using System.Net.Http.Headers;
using System.Text;
using System.Text.Json;
using Kira.Core;

namespace Kira.Agent;

/// <summary>
/// OpenAI-compatible chat client (works with OpenAI, Gemini via OpenAI-compat
/// endpoint, and local Ollama/LM Studio). Vision messages carry base64 JPEG.
/// When <see cref="KiraConfig.OfflineOnly"/> is set, only loopback endpoints are allowed.
/// </summary>
public sealed class LlmClient
{
    private readonly HttpClient _http = new() { Timeout = TimeSpan.FromSeconds(60) };
    private readonly KiraConfig _config;
    private readonly Action<int, int>? _onUsage;

    public LlmClient(KiraConfig config, Action<int, int>? onUsage = null)
    {
        _config = config;
        _onUsage = onUsage;
    }

    public (int In, int Out) LastUsage { get; private set; }

    public static bool IsLoopback(Uri uri) =>
        uri.IsLoopback ||
        uri.Host.Equals("localhost", StringComparison.OrdinalIgnoreCase) ||
        uri.Host.Equals("127.0.0.1", StringComparison.Ordinal) ||
        uri.Host.Equals("::1", StringComparison.Ordinal);

    /// <summary>
    /// Returns either plain reply text or, when the model called a tool,
    /// a JSON string like {"function_call":{"name":...,"arguments":...}}
    /// that <see cref="KiraAgent"/> parses and executes.
    /// </summary>
    public async Task<string> ChatAsync(string system, List<(string Role, string Text, byte[]? Image)> messages,
        string? toolsJson = null, CancellationToken ct = default, string? model = null)
    {
        var endpoint = new Uri(_config.BaseUrl.TrimEnd('/') + "/chat/completions");
        if (_config.OfflineOnly && !IsLoopback(endpoint))
            throw new InvalidOperationException("offline_only is on: external model request blocked. Use a local endpoint (for example http://127.0.0.1:8080/v1).");

        var chatMessages = new List<object> { new Dictionary<string, object?> { ["role"] = "system", ["content"] = system } };
        chatMessages.AddRange(messages.Select(m =>
        {
            if (m.Image is null)
                return (object)new Dictionary<string, object?> { ["role"] = m.Role, ["content"] = m.Text };
            return new Dictionary<string, object?>
            {
                ["role"] = m.Role,
                ["content"] = new object[]
                {
                    new Dictionary<string, object?> { ["type"] = "text", ["text"] = m.Text },
                    new Dictionary<string, object?> { ["type"] = "image_url",
                        ["image_url"] = new Dictionary<string, object?>
                        { ["url"] = $"data:image/jpeg;base64,{Convert.ToBase64String(m.Image)}" } }
                }
            };
        }));

        var body = new Dictionary<string, object?>
        {
            ["model"] = string.IsNullOrWhiteSpace(model) ? _config.ChatModel : model,
            ["temperature"] = 0.2,
            ["messages"] = chatMessages,
        };
        if (toolsJson is not null)
        {
            body["tools"] = JsonSerializer.Deserialize<object>(toolsJson);
            body["tool_choice"] = "auto";
        }

        var req = new HttpRequestMessage(HttpMethod.Post, endpoint)
        {
            Content = new StringContent(JsonSerializer.Serialize(body), Encoding.UTF8, "application/json")
        };
        if (!string.IsNullOrEmpty(_config.ApiKey))
            req.Headers.Authorization = new AuthenticationHeaderValue("Bearer", _config.ApiKey);

        var res = await _http.SendAsync(req, ct);
        var text = await res.Content.ReadAsStringAsync(ct);
        if (!res.IsSuccessStatusCode)
            throw new InvalidOperationException($"LLM {res.StatusCode}: {text[..Math.Min(text.Length, 300)]}");

        using var doc = JsonDocument.Parse(text);
        if (doc.RootElement.TryGetProperty("usage", out var usage) && usage.ValueKind == JsonValueKind.Object)
        {
            var tin = usage.TryGetProperty("prompt_tokens", out var p) && p.TryGetInt32(out var pi) ? pi : 0;
            var tout = usage.TryGetProperty("completion_tokens", out var c) && c.TryGetInt32(out var ci) ? ci : 0;
            LastUsage = (tin, tout);
            _onUsage?.Invoke(tin, tout);
        }

        var message = doc.RootElement.GetProperty("choices")[0].GetProperty("message");

        // Tool-call responses: normalise to the function_call shape the agent parses.
        if (message.TryGetProperty("tool_calls", out var tc) && tc.ValueKind == JsonValueKind.Array && tc.GetArrayLength() > 0)
        {
            var fn = tc[0].GetProperty("function");
            return JsonSerializer.Serialize(new Dictionary<string, object?>
            {
                ["function_call"] = new Dictionary<string, object?>
                {
                    ["name"] = fn.GetProperty("name").GetString(),
                    ["arguments"] = fn.GetProperty("arguments").GetRawText()
                }
            });
        }

        if (message.TryGetProperty("content", out var content) && content.ValueKind == JsonValueKind.String)
            return content.GetString() ?? "";

        return "";
    }

    /// <summary>Vision pass: extract text/status from the current frame.</summary>
    public Task<string> ReadScreenAsync(byte[] jpeg, string instruction, CancellationToken ct = default) =>
        ChatAsync("You read computer screens precisely and report exactly what is shown.",
            [("user", instruction, jpeg)], ct: ct,
            model: string.IsNullOrWhiteSpace(_config.VisionModel) ? _config.ChatModel : _config.VisionModel);
}
