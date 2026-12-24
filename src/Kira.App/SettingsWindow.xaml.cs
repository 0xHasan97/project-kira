using System.Diagnostics;
using System.Net.Http;
using System.Windows;
using Kira.Core;

namespace Kira.App;

/// <summary>
/// Nyx-inspired glass settings dialog. The API key box detects the service (Gemini, OpenAI,
/// OpenRouter, Fireworks, Groq), fills the base URL and asks the service for its models,
/// then picks a working chat, vision and speech model (ITACHI Cloud.Pick rules).
/// </summary>
public partial class SettingsWindow : Window
{
    private readonly KiraConfig _config;
    private bool _filling;
    private string _detected = "";
    private string _latestReleaseUrl = "";

    public SettingsWindow()
    {
        InitializeComponent();
        _config = App.Config;
        LoadFromConfig();
    }

    private void LoadFromConfig()
    {
        // --- AI Provider section ---
        foreach (var item in ProviderCombo.Items)
        {
            if (item is System.Windows.Controls.ComboBoxItem cbi &&
                string.Equals(cbi.Content?.ToString(), _config.Provider, StringComparison.OrdinalIgnoreCase))
            {
                ProviderCombo.SelectedItem = cbi;
                break;
            }
        }
        if (ProviderCombo.SelectedIndex < 0) ProviderCombo.SelectedIndex = 0;

        BaseUrlBox.Text = _config.BaseUrl;
        ApiKeyBox.Password = _config.ApiKey;
        ModelBox.Text = _config.ChatModel;
        VisionModelBox.Text = _config.VisionModel;
        SttModelBox.Text = _config.SttModel;

        // --- Screen Capture section ---
        IdleIntervalSlider.Value = _config.CaptureIntervalMs;
        ActiveIntervalSlider.Value = _config.CaptureIntervalActiveMs;
        MaxWidthSlider.Value = _config.VisionMaxWidth;

        // --- Voice Profile section ---
        var voices = App.Voice.AvailableVoices();
        VoiceCombo.Items.Clear();
        VoiceCombo.Items.Add("(system default)");
        foreach (var v in voices) VoiceCombo.Items.Add(v);
        VoiceCombo.SelectedItem = string.IsNullOrEmpty(_config.Voice.VoiceName)
            ? "(system default)"
            : _config.Voice.VoiceName;
        if (VoiceCombo.SelectedIndex < 0) VoiceCombo.SelectedIndex = 0;

        RateSlider.Value = _config.Voice.Rate;
        VolumeSlider.Value = _config.Voice.Volume;
        PitchSlider.Value = _config.Voice.Pitch;

        // --- Toggles ---
        ReadAloudCheck.IsChecked = _config.Voice.ReadAloudReplies;
        ContinuousReaderCheck.IsChecked = _config.Voice.ContinuousTextReader;
        ReducedMotionCheck.IsChecked = _config.MotionReduced;
        EyeFollowCheck.IsChecked = _config.EyeFollowMouse;
        StartupSequenceCheck.IsChecked = _config.StartupSequence;
        foreach (var item in EyeCombo.Items)
        {
            if (item is System.Windows.Controls.ComboBoxItem cbi &&
                string.Equals(cbi.Content?.ToString(), _config.Eye, StringComparison.OrdinalIgnoreCase))
            { EyeCombo.SelectedItem = cbi; break; }
        }
        if (EyeCombo.SelectedIndex < 0) EyeCombo.SelectedIndex = 0;
        var dictModeLabel = DictModeLabel(_config.DictationMode);
        DictationModeCombo.SelectedIndex = 0;
        foreach (var item in DictationModeCombo.Items)
        {
            if (item is System.Windows.Controls.ComboBoxItem cbi &&
                string.Equals(cbi.Content?.ToString(), dictModeLabel, StringComparison.OrdinalIgnoreCase))
            { DictationModeCombo.SelectedItem = cbi; break; }
        }
        DictationCleanCheck.IsChecked = _config.DictationAiClean;
        DictationPasteCheck.IsChecked = _config.DictationTypeAtCursor;
        DictationWakeBox.Text = _config.DictationWake;
        foreach (var item in ModeCombo.Items)
        {
            if (item is System.Windows.Controls.ComboBoxItem cbi &&
                string.Equals(cbi.Content?.ToString(), _config.InteractionMode, StringComparison.OrdinalIgnoreCase))
            { ModeCombo.SelectedItem = cbi; break; }
        }
        if (ModeCombo.SelectedIndex < 0) ModeCombo.SelectedIndex = 0;
        SoundCheck.IsChecked = _config.SoundEnabled;
        OfflineOnlyCheck.IsChecked = _config.OfflineOnly;
        SttCommandBox.Text = _config.LocalSttCommand;
        LocalModelBox.Text = _config.LocalModelPath;
        ModelShaBox.Text = _config.LocalModelSha256;
        HandsFreeCheck.IsChecked = _config.HandsFree;
        CheckUpdatesCheck.IsChecked = _config.CheckUpdates;
        GoogleClientIdBox.Text = _config.GoogleClientId;
        GoogleSecretBox.Password = _config.GoogleClientSecret;
        foreach (var item in DisciplineCombo.Items)
        {
            if (item is System.Windows.Controls.ComboBoxItem cbi &&
                string.Equals(cbi.Content?.ToString(), _config.DisciplineMode, StringComparison.OrdinalIgnoreCase))
            { DisciplineCombo.SelectedItem = cbi; break; }
        }
        if (DisciplineCombo.SelectedIndex < 0) DisciplineCombo.SelectedIndex = 2;

        UpdateManifestUrlBox.Text = _config.UpdateManifestUrl;
        UpdateStatusText.Text = $"KIRA {VersionInfo.Current}. Press Check for updates.";

        UpdateLabels();

        _detected = ModelCatalog.Detect(_config.ApiKey);
        if (_detected.Length > 0 && ModelCatalog.Info(_detected) is { } known)
        {
            KeyStatusText.Text = $"Key detected: {known.Name}. Press Save to check the key and confirm the model.";
            FillModels([_config.ChatModel], _config.ChatModel);
        }

        // Wire up live label updates
        RateSlider.ValueChanged += (_, _) => UpdateLabels();
        VolumeSlider.ValueChanged += (_, _) => UpdateLabels();
        PitchSlider.ValueChanged += (_, _) => UpdateLabels();
        IdleIntervalSlider.ValueChanged += (_, _) => UpdateLabels();
        ActiveIntervalSlider.ValueChanged += (_, _) => UpdateLabels();
        MaxWidthSlider.ValueChanged += (_, _) => UpdateLabels();
    }

    private async void OnCheckUpdates(object sender, RoutedEventArgs e)
    {
        CheckUpdateButton.IsEnabled = false;
        OpenReleaseButton.IsEnabled = false;
        UpdateStatusText.Text = "Checking for updates…";
        try
        {
            var r = await UpdateService.CheckAsync(UpdateManifestUrlBox.Text.Trim(), VersionInfo.Current);
            UpdateStatusText.Text = r.Message;
            _latestReleaseUrl = r.UpdateAvailable ? r.Url : "";
            OpenReleaseButton.IsEnabled = r.UpdateAvailable && _latestReleaseUrl.Length > 0;
        }
        finally { CheckUpdateButton.IsEnabled = true; }
    }

    private void OnOpenRelease(object sender, RoutedEventArgs e)
    {
        if (_latestReleaseUrl.Length == 0) return;
        try { Process.Start(new ProcessStartInfo(_latestReleaseUrl) { UseShellExecute = true }); } catch { }
    }

    private void OnKeyChanged(object sender, RoutedEventArgs e)
    {
        var key = ApiKeyBox.Password.Trim();
        if (key.Length == 0)
        {
            _detected = "";
            KeyStatusText.Text = "No key. Local models still work.";
            return;
        }
        var id = ModelCatalog.Detect(key);
        var p = ModelCatalog.Info(id);
        if (p is null)
        {
            _detected = "";
            KeyStatusText.Text = key.Length < 12
                ? "Keep typing the key…"
                : "Key shape not recognised. Choose the provider yourself, or press Detect & fetch models.";
            return;
        }
        _detected = id;
        KeyStatusText.Text = $"Key looks like {p.Name}. Base URL and default models set. Press Detect & fetch models or Save.";
        SelectCombo(ProviderCombo, p.Id);
        BaseUrlBox.Text = p.Base;
        // Only replace the model fields when they still hold another service's default.
        var foreign = ModelCatalog.Providers.Any(q => q.Id != p.Id && (q.Chat == ModelBox.Text.Trim() || q.Chat == VisionModelBox.Text.Trim()));
        if (string.IsNullOrWhiteSpace(ModelBox.Text) || foreign)
        {
            ModelBox.Text = p.Chat;
            VisionModelBox.Text = p.Chat;
            SttModelBox.Text = p.Stt;
        }
        if (p.Id == "groq" && !SttModelBox.Text.Contains("whisper", StringComparison.OrdinalIgnoreCase)) SttModelBox.Text = p.Stt;
    }

    private async void OnDetectModels(object sender, RoutedEventArgs e)
    {
        await FetchAndFillAsync();
    }

    private void OnModelPicked(object sender, System.Windows.Controls.SelectionChangedEventArgs e)
    {
        if (_filling) return;
        if (ModelsCombo.SelectedItem is string m && m.Length > 0)
        {
            ModelBox.Text = m;
            VisionModelBox.Text = m;
        }
    }

    private void FillModels(IEnumerable<string> models, string? selected)
    {
        _filling = true;
        try
        {
            ModelsCombo.Items.Clear();
            foreach (var m in models) ModelsCombo.Items.Add(m);
            if (!string.IsNullOrEmpty(selected) && ModelsCombo.Items.Contains(selected)) ModelsCombo.SelectedItem = selected;
            else if (ModelsCombo.Items.Count > 0) ModelsCombo.SelectedIndex = 0;
        }
        finally { _filling = false; }
    }

    private async Task FetchAndFillAsync()
    {
        var key = ApiKeyBox.Password.Trim();
        if (key.Length == 0) { KeyStatusText.Text = "Paste an API key first."; return; }
        var id = ModelCatalog.Detect(key);
        var p = ModelCatalog.Info(id) ?? ModelCatalog.Info((ProviderCombo.SelectedItem as System.Windows.Controls.ComboBoxItem)?.Content?.ToString() ?? "");
        if (p is null) { KeyStatusText.Text = "Key shape not recognised. Choose the provider first."; return; }
        var baseUrl = BaseUrlBox.Text.Trim();
        if (string.IsNullOrWhiteSpace(baseUrl) || (id.Length > 0 && p.Id == id && baseUrl != p.Base)) baseUrl = p.Base;
        DetectButton.IsEnabled = false;
        KeyStatusText.Text = $"Checking the key with {p.Name}…";
        try
        {
            using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(12));
            var got = await ModelCatalog.FetchAsync(p.Id, baseUrl, key, cts.Token);
            if (got.Models.Count == 0)
            {
                KeyStatusText.Text = $"{p.Name}: the key works, but no suitable model is offered. Type a model name yourself.";
                return;
            }
            FillModels(got.Models, got.Suggested);
            ModelBox.Text = got.Suggested;
            VisionModelBox.Text = got.Suggested;
            if (got.Speech.Length > 0) SttModelBox.Text = got.Speech;
            else if (!string.IsNullOrWhiteSpace(p.Stt) && id.Length > 0) SttModelBox.Text = p.Stt;
            SelectCombo(ProviderCombo, p.Id);
            BaseUrlBox.Text = baseUrl;
            KeyStatusText.Text = $"{p.Name}: the key works. Model set to {got.Suggested}" + (got.Speech.Length > 0 ? $", speech {got.Speech}." : ".");
        }
        catch (Exception ex) when (ex is HttpRequestException or TaskCanceledException or OperationCanceledException or InvalidOperationException or System.Text.Json.JsonException)
        {
            KeyStatusText.Text = ex is TaskCanceledException or OperationCanceledException ? $"{p.Name} didn't answer in time." : ex.Message;
        }
        finally { DetectButton.IsEnabled = true; }
    }

    private static void SelectCombo(System.Windows.Controls.ComboBox combo, string value)
    {
        foreach (var item in combo.Items)
            if (item is System.Windows.Controls.ComboBoxItem cbi && string.Equals(cbi.Content?.ToString(), value, StringComparison.OrdinalIgnoreCase))
            { combo.SelectedItem = item; return; }
    }

    private static string DictModeLabel(string? mode) => (mode ?? "clean").ToLowerInvariant() switch
    {
        "email" => "Email", "chat" => "Chat", "prompt" => "AI prompt", "notes" => "Notes", "raw" => "Raw", _ => "Clean"
    };

    private void UpdateLabels()
    {
        RateVal.Text = ((int)RateSlider.Value).ToString();
        VolumeVal.Text = ((int)VolumeSlider.Value).ToString();
        PitchVal.Text = ((int)PitchSlider.Value).ToString();
        IdleIntervalVal.Text = ((int)IdleIntervalSlider.Value).ToString();
        ActiveIntervalVal.Text = ((int)ActiveIntervalSlider.Value).ToString();
        MaxWidthVal.Text = ((int)MaxWidthSlider.Value).ToString();
    }

    private async void OnSave(object sender, RoutedEventArgs e)
    {
        // Key first: detect the service, then ask it for the right model before saving.
        var key = ApiKeyBox.Password.Trim();
        var note = "";
        if (key.Length > 0)
        {
            var detected = ModelCatalog.Detect(key);
            var info = ModelCatalog.Info(detected);
            if (info is not null)
            {
                SelectCombo(ProviderCombo, info.Id);
                if (string.IsNullOrWhiteSpace(BaseUrlBox.Text) || ModelCatalog.Providers.Any(q => q.Base == BaseUrlBox.Text.Trim()))
                    BaseUrlBox.Text = info.Base;
                if (string.IsNullOrWhiteSpace(ModelBox.Text) || ModelCatalog.Providers.Any(q => q.Chat == ModelBox.Text.Trim())) ModelBox.Text = info.Chat;
                if (string.IsNullOrWhiteSpace(VisionModelBox.Text) || ModelCatalog.Providers.Any(q => q.Chat == VisionModelBox.Text.Trim())) VisionModelBox.Text = ModelBox.Text.Trim();
                if (string.IsNullOrWhiteSpace(SttModelBox.Text) || ModelCatalog.Providers.Any(q => q.Stt.Length > 0 && q.Stt == SttModelBox.Text.Trim())) SttModelBox.Text = info.Stt;
                try
                {
                    using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(10));
                    var got = await ModelCatalog.FetchAsync(info.Id, BaseUrlBox.Text.Trim(), key, cts.Token);
                    if (got.Models.Count > 0)
                    {
                        FillModels(got.Models, got.Suggested);
                        ModelBox.Text = got.Suggested;
                        VisionModelBox.Text = got.Suggested;
                        if (got.Speech.Length > 0) SttModelBox.Text = got.Speech;
                        note = $" Key checked: {info.Name}, model {got.Suggested}.";
                    }
                }
                catch (Exception ex) when (ex is HttpRequestException or TaskCanceledException or OperationCanceledException or InvalidOperationException or System.Text.Json.JsonException)
                {
                    note = $" Key saved with the default {info.Name} model ({info.Chat}); model check failed: {ex.Message}";
                }
            }
        }
        // Provider
        var prov = (ProviderCombo.SelectedItem as System.Windows.Controls.ComboBoxItem)?.Content?.ToString() ?? "openai";
        _config.Provider = prov.ToLowerInvariant();
        _config.BaseUrl = BaseUrlBox.Text.Trim();
        _config.ApiKey = key;
        Secrets.Set(Secrets.ApiKeyName, key);
        _config.ChatModel = ModelBox.Text.Trim();
        _config.VisionModel = VisionModelBox.Text.Trim();
        _config.SttModel = SttModelBox.Text.Trim();

        // Screen capture
        _config.CaptureIntervalMs = (int)IdleIntervalSlider.Value;
        _config.CaptureIntervalActiveMs = (int)ActiveIntervalSlider.Value;
        _config.VisionMaxWidth = (int)MaxWidthSlider.Value;

        // Voice profile
        var voiceName = VoiceCombo.SelectedItem?.ToString() ?? "";
        _config.Voice.VoiceName = voiceName == "(system default)" ? "" : voiceName;
        _config.Voice.Rate = (int)RateSlider.Value;
        _config.Voice.Volume = (int)VolumeSlider.Value;
        _config.Voice.Pitch = (int)PitchSlider.Value;
        _config.Voice.ReadAloudReplies = ReadAloudCheck.IsChecked == true;
        _config.Voice.ContinuousTextReader = ContinuousReaderCheck.IsChecked == true;
        _config.MotionReduced = ReducedMotionCheck.IsChecked == true;
        _config.EyeFollowMouse = EyeFollowCheck.IsChecked == true;
        _config.StartupSequence = StartupSequenceCheck.IsChecked == true;
        _config.Eye = (EyeCombo.SelectedItem as System.Windows.Controls.ComboBoxItem)?.Content?.ToString() ?? "sharingan";
        var dictLabel = (DictationModeCombo.SelectedItem as System.Windows.Controls.ComboBoxItem)?.Content?.ToString() ?? "Clean";
        _config.DictationMode = dictLabel.ToLowerInvariant() switch
        {
            "email" => "email", "chat" => "chat", "ai prompt" => "prompt", "notes" => "notes", "raw" => "raw", _ => "clean"
        };
        if (!string.IsNullOrWhiteSpace(DictationWakeBox.Text)) _config.DictationWake = DictationWakeBox.Text.Trim();
        _config.DictationAiClean = DictationCleanCheck.IsChecked == true;
        _config.DictationTypeAtCursor = DictationPasteCheck.IsChecked == true;
        _config.InteractionMode = (ModeCombo.SelectedItem as System.Windows.Controls.ComboBoxItem)?.Content?.ToString() ?? "Drive";
        _config.SoundEnabled = SoundCheck.IsChecked == true;
        _config.OfflineOnly = OfflineOnlyCheck.IsChecked == true;
        _config.LocalSttCommand = SttCommandBox.Text.Trim();
        _config.LocalModelPath = LocalModelBox.Text.Trim();
        _config.LocalModelSha256 = ModelShaBox.Text.Trim();
        _config.HandsFree = HandsFreeCheck.IsChecked == true;
        _config.CheckUpdates = CheckUpdatesCheck.IsChecked == true;
        _config.UpdateManifestUrl = UpdateManifestUrlBox.Text.Trim();
        _config.DisciplineMode = (DisciplineCombo.SelectedItem as System.Windows.Controls.ComboBoxItem)?.Content?.ToString() ?? "Contextual";
        _config.GoogleClientId = GoogleClientIdBox.Text.Trim();
        _config.GoogleClientSecret = GoogleSecretBox.Password;
        Secrets.Set(Secrets.GoogleClientSecretName, _config.GoogleClientSecret);
        Kira.Voice.SoundService.Enabled = _config.SoundEnabled;

        // Apply immediately
        App.Voice.ApplyProfile(_config.Voice);
        _config.Save();

        // Toggle continuous reader to match new setting
        if (_config.Voice.ContinuousTextReader && !App.TextReader.IsRunning)
            App.TextReader.Start();
        else if (!_config.Voice.ContinuousTextReader && App.TextReader.IsRunning)
            App.TextReader.Stop();

        StatusLabel.Text = "Saved." + note;
        StatusLabel.Foreground = (System.Windows.Media.Brush)FindResource("SuccessBrush");
        DialogResult = true;
        Close();
    }

    private void OnCancel(object sender, RoutedEventArgs e)
    {
        DialogResult = false;
        Close();
    }
}