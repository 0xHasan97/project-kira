using System.Diagnostics;
using System.Text;

namespace Kira.Voice;

/// <summary>
/// Local speech-to-text through a user-installed CLI (whisper.cpp). The command template is
/// parsed into ArgumentList entries, so text is never passed through a shell.
/// </summary>
public static class LocalStt
{
    public static (string FileName, List<string> Args) ParseCommand(string template, string wavPath)
    {
        if (string.IsNullOrWhiteSpace(template))
            throw new InvalidOperationException("Local speech command is empty. Set it in Settings.");
        var expanded = Environment.ExpandEnvironmentVariables(template.Replace("{file}", wavPath, StringComparison.Ordinal));
        var parts = SplitArgs(expanded);
        if (parts.Count == 0) throw new InvalidOperationException("Local speech command has no program.");
        return (parts[0], parts.Skip(1).ToList());
    }

    /// <summary>Splits a command line on spaces, keeping double-quoted spans together.</summary>
    public static List<string> SplitArgs(string line)
    {
        var parts = new List<string>();
        var current = new StringBuilder();
        var quoted = false;
        foreach (var c in line)
        {
            if (c == '"') { quoted = !quoted; continue; }
            if (char.IsWhiteSpace(c) && !quoted)
            {
                if (current.Length > 0) { parts.Add(current.ToString()); current.Clear(); }
                continue;
            }
            current.Append(c);
        }
        if (current.Length > 0) parts.Add(current.ToString());
        return parts;
    }

    public static async Task<string> TranscribeAsync(string template, string wavPath, CancellationToken ct = default)
    {
        var (exe, args) = ParseCommand(template, wavPath);
        var psi = new ProcessStartInfo(exe)
        {
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            UseShellExecute = false,
            CreateNoWindow = true
        };
        foreach (var a in args) psi.ArgumentList.Add(a);

        Process? proc;
        try { proc = Process.Start(psi); }
        catch (System.ComponentModel.Win32Exception)
        {
            throw new InvalidOperationException(
                $"Speech tool not found: {exe}. Install whisper.cpp (whisper-cli) or set the local speech command in Settings.");
        }
        if (proc is null) throw new InvalidOperationException($"Could not start speech tool: {exe}.");

        using (proc)
        {
            var stdout = proc.StandardOutput.ReadToEndAsync(ct);
            var stderr = proc.StandardError.ReadToEndAsync(ct);
            using var timeout = CancellationTokenSource.CreateLinkedTokenSource(ct);
            timeout.CancelAfter(TimeSpan.FromSeconds(60));
            try
            {
                await proc.WaitForExitAsync(timeout.Token).ConfigureAwait(false);
            }
            catch (OperationCanceledException)
            {
                try { proc.Kill(entireProcessTree: true); } catch { }
                throw new InvalidOperationException("Speech tool timed out.");
            }
            var text = (await stdout.ConfigureAwait(false)).Trim();
            if (proc.ExitCode != 0)
            {
                var err = (await stderr.ConfigureAwait(false)).Trim();
                throw new InvalidOperationException($"Speech tool failed ({proc.ExitCode}): {(err.Length > 200 ? err[..200] : err)}");
            }
            return text;
        }
    }
}
