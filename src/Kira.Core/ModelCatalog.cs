using System.Net.Http.Headers;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace Kira.Core;

/// <summary>
/// API key detection and model choice. Ported from the three references:
/// ITACHI Itachi.Service/Cloud.cs (provider list, /models prompt, Pick filter and suggestion),
/// Nyx nyx/brains.json + nyx/api_brain.py (per-service base URL and model), and
/// Voxa index.html (Groq Whisper: whisper-large-v3-turbo on api.groq.com/openai/v1).
/// </summary>
public static class ModelCatalog
{
    public sealed record ProviderInfo(string Id, string Name, string Base, string KeyPage, string Chat, string Stt);

    public static readonly IReadOnlyList<ProviderInfo> Providers =
    [
        new("gemini", "Google Gemini", "https://generativelanguage.googleapis.com/v1beta/openai", "https://aistudio.google.com/apikey", "gemini-3.5-flash-lite", "gemini-3.5-transcribe"),
        new("openai", "OpenAI (ChatGPT)", "https://api.openai.com/v1", "https://platform.openai.com/api-keys", "gpt-4o-mini", ""),
        new("openrouter", "OpenRouter", "https://openrouter.ai/api/v1", "https://openrouter.ai/settings/keys", "anthropic/claude-haiku-4.5", ""),
        new("fireworks", "Fireworks", "https://api.fireworks.ai/inference/v1", "https://fireworks.ai/account/api-keys", "accounts/fireworks/routers/deepseek-v4p1-flash-1214-ultrafast", ""),
        new("groq", "Groq", "https://api.groq.com/openai/v1", "https://console.groq.com/keys", "openai/gpt-oss-120b", "whisper-large-v3-turbo"),
    ];

    public static ProviderInfo? Info(string? id) =>
        Providers.FirstOrDefault(p => string.Equals(p.Id, id, StringComparison.OrdinalIgnoreCase));

    /// <summary>Which service a pasted key belongs to. "" = not recognised.</summary>
    public static string Detect(string? key)
    {
        var k = (key ?? "").Trim();
        if (k.Length < 12) return "";
        if (k.StartsWith("AIza", StringComparison.Ordinal) || k.StartsWith("AQ.", StringComparison.Ordinal)) return "gemini";
        if (k.StartsWith("sk-or-", StringComparison.Ordinal)) return "openrouter";
        if (k.StartsWith("gsk_", StringComparison.Ordinal)) return "groq";
        if (k.StartsWith("fw_", StringComparison.Ordinal)) return "fireworks";
        if (k.StartsWith("sk-proj-", StringComparison.Ordinal) || k.StartsWith("sk-", StringComparison.Ordinal)) return "openai";
        return "";
    }

    /// <summary>Sets provider, base URL and default models from the key. Returns null when the key shape is unknown.</summary>
    public static ProviderInfo? Apply(string key, KiraConfig cfg)
    {
        var p = Info(Detect(key));
        if (p is null) return null;
        cfg.Provider = p.Id;
        cfg.BaseUrl = p.Base;
        cfg.ApiKey = key.Trim();
        cfg.ChatModel = p.Chat;
        cfg.VisionModel = p.Chat;
        cfg.SttModel = p.Stt;
        return p;
    }

    /// <summary>Repairs a config whose saved key does not match its provider (for example a Gemini key left on the OpenAI default).</summary>
    public static bool Reconcile(KiraConfig cfg)
    {
        var p = Info(Detect(cfg.ApiKey));
        if (p is null) return false;
        var changed = false;
        var baseIsDefault = string.Equals(cfg.BaseUrl, "https://api.openai.com/v1", StringComparison.OrdinalIgnoreCase) || string.IsNullOrWhiteSpace(cfg.BaseUrl);
        if (!string.Equals(cfg.Provider, p.Id, StringComparison.OrdinalIgnoreCase) && (cfg.Provider == "openai" || baseIsDefault))
        {
            cfg.Provider = p.Id; cfg.BaseUrl = p.Base; changed = true;
        }
        if (string.IsNullOrWhiteSpace(cfg.ChatModel)) { cfg.ChatModel = p.Chat; changed = true; }
        if (string.IsNullOrWhiteSpace(cfg.VisionModel)) { cfg.VisionModel = cfg.ChatModel; changed = true; }
        if (p.Id == "gemini" && cfg.ChatModel.StartsWith("gemini-2.0", StringComparison.OrdinalIgnoreCase)) { cfg.ChatModel = p.Chat; changed = true; }
        if (p.Id == "gemini" && cfg.VisionModel.StartsWith("gemini-2.0", StringComparison.OrdinalIgnoreCase)) { cfg.VisionModel = cfg.ChatModel; changed = true; }
        if (string.IsNullOrWhiteSpace(cfg.SttModel) || (p.Id == "groq" && !cfg.SttModel.Contains("whisper", StringComparison.OrdinalIgnoreCase)))
        {
            // Gemini speech model cannot serve a Groq key, and Groq Whisper cannot serve a Gemini key.
            if (p.Stt.Length > 0 || p.Id == "groq") { cfg.SttModel = p.Stt; changed = true; }
        }
        return changed;
    }

    private static readonly Regex Noise = new(
        "embed|whisper|tts|audio|image|imagen|veo|lyria|dall-e|moderation|realtime|transcri|-live|guard|sora|babbage|davinci|-search|computer-use|robotics|aqa",
        RegexOptions.IgnoreCase | RegexOptions.Compiled);
    private static readonly Regex Speech = new("whisper|transcribe|transcription", RegexOptions.IgnoreCase | RegexOptions.Compiled);

    public sealed record Fetched(List<string> Models, string Suggested, string Speech);

    /// <summary>Asks the service for its model list, drops non-chat models (ITACHI Cloud.Pick), and suggests one.</summary>
    public static Fetched ParseModels(string provider, string json)
    {
        var (raw, allIds) = ReadIds(json);
        var of = raw;
        if (provider is "openai" or "groq")
            of = [.. of.OrderByDescending(m => m.Created ?? 0)];
        if (provider == "openrouter")
            of = [.. of.Where(m => m.Tools)]; // without tools it can't act (ITACHI)
        var ids = of.Select(m => m.Id).Select(i => i.StartsWith("models/", StringComparison.Ordinal) ? i[7..] : i)
            .Where(i => !Noise.IsMatch(i)).Distinct(StringComparer.OrdinalIgnoreCase).ToList();
        string? First(string like) => ids.FirstOrDefault(i => Regex.IsMatch(i, like, RegexOptions.IgnoreCase));
        var best = provider switch
        {
            "gemini" => (ids.Contains("gemini-3.5-flash-lite") ? "gemini-3.5-flash-lite" : First("^gemini-flash-latest$")) ?? First("flash"),
            "openai" => First(@"^gpt-[\d.]+-mini$") ?? First(@"^gpt-\d"),
            "openrouter" => First(":free$"),
            "groq" => First("gpt-oss-120b") ?? First(@"llama.*70b"),
            "fireworks" => ids.Contains("accounts/fireworks/routers/deepseek-v4p1-flash-1214-ultrafast") ? "accounts/fireworks/routers/deepseek-v4p1-flash-1214-ultrafast" : null,
            _ => null,
        } ?? ids.FirstOrDefault() ?? "";

        var speech = "";
        if (provider == "gemini")
            speech = allIds.FirstOrDefault(i => Regex.IsMatch(i, @"^gemini-.*transcribe", RegexOptions.IgnoreCase)) ?? "";
        else if (provider == "groq")
            speech = allIds.Contains("whisper-large-v3-turbo") ? "whisper-large-v3-turbo" : allIds.FirstOrDefault(i => Speech.IsMatch(i)) ?? "";
        return new(ids, best, speech);
    }

    private static (List<(string Id, bool Tools, long? Created)> Raw, List<string> All) ReadIds(string json)
    {
        var raw = new List<(string, bool, long?)>();
        var all = new List<string>();
        using var doc = JsonDocument.Parse(json);
        var root = doc.RootElement;
        if (root.ValueKind != JsonValueKind.Object || !root.TryGetProperty("data", out var list) || list.ValueKind != JsonValueKind.Array)
            throw new JsonException("no model list");
        foreach (var m in list.EnumerateArray())
        {
            if (!m.TryGetProperty("id", out var id) || id.ValueKind != JsonValueKind.String) continue;
            var s = id.GetString() ?? "";
            if (s.Length == 0) continue;
            var plain = s.StartsWith("models/", StringComparison.Ordinal) ? s[7..] : s;
            all.Add(plain);
            var tools = false;
            if (m.TryGetProperty("supported_parameters", out var sp) && sp.ValueKind == JsonValueKind.Array)
                tools = sp.EnumerateArray().Any(x => x.ValueKind == JsonValueKind.String && x.GetString() == "tools");
            long? created = m.TryGetProperty("created", out var c) && c.TryGetInt64(out var cv) ? cv : null;
            raw.Add((s, tools, created));
        }
        return (raw, all);
    }

    private static readonly HttpClient Http = new() { Timeout = TimeSpan.FromSeconds(12) };

    /// <summary>Checks the key against GET /models and returns the pick. Throws with a short reason on failure.</summary>
    public static async Task<Fetched> FetchAsync(string providerId, string baseUrl, string apiKey, CancellationToken ct = default)
    {
        var p = Info(providerId) ?? throw new InvalidOperationException("Unknown AI service.");
        var baseUrlNow = string.IsNullOrWhiteSpace(baseUrl) ? p.Base : baseUrl.TrimEnd('/');
        using var req = new HttpRequestMessage(HttpMethod.Get, baseUrlNow + "/models");
        req.Headers.Authorization = new AuthenticationHeaderValue("Bearer", apiKey);
        if (p.Id == "openrouter")
        {
            // It shows its models to anyone, so the key is asked about first (ITACHI).
            using var kreq = new HttpRequestMessage(HttpMethod.Get, baseUrlNow + "/key");
            kreq.Headers.Authorization = new AuthenticationHeaderValue("Bearer", apiKey);
            using var kres = await Http.SendAsync(kreq, ct).ConfigureAwait(false);
            if (!kres.IsSuccessStatusCode)
                throw new InvalidOperationException(Explain(p, (int)kres.StatusCode));
        }
        using var res = await Http.SendAsync(req, ct).ConfigureAwait(false);
        var text = await res.Content.ReadAsStringAsync(ct).ConfigureAwait(false);
        if (!res.IsSuccessStatusCode)
            throw new InvalidOperationException(Explain(p, (int)res.StatusCode));
        return ParseModels(p.Id, text);
    }

    private static string Explain(ProviderInfo p, int code) => (code is 401 or 403 || code == 400)
        ? $"{p.Name} refused the key. Check that you copied all of it."
        : code == 402 ? $"{p.Name} says there is no credit left on your account."
        : code == 404 ? $"{p.Name} did not offer a model list at this address."
        : $"{p.Name} answered with code {code}.";
}
