using System.Diagnostics;

namespace ShoneHtml;

// Producers may post from I/O or timer threads; only the page owner runs callbacks.
internal sealed class HtmlTaskQueue(SynchronizationContext? context, CancellationToken lifetime, Action<string, Action> run,
    Action<HtmlOwnerTaskTiming>? trace = null) : IDisposable
{
    internal sealed class OverflowException() : InvalidOperationException("Page task queue limit exceeded.");
    private const int Capacity = 1024;
    private const int TurnSize = 64;
    private static readonly TimeSpan TurnBudget = TimeSpan.FromMilliseconds(8);
    private readonly record struct Entry(string Source, Action Work, long Posted = 0, int Depth = 0);
    private readonly Queue<Entry> _ready = new();
    private readonly int _owner = Environment.CurrentManagedThreadId;
    private bool _scheduled;
    private bool _disposed;
    private bool _overflow;
    private bool _pumping;
    private Action? _recovery;

    public bool HasPendingTasks
    {
        get { lock (_ready) return !_disposed && !lifetime.IsCancellationRequested && (_ready.Count > 0 || _overflow || _recovery is not null); }
    }

    public bool Post(string source, Action work)
    {
        bool notify;
        bool accepted;
        lock (_ready)
        {
            if (_disposed || lifetime.IsCancellationRequested) return false;
            accepted = _ready.Count < Capacity;
            if (accepted) _ready.Enqueue(new(source, work, trace is null ? 0 : Stopwatch.GetTimestamp(), _ready.Count + 1));
            else _overflow = true;
            notify = context is not null && !_scheduled && !_pumping;
            if (notify) _scheduled = true;
        }
        if (notify) Schedule();
        return accepted;
    }

    // Single coalescing slot for bookkeeping that must settle after a rejected post.
    // This is not an alternative queue for application callbacks.
    public void PostRecovery(Action work)
    {
        bool notify;
        lock (_ready)
        {
            if (_disposed || lifetime.IsCancellationRequested) return;
            _recovery = work;
            notify = context is not null && !_scheduled && !_pumping;
            if (notify) _scheduled = true;
        }
        if (notify) Schedule();
    }

    private void Schedule() => context!.Post(static state => ((HtmlTaskQueue)state!).Pump(scheduled: true), this);

    public void Pump() => Pump(scheduled: false);

    private void Pump(bool scheduled)
    {
        lock (_ready)
        {
            if (_disposed || lifetime.IsCancellationRequested) return;
            if (Environment.CurrentManagedThreadId != _owner)
                throw new InvalidOperationException("Page tasks must run on the page owner thread.");
            // A manual PumpFrame may run before the posted notification, or a nested
            // dispatcher may consume it. Keep at most one outstanding notification.
            if (scheduled) _scheduled = false;
            if (_pumping) return;
            _pumping = true;
        }
        try
        {
            var turnStart = Stopwatch.GetTimestamp();
            for (var i = 0; i < TurnSize; i++)
            {
                Entry item;
                lock (_ready)
                {
                    if (_disposed || lifetime.IsCancellationRequested) break;
                    if (_overflow)
                    {
                        _overflow = false;
                        item = new("task queue", static () => throw new OverflowException());
                    }
                    else if (_recovery is { } recovery)
                    {
                        _recovery = null;
                        item = new("task queue recovery", recovery);
                    }
                    else if (!_ready.TryDequeue(out item)) break;
                }
                var started = trace is null ? 0 : Stopwatch.GetTimestamp();
                run(item.Source, item.Work);
                trace?.Invoke(new(item.Source, item.Depth, item.Posted == 0 ? TimeSpan.Zero : Stopwatch.GetElapsedTime(item.Posted, started),
                    Stopwatch.GetElapsedTime(started)));
                // Yield between complete JS turns, never in a listener or a microtask checkpoint.
                // Manually pumped documents have no dispatcher to schedule a continuation.
                if (context is not null && Stopwatch.GetElapsedTime(turnStart) >= TurnBudget) break;
            }
        }
        finally
        {
            bool again;
            lock (_ready)
            {
                _pumping = false;
                again = context is not null && !_scheduled && !_disposed && !lifetime.IsCancellationRequested &&
                    (_ready.Count > 0 || _overflow || _recovery is not null);
                if (again) _scheduled = true;
            }
            if (again) Schedule();
        }
    }

    public void Dispose()
    {
        lock (_ready)
        {
            _disposed = true;
            _ready.Clear();
            _recovery = null;
        }
    }
}
