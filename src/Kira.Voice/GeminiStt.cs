using System.Net.Http;
using System.Text;
using System.Text.Json;
using Kira.Core;

namespace Kira.Voice;

/// <summary>
/// Cloud speech-to-text through the Gemini API (models/gemini-3.5-transcribe) with the WAV sent inline.
/// Used as the fallback when the local whisper-cli command is not installed.
/// </summary>
public static class GeminiStt
{
    private static readonly HttpClient Http = new() { Timeout = TimeSpan.FromSeconds(60) };

    public static async Task<string> TranscribeAsync(string wavPath, KiraConfig config, CancellationToken ct = default)
    {
        if (config.OfflineOnly)
            throw new InvalidOperationException("offline_only is on: cloud transcription blocked.");
        if (string.IsNullOrWhiteSpace(config.ApiKey))
            throw new InvalidOperationException("No API key set for AI transcription.");
        var model = string.IsNullOrWhiteSpace(config.SttModel) ? "gemini-3.5-transcribe" : config.SttModel;
        var bytes = await File.ReadAllBytesAsync(wavPath, ct).ConfigureAwait(false);
        var body = new Dictionary<string, object?>
        {
            ["contents"] = new object[]
            {
                new Dictionary<string, object?>
                {
                    ["parts"] = new object[]
                    {
                        new Dictionary<string, object?> { ["text"] = "Transcribe this audio exactly as spoken. Return only the transcribed text, with no notes, labels or quotes." },
                        new Dictionary<string, object?> { ["inline_data"] = new Dictionary<string, object?> { ["mime_type"] = "audio/wav", ["data"] = Convert.ToBase64String(bytes) } }
                    }
                }
            },
            ["generationConfig"] = new Dictionary<string, object?> { ["temperature"] = 0 }
        };
        using var req = new HttpRequestMessage(HttpMethod.Post, $"https://generativelanguage.googleapis.com/v1beta/models/{model}:generateContent")
        {
            Content = new StringContent(JsonSerializer.Serialize(body), Encoding.UTF8, "application/json")
        };
        req.Headers.TryAddWithoutValidation("x-goog-api-key", config.ApiKey);
        using var res = await Http.SendAsync(req, ct).ConfigureAwait(false);
        var text = await res.Content.ReadAsStringAsync(ct).ConfigureAwait(false);
        if (!res.IsSuccessStatusCode)
            throw new InvalidOperationException($"Transcription {res.StatusCode}: {text[..Math.Min(text.Length, 200)]}");
        using var doc = JsonDocument.Parse(text);
        var sb = new StringBuilder();
        if (doc.RootElement.TryGetProperty("candidates", out var cands) && cands.ValueKind == JsonValueKind.Array && cands.GetArrayLength() > 0 &&
            cands[0].TryGetProperty("content", out var content) && content.TryGetProperty("parts", out var parts) && parts.ValueKind == JsonValueKind.Array)
        {
            foreach (var p in parts.EnumerateArray())
                if (p.TryGetProperty("text", out var t) && t.ValueKind == JsonValueKind.String) sb.Append(t.GetString());
        }
        return sb.ToString().Trim();
    }
}
