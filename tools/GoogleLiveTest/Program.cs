using Kira.Agent;
using Kira.Core;

// Live Google connector test. Uses the same GoogleConnector code as KIRA.
// Client id/secret come from --id/--secret, GOOGLE_CLIENT_ID/GOOGLE_CLIENT_SECRET, or KIRA config.
var to = "me";
string? idArg = null, secretArg = null;
for (var i = 0; i < args.Length; i++)
{
    if (args[i] == "--to" && i + 1 < args.Length) to = args[++i];
    else if (args[i] == "--id" && i + 1 < args.Length) idArg = args[++i];
    else if (args[i] == "--secret" && i + 1 < args.Length) secretArg = args[++i];
}

var config = KiraConfig.Load();
if (idArg is not null) config.GoogleClientId = idArg;
if (secretArg is not null) config.GoogleClientSecret = secretArg;
var connector = new GoogleConnector(config);
if (!connector.IsConfigured)
{
    Console.WriteLine("NOT CONFIGURED: set KIRA Google client id and secret in Settings, or pass --id and --secret, or set GOOGLE_CLIENT_ID / GOOGLE_CLIENT_SECRET.");
    return 2;
}

Console.WriteLine($"Client id: {config.GoogleClientId[..Math.Min(12, config.GoogleClientId.Length)]}…  (to={to})");
var failed = 0;
void Step(bool ok, string label, string detail)
{
    Console.WriteLine($"{(ok ? "PASS" : "FAIL")}  {label}: {detail}");
    if (!ok) failed++;
}

Console.WriteLine("Step 1/5: Google consent. The browser opens. Approve the scopes for your test account.");
var (connected, connectMsg) = await connector.ConnectAsync();
Step(connected, "connect google", connectMsg);
if (!connected) return 1;

Console.WriteLine("Step 2/5: Sheets create + append + read back.");
var (sheetOk, sheetIdOrError) = await connector.CreateSpreadsheetAsync($"KIRA live test {DateTimeOffset.UtcNow:yyyy-MM-dd HH:mm:ss}");
Step(sheetOk, "sheets create", sheetOk ? $"spreadsheetId={sheetIdOrError}" : sheetIdOrError);
if (sheetOk)
{
    var value = $"KIRA live row {DateTimeOffset.UtcNow:O}";
    var appendResult = await connector.AppendSheetAsync(sheetIdOrError, "A1", value);
    Step(appendResult == "row appended", "sheets append", appendResult);
    var readBack = await connector.ReadSheetAsync(sheetIdOrError, "A1");
    Step(readBack.Contains(value), "sheets read back", readBack.Length > 200 ? readBack[..200] : readBack);
}

Console.WriteLine("Step 3/5: Gmail draft (never sent).");
var draft = await connector.CreateGmailDraftAsync(to, "KIRA live test draft", "Draft created by the KIRA Google connector live test. Safe to delete.");
Step(draft.StartsWith("draft created"), "gmail draft", draft);

Console.WriteLine("Step 4/5: Calendar list.");
var cal = await connector.ListCalendarEventsAsync(5);
Step(!cal.StartsWith("Google"), "calendar list", cal.Length == 0 ? "(empty)" : cal.Replace("\n", " | "));

Console.WriteLine("Step 5/5: Drive files list.");
var drive = await connector.ListDriveFilesAsync(5);
Step(!drive.StartsWith("Google"), "drive list", drive.Length == 0 ? "(empty)" : drive.Replace("\n", " | "));

Console.WriteLine(failed == 0 ? "\nALL LIVE CHECKS PASSED" : $"\n{failed} LIVE CHECK(S) FAILED");
return failed == 0 ? 0 : 1;
