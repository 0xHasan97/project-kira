using System.Runtime.InteropServices;

namespace Kira.Voice;

/// <summary>
/// ITACHI's synthesised sound score, played from memory through winmm PlaySound.
/// Cues: wake (startup), open, deepen, agent, close, shutdown, listen, heard, start, reveal,
/// tick, done, warn, error, dismiss. Old names (activate, advanced, relax, startup, warning) map to them.
/// </summary>
public static class SoundService
{
    private const uint SND_ASYNC = 0x0001, SND_NODEFAULT = 0x0002, SND_MEMORY = 0x0004;

    [DllImport("winmm.dll", CharSet = CharSet.Unicode)]
    private static extern bool PlaySound(byte[] data, IntPtr hmod, uint flags);

    private static readonly object Gate = new();
    private static readonly Dictionary<string, byte[]> WavCache = new(StringComparer.OrdinalIgnoreCase);
    private static readonly Dictionary<string, string> Alias = new(StringComparer.OrdinalIgnoreCase)
    {
        ["activate"] = "start",
        ["advanced"] = "deepen",
        ["relax"] = "close",
        ["startup"] = "wake",
        ["warning"] = "warn",
    };

    private static byte[]? _last; // keeps the playing buffer alive while async playback runs

    public static bool Enabled { get; set; } = true;

    /// <summary>Render every ITACHI cue once in the background so the first play is instant.</summary>
    public static void Warm() => Task.Run(() =>
    {
        foreach (var n in ItachiSynth.Names)
        {
            try { Wav(n); } catch { /* keep going */ }
        }
    });

    public static void Play(string name)
    {
        if (!Enabled) return;
        var wav = Tone(name);
        if (wav is null) return;
        try
        {
            _last = wav;
            PlaySound(wav, IntPtr.Zero, SND_ASYNC | SND_MEMORY | SND_NODEFAULT);
        }
        catch { /* no audio device: stay silent */ }
    }

    /// <summary>Returns the WAV bytes for a cue name (ITACHI name or legacy alias), or null for an unknown cue.</summary>
    public static byte[]? Tone(string name)
    {
        var real = Alias.TryGetValue(name, out var mapped) ? mapped : name;
        if (!ItachiSynth.IsKnown(real)) return null;
        return Wav(real);
    }

    private static byte[] Wav(string name)
    {
        lock (Gate)
        {
            if (WavCache.TryGetValue(name, out var bytes)) return bytes;
            bytes = ItachiSynth.RenderWav(name, out _);
            WavCache[name] = bytes;
            return bytes;
        }
    }
}
