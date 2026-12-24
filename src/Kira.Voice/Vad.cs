namespace Kira.Voice;

/// <summary>Energy-based voice activity detection on 16 kHz mono 16-bit PCM.</summary>
public static class Vad
{
    public const double DefaultThreshold = 0.02;

    public static bool IsSpeech(double rms, double threshold = DefaultThreshold) => rms >= threshold;

    /// <summary>Returns 0..1 RMS of a PCM16 buffer slice.</summary>
    public static double Rms(byte[] pcm16, int offset, int count)
    {
        var end = Math.Min(pcm16.Length, offset + count);
        double sum = 0;
        var n = 0;
        for (var i = Math.Max(0, offset); i + 1 < end; i += 2)
        {
            short s = (short)(pcm16[i] | (pcm16[i + 1] << 8));
            sum += (double)s * s;
            n++;
        }
        return n == 0 ? 0 : Math.Sqrt(sum / n) / short.MaxValue;
    }
}

/// <summary>Wake phrase handling for hands-free listening ("hey kira, ..." or "kira, ...").</summary>
public static class WakePhrase
{
    public static (bool HasWake, string Text) Strip(string transcript, string phrase)
    {
        var p = string.IsNullOrWhiteSpace(phrase) ? "kira" : phrase.Trim();
        var text = transcript.Trim();
        var options = System.Text.RegularExpressions.RegexOptions.IgnoreCase | System.Text.RegularExpressions.RegexOptions.CultureInvariant;
        var m = System.Text.RegularExpressions.Regex.Match(text, $@"^(?:hey\s+|ok\s+)?{System.Text.RegularExpressions.Regex.Escape(p)}\b[\s,.:;!-]*", options);
        if (!m.Success) return (false, text);
        var rest = text[m.Length..].Trim();
        return (true, rest.Length == 0 ? text : rest);
    }
}
