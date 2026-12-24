using System.IO;
using System.Diagnostics;
using System.Text.Json;
using Kira.Core;
using Kira.Input;
using Kira.Screen;
using Kira.Voice;

var config = new KiraConfig();
var bus = new EventBus();
var results = new Dictionary<string, object?>
{
    ["measuredAt"] = DateTimeOffset.UtcNow.ToString("O"),
    ["os"] = Environment.OSVersion.ToString(),
    ["cpuCount"] = Environment.ProcessorCount,
    ["runtime"] = Environment.Version.ToString(),
    ["ocrAvailable"] = OcrService.IsAvailable,
    ["ocrLanguages"] = OcrService.AvailableLanguages
};

// Screen capture + JPEG encode latency
using (var watcher = new ScreenWatcher(bus, config))
{
    watcher.Start();
    Thread.Sleep(1500);
    var times = new List<double>();
    for (var i = 0; i < 10; i++)
    {
        var sw = Stopwatch.StartNew();
        var jpeg = watcher.GrabNow();
        sw.Stop();
        times.Add(sw.Elapsed.TotalMilliseconds);
        if (i == 0) results["jpegBytes"] = jpeg?.Length ?? 0;
    }
    times.Sort();
    results["captureGrabMedianMs"] = Math.Round(times[times.Count / 2], 2);
    results["captureGrabP95Ms"] = Math.Round(times[(int)(times.Count * 0.95)], 2);
    results["frameWidth"] = watcher.LastWidth;
    results["frameHeight"] = watcher.LastHeight;
}

// UI Automation scan latency
var uiTimes = new List<double>();
for (var i = 0; i < 3; i++)
{
    var sw = Stopwatch.StartNew();
    var n = UiaScanner.Enumerate(20).Count;
    sw.Stop();
    uiTimes.Add(sw.Elapsed.TotalMilliseconds);
    results["uiaElementsSeen"] = n;
}
results["uiaScanMedianMs"] = Math.Round(uiTimes[uiTimes.Count / 2], 2);

// Synthesized cue latency
var swSound = Stopwatch.StartNew();
var wav = SoundService.Tone("advanced");
swSound.Stop();
results["soundCueBytes"] = wav?.Length ?? 0;
results["soundSynthMs"] = Math.Round(swSound.Elapsed.TotalMilliseconds, 3);

// Offline backend availability (binaries are not bundled)
results["localSttCommand"] = config.LocalSttCommand;
results["localSttToolInstalled"] = new[] { "whisper-cli", "main" }.Any(IsOnPath);
results["llamaServerInstalled"] = IsOnPath(config.LlamaServerCommand);
results["ffmpegInstalled"] = IsOnPath("ffmpeg");

var json = JsonSerializer.Serialize(results, new JsonSerializerOptions { WriteIndented = true });
var outPath = args.Length > 0 ? args[0] : Path.Combine(AppContext.BaseDirectory, "benchmark.json");
File.WriteAllText(outPath, json);
Console.WriteLine(json);

static bool IsOnPath(string exe)
{
    if (string.IsNullOrWhiteSpace(exe)) return false;
    var paths = (Environment.GetEnvironmentVariable("PATH") ?? "").Split(Path.PathSeparator);
    return paths.Any(p => { try { return File.Exists(Path.Combine(p, exe + ".exe")) || File.Exists(Path.Combine(p, exe)); } catch { return false; } });
}
