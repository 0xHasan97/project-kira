using System.Diagnostics;
using System.Reflection;
using System.Security.Cryptography;

// KIRA installer: copies the embedded KIRA.exe to %LocalAppData%\KIRA, verifies it against the
// embedded SHA256SUMS, creates shortcuts, then starts KIRA. No admin rights needed.
try
{
    var asm = Assembly.GetExecutingAssembly();
    var targetDir = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "KIRA");
    Directory.CreateDirectory(targetDir);
    var targetExe = Path.Combine(targetDir, "KIRA.exe");
    var sumsPath = Path.Combine(targetDir, "SHA256SUMS");

    using (var s = asm.GetManifestResourceStream("KIRA.exe") ?? throw new InvalidOperationException("KIRA.exe resource missing"))
    using (var f = File.Create(targetExe)) s.CopyTo(f);
    using (var s = asm.GetManifestResourceStream("SHA256SUMS") ?? throw new InvalidOperationException("SHA256SUMS missing"))
    using (var f = File.Create(sumsPath)) s.CopyTo(f);

    var expected = File.ReadAllLines(sumsPath).FirstOrDefault(l => l.Contains("KIRA.exe"))?.Split(' ', StringSplitOptions.RemoveEmptyEntries)[0] ?? "";
    var actual = Convert.ToHexString(SHA256.HashData(File.ReadAllBytes(targetExe)));
    if (!actual.Equals(expected, StringComparison.OrdinalIgnoreCase))
        throw new InvalidOperationException("Extracted KIRA.exe does not match SHA256SUMS.");

    CreateShortcut(Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.StartMenu), "Programs", "KIRA.lnk"), targetExe);
    CreateShortcut(Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.DesktopDirectory), "KIRA.lnk"), targetExe);
    using (var key = Microsoft.Win32.Registry.CurrentUser.CreateSubKey(@"Software\Microsoft\Windows\CurrentVersion\Uninstall\KIRA"))
    {
        key?.SetValue("DisplayName", "KIRA");
        key?.SetValue("DisplayVersion", "0.2.0");
        key?.SetValue("InstallLocation", targetDir);
        key?.SetValue("UninstallString", $"cmd /c rmdir /s /q \"{targetDir}\"");
        key?.SetValue("NoModify", 1, Microsoft.Win32.RegistryValueKind.DWord);
        key?.SetValue("NoRepair", 1, Microsoft.Win32.RegistryValueKind.DWord);
    }
    Process.Start(new ProcessStartInfo(targetExe) { UseShellExecute = true });
}
catch (Exception ex)
{
    System.Windows.Forms.MessageBox.Show("KIRA setup failed: " + ex.Message, "KIRA Setup");
    Environment.ExitCode = 1;
}

static void CreateShortcut(string lnkPath, string targetExe)
{
    Directory.CreateDirectory(Path.GetDirectoryName(lnkPath)!);
    var shellType = Type.GetTypeFromProgID("WScript.Shell");
    if (shellType is null) return;
    dynamic shell = Activator.CreateInstance(shellType)!;
    dynamic link = shell.CreateShortcut(lnkPath);
    link.TargetPath = targetExe;
    link.WorkingDirectory = Path.GetDirectoryName(targetExe);
    link.Description = "KIRA";
    link.Save();
}
