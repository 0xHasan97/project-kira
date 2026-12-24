using System.Speech.Synthesis;
using Kira.Core;

namespace Kira.Voice;

/// <summary>
/// TTS with a fully user-editable profile (voice, rate, volume, pitch).
/// Pitch is applied through SSML prosody since System.Speech exposes no
/// pitch setter — this removes ITACHI's "cannot alter my core voice profile" limit.
/// Lazy-initializes the synthesizer so the app starts even when no voices are installed.
/// </summary>
public sealed class VoiceService : IDisposable
{
    private SpeechSynthesizer? _synth;
    private readonly KiraConfig _config;
    private readonly EventBus _bus;
    private bool _voiceAvailable = true;

    public VoiceService(KiraConfig config, EventBus bus)
    {
        _config = config;
        _bus = bus;
        // Defer synth creation: ApplyProfile is called lazily on first Speak/AvailableVoices.
    }

    private bool EnsureSynth()
    {
        if (_synth != null) return _voiceAvailable;
        try
        {
            _synth = new SpeechSynthesizer();
            ApplyProfile(_config.Voice);
            _voiceAvailable = true;
        }
        catch (PlatformNotSupportedException)
        {
            _voiceAvailable = false;
            _synth = null;
            _bus.Publish(new StatusChanged("No TTS voices installed — voice disabled.", false));
        }
        catch (Exception ex)
        {
            _voiceAvailable = false;
            _synth = null;
            _bus.Publish(new StatusChanged($"Voice init failed: {ex.Message}", false));
        }
        return _voiceAvailable;
    }

    public IReadOnlyList<string> AvailableVoices()
    {
        if (!EnsureSynth()) return [];
        try { return _synth!.GetInstalledVoices().Where(v => v.Enabled).Select(v => v.VoiceInfo.Name).ToList(); }
        catch { return []; }
    }

    public void ApplyProfile(VoiceProfile p)
    {
        if (!EnsureSynth()) return;
        try
        {
            _synth!.Volume = Math.Clamp(p.Volume, 0, 100);
            _synth.Rate = Math.Clamp(p.Rate, -10, 10);
            if (!string.IsNullOrEmpty(p.VoiceName))
            {
                try { _synth.SelectVoice(p.VoiceName); }
                catch { /* keep current voice */ }
            }
        }
        catch { /* synth may be broken; next Speak will report it */ }
    }

    public void Speak(string text, CancellationToken ct = default)
    {
        if (string.IsNullOrWhiteSpace(text)) return;
        if (!_voiceAvailable && _synth == null && !EnsureSynth())
        {
            // No voices available — still publish the reply so the UI shows it.
            _bus.Publish(new AssistantReply(text, Spoken: false));
            return;
        }

        Task.Run(() =>
        {
            _bus.Publish(new SpeakingStateChanged(true));
            try
            {
                var pitch = Math.Clamp(_config.Voice.Pitch, -10, 10);
                if (pitch != 0)
                {
                    var semitones = pitch >= 0 ? $"+{pitch}st" : $"{pitch}st";
                    var ssml = $"<speak version='1.0' xmlns='http://www.w3.org/2001/10/synthesis'>" +
                               $"<prosody pitch='{semitones}'>{System.Net.WebUtility.HtmlEncode(text)}</prosody></speak>";
                    _synth!.SpeakSsml(ssml);
                }
                else
                {
                    _synth!.Speak(text);
                }
                _bus.Publish(new AssistantReply(text, Spoken: true));
            }
            catch (Exception)
            {
                // Speech output can fail on machines without an audio device; keep the reply visible.
                _bus.Publish(new AssistantReply(text, Spoken: false));
            }
            finally
            {
                _bus.Publish(new SpeakingStateChanged(false));
            }
        }, ct);
    }

    public void StopSpeaking()
    {
        try { _synth?.SpeakAsyncCancelAll(); } catch { }
        _bus.Publish(new SpeakingStateChanged(false));
    }

    public void Dispose()
    {
        try { _synth?.Dispose(); } catch { }
    }
}