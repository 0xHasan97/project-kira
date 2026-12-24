using Windows.Graphics.Imaging;
using Windows.Media.Ocr;
using Windows.Storage.Streams;

namespace Kira.Screen;

/// <summary>Windows OCR fallback for unlabeled apps (games, custom-drawn windows).</summary>
public static class OcrService
{
    public static bool IsAvailable => OcrEngine.AvailableRecognizerLanguages.Count > 0;

    public static string AvailableLanguages =>
        string.Join(", ", OcrEngine.AvailableRecognizerLanguages.Select(l => l.LanguageTag));

    /// <summary>Reads text from a BGRA frame. Returns an empty string when no OCR language is installed.</summary>
    public static async Task<string> ReadTextAsync(byte[] bgra, int width, int height)
    {
        if (width <= 0 || height <= 0 || bgra.Length < width * height * 4) return "";
        var engine = OcrEngine.TryCreateFromUserProfileLanguages();
        if (engine is null && OcrEngine.AvailableRecognizerLanguages.Count > 0)
            engine = OcrEngine.TryCreateFromLanguage(OcrEngine.AvailableRecognizerLanguages[0]);
        if (engine is null) return "";

        using var bitmap = new SoftwareBitmap(BitmapPixelFormat.Bgra8, width, height, BitmapAlphaMode.Premultiplied);
        var writer = new DataWriter();
        writer.WriteBytes(bgra);
        bitmap.CopyFromBuffer(writer.DetachBuffer());
        var result = await engine.RecognizeAsync(bitmap).AsTask().ConfigureAwait(false);
        return string.Join("\n", result.Lines.Select(l => l.Text));
    }
}
