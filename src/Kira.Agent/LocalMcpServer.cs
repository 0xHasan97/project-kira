using System.Net;
using System.Net.Sockets;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Kira.Core;
using Kira.Store;

namespace Kira.Agent;

/// <summary>
/// Loopback-only, bearer-token MCP-style JSON-RPC endpoint with a read-only tool subset.
/// The token is generated per launch (256 bits). Nothing outside 127.0.0.1 can connect.
/// </summary>
public sealed class LocalMcpServer : IDisposable
{
    private readonly HttpListener _listener = new();
    private readonly CancellationTokenSource _cts = new();
    private readonly AgentTools _tools;
    private readonly string _token;
    private Task? _loop;

    public int Port { get; }
    public string Token => _token;
    public string Url => $"http://127.0.0.1:{Port}/mcp";
    public static string InfoPath =>
        Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "KIRA", "mcp.json");

    public LocalMcpServer(AgentTools tools, string? portOverride = null)
    {
        _tools = tools;
        Port = portOverride is not null && int.TryParse(portOverride, out var p) ? p : FreePort();
        _token = Convert.ToHexString(RandomNumberGenerator.GetBytes(32));
        _listener.Prefixes.Add($"http://127.0.0.1:{Port}/");
    }

    private static int FreePort()
    {
        var l = new TcpListener(IPAddress.Loopback, 0);
        l.Start();
        var port = ((IPEndPoint)l.LocalEndpoint).Port;
        l.Stop();
        return port;
    }

    public void Start()
    {
        _listener.Start();
        Directory.CreateDirectory(Path.GetDirectoryName(InfoPath)!);
        File.WriteAllText(InfoPath, JsonSerializer.Serialize(new
        {
            url = Url, token = _token, version = VersionInfo.Current, startedAt = DateTimeOffset.UtcNow.ToString("O")
        }, new JsonSerializerOptions { WriteIndented = true }));
        _loop = Task.Run(() => AcceptLoopAsync(_cts.Token));
    }

    private async Task AcceptLoopAsync(CancellationToken ct)
    {
        while (!ct.IsCancellationRequested && _listener.IsListening)
        {
            HttpListenerContext ctx;
            try { ctx = await _listener.GetContextAsync().ConfigureAwait(false); }
            catch { break; }
            _ = Task.Run(() => HandleAsync(ctx), ct);
        }
    }

    private async Task HandleAsync(HttpListenerContext ctx)
    {
        try
        {
            var auth = ctx.Request.Headers["Authorization"] ?? "";
            var expected = "Bearer " + _token;
            if (!CryptographicOperations.FixedTimeEquals(Encoding.UTF8.GetBytes(auth), Encoding.UTF8.GetBytes(expected)))
            {
                await WriteAsync(ctx, 401, """{"error":"unauthorized"}""").ConfigureAwait(false);
                return;
            }
            if (ctx.Request.HttpMethod != "POST")
            {
                await WriteAsync(ctx, 405, """{"error":"POST only"}""").ConfigureAwait(false);
                return;
            }
            using var reader = new StreamReader(ctx.Request.InputStream, Encoding.UTF8);
            var body = await reader.ReadToEndAsync().ConfigureAwait(false);
            using var doc = JsonDocument.Parse(body);
            var id = doc.RootElement.TryGetProperty("id", out var idEl) ? idEl.Clone() : (JsonElement?)null;
            var method = doc.RootElement.TryGetProperty("method", out var m) ? m.GetString() ?? "" : "";
            object result = HandleMethod(method, doc.RootElement);
            var payload = JsonSerializer.Serialize(new Dictionary<string, object?>
            {
                ["jsonrpc"] = "2.0", ["id"] = id, ["result"] = result
            });
            await WriteAsync(ctx, 200, payload).ConfigureAwait(false);
        }
        catch (Exception ex)
        {
            try { await WriteAsync(ctx, 400, JsonSerializer.Serialize(new { error = ex.Message })).ConfigureAwait(false); }
            catch { }
        }
    }

    private object HandleMethod(string method, JsonElement root)
    {
        switch (method)
        {
            case "initialize":
                return new Dictionary<string, object?>
                {
                    ["protocolVersion"] = "2024-11-05",
                    ["serverInfo"] = new Dictionary<string, object?> { ["name"] = "kira", ["version"] = VersionInfo.Current },
                    ["capabilities"] = new Dictionary<string, object?> { ["tools"] = new Dictionary<string, object?>() }
                };
            case "tools/list":
                return new Dictionary<string, object?> { ["tools"] = ToolList() };
            case "tools/call":
                var prm = root.TryGetProperty("params", out var p) ? p : default;
                var name = prm.ValueKind == JsonValueKind.Object && prm.TryGetProperty("name", out var n) ? n.GetString() ?? "" : "";
                var args = prm.ValueKind == JsonValueKind.Object && prm.TryGetProperty("arguments", out var a) ? a : default;
                return new Dictionary<string, object?>
                {
                    ["content"] = new object[]
                    {
                        new Dictionary<string, object?> { ["type"] = "text", ["text"] = CallTool(name, args) }
                    }
                };
            default:
                throw new InvalidOperationException($"unknown method: {method}");
        }
    }

    private static object[] ToolList() =>
    [
        Tool("kira_status", "KIRA version and mode", new { type = "object", properties = new { } }),
        Tool("list_elements", "Visible UI elements with badge numbers", new { type = "object", properties = new { max = new { type = "integer" } } }),
        Tool("read_file", "Read a workspace file (max 64 KB)", new { type = "object", properties = new { name = new { type = "string" } }, required = new[] { "name" } }),
        Tool("list_files", "List workspace files", new { type = "object", properties = new { } })
    ];

    private static object Tool(string name, string description, object schema) => new Dictionary<string, object?>
    {
        ["name"] = name, ["description"] = description, ["inputSchema"] = schema
    };

    private string CallTool(string name, JsonElement args)
    {
        string Arg(string key) =>
            args.ValueKind == JsonValueKind.Object && args.TryGetProperty(key, out var v) && v.ValueKind == JsonValueKind.String
                ? v.GetString() ?? "" : "";

        switch (name)
        {
            case "kira_status":
                return $"KIRA {VersionInfo.Current} ready";
            case "list_elements":
                var max = args.ValueKind == JsonValueKind.Object && args.TryGetProperty("max", out var mx) && mx.TryGetInt32(out var mi) ? mi : 20;
                return _tools.ListElements(Math.Clamp(max, 1, 40));
            case "read_file":
                var file = Arg("name");
                if (string.IsNullOrWhiteSpace(file) || file.IndexOfAny(Path.GetInvalidFileNameChars()) >= 0)
                    return "rejected: name must be a plain file name";
                return _tools.ReadFile(Path.Combine(AgentTools.Workspace, file));
            case "list_files":
                return _tools.ListFiles(AgentTools.Workspace);
            default:
                return $"rejected: unknown tool {name}";
        }
    }

    private static async Task WriteAsync(HttpListenerContext ctx, int status, string body)
    {
        ctx.Response.StatusCode = status;
        ctx.Response.ContentType = "application/json";
        var bytes = Encoding.UTF8.GetBytes(body);
        ctx.Response.ContentLength64 = bytes.Length;
        await ctx.Response.OutputStream.WriteAsync(bytes).ConfigureAwait(false);
        ctx.Response.Close();
    }

    public void Dispose()
    {
        try { _cts.Cancel(); } catch { }
        try { _listener.Stop(); _listener.Close(); } catch { }
        try { if (File.Exists(InfoPath)) File.Delete(InfoPath); } catch { }
    }
}
