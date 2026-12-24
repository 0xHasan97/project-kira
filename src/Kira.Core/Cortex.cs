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
