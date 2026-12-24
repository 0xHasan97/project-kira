using System.Windows;
using Kira.Core;

namespace Kira.App;

/// <summary>
/// Modern settings dialog matching the Nyx-inspired glass aesthetic.
/// Sectioned layout: AI Provider, Screen Capture tuning, Voice Profile, and toggles.
/// </summary>
public partial class SettingsWindow : Window
{
    private readonly KiraConfig _config;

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

        UpdateLabels();

        // Wire up live label updates
        RateSlider.ValueChanged += (_, _) => UpdateLabels();
        VolumeSlider.ValueChanged += (_, _) => UpdateLabels();
        PitchSlider.ValueChanged += (_, _) => UpdateLabels();
        IdleIntervalSlider.ValueChanged += (_, _) => UpdateLabels();
        ActiveIntervalSlider.ValueChanged += (_, _) => UpdateLabels();
        MaxWidthSlider.ValueChanged += (_, _) => UpdateLabels();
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

    private void OnSave(object sender, RoutedEventArgs e)
    {
        // Provider
        var prov = (ProviderCombo.SelectedItem as System.Windows.Controls.ComboBoxItem)?.Content?.ToString() ?? "openai";
        _config.Provider = prov.ToLowerInvariant();
        _config.BaseUrl = BaseUrlBox.Text.Trim();
        _config.ApiKey = ApiKeyBox.Password;
        Secrets.Set(Secrets.ApiKeyName, ApiKeyBox.Password);
        _config.ChatModel = ModelBox.Text.Trim();
        _config.VisionModel = VisionModelBox.Text.Trim();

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

        StatusLabel.Text = "Saved.";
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