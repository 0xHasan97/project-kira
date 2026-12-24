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
    public string ChatModel { get; set; } = "gpt-4o-mini";
    public string VisionModel { get; set; } = "gpt-4o-mini";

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
                loaded.ApiKey = Secrets.Get(Secrets.ApiKeyName);
                loaded.GoogleClientSecret = Secrets.Get(Secrets.GoogleClientSecretName);
                return loaded;
            }
        }
        catch { /* fall through to defaults */ }
        return new KiraConfig
        {
            ApiKey = Secrets.Get(Secrets.ApiKeyName),
            GoogleClientSecret = Secrets.Get(Secrets.GoogleClientSecretName)
        };
    }

    public void Save()
    {
        Directory.CreateDirectory(Path.GetDirectoryName(ConfigPath)!);
        File.WriteAllText(ConfigPath, JsonSerializer.Serialize(this, new JsonSerializerOptions { WriteIndented = true }));
    }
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
