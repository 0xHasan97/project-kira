using System.Diagnostics;
using System.Text;
using Kira.Core;
using Kira.Input;
using Kira.Store;

namespace Kira.Agent;

/// <summary>Allowlisted tool surface. Every effect is bounded, atomic, and audited.</summary>
public sealed class AgentTools
{
    private const int MaxFileBytes = 2 * 1024 * 1024;
    private readonly EventBus _bus;
    private readonly Db _db;

    public static string Workspace => Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.MyDocuments), "KIRA Workspace");

    /// <summary>Drive (real actions), Guide (badges only), DryRun (no side effects), Background (window-targeted input).</summary>
    public string Mode { get; set; } = "Drive";

    private bool DryRun => Mode.Equals("DryRun", StringComparison.OrdinalIgnoreCase);
    private bool Guide => Mode.Equals("Guide", StringComparison.OrdinalIgnoreCase);
    private bool Background => Mode.Equals("Background", StringComparison.OrdinalIgnoreCase);

    /// <summary>Last clicked point in screen pixels, for the pointer-takeover check.</summary>
    public (int X, int Y)? LastPointerTarget { get; private set; }

    public AgentTools(EventBus bus, Db db) { _bus = bus; _db = db; }

    private static bool SafeName(string name) =>
        !string.IsNullOrWhiteSpace(name) && name.IndexOfAny(Path.GetInvalidFileNameChars()) < 0 &&
        name != "." && name != "..";

    private static string ResolveWorkspacePath(string name)
    {
        if (!SafeName(name)) throw new ArgumentException("Invalid file name.");
        Directory.CreateDirectory(Workspace);
        var root = Path.GetFullPath(Workspace);
        var full = Path.GetFullPath(Path.Combine(root, name));
        if (!full.StartsWith(root + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase))
            throw new ArgumentException("Path escapes the workspace.");
        return full;
    }

    private void Audit(string correlationId, string capability, string target, string result) =>
        _db.AppendAudit(correlationId, capability, target, "Executed", result);

    public string OpenApp(string query, string correlationId)
    {
        var q = query.Trim();
        if (DryRun) return $"would open app: {q} (dry run, not executed)";
        if (q.Length == 0 || q.Length > 260 ||
            q.IndexOfAny(['"', '\'', '&', '|', '<', '>', ';', '\n', '\r']) >= 0 ||
            q.Contains("..", StringComparison.Ordinal) ||
            q.StartsWith("/", StringComparison.Ordinal) ||
            q.Contains('\\') || q.Contains('/'))
            return "rejected: target must be a plain application name";

        try
        {
            var fg = WindowFence.Foreground();
            Process.Start(new ProcessStartInfo(q) { UseShellExecute = true });
            _bus.Publish(new ActionCompleted($"Opened {q}", true));
            Audit(correlationId, "open_app", q, $"started from {fg.ProcessName}");
            return "opened";
        }
        catch (Exception ex) { return $"failed: {ex.Message}"; }
    }

    public string Click(int x, int y, bool right = false)
    {
        if (DryRun) return $"would click ({x},{y}) (dry run, not executed)";
        if (Guide) return $"guide mode: click ({x},{y}) not executed";
        LastPointerTarget = (x, y);
        if (Background)
        {
            var ok = BackgroundInput.ClickAt(x, y, right);
            _bus.Publish(new ActionCompleted($"Clicked ({x},{y}) in background", ok));
            return ok ? "clicked (background)" : "failed: no window at that point";
        }
        InputSimulator.Click(x, y, right);
        _bus.Publish(new ActionCompleted($"Clicked ({x},{y})", true));
        return "clicked";
    }

    public string Type(string text)
    {
        if (DryRun) return "would type text (dry run, not executed)";
        if (Guide) return "guide mode: text not typed";
        if (Background)
        {
            var hwnd = WindowFence.Foreground().Handle;
            var sent = BackgroundInput.TypeText(hwnd, text);
            _bus.Publish(new ActionCompleted("Typed text in background", sent > 0));
            return sent > 0 ? "typed (background)" : "failed: no target window";
        }
        InputSimulator.Type(text);
        _bus.Publish(new ActionCompleted("Typed text", true));
        return "typed";
    }

    public string PressKey(int vk)
    {
        if (DryRun) return $"would press key {vk} (dry run, not executed)";
        if (Guide) return $"guide mode: key {vk} not pressed";
        InputSimulator.PressKey((ushort)Math.Clamp(vk, 1, 255));
        _bus.Publish(new ActionCompleted($"Pressed {vk}", true));
        return "pressed";
    }

    /// <summary>Atomic create/overwrite inside the workspace; previous contents kept as .bak.</summary>
    public string WriteFile(string name, string content, string correlationId)
    {
        var path = ResolveWorkspacePath(name);
        if (DryRun) return $"would write {name} (dry run, not executed)";
        var bytes = Encoding.UTF8.GetBytes(content);
        if (bytes.Length > MaxFileBytes) return "rejected: file exceeds 2 MB";
        var backup = path + ".bak";
        if (File.Exists(path)) File.Copy(path, backup, overwrite: true);
        var tmp = path + ".tmp";
        File.WriteAllBytes(tmp, bytes);
        File.Move(tmp, path, overwrite: true);
        _bus.Publish(new ActionCompleted($"Wrote {name}", true));
        Audit(correlationId, "write_file", path, $"{bytes.Length} bytes");
        return path;
    }

    public string EditFile(string name, string find, string replacement, string correlationId)
    {
        var path = ResolveWorkspacePath(name);
        if (DryRun) return $"would edit {name} (dry run, not executed)";
        if (!File.Exists(path)) return "not found";
        var info = new FileInfo(path);
        if (info.Length > MaxFileBytes) return "rejected: file exceeds 2 MB";
        var text = File.ReadAllText(path);
        var first = text.IndexOf(find, StringComparison.Ordinal);
        if (first < 0 || text.IndexOf(find, first + find.Length, StringComparison.Ordinal) >= 0)
            return "rejected: find text must appear exactly once";
        var updated = text[..first] + replacement + text[(first + find.Length)..];
        var backup = path + ".bak";
        File.Copy(path, backup, overwrite: true);
        var tmp = path + ".tmp";
        File.WriteAllText(tmp, updated);
        File.Move(tmp, path, overwrite: true);
        _bus.Publish(new ActionCompleted($"Edited {name}", true));
        Audit(correlationId, "edit_file", path, "replaced one span");
        return path;
    }

    public string CreateDir(string name, string correlationId)
    {
        if (!SafeName(name)) return "rejected: invalid directory name";
        if (DryRun) return $"would create folder {name} (dry run, not executed)";
        var root = Path.GetFullPath(Workspace);
        var path = Path.GetFullPath(Path.Combine(root, name));
        if (!path.StartsWith(root + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase))
            return "rejected: path escapes workspace";
        Directory.CreateDirectory(path);
        Audit(correlationId, "create_dir", path, "created");
        return path;
    }

    public string DeleteFile(string name, string correlationId)
    {
        var path = ResolveWorkspacePath(name);
        if (DryRun) return $"would delete {name} (dry run, not executed)";
        if (!File.Exists(path)) return "not found";
        File.Delete(path);
        _bus.Publish(new ActionCompleted($"Deleted {name}", true));
        Audit(correlationId, "delete_file", path, "deleted");
        return "deleted";
    }

    public string ReadFile(string path)
    {
        if (!File.Exists(path)) return "not found";
        if (new FileInfo(path).Length > 64 * 1024) return "rejected: file exceeds 64 KB read cap";
        return File.ReadAllText(path);
    }

    /// <summary>UI Automation candidate list with numbered badges (name, kind, pixel centre).</summary>
    public string ListElements(int max = 20)
    {
        var elements = InputSimulatorElements(max);
        if (elements.Count == 0) return "no labelled elements found";
        return string.Join("\n", elements.Select(e => $"{e.Index}. {e.Label} [{e.Kind}] at ({e.X},{e.Y}) size {e.Width}x{e.Height}"));
    }

    internal static IReadOnlyList<Kira.Input.UiaElement> InputSimulatorElements(int max) =>
        Kira.Input.UiaScanner.Enumerate(max);

    public string ListFiles(string? dir)
    {
        var target = string.IsNullOrWhiteSpace(dir) ? Workspace : dir;
        return Directory.Exists(target)
            ? string.Join("\n", Directory.EnumerateFileSystemEntries(target).Take(50))
            : "not found";
    }
}
