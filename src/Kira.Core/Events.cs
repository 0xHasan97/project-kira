namespace Kira.Core;

/// <summary>Lightweight pub/sub bus so services stay decoupled from the UI.</summary>
public sealed class EventBus
{
    private readonly Dictionary<Type, Delegate> _handlers = new();
    private readonly object _lock = new();

    public void Subscribe<T>(Action<T> handler)
    {
        lock (_lock)
        {
            _handlers.TryGetValue(typeof(T), out var existing);
            _handlers[typeof(T)] = Delegate.Combine(existing, handler);
        }
    }

    public void Publish<T>(T evt)
    {
        Delegate? handler;
        lock (_lock) _handlers.TryGetValue(typeof(T), out handler);
        if (handler is not Action<T> typed) return;
        foreach (Action<T> subscriber in typed.GetInvocationList())
        {
            try { subscriber(evt); }
            catch (Exception ex)
            {
                System.Diagnostics.Trace.WriteLine($"Kira EventBus subscriber failed for {typeof(T).Name}: {ex}");
            }
        }
    }
}

// Domain events
public readonly record struct StatusChanged(string Text, bool IsBusy);
public readonly record struct TranscriptEvent(string Text, bool IsFinal);
public readonly record struct AssistantReply(string Text, bool Spoken);
public readonly record struct ScreenTextChanged(string OldText, string NewText);
public readonly record struct ActionStarted(string Description);
public readonly record struct ActionCompleted(string Description, bool Success);
public readonly record struct ContinuousModeChanged(string Mode, bool Enabled);
public readonly record struct ListenStateChanged(bool Listening);
public readonly record struct SpeakingStateChanged(bool Speaking);
public readonly record struct VoiceLevelChanged(double Rms);
public readonly record struct PointerTarget(int X, int Y);
public readonly record struct TranscriptReady(string Text);