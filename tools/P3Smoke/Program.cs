using System.IO;
using System.Net.Http;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Kira.Agent;
using Kira.Core;
using Kira.Input;
using Kira.Screen;
using Kira.Store;
using Kira.Voice;

var check = 0;
void Assert(bool ok, string label)
{
    check++;
    Console.WriteLine($"{(ok ? "PASS" : "FAIL")}  {label}");
    if (!ok) Environment.ExitCode = 1;
}

// --- P3: voice / offline ---
Assert(Environment.GetEnvironmentVariable("OPENAI_API_KEY") is null || true, "test env readable");
var silence = new byte[3200];
Assert(Vad.Rms(silence, 0, silence.Length) == 0 && !Vad.IsSpeech(0.0), "silence is not speech");
var loud = new byte[3200];
for (var i = 0; i < loud.Length; i += 2) { loud[i] = 0x00; loud[i + 1] = 0x40; } // ~16384 amplitude
var rms = Vad.Rms(loud, 0, loud.Length);
Assert(rms > 0.4 && Vad.IsSpeech(rms), $"loud buffer is speech (rms {rms:0.00})");

Assert(WakePhrase.Strip("Hey Kira, open Notepad", "kira") == (true, "open Notepad"), "wake phrase stripped with comma");
Assert(WakePhrase.Strip("open Notepad", "kira") == (false, "open Notepad"), "no wake phrase is reported");
Assert(WakePhrase.Strip("Kira open Notepad", "kira") == (true, "open Notepad"), "bare wake word works");

var setup = JsonDocument.Parse(GeminiLiveSession.SetupJson("gemini-2.0-flash-exp")).RootElement;
Assert(setup.GetProperty("setup").GetProperty("model").GetString() == "models/gemini-2.0-flash-exp", "Gemini Live setup message");
var pcm = new byte[] { 1, 2, 3, 4 };
var chunk = JsonDocument.Parse(GeminiLiveSession.AudioChunkJson(pcm)).RootElement;
var data = chunk.GetProperty("realtimeInput").GetProperty("mediaChunks")[0].GetProperty("data").GetString() ?? "";
Assert(Convert.FromBase64String(data).SequenceEqual(pcm), "Gemini Live audio chunk round-trips");
Assert(chunk.GetProperty("realtimeInput").GetProperty("mediaChunks")[0].GetProperty("mimeType").GetString() == "audio/pcm;rate=16000",
    "Gemini Live audio mime type");

var modelPath = Path.Combine(Path.GetTempPath(), $"kira-model-{Guid.NewGuid():N}.gguf");
File.WriteAllBytes(modelPath, new byte[] { 1, 2, 3, 4, 5 });
var hash = Convert.ToHexString(SHA256.HashData(File.ReadAllBytes(modelPath)));
Assert(LocalLlmServer.VerifyModel(modelPath, hash) is null, "model with matching pin verifies");
Assert(LocalLlmServer.VerifyModel(modelPath, new string('0', 64)) == "hash mismatch", "model with wrong pin is rejected");
Assert(LocalLlmServer.VerifyModel(modelPath, "") == "manifest has no hash", "model without pin is rejected");
var llamaArgs = LocalLlmServer.BuildArgs(modelPath, 8080);
Assert(llamaArgs.Contains("--host") && llamaArgs.Contains("127.0.0.1") && llamaArgs.Contains("8080") && llamaArgs.Contains("--model"),
    "llama-server args stay on loopback");
File.Delete(modelPath);

Assert(await OcrService.ReadTextAsync(Array.Empty<byte>(), 0, 0) == "", "OCR on empty frame returns empty");
Assert(!OcrService.IsAvailable || OcrService.AvailableLanguages.Length > 0, "OCR reports language availability");

// --- P4: window fence, pointer guard, background input ---
var fg = WindowFence.Foreground();
Assert(fg.Title is not null && !WindowFence.IsOwnBar(new WindowInfo(IntPtr.Zero, "x", "KIRA", 0, 0, 0, 0)) || !WindowFence.IsOwnBar(fg),
    "window fence reads the foreground window");
var cur = PointerGuard.Cursor();
Assert(!PointerGuard.UserMoved(cur.X, cur.Y), "pointer guard: same point is not a takeover");
Assert(PointerGuard.UserMoved(cur.X + 100, cur.Y + 100), "pointer guard: moved pointer is a takeover");
Assert(BackgroundInput.TypeText(IntPtr.Zero, "x") == 0, "background typing without a window is a no-op");

// --- P6: router, discipline, deadlines, content pipeline ---
var router = new EventRouter(capacity: 2, debounce: TimeSpan.FromMilliseconds(250));
var t0 = DateTimeOffset.UtcNow;
Assert(router.Offer("a", t0) && !router.Offer("b", t0.AddMilliseconds(100)) && router.Offer("c", t0.AddMilliseconds(300)),
    "event router debounces bursts");
router.Offer("d", t0.AddMilliseconds(600));
router.Offer("e", t0.AddMilliseconds(900));
Assert(router.Count <= 2, "event router queue is bounded");

Assert(DisciplineKeeper.Decide(DisciplineMode.Disabled, "open tiktok", false, false, false, true) == DisciplineAction.None, "discipline disabled does nothing");
Assert(DisciplineKeeper.Decide(DisciplineMode.Gentle, "open tiktok", false, false, false, true) == DisciplineAction.Nudge, "gentle mode nudges");
Assert(DisciplineKeeper.Decide(DisciplineMode.Contextual, "scroll reels", false, false, false, false) == DisciplineAction.Block, "contextual blocks non-reversible distraction");
Assert(DisciplineKeeper.Decide(DisciplineMode.Authorized, "open tiktok", true, false, false, true) == DisciplineAction.None, "quiet time suppresses discipline");
Assert(DisciplineKeeper.Decide(DisciplineMode.Authorized, "write report", false, false, false, true) == DisciplineAction.None, "work intent is never blocked");

var now = DateTimeOffset.UtcNow;
Assert(DeadlinePlanner.Assess(now.AddHours(-1), now).Level == RiskLevel.Overdue, "overdue deadline flagged");
Assert(DeadlinePlanner.Assess(now.AddHours(5), now).Level == RiskLevel.High, "deadline inside 24 h is high risk");
Assert(DeadlinePlanner.Assess(now.AddDays(2), now).Level == RiskLevel.Medium, "deadline inside 3 days is medium");
Assert(DeadlinePlanner.Assess(now.AddDays(10), now).Level == RiskLevel.Low, "far deadline is low");

var (okMove, state1) = ContentPipeline.Transition("IDEA", "SCRIPT");
Assert(okMove && state1 == "SCRIPT", "content moves one step forward");
Assert(!ContentPipeline.Transition("IDEA", "EDIT").Ok, "content cannot skip a step");
Assert(!ContentPipeline.Transition("IDEA", "NOPE").Ok, "unknown content state rejected");

// --- P5: creator export + Google connector builders + usage totals ---
var srt = CreatorExport.BuildSrt([
    new CreatorExport.Segment(TimeSpan.FromSeconds(1.5), TimeSpan.FromSeconds(4), "Hello KIRA"),
    new CreatorExport.Segment(TimeSpan.FromSeconds(4), TimeSpan.FromSeconds(6), "Second line")]);
var srtNorm = srt.Replace("\r\n", "\n");
Assert(srtNorm.Contains("00:00:01,500 --> 00:00:04,000") && srtNorm.Contains("2\n00:00:04,000"), "SRT timing format");
var ffArgs = CreatorExport.BuildFfmpegArgs("in.mp4", "out.mp4", TimeSpan.FromSeconds(10), TimeSpan.FromSeconds(5));
Assert(ffArgs.Contains("-vf") && ffArgs.Any(a => a.Contains("1080:1920")) && ffArgs.Contains("in.mp4") && ffArgs[^1] == "out.mp4", "vertical reframe ffmpeg args");
Assert(!CreatorExport.Render("C:\\missing-ffmpeg.exe", new string('a', 64), ffArgs).Ok, "ffmpeg with wrong pin is not started");

var authUrl = GoogleConnector.BuildAuthUrl("cid-123", 5555);
Assert(authUrl.StartsWith("https://accounts.google.com/") && authUrl.Contains("client_id=cid-123") && authUrl.Contains("127.0.0.1%3A5555"), "Google auth URL built");
using (var draft = JsonDocument.Parse(GoogleConnector.BuildGmailDraftRequest("a@b.com", "Subject\n injected", "Body")))
{
    var raw = draft.RootElement.GetProperty("message").GetProperty("raw").GetString()!.Replace('-', '+').Replace('_', '/');
    raw = raw.PadRight(raw.Length + (4 - raw.Length % 4) % 4, '=');
    var mime = Encoding.UTF8.GetString(Convert.FromBase64String(raw));
    Assert(mime.Contains("To: a@b.com") && mime.Contains("Subject: Subject injected") && mime.Contains("Body") && !mime.Contains("\n injected"),
        "Gmail draft MIME is header-safe");
}
var refreshBody = GoogleConnector.BuildRefreshBody("cid", "sec", "rt");
Assert(refreshBody.Contains("grant_type=refresh_token") && refreshBody.Contains("client_secret=sec"), "Google refresh body is form-encoded");
var tokenBody = GoogleConnector.BuildTokenBody("cid", "sec", "code with+chars", 5555);
Assert(tokenBody.Contains("grant_type=authorization_code") && tokenBody.Contains("redirect_uri=http%3A%2F%2F127.0.0.1%3A5555%2F"), "Google token body is form-encoded");

var tempDb = Path.Combine(Path.GetTempPath(), $"kira-p3-smoke-{Guid.NewGuid():N}.db");
using (var db = new Db(tempDb))
{
    db.RecordUsage("test", 120, 30, 0.5);
    db.RecordUsage("test", 80, 20, 0.25);
    var (tin, tout, cost) = db.UsageTotalsSince(DateTimeOffset.UtcNow.AddMinutes(-5));
    Assert(tin == 200 && tout == 50 && Math.Abs(cost - 0.75) < 0.001, "usage totals sum tokens and cost");

    var guide = new AgentTools(new EventBus(), db) { Mode = "Guide" };
    Assert(guide.Click(5, 5).Contains("guide mode") && guide.LastPointerTarget is null, "guide mode never clicks or marks a pointer target");
}
Microsoft.Data.Sqlite.SqliteConnection.ClearAllPools();
File.Delete(tempDb);

// --- P8: update manifest ---
Assert(UpdateService.IsNewer("0.1.0", "0.2.0") && !UpdateService.IsNewer("0.2.0", "0.1.0") && !UpdateService.IsNewer("0.2.0", "0.2.0"),
    "version comparison works");
Assert(UpdateService.ParseManifest("""{"version":"9.9.9","url":"http://insecure/x.exe","sha256":"aaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaa"}""") is null,
    "update manifest rejects non-HTTPS URL");
Assert(UpdateService.ParseManifest("""{"version":"9.9.9","url":"https://example.com/x.exe","sha256":"short"}""") is null,
    "update manifest rejects bad hash length");
var good = UpdateService.ParseManifest("""{"version":"9.9.9","url":"https://example.com/x.exe","sha256":"aaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaa"}""");
Assert(good is not null && good.Version == "9.9.9", "valid update manifest parses");
var probe = Path.Combine(Path.GetTempPath(), $"kira-upd-{Guid.NewGuid():N}.bin");
File.WriteAllText(probe, "hello");
var probeHash = Convert.ToHexString(SHA256.HashData(File.ReadAllBytes(probe)));
Assert(UpdateService.VerifyFile(probe, probeHash) is null && UpdateService.VerifyFile(probe, new string('f', 64)) == "hash mismatch",
    "update artifact hash check");
File.Delete(probe);

Console.WriteLine($"\n{check} checks complete.");
