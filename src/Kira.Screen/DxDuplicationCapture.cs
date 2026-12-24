using SharpDX;
using SharpDX.Direct3D;
using SharpDX.Direct3D11;
using SharpDX.DXGI;
using Device = SharpDX.Direct3D11.Device;
using MapFlags = SharpDX.Direct3D11.MapFlags;
using ResultCode = SharpDX.DXGI.ResultCode;

namespace Kira.Screen;

/// <summary>
/// DXGI Desktop Duplication capture. Unlike GDI BitBlt, this grabs the final
/// composited desktop, so fullscreen apps and games (exclusive or borderless)
/// are captured too — the ITACHI limitation this project exists to remove.
/// </summary>
public sealed class DxDuplicationCapture : IDisposable
{
    private readonly Device _device;
    private OutputDuplication? _duplication;
    private Texture2D? _staging;
    private int _width, _height;
    private bool _needsRecreate = true;

    public int Width => _width;
    public int Height => _height;

    public DxDuplicationCapture()
    {
        _device = new Device(DriverType.Hardware, DeviceCreationFlags.None);
    }

    /// <summary>Grab one frame as BGRA bytes. Returns false when nothing changed.</summary>
    public bool TryGrabFrame(out byte[] bgra, int timeoutMs = 50)
    {
        bgra = [];
        if (_needsRecreate && !TryCreateDuplication()) return false;

        try
        {
            var result = _duplication!.TryAcquireNextFrame(timeoutMs, out var info, out var desktopResource);
            if (result.Failure || desktopResource == null)
                return false;

            using var frame = desktopResource.QueryInterface<Texture2D>();
            desktopResource.Dispose();

            EnsureStaging(frame.Description.Width, frame.Description.Height);
            _device.ImmediateContext.CopyResource(frame, _staging!);

            var map = _device.ImmediateContext.MapSubresource(_staging!, 0, MapMode.Read, MapFlags.None);
            var rowPitch = map.RowPitch;
            var stride = _width * 4;
            bgra = new byte[stride * _height];
            unsafe
            {
                var src = (byte*)map.DataPointer;
                for (var y = 0; y < _height; y++)
                    System.Runtime.InteropServices.Marshal.Copy((IntPtr)(src + y * rowPitch), bgra, y * stride, stride);
            }
            _device.ImmediateContext.UnmapSubresource(_staging!, 0);

            _duplication.ReleaseFrame();
            return info.LastPresentTime > 0;
        }
        catch (SharpDXException ex) when (ex.ResultCode == ResultCode.WaitTimeout)
        {
            return false; // nothing new since last frame
        }
        catch (SharpDXException)
        {
            _needsRecreate = true; // session changed, desktop switched, etc.
            return false;
        }
    }

    private bool TryCreateDuplication()
    {
        _duplication?.Dispose();
        _duplication = null;
        try
        {
            using var factory = new Factory1();
            using var adapter = factory.GetAdapter1(0);
            var output = adapter.Outputs.First();
            var output1 = output.QueryInterface<Output1>();
            _duplication = output1.DuplicateOutput(_device);
            var desc = _duplication.Description;
            _width = desc.ModeDescription.Width;
            _height = desc.ModeDescription.Height;
            _needsRecreate = false;
            output1.Dispose();
            output.Dispose();
            return true;
        }
        catch
        {
            return false;
        }
    }

    private void EnsureStaging(int width, int height)
    {
        if (_staging != null && _width == width && _height == height) return;
        _width = width; _height = height;
        _staging?.Dispose();
        _staging = new Texture2D(_device, new Texture2DDescription
        {
            CpuAccessFlags = CpuAccessFlags.Read,
            BindFlags = BindFlags.None,
            Format = Format.B8G8R8A8_UNorm,
            Width = width,
            Height = height,
            OptionFlags = ResourceOptionFlags.None,
            MipLevels = 1,
            ArraySize = 1,
            SampleDescription = { Count = 1, Quality = 0 },
            Usage = ResourceUsage.Staging,
        });
    }

    public void Dispose()
    {
        _staging?.Dispose();
        _duplication?.Dispose();
        _device.Dispose();
    }
}