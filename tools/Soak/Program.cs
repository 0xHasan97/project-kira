using System.IO;
using System.Text.Json;
using Kira.Core;
using Kira.Input;
using Kira.Screen;
using Kira.Store;

// Short soak: runs capture, DB writes, audit chain, UIA scan for N seconds and samples memory.
var seconds = 60;
if (args.Length > 0 && int.TryParse(args[0], out var s)) seconds = Math.Clamp(s, 5, 3600);
var outPath = args.Length > 1 ? args[1] : Path.Combine(AppContext.BaseDirectory, "soak-report.json");

var config = new KiraConfig();
var bus = new EventBus();
var dbPath = Path.Combine(Path.GetTempPath(), $"kira-soak-{Guid.NewGuid():N}.db");
var samples = new List<object>();
using var db = new Db(dbPath);
using var watcher = new ScreenWatcher(bus, config);
watcher.Start();

var start = DateTime.UtcNow;
var errors = 0;
var iterations = 0;
var lastSample = DateTime.MinValue;
while ((DateTime.UtcNow - start).TotalSeconds < seconds)
{
    try
    {
        iterations++;
        db.AppendAudit("soak", "read_screen", "soak", "Allow", "tick");
        if (iterations % 20 == 0) watcher.GrabNow();
        if (iterations % 40 == 0) UiaScanner.Enumerate(5);
        if (iterations % 60 == 0) db.SaveClaim("soak", "health", "soak", "tick", iterations.ToString(), "soak");
    }
    catch { errors++; }

    if ((DateTime.UtcNow - lastSample).TotalSeconds >= 5)
    {
        lastSample = DateTime.UtcNow;
        GC.Collect();
        samples.Add(new
        {
            seconds = Math.Round((DateTime.UtcNow - start).TotalSeconds, 1),
            managedMb = Math.Round(GC.GetTotalMemory(false) / 1048576.0, 1),
            privateMb = Math.Round(System.Diagnostics.Process.GetCurrentProcess().PrivateMemorySize64 / 1048576.0, 1)
        });
    }
    Thread.Sleep(100);
}

watcher.Dispose();
var report = new
{
    durationRequestedS = seconds,
    durationActualS = Math.Round((DateTime.UtcNow - start).TotalSeconds, 1),
    iterations,
    errors,
    ledgerVerified = db.VerifyLedger() is null,
    memory = samples
};
File.WriteAllText(outPath, JsonSerializer.Serialize(report, new JsonSerializerOptions { WriteIndented = true }));
Console.WriteLine(JsonSerializer.Serialize(report, new JsonSerializerOptions { WriteIndented = true }));
Console.WriteLine("ledger intact: " + report.ledgerVerified);
Microsoft.Data.Sqlite.SqliteConnection.ClearAllPools();
try { File.Delete(dbPath); } catch { }
