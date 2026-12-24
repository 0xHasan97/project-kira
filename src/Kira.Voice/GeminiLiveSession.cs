using System.Net.WebSockets;
using System.Text;
using System.Text.Json;

namespace Kira.Voice;

/// <summary>
/// Gemini Live native-audio session over a WebSocket: streams 16 kHz PCM input and receives
/// 24 kHz PCM audio plus text. The wire messages are unit-tested; live use needs the owner key.
/// </summary>
public sealed class GeminiLiveSession : IAsyncDisposable
{
    public const string Endpoint =
        "wss://generativelanguage.googleapis.com/ws/google.ai.generativelanguage.v1beta.GenerativeService.BidiGenerateContent";

    private readonly string _apiKey;
    private readonly string _model;
    private ClientWebSocket? _socket;
    private CancellationTokenSource? _cts;

    public event Action<string>? TextReceived;
    public event Action<byte[]>? AudioReceived;
    public event Action<string>? StatusChanged;
    public bool IsOpen => _socket?.State == WebSocketState.Open;

    public GeminiLiveSession(string apiKey, string model = "gemini-2.0-flash-exp")
    {
        _apiKey = apiKey;
        _model = string.IsNullOrWhiteSpace(model) ? "gemini-2.0-flash-exp" : model;
    }

    public static string SetupJson(string model) => JsonSerializer.Serialize(new
    {
        setup = new
        {
            model = model.StartsWith("models/", StringComparison.Ordinal) ? model : "models/" + model,
            generationConfig = new { responseModalities = new[] { "AUDIO" } }
        }
    });

    public static string AudioChunkJson(byte[] pcm16k) => JsonSerializer.Serialize(new
    {
        realtimeInput = new
        {
            mediaChunks = new[]
            {
                new { mimeType = "audio/pcm;rate=16000", data = Convert.ToBase64String(pcm16k) }
            }
        }
    });

    public async Task ConnectAsync(CancellationToken ct = default)
    {
        if (string.IsNullOrWhiteSpace(_apiKey)) throw new InvalidOperationException("Gemini Live needs an API key.");
        _socket = new ClientWebSocket();
        _cts = CancellationTokenSource.CreateLinkedTokenSource(ct);
        await _socket.ConnectAsync(new Uri($"{Endpoint}?key={_apiKey}"), _cts.Token).ConfigureAwait(false);
        await SendAsync(SetupJson(_model), _cts.Token).ConfigureAwait(false);
        _ = Task.Run(() => ReceiveLoopAsync(_cts.Token));
    }

    public Task SendAudioAsync(byte[] pcm16k, CancellationToken ct = default) =>
        SendAsync(AudioChunkJson(pcm16k), ct);

    public async Task SendTextAsync(string text, CancellationToken ct = default)
    {
        var json = JsonSerializer.Serialize(new { clientContent = new { turns = new[] { new { role = "user", parts = new[] { new { text } } } }, turnComplete = true } });
        await SendAsync(json, ct).ConfigureAwait(false);
    }

    private async Task SendAsync(string json, CancellationToken ct)
    {
        if (_socket is null || _socket.State != WebSocketState.Open)
            throw new InvalidOperationException("Session is not open.");
        var bytes = Encoding.UTF8.GetBytes(json);
        await _socket.SendAsync(bytes, WebSocketMessageType.Text, true, ct).ConfigureAwait(false);
    }

    private async Task ReceiveLoopAsync(CancellationToken ct)
    {
        var buffer = new byte[64 * 1024];
        try
        {
            while (!ct.IsCancellationRequested && _socket is { State: WebSocketState.Open })
            {
                using var ms = new System.IO.MemoryStream();
                WebSocketReceiveResult result;
                do
                {
                    result = await _socket.ReceiveAsync(buffer, ct).ConfigureAwait(false);
                    if (result.MessageType == WebSocketMessageType.Close)
                    {
                        StatusChanged?.Invoke("closed");
                        return;
                    }
                    ms.Write(buffer, 0, result.Count);
                } while (!result.EndOfMessage);

                HandleMessage(ms.ToArray());
            }
        }
        catch (OperationCanceledException) { }
        catch (Exception ex) { StatusChanged?.Invoke("error: " + ex.Message); }
    }

    private void HandleMessage(byte[] utf8)
    {
        try
        {
            using var doc = JsonDocument.Parse(utf8);
            var root = doc.RootElement;
            if (root.TryGetProperty("setupComplete", out _)) { StatusChanged?.Invoke("ready"); return; }
            if (!root.TryGetProperty("serverContent", out var sc)) return;
            if (sc.TryGetProperty("modelTurn", out var turn) && turn.TryGetProperty("parts", out var parts))
            {
                foreach (var part in parts.EnumerateArray())
                {
                    if (part.TryGetProperty("text", out var t) && t.ValueKind == JsonValueKind.String)
                        TextReceived?.Invoke(t.GetString() ?? "");
                    if (part.TryGetProperty("inlineData", out var inline) &&
                        inline.TryGetProperty("data", out var data) && data.ValueKind == JsonValueKind.String)
                    {
                        try { AudioReceived?.Invoke(Convert.FromBase64String(data.GetString() ?? "")); } catch { }
                    }
                }
            }
        }
        catch (JsonException) { }
    }

    public async ValueTask DisposeAsync()
    {
        try { _cts?.Cancel(); } catch { }
        if (_socket is not null)
        {
            try
            {
                if (_socket.State == WebSocketState.Open)
                    await _socket.CloseAsync(WebSocketCloseStatus.NormalClosure, "bye", CancellationToken.None).ConfigureAwait(false);
            }
            catch { }
            _socket.Dispose();
            _socket = null;
        }
        _cts?.Dispose();
        _cts = null;
    }
}
