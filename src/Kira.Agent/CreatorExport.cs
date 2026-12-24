using System.Diagnostics;
using System.Text;
using Kira.Core;

namespace Kira.Agent;

/// <summary>Creator workflow export: SRT captions and vertical reframe render through a pinned ffmpeg.</summary>
public static class CreatorExport
{
    public sealed record Segment(TimeSpan Start, TimeSpan End, string Text);

    public static string BuildSrt(IEnumerable<Segment> segments)
    {
        var sb = new StringBuilder();
        var i = 1;
        foreach (var s in segments.OrderBy(s => s.Start))
        {
            sb.AppendLine(i.ToString());
            sb.AppendLine($"{Format(s.Start)} --> {Format(s.End)}");
            sb.AppendLine(s.Text.Trim());
            sb.AppendLine();
            i++;
        }
        return sb.ToString();
    }

    public static string Format(TimeSpan t) =>
        $"{(int)t.TotalHours:00}:{t.Minutes:00}:{t.Seconds:00},{t.Milliseconds:000}";

    /// <summary>Arguments for a 1080x1920 centre-crop reframe of a time range.</summary>
    public static List<string> BuildFfmpegArgs(string input, string output, TimeSpan start, TimeSpan duration)
    {
        var args = new List<string>
        {
            "-y", "-ss", start.TotalSeconds.ToString("0.###", System.Globalization.CultureInfo.InvariantCulture),
            "-t", duration.TotalSeconds.ToString("0.###", System.Globalization.CultureInfo.InvariantCulture),
            "-i", input,
            "-vf", "scale=1080:1920:force_original_aspect_ratio=increase,crop=1080:1920",
            "-c:v", "libx264", "-preset", "veryfast", "-crf", "20", "-c:a", "aac", "-b:a", "160k",
            output
        };
        return args;
    }

    /// <summary>Runs ffmpeg only after its SHA-256 matches the pin. Text goes through ArgumentList.</summary>
    public static (bool Ok, string Message) Render(string ffmpegPath, string pinnedSha256, IEnumerable<string> args)
    {
        var pin = UpdateService.VerifyFile(ffmpegPath, pinnedSha256);
        if (pin is not null) return (false, $"ffmpeg not run: {pin}");
        var psi = new ProcessStartInfo(ffmpegPath)
        {
            UseShellExecute = false, CreateNoWindow = true,
            RedirectStandardError = true, RedirectStandardOutput = true
        };
        foreach (var a in args) psi.ArgumentList.Add(a);
        try
        {
            using var p = Process.Start(psi) ?? throw new InvalidOperationException("ffmpeg did not start");
            var err = p.StandardError.ReadToEnd();
            p.WaitForExit(120_000);
            return p.ExitCode == 0 ? (true, "rendered") : (false, err.Length > 300 ? err[..300] : err);
        }
        catch (Exception ex) { return (false, ex.Message); }
    }
}
