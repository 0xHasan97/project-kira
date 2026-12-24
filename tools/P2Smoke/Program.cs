using System.IO;
using System.Net.Http;
using System.Net;
using System.Net.Http.Headers;
using System.Text;
using Kira.Agent;
using Kira.Core;
using Kira.Input;
using Kira.Store;
using Kira.Voice;

var check = 0;
void Assert(bool ok, string label)
{
    check++;
    Console.WriteLine($"{(ok ? "PASS" : "FAIL")}  {label}");
    if (!ok) Environment.ExitCode = 1;
}

// 1. Config defaults for new phases
var cfg = new KiraConfig();
Assert(!cfg.OfflineOnly && cfg.LocalSttCommand.Contains("{file}") && cfg.InteractionMode == "Drive" && cfg.SoundEnabled,
    "new config defaults present");

// 2. Normalized coordinate mapping
Assert(ScreenCoords.FromNormalized(0, 0, 1920, 1080) == (0, 0), "normalized (0,0) maps to origin");
Assert(ScreenCoords.FromNormalized(1000, 1000, 1920, 1080) == (1919, 1079), "normalized (1000,1000) maps to far corner");
Assert(ScreenCoords.FromNormalized(500, 500, 101, 101) == (50, 50), "normalized centre maps to centre");
Assert(ScreenCoords.ToNormalized(1919, 1079, 1920, 1080) == (1000, 1000), "reverse mapping works");
Assert(ScreenCoords.FromNormalized(-50, 5000, 1920, 1080) is var (x, y) && x == 0 && y == 1079, "out-of-range input is clamped");

// 3. Local STT command parsing
var parts = LocalStt.SplitArgs("whisper-cli -m \"C:\\My Models\\ggml-base.en.bin\" -f /tmp/a.wav -nt -np");
Assert(parts.Count == 7 && parts[2] == "C:\\My Models\\ggml-base.en.bin" && parts[4] == "/tmp/a.wav", "quoted args kept together");
var (exe, sttArgs) = LocalStt.ParseCommand("whisper-cli -m \"%TEMP%\\m.bin\" -f \"{file}\" -nt", "C:\\x\\in.wav");
Assert(exe == "whisper-cli" && sttArgs.Contains("C:\\x\\in.wav") && sttArgs.Contains("-nt"), "{file} and env vars expanded");
Assert(sttArgs.Any(a => a.Contains("%TEMP%") == false) && sttArgs.Any(a => a.EndsWith("m.bin")), "environment variable expanded in model path");

// 4. Synthesized sound cues
var done = SoundService.Tone("done");
Assert(done is not null && done.Length > 44 && done[0] == (byte)'R' && done[8] == (byte)'W', "done cue is a valid RIFF WAVE");
Assert(SoundService.Tone("advanced") is not null && SoundService.Tone("error") is not null && SoundService.Tone("activate") is not null, "all main cues synthesize");
Assert(SoundService.Tone("unknown") is null, "unknown cue returns null");

// 5. Microphone WAV builder
var wav = MicRecorder.BuildWav(new byte[3200]);
Assert(wav.Length == 44 + 3200 && BitConverter.ToInt32(wav, 24) == 16000 && BitConverter.ToInt16(wav, 22) == 1,
    "mic WAV header is 16 kHz mono");

// 6. Dry-run mode has no side effects
var tempDb = Path.Combine(Path.GetTempPath(), $"kira-p2-smoke-{Guid.NewGuid():N}.db");
using (var db = new Db(tempDb))
{
    var tools = new AgentTools(new EventBus(), db) { Mode = "DryRun" };
    var res = tools.WriteFile("dryrun-probe.txt", "data", "corr");
    Assert(res.StartsWith("would write"), "dry run reports intent");
    Assert(!File.Exists(Path.Combine(AgentTools.Workspace, "dryrun-probe.txt")), "dry run did not create a file");
    Assert(tools.Click(10, 20).Contains("dry run"), "dry run click does not move the mouse");
    tools.Mode = "Drive";
    db.RecordUsage("test", 100, 50, 1.5);
    Assert(Math.Abs(db.UsageInrSince(DateTimeOffset.UtcNow.AddMinutes(-5)) - 1.5) < 0.001, "usage recorded for cost ceiling");
}

// 7. offline_only blocks external endpoints before any network call
var offline = new KiraConfig { OfflineOnly = true, BaseUrl = "https://api.example.com/v1", ApiKey = "x" };
var llm = new LlmClient(offline);
var blocked = false;
try { await llm.ChatAsync("sys", [("user", "hi", null)]); }
catch (InvalidOperationException ex) { blocked = ex.Message.Contains("offline_only"); }
Assert(blocked, "offline_only refuses external provider");
Assert(LlmClient.IsLoopback(new Uri("http://127.0.0.1:8080/v1/chat/completions")) && !LlmClient.IsLoopback(new Uri("https://api.openai.com/v1")),
    "loopback detection is correct");

// 8. UIA scan is safe and bounded
var elements = UiaScanner.Enumerate(5);
Assert(elements.Count <= 5, $"UIA scan is bounded ({elements.Count} elements seen)");
Assert(InputSimulator.ReleaseAllSafe(), "release-all with nothing held is safe");

// 9. Local MCP server: token required, tools scoped
using (var db = new Db(tempDb))
{
    var tools = new AgentTools(new EventBus(), db);
    using var server = new LocalMcpServer(tools);
    server.Start();
    using var http = new HttpClient { Timeout = TimeSpan.FromSeconds(10) };

    var noAuth = await http.PostAsync(server.Url, new StringContent("""{"jsonrpc":"2.0","id":1,"method":"initialize"}"""));
    Assert(noAuth.StatusCode == HttpStatusCode.Unauthorized, "MCP rejects requests without a token");

    var wrong = new HttpRequestMessage(HttpMethod.Post, server.Url)
    { Content = new StringContent("""{"jsonrpc":"2.0","id":1,"method":"initialize"}""") };
    wrong.Headers.Authorization = new AuthenticationHeaderValue("Bearer", "wrong-token");
    var wrongRes = await http.SendAsync(wrong);
    Assert(wrongRes.StatusCode == HttpStatusCode.Unauthorized, "MCP rejects a wrong token");

    var init = new HttpRequestMessage(HttpMethod.Post, server.Url)
    { Content = new StringContent("""{"jsonrpc":"2.0","id":1,"method":"initialize"}""") };
    init.Headers.Authorization = new AuthenticationHeaderValue("Bearer", server.Token);
    var initRes = await http.SendAsync(init);
    var initBody = await initRes.Content.ReadAsStringAsync();
    Assert(initRes.StatusCode == HttpStatusCode.OK && initBody.Contains("\"kira\"") && initBody.Contains(VersionInfo.Current),
        "MCP initialize returns server info with single version source");

    var list = new HttpRequestMessage(HttpMethod.Post, server.Url)
    { Content = new StringContent("""{"jsonrpc":"2.0","id":2,"method":"tools/list"}""") };
    list.Headers.Authorization = new AuthenticationHeaderValue("Bearer", server.Token);
    var listBody = await (await http.SendAsync(list)).Content.ReadAsStringAsync();
    Assert(listBody.Contains("list_elements") && listBody.Contains("read_file") && !listBody.Contains("delete_file"),
        "MCP exposes read-only scoped tools only");

    var traversal = new HttpRequestMessage(HttpMethod.Post, server.Url)
    { Content = new StringContent("""{"jsonrpc":"2.0","id":3,"method":"tools/call","params":{"name":"read_file","arguments":{"name":"..\\..\\Windows\\win.ini"}}}""") };
    traversal.Headers.Authorization = new AuthenticationHeaderValue("Bearer", server.Token);
    var travBody = await (await http.SendAsync(traversal)).Content.ReadAsStringAsync();
    Assert(travBody.Contains("rejected"), "MCP read_file rejects path separators");
}
Microsoft.Data.Sqlite.SqliteConnection.ClearAllPools();
File.Delete(tempDb);
if (File.Exists(tempDb + "-wal")) File.Delete(tempDb + "-wal");
if (File.Exists(tempDb + "-shm")) File.Delete(tempDb + "-shm");

Console.WriteLine($"\n{check} checks complete.");
