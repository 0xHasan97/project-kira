using System.ComponentModel;
using System.Runtime.InteropServices;
using System.Text.RegularExpressions;
using System.Windows;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Threading;
using Kira.Avie;
using Kira.Core;
using Kira.Input;
using Kira.Voice;
using KeyEventArgs = System.Windows.Input.KeyEventArgs;
using Application = System.Windows.Application;
using Point = System.Windows.Point;

namespace Kira.App;

/// <summary>
/// The glass bar. Sits at the top of the screen like Nyx's pill (680px wide, 46px min height).
/// Shows live status with action verbs ("Clicking", "Typing" — from Nyx main.rs:45-47),
/// expands an input pill on Ctrl+Alt+Space, supports instant commands that bypass the LLM
/// (Freefall pattern: ~23ms for "scroll down", "click", etc.), and displays numbered element
/// badges (Opensky overlay.js pattern) for quick selection.
/// </summary>
public partial class MainWindow : Window
{
    private const int HotkeyId = 0xF051;
    private const int HotkeyVoiceId = 0xF052;
    private const int HotkeyToggleId = 0xF053;
    private const int WmAppDuck = 0x8000 + 7;  // Nyx WM_APP_DUCK equivalent
    private CancellationTokenSource? _currentRun;
    private EyeRenderer? _eye;
    private DispatcherTimer? _eyeTimer;
    private TrayHost? _tray;
    private PointerOverlay? _pointer;
    private bool _listening;
    private CancellationTokenSource? _watchdogCts;
    private IntPtr _hwnd;
    private bool _busy;
    private bool _advanced;
    private bool _duck;
    private bool _passThrough;
    private bool _speaking;
    private float _ignition;
    private float _melt;
    private float _lookX;
    private float _lookY;
    private float _red;        // ITACHI a.z flood: 0 = blue at rest, 1 = red marks
    private float _pupil = 0.36f;
    private float _voice;      // ITACHI b voice presence (smoothed)
    private readonly DateTime _started = DateTime.UtcNow;

    // Nyx-style action verbs (bar/src/main.rs:45-47)
    private static readonly HashSet<string> ActionVerbs = new(StringComparer.OrdinalIgnoreCase)
    {
        "Clicking", "Double-clicking", "Right-clicking", "Typing", "Pressing",
        "Scrolling", "Dragging", "Opening", "Looking", "Waiting", "Pointing",
        "Turning", "Holding", "Working", "Thinking", "Checking", "Finding",
        "Going", "Watching", "Reading", "Switching"
    };

    // Freefall instant command patterns: intercepted before hitting the LLM (~23ms median)
    private static readonly (Regex Pattern, Action<Match> Match)[] InstantCommands;

    // Numbered badges for Opensky-style element selection
    private readonly List<BadgeItem> _badges = new();

    static MainWindow()
    {
        // Pre-compile instant command patterns (Freefall README lines 477-491)
        InstantCommands = new (Regex, Action<Match>)[]
        {
            (new(@"^scroll\s+(up|down|left|right)(?:\s+(\d+))?$", RegexOptions.IgnoreCase | RegexOptions.Compiled), m =>
            {
                var dir = m.Groups[1].Value.ToLowerInvariant();
                var amount = int.TryParse(m.Groups[2].Value, out var n) ? n : 3;
                // Mouse wheel: WHEEL_DELTA = 120 per notch
                var delta = dir is "up" ? 120 * amount : dir is "down" ? -120 * amount : 0;
                if (delta != 0) Scroll(delta);
            }),
            (new(@"^click(?:\s+(\d+)\s+(\d+))?(?:\s+(left|right|middle))?$", RegexOptions.IgnoreCase | RegexOptions.Compiled), m =>
            {
                var right = string.Equals(m.Groups[3].Value, "right", StringComparison.OrdinalIgnoreCase);
                if (m.Groups[1].Success && m.Groups[2].Success)
                    InputSimulator.Click(int.Parse(m.Groups[1].Value), int.Parse(m.Groups[2].Value), right);
                else
                {
                    GetCursorPos(out var pt);
                    InputSimulator.Click(pt.X, pt.Y, right);
                }
            }),
            (new(@"^type\s+(.+)$", RegexOptions.IgnoreCase | RegexOptions.Compiled), m =>
                InputSimulator.Type(m.Groups[1].Value)),
            (new(@"^press\s+(enter|escape|tab|backspace|delete|home|end|pageup|pagedown|f\d+|[a-z0-9])$", RegexOptions.IgnoreCase | RegexOptions.Compiled), m =>
            {
                var key = m.Groups[1].Value.ToLowerInvariant();
                var vk = key switch
                {
                    "enter" => 0x0D, "escape" => 0x1B, "tab" => 0x09,
                    "backspace" => 0x08, "delete" => 0x2E, "home" => 0x24,
                    "end" => 0x23, "pageup" => 0x21, "pagedown" => 0x22,
                    _ when key.StartsWith('f') && int.TryParse(key[1..], out var fn) && fn >= 1 && fn <= 24 => 0x70 + fn - 1,
                    _ when key.Length == 1 => char.ToUpper(key[0]),
                    _ => 0
                };
                if (vk > 0) InputSimulator.PressKey((ushort)vk);
            }),
            (new(@"^(open|launch|start)\s+(.+)$", RegexOptions.IgnoreCase | RegexOptions.Compiled), m =>
            {
                var target = m.Groups[2].Value.Trim();
                if (target.Length == 0 || target.Length > 260 ||
                    target.IndexOfAny(['"', '\'', '&', '|', '<', '>', ';', '\n', '\r']) >= 0)
                    throw new ArgumentException("Target must be a plain application name.");
                System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo(target) { UseShellExecute = true });
            }),
        };
    }

    public MainWindow()
    {
        InitializeComponent();
        SourceInitialized += (_, _) =>
        {
            _hwnd = new WindowInteropHelper(this).Handle;
            NativeHotkeys.TryEnableGlassBlur(_hwnd);
            PositionAtTop();
            RegisterHotkeys();
            WireEvents();
            StartEye();
            StartTrayAndWatchdog();
            _pointer = new PointerOverlay();
        };
        Closed += (_, _) =>
        {
            _eyeTimer?.Stop();
            _eye?.Dispose();
            _tray?.Dispose();
            _pointer?.Close();
            _watchdogCts?.Cancel();
        };
    }

    private void StartEye()
    {
        try
        {
            _eye = new EyeRenderer();
            EyeImage.Source = _eye.Frame;
            _eyeTimer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(33) };
            _eyeTimer.Tick += (_, _) =>
            {
                if (_eye is null) return;
                _ignition = Math.Max(0f, _ignition - 0.04f);
                // Authored melt timeline: ease toward the deep-path wheel while a task runs.
                var target = _advanced ? 1f : 0f;
                _melt += (target - _melt) * 0.12f;
                if (Math.Abs(target - _melt) < 0.005f) _melt = target;
                // Startup ignition ramps over 0.8 s, then stays lit.
                var startup = App.Config.StartupSequence
                    ? Math.Min(1f, (float)(DateTime.UtcNow - _started).TotalSeconds / 0.8f)
                    : 1f;

                // ITACHI eye states: blue at rest, red marks when working, voice reaction when
                // the owner talks (listening) or KIRA speaks (TTS).
                var working = _busy || _advanced;
                var pupilTarget = _listening ? 0.44f : working ? 0.28f : _speaking ? 0.34f : 0.36f;
                _pupil += (pupilTarget - _pupil) * 0.15f;
                var redTarget = working ? 1f : 0f;
                _red += (redTarget - _red) * 0.07f;
                if (Math.Abs(redTarget - _red) < 0.003f) _red = redTarget;
                var voiceTarget = _listening || _speaking ? 1f : 0f;
                _voice += (voiceTarget - _voice) * 0.18f;
                if (Math.Abs(voiceTarget - _voice) < 0.004f) _voice = voiceTarget;
                var level = 0f;
                if (_voice > 0.01f)
                {
                    // Live voice envelope while listening or speaking drives the iris glow and wave rings.
                    var vt = (float)DateTime.UtcNow.TimeOfDay.TotalSeconds;
                    var vs = 0.60f + 0.24f * MathF.Sin(vt * 9.7f) + 0.18f * MathF.Sin(vt * 17.3f + 1.1f) * MathF.Sin(vt * 4.1f);
                    level = Math.Clamp(vs, 0.12f, 1f) * _voice;
                }
                // ITACHI gaze: the eye looks toward the mouse pointer (relative to the eye centre).
                float tx = 0f, ty = 0f;
                if (App.Config.EyeFollowMouse && GetCursorPos(out var cur))
                {
                    try
                    {
                        var dpi = VisualTreeHelper.GetDpi(this);
                        var origin = PointToScreen(new Point(0, 0));
                        var cx = origin.X + Width * 0.5 * dpi.DpiScaleX;
                        var cy = origin.Y + 105.0 * dpi.DpiScaleY;
                        tx = (float)Math.Clamp((cur.X - cx) / (620.0 * dpi.DpiScaleX), -1.0, 1.0);
                        ty = (float)Math.Clamp((cur.Y - cy) / (420.0 * dpi.DpiScaleY), -1.0, 1.0);
                    }
                    catch { /* window not on screen yet */ }
                }
                _lookX += (tx - _lookX) * 0.18f;
                _lookY += (ty - _lookY) * 0.18f;
                UpdateClickThrough();

                var original = string.Equals(App.Config.Eye, "original", StringComparison.OrdinalIgnoreCase);
                var state = new EyeState(
                    Melt: _melt,
                    Red: _red,                    // ITACHI a.z: 0 blue rest, 1 red marks (Sharingan) / gold (original)
                    Original: original,
                    Ignition: Math.Max(0.85f, _ignition) * startup,
                    VoiceLevel: level,            // ITACHI a.w: voice level from listening or speaking
                    ReducedMotion: App.Config.MotionReduced,
                    Angle: 0f,
                    Focus: _ignition,
                    Blur: 0f,
                    Pupil: Math.Clamp(_pupil + level * 0.05f, 0.1f, 0.6f),
                    LookX: _lookX * 0.36f,   // ITACHI Oculus.Gaze gain (look x * .36)
                    LookY: _lookY * 0.30f);  // ITACHI Oculus.Gaze gain (look y * .30)
                _eye.Render(state);
            };
            _eyeTimer.Start();
        }
        catch (Exception ex)
        {
            App.Bus.Publish(new StatusChanged($"Eye renderer unavailable: {ex.Message}", false));
        }
    }

    private void StartTrayAndWatchdog()
    {
        _tray = new TrayHost(() => Dispatcher.Invoke(() => { Show(); Activate(); }),
            () => Dispatcher.Invoke(() => new RunLogWindow(App.Store) { Owner = this }.Show()));
        _watchdogCts = new CancellationTokenSource();
        NativeHotkeys.Watch(() => Dispatcher.BeginInvoke(App.EmergencyStop), _watchdogCts.Token);
    }

    private void SetDuck(bool duck)
    {
        _duck = duck;
        ApplyClickThrough();
    }

    private void ApplyClickThrough()
    {
        if (_hwnd != IntPtr.Zero) NativeHotkeys.SetClickThrough(_hwnd, _duck || _passThrough);
    }

    // Nyx behaviour: only the pill, the reply card and the badges take the mouse; the empty
    // window area lets clicks reach the apps below.
    private void UpdateClickThrough()
    {
        if (_hwnd == IntPtr.Zero || !IsVisible) return;
        var over = true;
        if (GetCursorPos(out var cur))
        {
            try
            {
                var dpi = VisualTreeHelper.GetDpi(this);
                var origin = PointToScreen(new Point(0, 0));
                var pt = new Point((cur.X - origin.X) / dpi.DpiScaleX, (cur.Y - origin.Y) / dpi.DpiScaleY);
                over = InBounds(InputPanel, pt) || InBounds(TranscriptPanel, pt) || InBounds(BadgesPanel, pt);
            }
            catch { over = true; }
        }
        var pass = !over && !CommandBox.IsKeyboardFocused;
        if (pass != _passThrough)
        {
            _passThrough = pass;
            ApplyClickThrough();
        }
    }

    private bool InBounds(FrameworkElement el, Point p)
    {
        if (!el.IsVisible || el.ActualWidth <= 0) return false;
        var r = el.TransformToAncestor(this).TransformBounds(new Rect(0, 0, el.ActualWidth, el.ActualHeight));
        return r.Contains(p);
    }

    private void PositionAtTop()
    {
        // Per-monitor DPI v2 aware placement on the monitor hosting the bar.
        var dpi = VisualTreeHelper.GetDpi(this);
        var monitor = MonitorFromWindow(_hwnd, MONITOR_DEFAULTTONEAREST);
        var info = new MONITORINFO { cbSize = System.Runtime.InteropServices.Marshal.SizeOf<MONITORINFO>() };
        if (GetMonitorInfo(monitor, ref info))
        {
            var left = info.rcWork.left / dpi.DpiScaleX;
            var top = info.rcWork.top / dpi.DpiScaleY;
            var width = (info.rcWork.right - info.rcWork.left) / dpi.DpiScaleX;
            Left = left + (width - Width) / 2;
            Top = top + 12;
        }
        else
        {
            var area = SystemParameters.WorkArea;
            Left = area.Left + (area.Width - Width) / 2;
            Top = area.Top + 12;
        }
    }

    private void WireEvents()
    {
        App.Bus.Subscribe<StatusChanged>(e => Dispatcher.Invoke(() =>
        {
            // Nyx pattern: separate action verb from message (main.rs:49-52)
            var firstWord = e.Text.Split(' ', StringSplitOptions.RemoveEmptyEntries).FirstOrDefault() ?? "";
            if (ActionVerbs.Contains(firstWord))
            {
                ActionLabel.Text = firstWord.ToUpperInvariant();
                ActionLabel.Visibility = Visibility.Visible;
                StatusText.Text = e.Text[firstWord.Length..].TrimStart();
            }
            else
            {
                // Nyx-style ambient / execution / mission modes shown when no verb is active.
                ActionLabel.Text = e.IsBusy ? "EXECUTION" : _advanced ? "MISSION" : "AMBIENT";
                ActionLabel.Visibility = Visibility.Visible;
                StatusText.Text = e.Text;
            }

            _busy = e.IsBusy;
            if (!e.IsBusy) _advanced = false;
        }));

        App.Bus.Subscribe<ActionStarted>(e => Dispatcher.Invoke(() =>
        {
            TranscriptPanel.Visibility = Visibility.Visible;
            TranscriptText.Text = $"acting: {e.Description}";
            _ignition = 1f;
            if (!_advanced) SoundService.Play("advanced");   // ITACHI deepen score when the eye turns red
            else SoundService.Play("activate");               // ITACHI start chime for further work
            _advanced = true;
            SetDuck(true);   // Nyx WM_APP_DUCK: let the agent click beneath the bar
        }));

        App.Bus.Subscribe<ActionCompleted>(e => Dispatcher.Invoke(() =>
        {
            TranscriptText.Text = $"{(e.Success ? "done" : "failed")}: {e.Description}";
            SoundService.Play(e.Success ? "done" : "error");
            SetDuck(false);
        }));

        App.Bus.Subscribe<PointerTarget>(e => Dispatcher.Invoke(() => _pointer?.Flash(e.X, e.Y)));

        App.Bus.Subscribe<TranscriptReady>(e => Dispatcher.Invoke(async () => await SubmitTextAsync(e.Text)));

        App.Bus.Subscribe<ListenStateChanged>(e => Dispatcher.Invoke(() =>
        {
            var was = _listening;
            _listening = e.Listening;
            ReaderButton.Content = e.Listening ? "mic: listening" : "reader: " + (App.TextReader.IsRunning ? "on" : "off");
            if (e.Listening != was) SoundService.Play(e.Listening ? "listen" : "heard");
        }));

        App.Bus.Subscribe<SpeakingStateChanged>(e => Dispatcher.Invoke(() => _speaking = e.Speaking));

        App.Bus.Subscribe<ScreenTextChanged>(e => Dispatcher.Invoke(() =>
        {
            TranscriptPanel.Visibility = Visibility.Visible;
            TranscriptText.Text = $"reading: {e.NewText}";
        }));

        App.Bus.Subscribe<ContinuousModeChanged>(e => Dispatcher.Invoke(() =>
            ReaderButton.Content = e.Enabled ? "reader: on" : "reader: off"));
    }

    // --- Instant command bypass (Freefall pattern) ---

    /// <summary>Try to execute the user's text as an instant command without hitting the LLM.</summary>
    private bool TryInstantCommand(string text)
    {
        foreach (var (pattern, action) in InstantCommands)
        {
            var match = pattern.Match(text.Trim());
            if (match.Success)
            {
                try
                {
                    action(match);
                    App.Bus.Publish(new StatusChanged($"Done: {text}", false));
                    return true;
                }
                catch (Exception ex)
                {
                    App.Bus.Publish(new StatusChanged($"Instant failed: {ex.Message}", false));
                    return true; // consumed, don't fall through to LLM
                }
            }
        }
        return false;
    }

    // --- Badge management (Opensky overlay.js pattern) ---

    public void ShowBadges(IEnumerable<(string Label, int X, int Y)> elements)
    {
        _badges.Clear();
        var i = 1;
        foreach (var (label, x, y) in elements.Take(20))
            _badges.Add(new BadgeItem(i++, label, x, y));
        BadgesList.ItemsSource = _badges;
        BadgesPanel.Visibility = _badges.Count > 0 ? Visibility.Visible : Visibility.Collapsed;
    }

    public void ClearBadges()
    {
        _badges.Clear();
        BadgesPanel.Visibility = Visibility.Collapsed;
    }

    private void BadgeClicked(object sender, MouseButtonEventArgs e)
    {
        if (sender is FrameworkElement fe && fe.DataContext is BadgeItem badge)
        {
            CommandBox.Text = $"click {badge.X} {badge.Y}";
            SubmitCommand(this, new RoutedEventArgs());
        }
    }

    // --- Global hotkeys ---

    private void RegisterHotkeys()
    {
        var source = HwndSource.FromHwnd(new WindowInteropHelper(this).Handle);
        source?.AddHook(WndProc);
        var hwnd = new WindowInteropHelper(this).Handle;
        RegisterHotKey(hwnd, HotkeyId, ModAlt | ModControl, KeyInterop.VirtualKeyFromKey(Key.Space));
        RegisterHotKey(hwnd, HotkeyToggleId, ModAlt | ModControl, KeyInterop.VirtualKeyFromKey(Key.H));
        if (TryParseHotkey(App.Config.HotkeyVoice, out var voiceMods, out var voiceVk))
            RegisterHotKey(hwnd, HotkeyVoiceId, voiceMods, voiceVk);
    }

    /// <summary>Parses combinations such as "Ctrl+Alt+V" from config into Win32 modifiers and VK.</summary>
    private static bool TryParseHotkey(string spec, out uint mods, out int vk)
    {
        mods = 0; vk = 0;
        if (string.IsNullOrWhiteSpace(spec)) return false;
        var parts = spec.Split('+', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
        foreach (var part in parts)
        {
            var p = part.ToLowerInvariant();
            switch (p)
            {
                case "ctrl": case "control": mods |= ModControl; break;
                case "alt": mods |= ModAlt; break;
                case "shift": mods |= ModShift; break;
                case "win": case "meta": mods |= ModWin; break;
                default:
                    if (Enum.TryParse<Key>(part, true, out var key))
                        vk = KeyInterop.VirtualKeyFromKey(key);
                    else if (p.Length == 1 && char.IsLetterOrDigit(p[0]))
                        vk = char.ToUpperInvariant(p[0]);
                    else return false;
                    break;
            }
        }
        return vk > 0;
    }

    private void SpeakStatus()
    {
        var text = TranscriptPanel.Visibility == Visibility.Visible
            ? TranscriptText.Text
            : StatusText.Text;
        if (string.IsNullOrWhiteSpace(text)) return;
        App.Voice.StopSpeaking();
        App.Voice.Speak(text);
    }

    private IntPtr WndProc(IntPtr hwnd, int msg, IntPtr wParam, IntPtr lParam, ref bool handled)
    {
        if (msg == WmAppDuck)
        {
            SetDuck(wParam.ToInt32() != 0);
            handled = true;
        }
        if (msg == 0x0312)   // WM_HOTKEY
        {
            var id = wParam.ToInt32();
            if (id == HotkeyId || id == HotkeyToggleId) { ToggleBar(); handled = true; }
            else if (id == HotkeyVoiceId) { ToggleListening(); handled = true; }
        }
        return IntPtr.Zero;
    }

    // Nyx toggle: the hotkey opens the bar ready for typing, or hides it (stopping a running task).
    private void ToggleBar()
    {
        if (!IsVisible)
        {
            Show();
            PositionAtTop();
            _passThrough = false;
            ApplyClickThrough();
            Activate();
            CommandBox.Focus();
            CommandBox.SelectAll();
            return;
        }
        if (_busy) _currentRun?.Cancel();
        CommandBox.Text = "";
        Keyboard.ClearFocus();
        SoundService.Play("dismiss");
        Hide();
    }

    private void HideBar(object sender, RoutedEventArgs e)
    {
        SoundService.Play("dismiss");
        Hide();
    }

    private void OnDeactivated(object sender, EventArgs e)
    {
        // Nyx bar stays visible; only the caret drops.
        if (CommandBox.IsKeyboardFocusWithin) Keyboard.ClearFocus();
    }

    // --- Actions ---

    private void OnCommandKeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key == Key.Enter) { SubmitCommand(sender, new RoutedEventArgs()); e.Handled = true; }
        if (e.Key == Key.Escape) { CommandBox.Text = ""; Keyboard.ClearFocus(); }
    }

    private void OnPreviewInput(object sender, TextCompositionEventArgs e) { }

    private async void SubmitCommand(object sender, RoutedEventArgs e)
    {
        var text = CommandBox.Text.Trim();
        if (text.Length == 0) return;
        CommandBox.Text = "";
        await SubmitTextAsync(text);
    }

    /// <summary>Push-to-talk: first press records (and cancels speech), second press transcribes.</summary>
    private async void ToggleListening()
    {
        if (_listening)
        {
            var text = await App.VoiceInput.StopAsync();
            _listening = false;
            if (!string.IsNullOrWhiteSpace(text)) await SubmitTextAsync(text);
            else if (text is not null) App.Bus.Publish(new StatusChanged("Heard nothing.", false));
            return;
        }
        _listening = App.VoiceInput.Start();
    }

    private async Task SubmitTextAsync(string text)
    {
        // Spoken shortcuts
        if (text.Equals("stop reading", StringComparison.OrdinalIgnoreCase)) { App.TextReader.Stop(); return; }
        if (text.Equals("read the screen", StringComparison.OrdinalIgnoreCase) ||
            text.Equals("keep reading", StringComparison.OrdinalIgnoreCase)) { App.TextReader.Start(); return; }
        if (text.Equals("stop", StringComparison.OrdinalIgnoreCase)) { _currentRun?.Cancel(); return; }
        if (text.Equals("speak", StringComparison.OrdinalIgnoreCase) ||
            text.Equals("say status", StringComparison.OrdinalIgnoreCase)) { SpeakStatus(); return; }
        if (text.Equals("badges", StringComparison.OrdinalIgnoreCase) ||
            text.Equals("scan", StringComparison.OrdinalIgnoreCase))
        {
            var elements = UiaScanner.Enumerate(12);
            ShowBadges(elements.Select(e => (e.Label, e.X, e.Y)));
            App.Bus.Publish(new StatusChanged(elements.Count > 0
                ? $"Found {elements.Count} elements — pick a badge number."
                : "No labelled UI elements found.", false));
            return;
        }
        if (text.Equals("badges off", StringComparison.OrdinalIgnoreCase) ||
            text.Equals("clear badges", StringComparison.OrdinalIgnoreCase)) { ClearBadges(); return; }

        // P6/P5/P3 owner commands
        if (text.Equals("usage", StringComparison.OrdinalIgnoreCase))
        {
            var (tin, tout, cost) = App.Store.UsageTotalsSince(DateTimeOffset.UtcNow.Date);
            App.Bus.Publish(new StatusChanged($"Today: {tin} tokens in, {tout} out, INR {cost:0.00} spent.", false));
            return;
        }
        if (text.Equals("deadlines", StringComparison.OrdinalIgnoreCase)) { ShowDeadlines(); return; }
        if (text.Equals("connect google", StringComparison.OrdinalIgnoreCase))
        {
            App.Bus.Publish(new StatusChanged("Opening Google consent in your browser…", true));
            var (ok, msg) = await App.Google.ConnectAsync();
            App.Bus.Publish(new StatusChanged(msg, !ok));
            return;
        }
        if (GoogleDraftRegex().Match(text) is { Success: true } dm)
        {
            var result = await App.Google.CreateGmailDraftAsync(dm.Groups[1].Value, dm.Groups[2].Value, dm.Groups[3].Value);
            App.Bus.Publish(new StatusChanged(result, false));
            return;
        }
        if (text.Equals("calendar", StringComparison.OrdinalIgnoreCase))
        {
            App.Bus.Publish(new StatusChanged(await App.Google.ListCalendarEventsAsync(), false));
            return;
        }
        if (text.Equals("drive files", StringComparison.OrdinalIgnoreCase))
        {
            App.Bus.Publish(new StatusChanged(await App.Google.ListDriveFilesAsync(), false));
            return;
        }
        if (text.Equals("start local model", StringComparison.OrdinalIgnoreCase))
        {
            try
            {
                var server = new LocalLlmServer();
                server.Start(App.Config.LlamaServerCommand, App.Config.LocalModelPath, App.Config.LocalModelSha256);
                App.LocalModel = server;
                App.Config.BaseUrl = server.BaseUrl;
                App.Config.Provider = "ollama";
                App.Bus.Publish(new StatusChanged($"Local model starting at {server.BaseUrl} (pin verified).", false));
            }
            catch (Exception ex) { App.Bus.Publish(new StatusChanged(ex.Message, false)); }
            return;
        }
        if (text.Equals("stop local model", StringComparison.OrdinalIgnoreCase))
        {
            App.LocalModel?.Dispose();
            App.LocalModel = null;
            App.Bus.Publish(new StatusChanged("Local model stopped.", false));
            return;
        }

        // Freefall instant command bypass: pattern-match before LLM round-trip
        if (TryInstantCommand(text)) return;

        _currentRun?.Cancel();
        _currentRun = new CancellationTokenSource();
        try
        {
            await App.Agent.HandleAsync(text, _currentRun.Token);
        }
        catch (OperationCanceledException)
        {
            App.Bus.Publish(new StatusChanged("Stopped.", false));
        }
        catch (Exception ex)
        {
            App.Bus.Publish(new StatusChanged($"Error: {ex.Message}", false));
        }
    }

    private void ToggleReader(object sender, RoutedEventArgs e) => App.Agent.ToggleTextReader(App.TextReader);

    private static Regex GoogleDraftRegex() => new(
        @"^draft email to (\S+?) about ([^:]+?)(?::\s*(.+))?$",
        RegexOptions.IgnoreCase | RegexOptions.CultureInvariant, TimeSpan.FromMilliseconds(200));

    private void ShowDeadlines()
    {
        var now = DateTimeOffset.UtcNow;
        var lines = new List<string>();
        try
        {
            foreach (var c in App.Store.GetClaims().Where(c =>
                         c.Predicate.Contains("due", StringComparison.OrdinalIgnoreCase) ||
                         c.Predicate.Contains("deadline", StringComparison.OrdinalIgnoreCase)))
            {
                if (DateTimeOffset.TryParse(c.Value, out var due))
                {
                    var (level, suggestion) = Kira.Core.DeadlinePlanner.Assess(due, now);
                    lines.Add($"{level}: {c.Subject} — {suggestion}");
                }
            }
        }
        catch { }
        App.Bus.Publish(new StatusChanged(lines.Count == 0 ? "No deadlines stored yet." : string.Join("\n", lines), false));
    }

    private void OpenSettings(object sender, RoutedEventArgs e)
    {
        var settings = new SettingsWindow { Owner = this };
        settings.ShowDialog();
    }

    private void OpenRunLog(object sender, RoutedEventArgs e)
    {
        new RunLogWindow(App.Store) { Owner = this }.Show();
    }

    /// <summary>Called by the emergency-stop hook to cancel the active run.</summary>
    public void CancelCurrentRun()
    {
        try { _currentRun?.Cancel(); } catch { }
        _busy = false;
        ActionLabel.Visibility = Visibility.Visible;
        ActionLabel.Text = "STOPPED";
        StatusText.Text = "Stopped.";
    }

    private async void ExitApp(object sender, RoutedEventArgs e)
    {
        SoundService.Play("shutdown");
        await Task.Delay(600);
        Application.Current.Shutdown();
    }

    // --- P/Invoke ---

    private const uint ModAlt = 0x0001, ModControl = 0x0002, ModShift = 0x0004, ModWin = 0x0008;

    [DllImport("user32.dll", SetLastError = true)]
    private static extern bool RegisterHotKey(IntPtr hWnd, int id, uint fsModifiers, int vk);

    [DllImport("user32.dll")]
    private static extern bool GetCursorPos(out POINT lpPoint);

    private const uint MONITOR_DEFAULTTONEAREST = 2;

    [StructLayout(LayoutKind.Sequential)]
    private struct RECT { public int left, top, right, bottom; }

    [StructLayout(LayoutKind.Sequential)]
    private struct MONITORINFO { public int cbSize; public RECT rcMonitor; public RECT rcWork; public uint dwFlags; }

    [DllImport("user32.dll")]
    private static extern IntPtr MonitorFromWindow(IntPtr hwnd, uint dwFlags);

    [DllImport("user32.dll")]
    private static extern bool GetMonitorInfo(IntPtr hMonitor, ref MONITORINFO lpmi);

    [DllImport("user32.dll")]
    private static extern void mouse_event(uint dwFlags, uint dx, uint dy, int dwData, UIntPtr dwExtraInfo);

    private const uint MOUSEEVENTF_WHEEL = 0x0800;

    [StructLayout(LayoutKind.Sequential)]
    private struct POINT { public int X, Y; }

    private static void Scroll(int delta) =>
        mouse_event(MOUSEEVENTF_WHEEL, 0, 0, delta, UIntPtr.Zero);
}

/// <summary>Opensky-style numbered badge item for element selection.</summary>
public sealed class BadgeItem
{
    public int Index { get; }
    public string Label { get; }
    public int X { get; }
    public int Y { get; }

    public BadgeItem(int index, string label, int x, int y)
    {
        Index = index;
        Label = label;
        X = x;
        Y = y;
    }
}