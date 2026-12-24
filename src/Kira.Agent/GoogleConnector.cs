using System.Net;
using System.Net.Http.Headers;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Kira.Core;

namespace Kira.Agent;

/// <summary>
/// Google connectors for an owner-supplied OAuth desktop client. Tokens are stored through DPAPI.
/// Gmail is draft-only: this class never sends mail.
/// </summary>
public sealed class GoogleConnector
{
    private const string TokenSecret = "google_oauth";
    private const string TokenUrl = "https://oauth2.googleapis.com/token";
    private const string AuthUrl = "https://accounts.google.com/o/oauth2/v2/auth";
    public static readonly string[] Scopes =
    [
        "https://www.googleapis.com/auth/gmail.compose",
        "https://www.googleapis.com/auth/calendar.readonly",
        "https://www.googleapis.com/auth/drive.readonly",
        "https://www.googleapis.com/auth/spreadsheets"
    ];

    private readonly KiraConfig _config;
    private readonly HttpClient _http = new() { Timeout = TimeSpan.FromSeconds(30) };

    public GoogleConnector(KiraConfig config) => _config = config;

    // Config values win; environment variables are a fallback for CLI testing.
    private string ClientId => !string.IsNullOrWhiteSpace(_config.GoogleClientId)
        ? _config.GoogleClientId.Trim()
        : (Environment.GetEnvironmentVariable("GOOGLE_CLIENT_ID") ?? "").Trim();

    private string ClientSecret => !string.IsNullOrWhiteSpace(_config.GoogleClientSecret)
        ? _config.GoogleClientSecret.Trim()
        : (Environment.GetEnvironmentVariable("GOOGLE_CLIENT_SECRET") ?? "").Trim();

    public bool IsConfigured => !string.IsNullOrWhiteSpace(ClientId) && !string.IsNullOrWhiteSpace(ClientSecret);

    public static string BuildAuthUrl(string clientId, int port)
    {
        var redirect = Uri.EscapeDataString($"http://127.0.0.1:{port}/");
        var scope = Uri.EscapeDataString(string.Join(' ', Scopes));
        return $"{AuthUrl}?client_id={Uri.EscapeDataString(clientId)}&redirect_uri={redirect}&response_type=code" +
               $"&scope={scope}&access_type=offline&prompt=consent";
    }

    /// <summary>Google's token endpoint expects application/x-www-form-urlencoded, not JSON.</summary>
    public static string BuildTokenBody(string clientId, string clientSecret, string code, int port) =>
        new FormUrlEncodedContent(new Dictionary<string, string>
        {
            ["client_id"] = clientId, ["client_secret"] = clientSecret,
            ["code"] = code, ["grant_type"] = "authorization_code",
            ["redirect_uri"] = $"http://127.0.0.1:{port}/"
        }).ReadAsStringAsync().GetAwaiter().GetResult();

    public static string BuildRefreshBody(string clientId, string clientSecret, string refreshToken) =>
        new FormUrlEncodedContent(new Dictionary<string, string>
        {
            ["client_id"] = clientId, ["client_secret"] = clientSecret,
            ["refresh_token"] = refreshToken, ["grant_type"] = "refresh_token"
        }).ReadAsStringAsync().GetAwaiter().GetResult();

    /// <summary>RFC 822 message encoded for the Gmail drafts endpoint (base64url).</summary>
    public static string BuildGmailDraftRequest(string to, string subject, string body)
    {
        // Collapse CR/LF and whitespace runs so no header break can be injected.
        var safeSubject = System.Text.RegularExpressions.Regex.Replace(subject, @"\s+", " ").Trim();
        var safeTo = System.Text.RegularExpressions.Regex.Replace(to, @"\s+", "").Trim();
        var mime = $"To: {safeTo}\r\nSubject: {safeSubject}\r\nContent-Type: text/plain; charset=UTF-8\r\n\r\n{body}";
        var raw = Convert.ToBase64String(Encoding.UTF8.GetBytes(mime))
            .Replace('+', '-').Replace('/', '_').TrimEnd('=');
        return JsonSerializer.Serialize(new Dictionary<string, object?> { ["message"] = new Dictionary<string, object?> { ["raw"] = raw } });
    }

    private sealed class TokenState
    {
        public string AccessToken { get; set; } = "";
        public string RefreshToken { get; set; } = "";
        public DateTimeOffset ExpiresAt { get; set; }
    }

    private TokenState? LoadTokens()
    {
        var raw = Secrets.Get(TokenSecret);
        if (string.IsNullOrWhiteSpace(raw)) return null;
        try { return JsonSerializer.Deserialize<TokenState>(raw); }
        catch (JsonException) { return null; }
    }

    private void SaveTokens(TokenState state) => Secrets.Set(TokenSecret, JsonSerializer.Serialize(state));

    public bool HasToken => LoadTokens() is not null;

    /// <summary>Runs the loopback consent flow. Needs GoogleClientId/Secret from Settings.</summary>
    public async Task<(bool Ok, string Message)> ConnectAsync(CancellationToken ct = default)
    {
        if (!IsConfigured) return (false, "Set Google client id and secret in Settings first.");
        var port = FreePort();
        using var listener = new HttpListener();
        listener.Prefixes.Add($"http://127.0.0.1:{port}/");
        listener.Start();
        try
        {
            System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo(BuildAuthUrl(ClientId, port))
            { UseShellExecute = true });
            var ctx = await listener.GetContextAsync().WaitAsync(TimeSpan.FromMinutes(3), ct).ConfigureAwait(false);
            var error = ctx.Request.QueryString["error"] ?? "";
            var code = ctx.Request.QueryString["code"] ?? "";
            var html = error.Length > 0
                ? "<html><body>KIRA: consent was not granted. You can close this tab.</body></html>"
                : "<html><body>KIRA: you can close this tab.</body></html>";
            var bytes = Encoding.UTF8.GetBytes(html);
            ctx.Response.ContentType = "text/html";
            await ctx.Response.OutputStream.WriteAsync(bytes, ct).ConfigureAwait(false);
            ctx.Response.Close();
            if (error.Length > 0) return (false, $"Consent not granted: {error}");
            if (string.IsNullOrEmpty(code)) return (false, "No authorization code returned.");
            return await ExchangeAsync(code, port, ct).ConfigureAwait(false);
        }
        catch (TimeoutException) { return (false, "Consent timed out (3 minutes)."); }
        finally { try { listener.Stop(); } catch { } }
    }

    private async Task<(bool Ok, string Message)> ExchangeAsync(string code, int port, CancellationToken ct)
    {
        using var body = new StringContent(BuildTokenBody(ClientId, ClientSecret, code, port),
            Encoding.UTF8, "application/x-www-form-urlencoded");
        var res = await _http.PostAsync(TokenUrl, body, ct).ConfigureAwait(false);
        var text = await res.Content.ReadAsStringAsync(ct).ConfigureAwait(false);
        if (!res.IsSuccessStatusCode) return (false, $"Token exchange failed: {text[..Math.Min(text.Length, 200)]}");
        using var doc = JsonDocument.Parse(text);
        var state = new TokenState
        {
            AccessToken = doc.RootElement.GetProperty("access_token").GetString() ?? "",
            RefreshToken = doc.RootElement.TryGetProperty("refresh_token", out var rt) ? rt.GetString() ?? "" : "",
            ExpiresAt = DateTimeOffset.UtcNow.AddSeconds(doc.RootElement.TryGetProperty("expires_in", out var ex) ? ex.GetInt32() : 3600)
        };
        SaveTokens(state);
        return (true, "Google connected.");
    }

    private async Task<(string? Token, string? Error)> AccessTokenAsync(CancellationToken ct)
    {
        var state = LoadTokens();
        if (state is null) return (null, "Google is not connected. Use the 'connect google' command first.");
        if (state.ExpiresAt > DateTimeOffset.UtcNow.AddMinutes(2)) return (state.AccessToken, null);
        if (string.IsNullOrEmpty(state.RefreshToken)) return (state.AccessToken, null);
        using var body = new StringContent(BuildRefreshBody(ClientId, ClientSecret, state.RefreshToken),
            Encoding.UTF8, "application/x-www-form-urlencoded");
        var res = await _http.PostAsync(TokenUrl, body, ct).ConfigureAwait(false);
        var text = await res.Content.ReadAsStringAsync(ct).ConfigureAwait(false);
        if (!res.IsSuccessStatusCode)
            return (null, $"Google token refresh failed ({res.StatusCode}). Run 'connect google' again to sign in.");
        using var doc = JsonDocument.Parse(text);
        state.AccessToken = doc.RootElement.GetProperty("access_token").GetString() ?? "";
        state.ExpiresAt = DateTimeOffset.UtcNow.AddSeconds(doc.RootElement.TryGetProperty("expires_in", out var ex) ? ex.GetInt32() : 3600);
        if (doc.RootElement.TryGetProperty("refresh_token", out var newRt) && !string.IsNullOrEmpty(newRt.GetString()))
            state.RefreshToken = newRt.GetString()!;
        SaveTokens(state);
        return (state.AccessToken, null);
    }

    private async Task<(bool Ok, string Text)> CallAsync(HttpMethod method, string url, string? json, CancellationToken ct)
    {
        var (token, tokenError) = await AccessTokenAsync(ct).ConfigureAwait(false);
        if (token is null) return (false, tokenError ?? "Google is not connected.");
        var req = new HttpRequestMessage(method, url);
        req.Headers.Authorization = new AuthenticationHeaderValue("Bearer", token);
        if (json is not null) req.Content = new StringContent(json, Encoding.UTF8, "application/json");
        var res = await _http.SendAsync(req, ct).ConfigureAwait(false);
        var text = await res.Content.ReadAsStringAsync(ct).ConfigureAwait(false);
        return (res.IsSuccessStatusCode, res.IsSuccessStatusCode ? text : $"Google API {res.StatusCode}: {text[..Math.Min(text.Length, 200)]}");
    }

    public async Task<string> CreateGmailDraftAsync(string to, string subject, string body, CancellationToken ct = default)
    {
        var (ok, text) = await CallAsync(HttpMethod.Post, "https://gmail.googleapis.com/gmail/v1/users/me/drafts",
            BuildGmailDraftRequest(to, subject, body), ct).ConfigureAwait(false);
        if (!ok) return text;
        using var doc = JsonDocument.Parse(text);
        return "draft created (not sent): " + (doc.RootElement.TryGetProperty("id", out var id) ? id.GetString() : "ok");
    }

    public async Task<string> ListCalendarEventsAsync(int max = 10, CancellationToken ct = default)
    {
        var timeMin = Uri.EscapeDataString(DateTimeOffset.UtcNow.ToString("O"));
        var (ok, text) = await CallAsync(HttpMethod.Get,
            $"https://www.googleapis.com/calendar/v3/calendars/primary/events?maxResults={Math.Clamp(max, 1, 50)}&singleEvents=true&orderBy=startTime&timeMin={timeMin}",
            null, ct).ConfigureAwait(false);
        if (!ok) return text;
        using var doc = JsonDocument.Parse(text);
        if (!doc.RootElement.TryGetProperty("items", out var items)) return "no events";
        var lines = items.EnumerateArray().Select(e =>
            $"{(e.TryGetProperty("start", out var s) && s.TryGetProperty("dateTime", out var dt) ? dt.GetString() : "?")}  {(e.TryGetProperty("summary", out var sum) ? sum.GetString() : "(no title)")}");
        return string.Join("\n", lines);
    }

    public async Task<string> ListDriveFilesAsync(int max = 10, CancellationToken ct = default)
    {
        var (ok, text) = await CallAsync(HttpMethod.Get,
            $"https://www.googleapis.com/drive/v3/files?pageSize={Math.Clamp(max, 1, 50)}&fields=files(name,modifiedTime)", null, ct).ConfigureAwait(false);
        if (!ok) return text;
        using var doc = JsonDocument.Parse(text);
        if (!doc.RootElement.TryGetProperty("files", out var files)) return "no files";
        return string.Join("\n", files.EnumerateArray().Select(f =>
            $"{(f.TryGetProperty("modifiedTime", out var m) ? m.GetString() : "?")}  {(f.TryGetProperty("name", out var n) ? n.GetString() : "?")}"));
    }

    /// <summary>Creates a spreadsheet (used by the live test).</summary>
    public async Task<(bool Ok, string IdOrError)> CreateSpreadsheetAsync(string title, CancellationToken ct = default)
    {
        var body = JsonSerializer.Serialize(new Dictionary<string, object?> { ["properties"] = new Dictionary<string, object?> { ["title"] = title } });
        var (ok, text) = await CallAsync(HttpMethod.Post, "https://sheets.googleapis.com/v4/spreadsheets", body, ct).ConfigureAwait(false);
        if (!ok) return (false, text);
        using var doc = JsonDocument.Parse(text);
        var id = doc.RootElement.TryGetProperty("spreadsheetId", out var p) ? p.GetString() ?? "" : "";
        return id.Length > 0 ? (true, id) : (false, "no spreadsheetId in response");
    }

    public async Task<string> ReadSheetAsync(string spreadsheetId, string range, CancellationToken ct = default)
    {
        var url = $"https://sheets.googleapis.com/v4/spreadsheets/{Uri.EscapeDataString(spreadsheetId)}/values/{Uri.EscapeDataString(range)}";
        var (ok, text) = await CallAsync(HttpMethod.Get, url, null, ct).ConfigureAwait(false);
        return text;
    }

    public async Task<string> AppendSheetAsync(string spreadsheetId, string range, string value, CancellationToken ct = default)
    {
        var url = $"https://sheets.googleapis.com/v4/spreadsheets/{Uri.EscapeDataString(spreadsheetId)}/values/{Uri.EscapeDataString(range)}:append?valueInputOption=userEntered";
        var body = JsonSerializer.Serialize(new Dictionary<string, object?> { ["values"] = new[] { new[] { value } } });
        var (ok, text) = await CallAsync(HttpMethod.Post, url, body, ct).ConfigureAwait(false);
        return ok ? "row appended" : text;
    }

    private static int FreePort()
    {
        var l = new System.Net.Sockets.TcpListener(IPAddress.Loopback, 0);
        l.Start();
        var port = ((IPEndPoint)l.LocalEndpoint).Port;
        l.Stop();
        return port;
    }
}
