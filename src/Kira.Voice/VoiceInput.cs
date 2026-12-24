using Kira.Core;

namespace Kira.Voice;

/// <summary>
/// Push-to-talk voice input: start recording (barge-in cancels speech), stop, transcribe
/// locally with the configured command, and return text for the command pipeline.
/// </summary>
public sealed class VoiceInput : IDisposable
{
    private readonly KiraConfig _config;
    private readonly EventBus _bus;
    private readonly VoiceService _tts;
    private MicRecorder? _recorder;

    public bool IsRecording => _recorder is not null;

    public VoiceInput(KiraConfig config, EventBus bus, VoiceService tts)
    {
        _config = config;
        _bus = bus;
        _tts = tts;
    }

    public bool Start()
    {
        if (_recorder is not null) return true;
        _tts.StopSpeaking(); // barge-in: talking over KIRA cancels its speech immediately
        try
        {
            var rec = new MicRecorder();
            rec.Start();
            _recorder = rec;
            _bus.Publish(new StatusChanged(_config.HandsFree
                ? "Listening… say the wake phrase, pause to finish"
                : "Listening… release the talk key to transcribe", true));
            _bus.Publish(new ListenStateChanged(true));
            if (_config.HandsFree) StartHandsFreeMonitor(rec);
            return true;
        }
        catch (Exception ex)
        {
            _bus.Publish(new StatusChanged($"Mic unavailable: {ex.Message}", false));
            _bus.Publish(new ListenStateChanged(false));
            return false;
        }
    }

    /// <summary>Hands-free: waits for speech, then stops after 1.2 s of silence and publishes the transcript.</summary>
    private void StartHandsFreeMonitor(MicRecorder rec)
    {
        _ = Task.Run(async () =>
        {
            var sawSpeech = false;
            var silenceSince = DateTimeOffset.UtcNow;
            var started = DateTimeOffset.UtcNow;
            while (ReferenceEquals(_recorder, rec))
            {
                await Task.Delay(100, CancellationToken.None).ConfigureAwait(false);
                if (!ReferenceEquals(_recorder, rec)) return;
                var rms = rec.CurrentRms();
                if (Vad.IsSpeech(rms))
                {
                    sawSpeech = true;
                    silenceSince = DateTimeOffset.UtcNow;
                }
                else if (sawSpeech && DateTimeOffset.UtcNow - silenceSince > TimeSpan.FromMilliseconds(1200))
                {
                    var text = await StopAsync(requireWake: true).ConfigureAwait(false);
                    if (!string.IsNullOrWhiteSpace(text)) _bus.Publish(new TranscriptReady(text));
                    return;
                }
                if (DateTimeOffset.UtcNow - started > TimeSpan.FromSeconds(30))
                {
                    await StopAsync(requireWake: true).ConfigureAwait(false);
                    return;
                }
            }
        });
    }

    /// <summary>Stops recording and returns the transcript, or null on error. Empty string means silence.</summary>
    public async Task<string?> StopAsync(CancellationToken ct = default, bool requireWake = false)
    {
        var rec = _recorder;
        if (rec is null) return null;
        _recorder = null;
        string? wav;
        try { wav = rec.Stop(); }
        finally { rec.Dispose(); }
        _bus.Publish(new ListenStateChanged(false));

        if (wav is null)
        {
            _bus.Publish(new StatusChanged("No audio captured.", false));
            return null;
        }
        _bus.Publish(new StatusChanged("Transcribing…", true));
        try
        {
            var raw = await LocalStt.TranscribeAsync(_config.LocalSttCommand, wav, ct).ConfigureAwait(false);
            try { File.Delete(wav); } catch { }
            var text = raw.Trim();
            if (requireWake)
            {
                var (hasWake, clean) = WakePhrase.Strip(text, _config.WakePhrase);
                if (!hasWake)
                {
                    _bus.Publish(new StatusChanged("Heard speech without the wake phrase.", false));
                    return "";
                }
                return clean;
            }
            return text;
        }
        catch (Exception ex)
        {
            _bus.Publish(new StatusChanged(ex.Message, false));
            return null;
        }
    }

    public void Dispose()
    {
        try { _recorder?.Dispose(); } catch { }
        _recorder = null;
    }
}
