using System.Windows;
using Kira.Agent;
using Kira.Core;
using Kira.Guard;
using Kira.Input;
using Kira.Screen;
using Kira.Store;
using Kira.Voice;
using Application = System.Windows.Application;

namespace Kira.App;

/// <summary>Composition root: builds every service once, hands them to the glass bar.</summary>
public partial class App : Application
{
    public static KiraConfig Config { get; private set; } = new();
    public static EventBus Bus { get; private set; } = new();
    public static Db Store { get; private set; } = null!;
    public static Guardian Guardian { get; private set; } = null!;
    public static ScreenWatcher Screen { get; private set; } = null!;
    public static VoiceService Voice { get; private set; } = null!;
    public static VoiceInput VoiceInput { get; private set; } = null!;
    public static KiraAgent Agent { get; private set; } = null!;
    public static ContinuousTextReader TextReader { get; private set; } = null!;
    public static LocalMcpServer Mcp { get; private set; } = null!;
    public static GoogleConnector Google { get; private set; } = null!;
    public static LocalLlmServer? LocalModel { get; set; }
    public static string LocalModelBaseUrl { get; set; } = "";
    private static bool _bridgeMode;

    protected override void OnStartup(StartupEventArgs e)
    {
        base.OnStartup(e);

        // The Nyx bar starts its backend as "python.exe <root>/nyx/v2_stream.py …".
        // When KIRA is copied to that python.exe it enters bridge mode here instead of opening a window.
        var cmd = Environment.GetCommandLineArgs();
        if (cmd.Length > 1 && cmd.Skip(1).Any(a => a.EndsWith("v2_stream.py", StringComparison.OrdinalIgnoreCase)))
        {
            _bridgeMode = true;
            ShutdownMode = ShutdownMode.OnExplicitShutdown;
            BarShim.Run(cmd);
            Shutdown(0);
            return;
        }

        Secrets.MigrateLegacy();
        Config = KiraConfig.Load();
        SoundService.Enabled = Config.SoundEnabled;
        Bus = new EventBus();
        Store = new Db();
        Guardian = new Guardian(Store);
        Guardian.Mode = Enum.TryParse<AutonomyMode>(Config.AutonomyMode, true, out var mode)
            ? mode : AutonomyMode.Autonomous;
        Guardian.OnApprovalRequired = req => Dispatcher.BeginInvoke(() =>
        {
            var prompt = new ApprovalWindow(req, (id, yes) => Guardian.Resolve(id, yes)) { Owner = MainWindow };
            prompt.ShowDialog();
        });

        Screen = new ScreenWatcher(Bus, Config);
        Voice = new VoiceService(Config, Bus);
        VoiceInput = new VoiceInput(Config, Bus, Voice);
        Agent = new KiraAgent(Config, Bus, Screen, Voice, Store, Guardian);
        TextReader = new ContinuousTextReader(Screen, Agent.GetLlm(), Voice, Bus);
        Mcp = new LocalMcpServer(new AgentTools(Bus, Store) { Mode = "Drive" });
        try { Mcp.Start(); } catch { /* loopback port unavailable: MCP stays off */ }
        Google = new GoogleConnector(Config);

        Screen.Start();
        if (Config.Voice.ContinuousTextReader) TextReader.Start();

        var window = new MainWindow();
        MainWindow = window;
        window.Show();
        // When the bundled originals are present, the Nyx bar is the bar and ITACHI's eye is the eye.
        // KIRA's own WPF window steps aside and keeps running as the engine (tray, hotkeys, settings).
        if (ComponentsHost.TryStart(window)) window.Hide();
        Bus.Publish(new StatusChanged(
            $"Ready — Ctrl+Alt+Space to type", false));

        // ITACHI sound score: pre-render every cue, then play the wake score on startup.
        SoundService.Warm();
        if (Config.StartupSequence) Task.Run(() => SoundService.Play("startup"));
        if (Config.CheckUpdates) _ = Task.Run(CheckForUpdatesAsync);
    }

    /// <summary>Opt-in update check: shows a notice only. Download and install stay owner actions.</summary>
    private static async Task CheckForUpdatesAsync()
    {
        try
        {
            var r = await UpdateService.CheckAsync(Config.UpdateManifestUrl, VersionInfo.Current).ConfigureAwait(false);
            if (r.UpdateAvailable)
                Bus.Publish(new StatusChanged($"Update {r.Version} is available. Open Settings to download.", false));
        }
        catch { /* offline: stay quiet */ }
    }

    /// <summary>Emergency stop: cancel the active run, release held keys, stop reading and speech. Bound to Ctrl+Alt+End, F12, Esc Esc.</summary>
    public static void EmergencyStop()
    {
        try { InputSimulator.ReleaseAll(); } catch { }
        try { TextReader?.Stop(); } catch { }
        try { Voice?.StopSpeaking(); } catch { }
        if (Current?.MainWindow is MainWindow w) w.CancelCurrentRun();
        SoundService.Play("relax");
        Bus?.Publish(new StatusChanged("Stopped (emergency).", false));
    }

    protected override void OnExit(ExitEventArgs e)
    {
        if (_bridgeMode) { base.OnExit(e); return; }
        try { ComponentsHost.Stop(); } catch { }
        try { LocalModel?.Dispose(); } catch { }
        try { Mcp?.Dispose(); } catch { }
        try { VoiceInput?.Dispose(); } catch { }
        TextReader.Dispose();
        Screen.Dispose();
        Voice.Dispose();
        Store.Dispose();
        Config.Save();
        base.OnExit(e);
    }
}
