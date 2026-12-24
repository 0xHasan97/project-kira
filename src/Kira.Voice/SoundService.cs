using System.IO;
using System.Runtime.InteropServices;

namespace Kira.Voice;

/// <summary>
/// Original synthesized UI tones (pure sine envelopes, no sampled audio) played from memory
/// through winmm PlaySound. Events: activate, advanced, done, error, relax.
/// </summary>
public static class SoundService
{
    private const uint SND_ASYNC = 0x0001, SND_NODEFAULT = 0x0002, SND_MEMORY = 0x0004;

    [DllImport("winmm.dll", CharSet = CharSet.Unicode)]
    private static extern bool PlaySound(byte[] data, IntPtr hmod, uint flags);

    private static byte[]? _last; // keeps the playing buffer alive while async playback runs

    public static bool Enabled { get; set; } = true;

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

    public static byte[]? Tone(string name)
    {
        var seq = name switch
        {
            "activate" => new[] { (660, 60, 0.30), (880, 60, 0.30) },
            "advanced" => new[] { (440, 90, 0.35), (660, 90, 0.35), (990, 160, 0.40) },
            "done" => new[] { (880, 70, 0.30), (1175, 110, 0.30) },
            "error" => new[] { (220, 140, 0.35), (165, 180, 0.35) },
            "relax" => new[] { (330, 160, 0.25) },
            _ => Array.Empty<(int, int, double)>()
        };
        return seq.Length == 0 ? null : BuildWav(seq);
    }

    public static byte[] BuildWav((int Freq, int Ms, double Amp)[] seq)
    {
        const int rate = 16000;
        var samples = new List<short>();
        foreach (var (freq, ms, amp) in seq)
        {
            var count = rate * ms / 1000;
            for (var i = 0; i < count; i++)
            {
                var t = (double)i / count;
                var envelope = Math.Sin(Math.PI * Math.Min(1.0, t * 8)) * Math.Sin(Math.PI * Math.Min(1.0, (1 - t) * 8));
                envelope = Math.Clamp(envelope, 0, 1);
                var value = Math.Sin(2 * Math.PI * freq * i / rate) * amp * envelope;
                samples.Add((short)(value * short.MaxValue));
            }
        }
        using var msOut = new MemoryStream();
        using var w = new BinaryWriter(msOut);
        var dataBytes = samples.Count * 2;
        w.Write("RIFF"u8); w.Write(36 + dataBytes); w.Write("WAVE"u8);
        w.Write("fmt "u8); w.Write(16); w.Write((ushort)1); w.Write((ushort)1);
        w.Write(rate); w.Write(rate * 2); w.Write((ushort)2); w.Write((ushort)16);
        w.Write("data"u8); w.Write(dataBytes);
        foreach (var s in samples) w.Write(s);
        return msOut.ToArray();
    }
}
