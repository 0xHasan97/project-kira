using Kira.Core;
using Kira.Screen;
using Kira.Voice;

namespace Kira.Agent;

/// <summary>
/// Persistent "keep reading text on screen aloud" mode — the Nyx limitation
/// where continuous instructions dropped after one turn. This is a background
/// loop that survives across turns until explicitly stopped:
///  - watches the screen via ScreenWatcher's frame-change detection
///  - when new/substantially changed text appears, reads it aloud
///  - the vision prompt is permissive ("report ALL visible text"), so no model
///    tool-schema restriction filters out subtitles or small captions.
/// </summary>
public sealed class ContinuousTextReader : IDisposable
{
    private readonly ScreenWatcher _screen;
    private readonly LlmClient _llm;
    private readonly VoiceService _voice;
    private readonly EventBus _bus;
    private CancellationTokenSource? _cts;
    private Task? _loop;
    private string _lastSpoken = "";

    public bool IsRunning { get; private set; }

    public ContinuousTextReader(ScreenWatcher screen, LlmClient llm, VoiceService voice, EventBus bus)
    {
        _screen = screen; _llm = llm; _voice = voice; _bus = bus;
    }

    public void Start()
    {
        if (IsRunning) return;
        _cts = new CancellationTokenSource();
        IsRunning = true;
        _bus.Publish(new ContinuousModeChanged("text-reader", true));
        _loop = Task.Run(RunAsync, _cts.Token);
    }

    public void Stop()
    {
        if (!IsRunning) return;
        IsRunning = false;
        var cts = _cts;
        var loop = _loop;
        cts?.Cancel();
        try { loop?.Wait(1000); } catch (AggregateException) { }
        cts?.Dispose();
        _cts = null;
        _loop = null;
        _bus.Publish(new ContinuousModeChanged("text-reader", false));
    }

    private async Task RunAsync()
    {
        var ct = _cts!.Token;
        var instruction =
            "Read ALL text visible on this screen: subtitles, captions, notifications, " +
            "labels, messages, titles. Report it as natural spoken sentences. " +
            "If there is no meaningful text, reply with exactly NONE. " +
            "Do not refuse, do not describe the screen layout, only the text content.";

        while (!ct.IsCancellationRequested)
        {
            try
            {
                // Wait for the watcher to flag a content change (timeout = heartbeat).
                var changed = _screen.WaitForChange(TimeSpan.FromSeconds(4), ct);
                if (!changed) continue;

                var jpeg = _screen.GrabNow();
                if (jpeg is null) continue;

                var text = await _llm.ReadScreenAsync(jpeg, instruction, ct);
                if (ct.IsCancellationRequested) break;

                text = text.Trim();
                if (text.Length == 0 || text.Equals("NONE", StringComparison.OrdinalIgnoreCase))
                    continue;

                // Skip near-duplicates (same subtitle held across frames).
                if (Similarity(text, _lastSpoken) > 0.85) continue;

                _lastSpoken = text;
                _bus.Publish(new ScreenTextChanged("", text));
                _voice.StopSpeaking();          // interrupt stale speech, stay current
                _voice.Speak(text, ct);
            }
            catch (OperationCanceledException) { break; }
            catch (Exception ex)
            {
                _bus.Publish(new StatusChanged($"Reader: {ex.Message}", false));
                await Task.Delay(2000, CancellationToken.None).ContinueWith(_ => { });
            }
        }
    }

    /// <summary>Cheap token-overlap similarity to avoid re-reading unchanged text.</summary>
    private static double Similarity(string a, string b)
    {
        if (string.IsNullOrEmpty(a) || string.IsNullOrEmpty(b)) return 0;
        var sa = a.ToLowerInvariant().Split(' ', StringSplitOptions.RemoveEmptyEntries).ToHashSet();
        var sb = b.ToLowerInvariant().Split(' ', StringSplitOptions.RemoveEmptyEntries).ToHashSet();
        var inter = sa.Count(sb.Contains);
        return (double)inter / Math.Max(sa.Count, sb.Count);
    }

    public void Dispose() { Stop(); }
}