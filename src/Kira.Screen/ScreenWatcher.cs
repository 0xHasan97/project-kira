using System.Drawing;
using System.Drawing.Imaging;
using System.IO;
using Kira.Core;

namespace Kira.Screen;

/// <summary>
/// Continuous capture loop. This is where Nyx's slowness is fixed:
///  - adaptive interval (fast while acting, slow when idle)
///  - cheap downscale + JPEG before anything is sent to a model
///  - dirty-frame detection so unchanged screens cost nothing
/// </summary>
public sealed class ScreenWatcher : IDisposable
{
    private readonly DxDuplicationCapture _capture = new();
    private readonly EventBus _bus;
    private readonly KiraConfig _config;
    private readonly CancellationTokenSource _cts = new();
    private Task? _loop;

    private readonly ManualResetEventSlim _changeSignal = new(false);
    private ulong _lastHash;

    public bool IsActive { get; set; }          // acting mode -> fast cadence
    public byte[]? LastJpeg { get; private set; }
    public byte[]? LastFrameBgra { get; private set; }
    public int LastRawWidth { get; private set; }
    public int LastRawHeight { get; private set; }
    public int LastWidth { get; private set; }
    public int LastHeight { get; private set; }

    /// <summary>OCR fallback on the latest raw frame.</summary>
    public Task<string> OcrTextAsync()
    {
        var bgra = LastFrameBgra;
        var w = LastRawWidth;
        var h = LastRawHeight;
        return bgra is null || w <= 0 || h <= 0
            ? Task.FromResult("")
            : OcrService.ReadTextAsync(bgra, w, h);
    }

    public ScreenWatcher(EventBus bus, KiraConfig config)
    {
        _bus = bus;
        _config = config;
    }

    public void Start() => _loop = Task.Run(RunAsync);

    private async Task RunAsync()
    {
        while (!_cts.IsCancellationRequested)
        {
            var interval = IsActive ? _config.CaptureIntervalActiveMs : _config.CaptureIntervalMs;
            try
            {
                if (_capture.TryGrabFrame(out var bgra))
                    EncodeFrame(bgra, _capture.Width, _capture.Height);
            }
            catch { /* transient DXGI errors; next iteration retries */ }
            await Task.Delay(interval, _cts.Token).ConfigureAwait(false);
        }
    }

    private void EncodeFrame(byte[] bgra, int width, int height)
    {
        LastFrameBgra = bgra;
        LastRawWidth = width;
        LastRawHeight = height;
        // Cheap FNV-1a over strided pixels: detect screen changes without a full diff.
        ulong hash = 14695981039346656037UL;
        for (var i = 0; i < bgra.Length; i += 4096)
        {
            hash ^= bgra[i];
            hash *= 1099511628211UL;
        }
        if (hash != _lastHash) { _lastHash = hash; _changeSignal.Set(); }

        // Downscale to VisionMaxWidth so upload + inference stay fast.
        var scale = Math.Min(1.0, (double)_config.VisionMaxWidth / width);
        var w = (int)(width * scale);
        var h = (int)(height * scale);

        using var full = new Bitmap(width, height, PixelFormat.Format32bppRgb);
        var data = full.LockBits(new Rectangle(0, 0, width, height), ImageLockMode.WriteOnly, PixelFormat.Format32bppRgb);
        System.Runtime.InteropServices.Marshal.Copy(bgra, 0, data.Scan0, bgra.Length);
        full.UnlockBits(data);

        using var scaled = new Bitmap(full, w, h);
        using var ms = new MemoryStream();
        var enc = ImageCodecInfo.GetImageEncoders().First(e => e.MimeType == "image/jpeg");
        var ep = new EncoderParameters(1) { Param = { [0] = new EncoderParameter(Encoder.Quality, (long)_config.JpegQuality) } };
        scaled.Save(ms, enc, ep);

        LastJpeg = ms.ToArray();
        LastWidth = w;
        LastHeight = h;
    }

    /// <summary>Blocks until the screen content changes (or timeout/cancel).</summary>
    public bool WaitForChange(TimeSpan timeout, CancellationToken ct)
    {
        try
        {
            var changed = _changeSignal.Wait(timeout, ct);
            if (changed) _changeSignal.Reset();
            return changed;
        }
        catch (OperationCanceledException) { return false; }
    }

    /// <summary>One-shot capture for on-demand requests ("what's on screen?").</summary>
    public byte[]? GrabNow()
    {
        if (_capture.TryGrabFrame(out var bgra, timeoutMs: 500))
            EncodeFrame(bgra, _capture.Width, _capture.Height);
        return LastJpeg;
    }

    public void Dispose()
    {
        _cts.Cancel();
        try { _loop?.Wait(1000); } catch { }
        _capture.Dispose();
        _changeSignal.Dispose();
    }
}