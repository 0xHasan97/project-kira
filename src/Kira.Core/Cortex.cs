using System.Text.RegularExpressions;

namespace Kira.Core;

/// <summary>Debounced, bounded event queue: bursts collapse and the queue never grows past a cap.</summary>
public sealed class EventRouter
{
    private readonly int _capacity;
    private readonly TimeSpan _debounce;
    private readonly Queue<(string Key, DateTimeOffset At)> _queue = new();
    private readonly object _lock = new();
    private DateTimeOffset _last;

    public EventRouter(int capacity = 32, TimeSpan? debounce = null)
    {
        _capacity = Math.Max(1, capacity);
        _debounce = debounce ?? TimeSpan.FromMilliseconds(250);
    }

    public int Count { get { lock (_lock) return _queue.Count; } }

    /// <summary>Returns true when the event is accepted (not debounced and within capacity).</summary>
    public bool Offer(string key, DateTimeOffset now)
    {
        lock (_lock)
        {
            if (now - _last < _debounce) return false;
            if (_queue.Count >= _capacity) _queue.Dequeue(); // drop oldest, keep bounded
            _queue.Enqueue((key, now));
            _last = now;
            return true;
        }
    }

    public (string Key, DateTimeOffset At)? Next()
    {
        lock (_lock) return _queue.Count == 0 ? null : _queue.Dequeue();
    }
}

public enum DisciplineMode { Disabled, Gentle, Contextual, Authorized }
public enum DisciplineAction { None, Nudge, Block }

/// <summary>
/// Discipline keeper: gentle nudges, never silent blocking. Respects quiet hours, recording
/// and owner grants. Authorized mode may block until the owner approves.
/// </summary>
public static class DisciplineKeeper
{
    public static DisciplineMode Parse(string? mode) =>
        Enum.TryParse<DisciplineMode>(mode, true, out var m) ? m : DisciplineMode.Contextual;

    public static DisciplineAction Decide(DisciplineMode mode, string intent, bool quiet, bool recording,
        bool meeting, bool reversible = true)
    {
        if (mode == DisciplineMode.Disabled) return DisciplineAction.None;
        if (quiet || recording || meeting) return DisciplineAction.None; // never interrupt quiet time
        if (string.IsNullOrWhiteSpace(intent)) return DisciplineAction.None;
        var distract = Regex.IsMatch(intent, @"\b(tiktok|instagram|reels|shorts|binge|doomscroll)\b",
            RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);
        if (!distract) return DisciplineAction.None;
        return mode switch
        {
            DisciplineMode.Gentle => DisciplineAction.Nudge,
            DisciplineMode.Contextual => reversible ? DisciplineAction.Nudge : DisciplineAction.Block,
            DisciplineMode.Authorized => DisciplineAction.Block,
            _ => DisciplineAction.None
        };
    }
}

public enum RiskLevel { Low, Medium, High, Overdue }

/// <summary>Deadline risk from a due date, with an alternative work slot suggestion.</summary>
public static class DeadlinePlanner
{
    public static (RiskLevel Level, string Suggestion) Assess(DateTimeOffset due, DateTimeOffset now)
    {
        var remaining = due - now;
        if (remaining <= TimeSpan.Zero)
            return (RiskLevel.Overdue, "Overdue: do the smallest next step now and move other work later.");
        if (remaining <= TimeSpan.FromHours(24))
            return (RiskLevel.High, $"Due in {Math.Max(1, (int)remaining.TotalHours)} h: start now in a 25 min block.");
        if (remaining <= TimeSpan.FromDays(3))
            return (RiskLevel.Medium, $"Due in {(int)remaining.TotalDays} d: split into two work blocks today and tomorrow.");
        return (RiskLevel.Low, $"Due in {(int)remaining.TotalDays} d: no action needed yet.");
    }
}

/// <summary>Content lifecycle: IDEA → SCRIPT → SHOOT → EDIT → PUBLISH → ANALYSIS.</summary>
public static class ContentPipeline
{
    public static readonly string[] States = ["IDEA", "SCRIPT", "SHOOT", "EDIT", "PUBLISH", "ANALYSIS"];

    public static bool IsValid(string state) => States.Contains(state, StringComparer.OrdinalIgnoreCase);

    /// <summary>Moves one step forward, or backward by one; rejects unknown states and skips.</summary>
    public static (bool Ok, string State) Transition(string current, string next)
    {
        var from = Array.FindIndex(States, s => s.Equals(current, StringComparison.OrdinalIgnoreCase));
        var to = Array.FindIndex(States, s => s.Equals(next, StringComparison.OrdinalIgnoreCase));
        if (from < 0 || to < 0 || Math.Abs(to - from) != 1) return (false, current);
        return (true, States[to]);
    }
}

/// <summary>Opt-in signed update check: compares versions, verifies SHA-256, never installs silently.</summary>
public static class UpdateService
{
    public sealed record Manifest(string Version, string Url, string Sha256);

    public static bool IsNewer(string current, string candidate)
    {
        return Version.TryParse(Normalize(current), out var cur) &&
               Version.TryParse(Normalize(candidate), out var cand) && cand > cur;
    }

    private static string Normalize(string v)
    {
        var plus = v.IndexOf('+');
        if (plus >= 0) v = v[..plus];
        var dash = v.IndexOf('-');
        if (dash >= 0) v = v[..dash];
        return v;
    }

    public static string? VerifyFile(string path, string expectedSha256)
    {
        if (!File.Exists(path)) return "file missing";
        if (string.IsNullOrWhiteSpace(expectedSha256)) return "manifest has no hash";
        var actual = Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(File.ReadAllBytes(path)));
        return actual.Equals(expectedSha256.Trim(), StringComparison.OrdinalIgnoreCase)
            ? null : "hash mismatch";
    }

    public const string GitHubLatestUrl = "https://api.github.com/repos/0xHasan97/project-kira/releases/latest";

    public sealed record CheckResult(bool UpdateAvailable, string Version, string Url, string Message);

    /// <summary>Reads the GitHub "latest release" reply: tag_name and html_url. Drafts and pre-releases are ignored.</summary>
    public static (string Version, string Url)? ParseGitHubRelease(string json)
    {
        try
        {
            using var doc = System.Text.Json.JsonDocument.Parse(json);
            var r = doc.RootElement;
            if (r.TryGetProperty("draft", out var d) && d.ValueKind == System.Text.Json.JsonValueKind.True) return null;
            if (r.TryGetProperty("prerelease", out var pr) && pr.ValueKind == System.Text.Json.JsonValueKind.True) return null;
            var tag = r.TryGetProperty("tag_name", out var t) ? t.GetString() ?? "" : "";
            var url = r.TryGetProperty("html_url", out var h) ? h.GetString() ?? "" : "";
            if (tag.StartsWith("v", StringComparison.OrdinalIgnoreCase)) tag = tag[1..];
            if (tag.Length == 0 || !url.StartsWith("https://", StringComparison.OrdinalIgnoreCase)) return null;
            return (tag, url);
        }
        catch { return null; }
    }

    /// <summary>Checks for a newer release. Uses the owner's manifest when set, otherwise GitHub's latest release.</summary>
    public static async Task<CheckResult> CheckAsync(string? manifestUrl, string current, CancellationToken ct = default)
    {
        using var http = new System.Net.Http.HttpClient { Timeout = TimeSpan.FromSeconds(12) };
        http.DefaultRequestHeaders.UserAgent.ParseAdd("KIRA/" + current);
        try
        {
            if (!string.IsNullOrWhiteSpace(manifestUrl))
            {
                var json = await http.GetStringAsync(manifestUrl.Trim(), ct).ConfigureAwait(false);
                var m = ParseManifest(json);
                if (m is null) return new(false, "", "", "The update manifest is not valid.");
                var newer = IsNewer(current, m.Version);
                return new(newer, m.Version, m.Url, newer ? $"Update {m.Version} is available. You have {current}." : $"You have the newest version ({current}).");
            }
            var gh = await http.GetStringAsync(GitHubLatestUrl, ct).ConfigureAwait(false);
            var r = ParseGitHubRelease(gh);
            if (r is null) return new(false, "", "", "GitHub did not return a release.");
            var n = IsNewer(current, r.Value.Version);
            return new(n, r.Value.Version, r.Value.Url, n ? $"Update {r.Value.Version} is available. You have {current}." : $"You have the newest version ({current}).");
        }
        catch (Exception ex) when (ex is System.Net.Http.HttpRequestException or TaskCanceledException or OperationCanceledException)
        {
            return new(false, "", "", "Could not check for updates. Check the internet connection.");
        }
    }

    public static Manifest? ParseManifest(string json)
    {
        try
        {
            using var doc = System.Text.Json.JsonDocument.Parse(json);
            var r = doc.RootElement;
            var v = r.GetProperty("version").GetString() ?? "";
            var u = r.GetProperty("url").GetString() ?? "";
            var s = r.GetProperty("sha256").GetString() ?? "";
            if (v.Length == 0 || u.Length == 0 || s.Length != 64) return null;
            if (!u.StartsWith("https://", StringComparison.OrdinalIgnoreCase)) return null;
            return new Manifest(v, u, s);
        }
        catch { return null; }
    }
}
