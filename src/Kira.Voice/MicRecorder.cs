using System.IO;
using System.Runtime.InteropServices;

namespace Kira.Voice;

/// <summary>
/// Push-to-talk microphone capture: 16 kHz mono 16-bit PCM through winmm waveIn into a WAV file.
/// No third-party audio package is needed.
/// </summary>
public sealed class MicRecorder : IDisposable
{
    private const int SampleRate = 16000, Channels = 1, BitsPerSample = 16;
    private const int BufferBytes = 3200;                 // 100 ms per buffer
    private const int BufferCount = 4;
    private const int MaxBytes = SampleRate * 2 * 60;     // 60 s cap
    private const uint CallbackFunction = 0x30000;

    [StructLayout(LayoutKind.Sequential)]
    private struct WAVEFORMATEX
    {
        public ushort wFormatTag, nChannels;
        public uint nSamplesPerSec, nAvgBytesPerSec;
        public ushort nBlockAlign, wBitsPerSample, cbSize;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct WAVEHDR
    {
        public IntPtr lpData;
        public uint dwBufferLength, dwBytesRecorded;
        public IntPtr dwUser;
        public uint dwFlags, dwLoops;
        public IntPtr lpNext, lpReserved;
    }

    [UnmanagedFunctionPointer(CallingConvention.StdCall)]
    private delegate void WaveInProc(IntPtr hwi, uint uMsg, IntPtr dwInstance, IntPtr dwParam1, IntPtr dwParam2);

    [DllImport("winmm.dll")] private static extern int waveInOpen(out IntPtr hwi, IntPtr uDeviceId,
        ref WAVEFORMATEX format, WaveInProc callback, IntPtr instance, uint flags);
    [DllImport("winmm.dll")] private static extern int waveInPrepareHeader(IntPtr hwi, IntPtr header, uint size);
    [DllImport("winmm.dll")] private static extern int waveInUnprepareHeader(IntPtr hwi, IntPtr header, uint size);
    [DllImport("winmm.dll")] private static extern int waveInAddBuffer(IntPtr hwi, IntPtr header, uint size);
    [DllImport("winmm.dll")] private static extern int waveInStart(IntPtr hwi);
    [DllImport("winmm.dll")] private static extern int waveInStop(IntPtr hwi);
    [DllImport("winmm.dll")] private static extern int waveInReset(IntPtr hwi);
    [DllImport("winmm.dll")] private static extern int waveInClose(IntPtr hwi);

    private const uint WIM_DATA = 0x3C0;

    private IntPtr _hwi;
    private readonly IntPtr[] _headers = new IntPtr[BufferCount];
    private readonly IntPtr[] _buffers = new IntPtr[BufferCount];
    private WaveInProc? _proc;
    private MemoryStream? _pcm;
    private readonly object _lock = new();

    public bool IsRecording => _hwi != IntPtr.Zero;

    /// <summary>RMS (0..1) of the latest captured audio for voice activity detection.</summary>
    public double CurrentRms()
    {
        lock (_lock)
        {
            if (_pcm is null || _pcm.Length < 640) return 0;
            var buf = _pcm.GetBuffer();
            var end = (int)_pcm.Length;
            var start = Math.Max(0, end - 3200);
            return Vad.Rms(buf, start, end - start);
        }
    }

    public void Start()
    {
        if (_hwi != IntPtr.Zero) throw new InvalidOperationException("Recording already started.");
        var format = new WAVEFORMATEX
        {
            wFormatTag = 1, nChannels = Channels,
            nSamplesPerSec = SampleRate,
            nAvgBytesPerSec = SampleRate * Channels * BitsPerSample / 8,
            nBlockAlign = Channels * BitsPerSample / 8,
            wBitsPerSample = BitsPerSample
        };
        _pcm = new MemoryStream();
        _proc = OnData;
        GC.KeepAlive(_proc);
        var headerSize = (uint)Marshal.SizeOf<WAVEHDR>();
        var rc = waveInOpen(out _hwi, IntPtr.Zero, ref format, _proc, IntPtr.Zero, CallbackFunction);
        if (rc != 0)
        {
            _hwi = IntPtr.Zero;
            _pcm.Dispose();
            _pcm = null;
            throw new InvalidOperationException(rc == 6 ? "No microphone driver found." : $"Microphone open failed (code {rc}).");
        }
        for (var i = 0; i < BufferCount; i++)
        {
            _buffers[i] = Marshal.AllocHGlobal(BufferBytes);
            var header = Marshal.AllocHGlobal((int)headerSize);
            var hdr = new WAVEHDR { lpData = _buffers[i], dwBufferLength = BufferBytes };
            Marshal.StructureToPtr(hdr, header, false);
            _headers[i] = header;
            waveInPrepareHeader(_hwi, header, headerSize);
            waveInAddBuffer(_hwi, header, headerSize);
        }
        waveInStart(_hwi);
    }

    private void OnData(IntPtr hwi, uint msg, IntPtr instance, IntPtr param1, IntPtr param2)
    {
        if (msg != WIM_DATA || param1 == IntPtr.Zero) return;
        var headerSize = (uint)Marshal.SizeOf<WAVEHDR>();
        lock (_lock)
        {
            if (_pcm is null) return;
            var hdr = Marshal.PtrToStructure<WAVEHDR>(param1);
            if (hdr.dwBytesRecorded > 0 && _pcm.Length < MaxBytes)
            {
                var chunk = new byte[hdr.dwBytesRecorded];
                Marshal.Copy(hdr.lpData, chunk, 0, chunk.Length);
                _pcm.Write(chunk, 0, chunk.Length);
            }
            if (_hwi != IntPtr.Zero && _pcm.Length < MaxBytes)
            {
                waveInUnprepareHeader(_hwi, param1, headerSize); // not strictly needed for re-add
                waveInAddBuffer(_hwi, param1, headerSize);
            }
        }
    }

    /// <summary>Stops recording and returns the path of the written 16 kHz mono WAV, or null when empty.</summary>
    public string? Stop()
    {
        if (_hwi == IntPtr.Zero) return null;
        var headerSize = (uint)Marshal.SizeOf<WAVEHDR>();
        waveInStop(_hwi);
        waveInReset(_hwi);
        byte[] pcm;
        lock (_lock)
        {
            pcm = _pcm?.ToArray() ?? Array.Empty<byte>();
        }
        for (var i = 0; i < BufferCount; i++)
        {
            if (_headers[i] != IntPtr.Zero)
            {
                waveInUnprepareHeader(_hwi, _headers[i], headerSize);
                Marshal.FreeHGlobal(_headers[i]);
                _headers[i] = IntPtr.Zero;
            }
            if (_buffers[i] != IntPtr.Zero)
            {
                Marshal.FreeHGlobal(_buffers[i]);
                _buffers[i] = IntPtr.Zero;
            }
        }
        waveInClose(_hwi);
        _hwi = IntPtr.Zero;
        _pcm?.Dispose();
        _pcm = null;
        if (pcm.Length < 3200) return null; // under 100 ms of audio

        var path = Path.Combine(Path.GetTempPath(), $"kira-mic-{Guid.NewGuid():N}.wav");
        var wav = BuildWav(pcm);
        File.WriteAllBytes(path, wav);
        return path;
    }

    /// <summary>Builds a standard 44-byte RIFF/WAVE header around 16 kHz mono 16-bit PCM.</summary>
    public static byte[] BuildWav(byte[] pcm)
    {
        using var ms = new MemoryStream(44 + pcm.Length);
        using var w = new BinaryWriter(ms);
        w.Write("RIFF"u8); w.Write(36 + pcm.Length); w.Write("WAVE"u8);
        w.Write("fmt "u8); w.Write(16); w.Write((ushort)1); w.Write((ushort)Channels);
        w.Write(SampleRate); w.Write(SampleRate * Channels * BitsPerSample / 8);
        w.Write((ushort)(Channels * BitsPerSample / 8)); w.Write((ushort)BitsPerSample);
        w.Write("data"u8); w.Write(pcm.Length); w.Write(pcm);
        return ms.ToArray();
    }

    public void Dispose()
    {
        try { if (_hwi != IntPtr.Zero) Stop(); } catch { }
    }
}
