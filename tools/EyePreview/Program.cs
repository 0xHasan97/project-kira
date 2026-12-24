using System.IO;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using Kira.Avie;

// Renders the KIRA optical core through the real D3D11 path and saves PNG previews.
var outDir = args.Length > 0 ? args[0] : ".";
Directory.CreateDirectory(outDir);

var thread = new Thread(() =>
{
    using var eye = new EyeRenderer();
    var phases = new (string Name, EyeState State)[]
    {
        ("rest-blue", new EyeState(0f, 0f, false, 1f, 0f, false, Pupil: 0.36f, Work: 0f)),
        ("working-red", new EyeState(0f, 1f, false, 1f, 0f, false, Pupil: 0.28f, Work: 1f)),
        ("deep-wheel", new EyeState(1f, 1f, false, 1f, 0f, false, Pupil: 0.28f, Work: 1f)),
        ("voice", new EyeState(0f, 0f, false, 1f, 0.9f, false, Pupil: 0.40f, Work: 0f)),
        ("voice-red", new EyeState(0f, 1f, false, 1f, 0.9f, false, Pupil: 0.30f, Work: 1f)),
        ("original-red", new EyeState(0.3f, 1f, true, 1f, 0f, false, Work: 1f)),
    };
    foreach (var (name, state) in phases)
    {
        eye.Render(state);
        eye.Render(state);
        eye.Render(state);
        var px = eye.LastPixels();
        int lit = 0, red = 0, maxA = 0;
        for (var i = 0; i < px.Length; i += 4)
        {
            var b = px[i]; var g = px[i + 1]; var r = px[i + 2]; var a = px[i + 3];
            if (a > 32) { lit++; if (r > g + 40 && r > b + 40) red++; if (a > maxA) maxA = a; }
        }
        Console.WriteLine($"{name}: lit={lit} red={red} maxA={maxA}");
        var wb = BitmapSource.Create(EyeRenderer.Size, EyeRenderer.Size, 96, 96,
            PixelFormats.Bgra32, null, px, EyeRenderer.Size * 4);
        var enc = new PngBitmapEncoder();
        enc.Frames.Add(BitmapFrame.Create(wb));
        using var fs = File.Create(Path.Combine(outDir, $"eye-{name}.png"));
        enc.Save(fs);
    }
});
thread.SetApartmentState(ApartmentState.STA);
thread.Start();
thread.Join();
