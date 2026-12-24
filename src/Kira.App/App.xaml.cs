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

    protected override void OnStartup(StartupEventArgs e)
    {
        base.OnStartup(e);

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
        Bus.Publish(new StatusChanged(
            $"Ready — Ctrl+Alt+Space to type", false));

        // ITACHI sound score: pre-render every cue, then play the wake score on startup.
        SoundService.Warm();
        if (Config.StartupSequence) Task.Run(() => SoundService.Play("startup"));
        if (Config.CheckUpdates && !string.IsNullOrWhiteSpace(Config.UpdateManifestUrl))
            _ = Task.Run(CheckForUpdatesAsync);
    }

    /// <summary>Opt-in update check: shows a notice only. Download and install stay owner actions.</summary>
    private static async Task CheckForUpdatesAsync()
    {
        try
        {
            using var http = new System.Net.Http.HttpClient { Timeout = TimeSpan.FromSeconds(10) };
            var json = await http.GetStringAsync(Config.UpdateManifestUrl).ConfigureAwait(false);
            var manifest = UpdateService.ParseManifest(json);
            if (manifest is null) return;
            if (UpdateService.IsNewer(VersionInfo.Current, manifest.Version))
                Bus.Publish(new StatusChanged($"Update {manifest.Version} is available. Open Settings to download.", false));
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
