using System.Diagnostics;
using System.IO;
using System.IO.Pipes;
using System.Net;
using System.Net.Http;
using System.Net.Http.Headers;
using System.Net.Sockets;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Windows.Threading;
using Kira.Core;

namespace Kira.App;

/// <summary>
/// Runs the two original reference UIs beside KIRA:
///   components/nyx-bar/nyx.exe      the original Nyx bar (Rust + Direct3D 11 + hud.hlsl)
///   components/itachi-eye/ItachiSpatial.exe  the original ITACHI eye (Itachi.Spatial + Fx.hlsl)
/// The Nyx bar launches "python.exe"; KIRA itself acts as that bridge (see <see cref="BarShim"/>)
/// and forwards goals to KIRA's own agent. ITACHI's eye is driven through its own control pipe.
/// </summary>
public static class ComponentsHost
{
    public static bool Active { get; private set; }
    private static Process? _nyx, _eye;
    private static BarBridgeServer? _bridge;
    private static bool _eyeBusy;

    public static bool TryStart(MainWindow window)
    {
        var root = FindComponents();
        if (root is null) return false;
        var nyxDir = Path.Combine(root, "nyx-bar");
        var eyeDir = Path.Combine(root, "itachi-eye");
        try
        {
            _bridge = new BarBridgeServer(window);
            _bridge.Start();

            // Nyx bar resolves its root by looking for nyx/v2_stream.py, and runs <root>/python/python.exe.
            // Use this same KIRA binary as python.exe: it detects the script argument and acts as the bridge.
            var pyDir = Path.Combine(nyxDir, "python");
            Directory.CreateDirectory(pyDir);
            var pyExe = Path.Combine(pyDir, "python.exe");
            CopySelfForBridge(AppContext.BaseDirectory, pyDir, pyExe);
            Directory.CreateDirectory(Path.Combine(nyxDir, "nyx"));
            var marker = Path.Combine(nyxDir, "nyx", "v2_stream.py");
            if (!File.Exists(marker))
                File.WriteAllText(marker, "# KIRA bridge marker: Nyx bar looks for this file to find its root folder.\n");

            var eyeExe = Path.Combine(eyeDir, "ItachiSpatial.exe");
            if (File.Exists(eyeExe))
            {
                var eyePsi = new ProcessStartInfo(eyeExe) { WorkingDirectory = eyeDir, UseShellExecute = false };
                eyePsi.ArgumentList.Add("--alone");
                eyePsi.ArgumentList.Add("--no-hotkeys");
                eyePsi.ArgumentList.Add("--quiet-start");
                eyePsi.Environment["ITACHI_NO_SPAWN"] = "1";
                _eye = Process.Start(eyePsi);
                var eyeKind = string.Equals(App.Config.Eye, "original", StringComparison.OrdinalIgnoreCase) ? "eye.original" : "eye.sharingan";
                _ = Task.Run(async () => { await Task.Delay(2500); Eye(eyeKind); });
            }
            _nyx = Process.Start(new ProcessStartInfo(Path.Combine(nyxDir, "nyx.exe")) { WorkingDirectory = nyxDir, UseShellExecute = false });

            App.Bus.Subscribe<StatusChanged>(OnStatus);
            Active = true;
            return true;
        }
        catch (Exception ex)
        {
            App.Bus.Publish(new StatusChanged($"Bundled Nyx bar / ITACHI eye could not start: {ex.Message}", false));
            Stop();
            return false;
        }
    }

    /// <summary>Copies KIRA beside the bar as python.exe. A published single file needs one copy; a dev build needs its DLLs too.</summary>
    private static void CopySelfForBridge(string binDir, string destDir, string destExe)
    {
        try
        {
            var self = Environment.ProcessPath ?? "";
            if (self.Length == 0 || !File.Exists(self)) return;
            var devBuild = File.Exists(Path.Combine(binDir, "KIRA.dll"));
            if (devBuild)
            {
                foreach (var f in Directory.EnumerateFiles(binDir))
                {
                    var name = Path.GetFileName(f);
                    if (name.StartsWith("KIRA.", StringComparison.OrdinalIgnoreCase) || name.Equals("KIRA.exe", StringComparison.OrdinalIgnoreCase))
                        File.Copy(f, Path.Combine(destDir, name.Equals("KIRA.exe", StringComparison.OrdinalIgnoreCase) ? "python.exe" : name), true);
                    else if (name.EndsWith(".dll", StringComparison.OrdinalIgnoreCase) || name.EndsWith(".json", StringComparison.OrdinalIgnoreCase))
                        File.Copy(f, Path.Combine(destDir, name), true);
                }
            }
            else if (!File.Exists(destExe) || new FileInfo(destExe).Length != new FileInfo(self).Length)
                File.Copy(self, destExe, true);
        }
        catch { /* a locked file keeps the earlier copy */ }
    }

    private static string? FindComponents()
    {
        foreach (var start in new[] { AppContext.BaseDirectory, AppDomain.CurrentDomain.BaseDirectory })
        {
            for (var d = new DirectoryInfo(start); d is not null; d = d.Parent)
            {
                var cand = Path.Combine(d.FullName, "components");
                if (File.Exists(Path.Combine(cand, "nyx-bar", "nyx.exe"))) return cand;
            }
        }
        return null;
    }

    private static void OnStatus(StatusChanged e)
    {
        if (e.IsBusy && !_eyeBusy) { _eyeBusy = true; Eye("work"); }
        else if (!e.IsBusy && _eyeBusy) { _eyeBusy = false; Eye("work"); } // toggles Thinking back to Ambient (ITACHI Acts.cs)
    }

    /// <summary>Sends one command line over ITACHI Spatial's own control pipe (Itachi.Spatial/App.cs Commands).</summary>
    public static void Eye(string command)
    {
        _ = Task.Run(() =>
        {
            try
            {
                using var p = new NamedPipeClientStream(".", "ItachiSpatial-control", PipeDirection.InOut, PipeOptions.CurrentUserOnly);
                p.Connect(2500);
                using var w = new StreamWriter(p, leaveOpen: true) { AutoFlush = true };
                using var r = new StreamReader(p, leaveOpen: true);
                w.WriteLine(command);
                r.ReadLine();
            }
            catch { /* eye not up yet or closed */ }
        });
    }

    public static void Stop()
    {
        Active = false;
        try { _bridge?.Dispose(); } catch { }
        _bridge = null;
        foreach (var p in new[] { _nyx, _eye })
        {
            try { if (p is { HasExited: false }) p.Kill(entireProcessTree: true); } catch { }
            try { p?.Dispose(); } catch { }
        }
        _nyx = _eye = null;
    }
}

/// <summary>Loopback endpoint that receives a goal from the Nyx bar bridge and runs it through KIRA's agent.</summary>
public sealed class BarBridgeServer : IDisposable
{
    private readonly HttpListener _listener = new();
    private readonly CancellationTokenSource _cts = new();
    private readonly MainWindow _window;
    private readonly string _token = Convert.ToHexString(RandomNumberGenerator.GetBytes(32));
    public int Port { get; }

    public static string InfoPath =>
        Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "KIRA", "bar-bridge.json");

    public BarBridgeServer(MainWindow window)
    {
        _window = window;
        var l = new TcpListener(IPAddress.Loopback, 0);
        l.Start();
        Port = ((IPEndPoint)l.LocalEndpoint).Port;
        l.Stop();
        _listener.Prefixes.Add($"http://127.0.0.1:{Port}/");
    }

    public void Start()
    {
        _listener.Start();
        Directory.CreateDirectory(Path.GetDirectoryName(InfoPath)!);
        File.WriteAllText(InfoPath, JsonSerializer.Serialize(new { port = Port, token = _token }));
        _ = Task.Run(LoopAsync);
    }

    private async Task LoopAsync()
    {
        while (!_cts.IsCancellationRequested && _listener.IsListening)
        {
            HttpListenerContext ctx;
            try { ctx = await _listener.GetContextAsync().ConfigureAwait(false); }
            catch { break; }
            _ = Task.Run(() => HandleAsync(ctx));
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
                await WriteAsync(ctx, 401, """{"status":"stopped","answer":"unauthorized"}""").ConfigureAwait(false);
                return;
            }
            if (ctx.Request.HttpMethod != "POST")
            {
                await WriteAsync(ctx, 405, """{"status":"stopped","answer":"POST only"}""").ConfigureAwait(false);
                return;
            }
            using var reader = new StreamReader(ctx.Request.InputStream, Encoding.UTF8);
            var body = await reader.ReadToEndAsync().ConfigureAwait(false);
            using var doc = JsonDocument.Parse(body);
            var goal = doc.RootElement.TryGetProperty("goal", out var g) ? g.GetString() ?? "" : "";
            var op = await _window.Dispatcher.InvokeAsync(() => _window.RunForBarAsync(goal));
            var answer = await op;
            var payload = JsonSerializer.Serialize(new { status = "done", answer = string.IsNullOrWhiteSpace(answer) ? "Done." : answer });
            await WriteAsync(ctx, 200, payload).ConfigureAwait(false);
        }
        catch (Exception ex)
        {
            try { await WriteAsync(ctx, 200, JsonSerializer.Serialize(new { status = "stopped", answer = ex.Message })).ConfigureAwait(false); } catch { }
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

/// <summary>
/// KIRA in "python.exe" mode for the Nyx bar. The bar starts:
///   python.exe &lt;root&gt;/nyx/v2_stream.py --execute --status-stdout --hwnd N --display ... --confirm ... --max-steps N --timeout N [--voice --speak] [--goal-stdin] [goal]
/// This prints the exact line protocol the bar reads: "@@status {...}", "[nyx] reply", and the final JSON result.
/// </summary>
public static class BarShim
{
    public static void Run(string[] argv)
    {
        Console.OutputEncoding = new UTF8Encoding(false);
        try
        {
            var args = argv.Skip(1).ToList(); // argv[0]=exe, argv[1]=script
            var voice = false; var stdinGoal = false; var goal = "";
            for (var i = 0; i < args.Count; i++)
            {
                var a = args[i];
                if (a == "--voice") { voice = true; continue; }
                if (a is "--speak" or "--execute" or "--status-stdout") continue;
                if (a == "--goal-stdin") { stdinGoal = true; continue; }
                if (a.StartsWith("--", StringComparison.Ordinal)) { if (i + 1 < args.Count) i++; continue; }
                goal = a;
            }
            if (stdinGoal) goal = Console.In.ReadLine() ?? "";
            goal = goal.Trim();

            if (voice)
            {
                Answer("done", "Voice needs KIRA's own microphone (Ctrl+Alt+V to talk, Ctrl+Alt+D to dictate). Type here for tasks.");
                return;
            }
            if (goal.Length == 0) { Answer("done", ""); return; }

            Status("working", "Working…");
            var infoPath = BarBridgeServer.InfoPath;
            if (!File.Exists(infoPath)) { Answer("stopped", "KIRA bridge is not running."); return; }
            using var doc = JsonDocument.Parse(File.ReadAllText(infoPath));
            var port = doc.RootElement.GetProperty("port").GetInt32();
            var token = doc.RootElement.GetProperty("token").GetString() ?? "";
            using var http = new HttpClient { Timeout = TimeSpan.FromMinutes(15) };
            using var req = new HttpRequestMessage(HttpMethod.Post, $"http://127.0.0.1:{port}/run");
            req.Headers.Authorization = new AuthenticationHeaderValue("Bearer", token);
            req.Content = new StringContent(JsonSerializer.Serialize(new { goal }), Encoding.UTF8, "application/json");
            using var res = http.Send(req);
            var text = res.Content.ReadAsStringAsync().GetAwaiter().GetResult();
            using var rd = JsonDocument.Parse(text);
            var answer = rd.RootElement.TryGetProperty("answer", out var a1) ? a1.GetString() ?? "" : "";
            var status = rd.RootElement.TryGetProperty("status", out var s1) ? s1.GetString() ?? "done" : "done";
            Answer(status, answer);
        }
        catch (Exception ex)
        {
            try { Answer("stopped", ex.Message); } catch { }
        }
    }

    private static void Status(string state, string caption) =>
        Console.WriteLine("@@status " + JsonSerializer.Serialize(new { state, caption }));

    private static void Answer(string status, string answer)
    {
        if (!string.IsNullOrWhiteSpace(answer)) Console.WriteLine("[nyx] " + answer.Replace("\r", " ").Replace("\n", " "));
        Console.WriteLine(JsonSerializer.Serialize(new { status, answer }));
        Console.Out.Flush();
    }
}
