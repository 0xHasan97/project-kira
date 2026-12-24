using System.Text.Json;
using System.Text.Json.Serialization;

namespace Kira.Core;

/// <summary>One validated configuration, persisted as %AppData%\KIRA\config.json.</summary>
public sealed class KiraConfig
{
    public string Provider { get; set; } = "openai";          // openai | gemini | ollama

    /// <summary>Never serialized; held in memory from DPAPI via <see cref="Secrets"/>.</summary>
    [JsonIgnore]
    public string ApiKey { get; set; } = "";
    public string BaseUrl { get; set; } = "https://api.openai.com/v1";
    public string ChatModel { get; set; } = "gemini-3.5-flash-lite";
    public string VisionModel { get; set; } = "gemini-3.5-flash-lite";
    /// <summary>Gemini speech model used when the local whisper command is missing (Voxa-style dictation).</summary>
    public string SttModel { get; set; } = "gemini-3.5-transcribe";

    /// <summary>When true, every non-loopback model request is refused (L36 offline_only).</summary>
    public bool OfflineOnly { get; set; }

    // Voice profile is fully user-editable (fixes ITACHI's fixed-profile limit).
    public VoiceProfile Voice { get; set; } = new();

    /// <summary>Local STT command. {file} is replaced with a 16 kHz mono WAV path.</summary>
    public string LocalSttCommand { get; set; } =
        "whisper-cli -m \"%USERPROFILE%\\whisper\\ggml-base.en.bin\" -f \"{file}\" -nt -np";

    // Capture tuning (fixes Nyx's slowness: adaptive interval + downscale).
    public int CaptureIntervalMs { get; set; } = 250;         // idle cadence
    public int CaptureIntervalActiveMs { get; set; } = 80;    // while acting
    public int VisionMaxWidth { get; set; } = 1280;           // downscale before sending
    public int JpegQuality { get; set; } = 72;

    public string HotkeyVoice { get; set; } = "Ctrl+Alt+V";
    public string HotkeyType { get; set; } = "Ctrl+Alt+Space";
    public string TimeZone { get; set; } = TimeZoneInfo.Local.Id;
    public double AdditionalSpendingLimitInr { get; set; }
    public string AutonomyMode { get; set; } = "Autonomous";
    public string Eye { get; set; } = "sharingan";   // sharingan | original
    public bool EyeFollowMouse { get; set; } = true;  // ITACHI gaze: eye looks toward the pointer
    /// <summary>Saved bar position in DIPs; null = centred at the top on start.</summary>
    public double? WindowX { get; set; }
    public double? WindowY { get; set; }

    // Voxa-style dictation: hold or press the dictation hotkey, speak, and clean text lands at the cursor.
    public string DictationHotkey { get; set; } = "Ctrl+Alt+D";
    public string DictationMode { get; set; } = "clean";   // clean | email | chat | prompt | notes | raw
    public bool DictationAiClean { get; set; } = true;
    public string DictationWake { get; set; } = "Kira";  // "Kira, make this formal" -> command mode
    public bool DictationTypeAtCursor { get; set; } = true;
    public List<DictationRule> Dictionary { get; set; } =
    [
        new("claude code", "Claude Code"),
        new("n eight n", "n8n"),
        new("go high level", "GoHighLevel"),
        new("kira", "KIRA"),
    ];
    public List<DictationRule> Snippets { get; set; } =
    [
        new("my booking link", "You can grab a time that works for you here: https://cal.com/your-link"),
    ];
    public bool MotionReduced { get; set; }
    public bool StartupSequence { get; set; } = true;

    /// <summary>Drive (real actions), Guide (badges only), DryRun (no side effects), Background.</summary>
    public string InteractionMode { get; set; } = "Drive";
    public bool SoundEnabled { get; set; } = true;

    // P3 voice / offline runtime
    public bool HandsFree { get; set; }                  // auto-stop recording after silence
    public string WakePhrase { get; set; } = "kira";
    public bool RealtimeVoice { get; set; }              // Gemini Live native-audio session
    public string LocalModelPath { get; set; } = "";    // owner-chosen .gguf
    public string LocalModelSha256 { get; set; } = "";  // required pin before llama-server starts
    public string LlamaServerCommand { get; set; } = "llama-server";
    public string LocalTtsVoice { get; set; } = "";

    // P6 discipline / P8 updates
    public string DisciplineMode { get; set; } = "Contextual"; // Disabled | Gentle | Contextual | Authorized
    public bool CheckUpdates { get; set; }
    public string UpdateManifestUrl { get; set; } = "";

    // P5 connectors (owner-supplied OAuth desktop client). Secret is DPAPI-only, never in JSON.
    public string GoogleClientId { get; set; } = "";
    [JsonIgnore]
    public string GoogleClientSecret { get; set; } = "";

    public static string ConfigPath =>
        Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "KIRA", "config.json");

    public static KiraConfig Load()
    {
        try
        {
            if (File.Exists(ConfigPath))
            {
                var loaded = JsonSerializer.Deserialize<KiraConfig>(File.ReadAllText(ConfigPath)) ?? new KiraConfig();
                // Gemini 2.0 models are retired; move old configs to the current model.
                if (string.Equals(loaded.Provider, "gemini", StringComparison.OrdinalIgnoreCase))
                {
                    if (string.IsNullOrWhiteSpace(loaded.ChatModel) || loaded.ChatModel.StartsWith("gemini-2.0", StringComparison.OrdinalIgnoreCase))
                        loaded.ChatModel = "gemini-3.5-flash-lite";
                    if (string.IsNullOrWhiteSpace(loaded.VisionModel) || loaded.VisionModel.StartsWith("gemini-2.0", StringComparison.OrdinalIgnoreCase))
                        loaded.VisionModel = "gemini-3.5-flash-lite";
                }
                loaded.ApiKey = Secrets.Get(Secrets.ApiKeyName);
                loaded.GoogleClientSecret = Secrets.Get(Secrets.GoogleClientSecretName);
                ModelCatalog.Reconcile(loaded);
                return loaded;
            }
        }
        catch { /* fall through to defaults */ }
        var fresh = new KiraConfig
        {
            ApiKey = Secrets.Get(Secrets.ApiKeyName),
            GoogleClientSecret = Secrets.Get(Secrets.GoogleClientSecretName)
        };
        if (!string.IsNullOrWhiteSpace(fresh.ApiKey)) ModelCatalog.Apply(fresh.ApiKey, fresh);
        return fresh;
    }

    public void Save()
    {
        Directory.CreateDirectory(Path.GetDirectoryName(ConfigPath)!);
        File.WriteAllText(ConfigPath, JsonSerializer.Serialize(this, new JsonSerializerOptions { WriteIndented = true }));
    }
}

/// <summary>One spoken-to-written replacement (dictionary) or phrase expansion (snippet).</summary>
public sealed class DictationRule
{
    public string From { get; set; } = "";
    public string To { get; set; } = "";
    public DictationRule() { }
    public DictationRule(string from, string to) { From = from; To = to; }
}

public sealed class VoiceProfile
{
    public string VoiceName { get; set; } = "";      // "" = system default
    public int Rate { get; set; } = 0;               // -10..10
    public int Volume { get; set; } = 100;           // 0..100
    public int Pitch { get; set; } = 0;              // semitone shift via SSML, -10..10
    public bool ReadAloudReplies { get; set; } = true;
    public bool ContinuousTextReader { get; set; } = false;
}
