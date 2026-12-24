using System.IO;
using System.Reflection;
using System.Windows.Media.Imaging;
using SharpDX;
using SharpDX.D3DCompiler;
using SharpDX.Direct3D;
using SharpDX.Direct3D11;
using SharpDX.DXGI;
using Device = SharpDX.Direct3D11.Device;
using D3DBuffer = SharpDX.Direct3D11.Buffer;

namespace Kira.Avie;

public readonly record struct EyeState(float Melt, float Red, bool Original,
    float Ignition, float VoiceLevel, bool ReducedMotion,
    float Angle = 0f, float Focus = 0f, float Blur = 0f, float Pupil = 0.135f,
    float LookX = 0f, float LookY = 0f, float Work = 0f);

/// <summary>
/// Renders the ITACHI-port optical core (kira-eye.hlsl, ps_iris) with D3D11 and presents it on a
/// WPF WriteableBitmap. 256 px square so the 180 px on-screen eye stays crisp.
/// </summary>
public sealed class EyeRenderer : IDisposable
{
    public const int Size = 256;
    private readonly Device _device;
    private readonly DeviceContext _ctx;
    private readonly Texture2D _target;
    private readonly Texture2D _staging;
    private readonly RenderTargetView _rtv;
    private readonly VertexShader _vs;
    private readonly PixelShader _ps;
    private readonly InputLayout _layout;
    private readonly D3DBuffer _vb;
    private readonly D3DBuffer _cb;
    private readonly D3DBuffer _dummy;
    private readonly RasterizerState _rs;
    private readonly byte[] _pixels = new byte[Size * Size * 4];
    private readonly object _lock = new();
    private float _phase;

    public WriteableBitmap Frame { get; }

    public EyeRenderer()
    {
        // Hardware first; WARP (software D3D11) keeps the eye visible on machines without a GPU.
        Device? device = null;
        Exception? last = null;
        foreach (var driver in new[] { DriverType.Hardware, DriverType.Warp })
        {
            try { device = new Device(driver, DeviceCreationFlags.BgraSupport, FeatureLevel.Level_11_0); break; }
            catch (Exception ex) { last = ex; }
        }
        _device = device ?? throw new InvalidOperationException("D3D11 device unavailable", last);
        _ctx = _device.ImmediateContext;

        var desc = new Texture2DDescription
        {
            Width = Size, Height = Size, MipLevels = 1, ArraySize = 1,
            Format = Format.B8G8R8A8_UNorm, SampleDescription = new SampleDescription(1, 0),
            Usage = ResourceUsage.Default,
            BindFlags = BindFlags.RenderTarget | BindFlags.ShaderResource,
            CpuAccessFlags = CpuAccessFlags.None, OptionFlags = ResourceOptionFlags.None
        };
        _target = new Texture2D(_device, desc);
        desc.Usage = ResourceUsage.Staging;
        desc.BindFlags = BindFlags.None;
        desc.CpuAccessFlags = CpuAccessFlags.Read;
        _staging = new Texture2D(_device, desc);
        _rtv = new RenderTargetView(_device, _target);

        using var stream = Assembly.GetExecutingAssembly()
            .GetManifestResourceStream("Kira.Avie.assets.kira-eye.hlsl")
            ?? throw new InvalidOperationException("kira-eye.hlsl resource missing");
        using var reader = new StreamReader(stream);
        var hlsl = reader.ReadToEnd();

        using var vsBytecode = ShaderCompiler.Compile(hlsl, "vs", "vs_5_0");
        using var psBytecode = ShaderCompiler.Compile(hlsl, "ps", "ps_5_0");
        _vs = new VertexShader(_device, vsBytecode);
        _ps = new PixelShader(_device, psBytecode);
        _layout = new InputLayout(_device, vsBytecode, new[]
        {
            new InputElement("POSITION", 0, Format.R32G32_Float, 0, 0)
        });

        var verts = new[] { -1f, -1f, 1f, -1f, -1f, 1f, 1f, 1f };
        _vb = D3DBuffer.Create(_device, verts, new BufferDescription
        {
            BindFlags = BindFlags.VertexBuffer, Usage = ResourceUsage.Immutable,
            SizeInBytes = verts.Length * sizeof(float), StructureByteStride = sizeof(float) * 2
        });
        _cb = new D3DBuffer(_device, new BufferDescription
        {
            BindFlags = BindFlags.ConstantBuffer, Usage = ResourceUsage.Dynamic,
            SizeInBytes = 64, CpuAccessFlags = CpuAccessFlags.Write
        });
        _dummy = new D3DBuffer(_device, new BufferDescription
        {
            BindFlags = BindFlags.ConstantBuffer, Usage = ResourceUsage.Default, SizeInBytes = 16
        });
        _rs = new RasterizerState(_device, new RasterizerStateDescription
        {
            FillMode = FillMode.Solid, CullMode = CullMode.None,
            IsDepthClipEnabled = false, IsScissorEnabled = false, IsMultisampleEnabled = false,
            IsAntialiasedLineEnabled = false, DepthBias = 0, DepthBiasClamp = 0, SlopeScaledDepthBias = 0,
            IsFrontCounterClockwise = false
        });

        Frame = new WriteableBitmap(Size, Size, 96, 96, System.Windows.Media.PixelFormats.Bgra32, null);
    }

    public void Render(EyeState state)
    {
        if (!state.ReducedMotion) _phase += 0.03f;
        var data = new float[16]
        {
            state.Melt, state.Red, state.Original ? 1f : 0f, _phase,
            state.Ignition, state.VoiceLevel, state.ReducedMotion ? 1f : 0f, state.Angle,
            state.Pupil, state.Focus, 1f, state.Blur,
            state.LookX, state.LookY, state.Work, 0f
        };
        lock (_lock)
        {
            var mappedCb = _ctx.MapSubresource(_cb, 0, MapMode.WriteDiscard, SharpDX.Direct3D11.MapFlags.None);
            try { System.Runtime.InteropServices.Marshal.Copy(data, 0, mappedCb.DataPointer, data.Length); }
            finally { _ctx.UnmapSubresource(_cb, 0); }
            _ctx.ClearRenderTargetView(_rtv, new SharpDX.Mathematics.Interop.RawColor4(0, 0, 0, 0));
            _ctx.Rasterizer.State = _rs;
            _ctx.VertexShader.Set(_vs);
            _ctx.PixelShader.Set(_ps);
            _ctx.VertexShader.SetConstantBuffer(0, _dummy);
            _ctx.PixelShader.SetConstantBuffer(0, _cb);
            _ctx.InputAssembler.InputLayout = _layout;
            _ctx.InputAssembler.PrimitiveTopology = PrimitiveTopology.TriangleStrip;
            _ctx.InputAssembler.SetVertexBuffers(0, new VertexBufferBinding(_vb, sizeof(float) * 2, 0));
            _ctx.Rasterizer.SetViewport(0, 0, Size, Size);
            _ctx.OutputMerger.SetRenderTargets(_rtv);
            _ctx.Draw(4, 0);
            _ctx.CopyResource(_target, _staging);

            var mapped = _ctx.MapSubresource(_staging, 0, MapMode.Read, SharpDX.Direct3D11.MapFlags.None);
            try
            {
                for (var y = 0; y < Size; y++)
                    MarshalCopy(mapped.DataPointer + y * mapped.RowPitch, _pixels, y * Size * 4, Size * 4);
                Frame.WritePixels(new System.Windows.Int32Rect(0, 0, Size, Size), _pixels, Size * 4, 0);
            }
            finally { _ctx.UnmapSubresource(_staging, 0); }
        }
    }

    /// <summary>Reads the last rendered frame as BGRA bytes (for tests and previews).</summary>
    public byte[] LastPixels() { lock (_lock) return (byte[])_pixels.Clone(); }

    private static void MarshalCopy(IntPtr src, byte[] dst, int dstOffset, int length) =>
        System.Runtime.InteropServices.Marshal.Copy(src, dst, dstOffset, length);

    public void Dispose()
    {
        _rs.Dispose(); _dummy.Dispose(); _cb.Dispose(); _vb.Dispose();
        _layout.Dispose(); _ps.Dispose(); _vs.Dispose(); _rtv.Dispose();
        _staging.Dispose(); _target.Dispose(); _ctx.Dispose(); _device.Dispose();
    }
}

internal static class ShaderCompiler
{
    public static CompilationResult Compile(string hlsl, string entry, string profile) =>
        ShaderBytecode.Compile(hlsl, entry, profile, ShaderFlags.EnableStrictness);
}
