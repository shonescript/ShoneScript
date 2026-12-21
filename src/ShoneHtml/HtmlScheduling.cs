using ShoneJs.Runtime;

namespace ShoneHtml;

// Script frames and WAAPI share one outstanding host request (or one fallback timer).
// The host signals a frame; only the page task queue may enter the script engine.
internal sealed partial class HtmlScriptHost
{
    private readonly long _schedulingOrigin = System.Diagnostics.Stopwatch.GetTimestamp();
    private readonly SortedDictionary<int, JsFunction> _frameCallbacks = [];
    private Timer? _frameTimer;
    private bool _frameArmed;
    private double? _frameTimestamp;
    private double ClockTime => _page.FrameClock?.Invoke().TotalMilliseconds ??
        System.Diagnostics.Stopwatch.GetElapsedTime(_schedulingOrigin).TotalMilliseconds;
    internal double SchedulingTime => _frameTimestamp ?? ClockTime;
    internal int PendingAnimationFrameCount { get { lock (_timers) return _frameCallbacks.Count; } }
    internal long AnimationFrameCallbackCount { get; private set; }

    private void BindScheduling()
    {
        Global("requestAnimationFrame", 1, (_, args) => ScheduleFrame(args));
        Global("cancelAnimationFrame", 1, (_, args) =>
        {
            lock (_timers) _frameCallbacks.Remove(ToId(Arg(args, 0)));
            return JsValue.Undefined;
        });
        Global("requestIdleCallback", 1, (_, args) => ScheduleIdle(args));
        Global("cancelIdleCallback", 1, (_, args) => { ClearTimer(ToId(Arg(args, 0))); return JsValue.Undefined; });

        var scheduler = NewObject();
        Method(scheduler, "postTask", 1, (_, args) => PostScheduledTask(args));
        Method(scheduler, "yield", 0, (_, _) =>
        {
            var promise = _engine.CreatePromise(out var resolve, out var reject);
            if (!PostTask("scheduler.yield", () => resolve(JsValue.Undefined))) reject(Error("AbortError", "The task was aborted"));
            return promise;
        });
        Accessor(_window, "scheduler", _ => JsValue.From(scheduler));
    }

    private JsValue ScheduleFrame(JsValue[] args)
    {
        if (Arg(args, 0).Data is not JsFunction callback) throw TypeError("requestAnimationFrame callback must be a function");
        int id;
        lock (_timers)
        {
            if (_timersDisposed || _page.Lifetime.IsCancellationRequested) return JsValue.From(0d);
            if (_timers.Count + _frameCallbacks.Count >= _options.MaximumTimers) throw BudgetError("Page scheduling limit exceeded");
            id = ++_nextTimer;
            _frameCallbacks.Add(id, callback);
        }
        try { EnsureFrame(); }
        catch
        {
            lock (_timers) _frameCallbacks.Remove(id);
            throw;
        }
        return JsValue.From((double)id);
    }

    private void EnsureFrame()
    {
        var scheduler = _page.FrameScheduler;
        lock (_timers)
        {
            if (_frameArmed || _timersDisposed || _page.Lifetime.IsCancellationRequested) return;
            _frameArmed = true;
            if (scheduler is null)
            {
                _frameTimer ??= new Timer(_ => SignalFrame());
                _frameTimer.Change(16, Timeout.Infinite);
                return;
            }
        }
        try
        {
            var signalled = 0;
            scheduler(() =>
            {
                if (Interlocked.Exchange(ref signalled, 1) == 0) SignalFrame();
            });
        }
        catch
        {
            lock (_timers) _frameArmed = false;
            throw;
        }
    }

    private void SignalFrame()
    {
        int[] ids;
        lock (_timers)
        {
            if (_timersDisposed) return;
            ids = [.. _frameCallbacks.Keys];
        }
        var now = ClockTime;
        if (!PostTask("requestAnimationFrame", () => DispatchFrame(ids, now)))
        {
            lock (_timers)
            {
                _frameArmed = false;
                foreach (var id in ids) _frameCallbacks.Remove(id);
            }
        }
    }

    private void DispatchFrame(int[] ids, double now)
    {
        _frameTimestamp = now;
        try
        {
            TickWaapi();
            foreach (var id in ids)
            {
                JsFunction? callback;
                lock (_timers) if (!_frameCallbacks.Remove(id, out callback)) continue;
                AnimationFrameCallbackCount++;
                Run("requestAnimationFrame", () => _engine.Invoke(callback, JsValue.From(_window), [JsValue.From(now)]));
                DrainJobs("requestAnimationFrame");
            }
        }
        finally
        {
            _frameTimestamp = null;
            lock (_timers) _frameArmed = false;
            if (PendingAnimationFrameCount != 0 || RunningWaapiAnimationCount != 0) EnsureFrame();
        }
    }

    private JsValue ScheduleIdle(JsValue[] args)
    {
        if (Arg(args, 0).Data is not JsFunction callback) throw TypeError("requestIdleCallback callback must be a function");
        var timeout = 0;
        if (args.Length > 1 && args[1].Data is JsObject options)
        {
            var value = options.Get("timeout").ToNumber();
            if (double.IsFinite(value) && value > 0) timeout = (int)Math.Min(value, int.MaxValue);
        }
        var scheduledAt = SchedulingTime;
        return ScheduleSpecial("requestIdleCallback", callback, 1, (fn, start) =>
        {
            var deadline = NewObject();
            var didTimeout = timeout > 0 && start - scheduledAt >= timeout;
            Accessor(deadline, "didTimeout", _ => JsValue.From(didTimeout));
            Method(deadline, "timeRemaining", 0, (_, _) => JsValue.From(didTimeout ? 0 : Math.Max(0, 50d - (SchedulingTime - start))));
            _engine.Invoke(fn, JsValue.From(_window), [JsValue.From(deadline)]);
        });
    }

    private JsValue ScheduleSpecial(string source, JsFunction callback, int delay, Action<JsFunction, double> invoke)
    {
        lock (_timers)
        {
            if (_timersDisposed || _page.Lifetime.IsCancellationRequested) return JsValue.From(0d);
            if (_timers.Count + _frameCallbacks.Count >= _options.MaximumTimers) throw BudgetError("Page scheduling limit exceeded");
            var id = ++_nextTimer;
            var timer = new Timer(_ =>
            {
                if (!PostTask(source, () =>
                {
                    lock (_timers) if (!_timers.ContainsKey(id)) return;
                    ClearTimer(id);
                    invoke(callback, SchedulingTime);
                })) ClearTimer(id);
            });
            _timers.Add(id, timer);
            timer.Change(Math.Max(1, delay), Timeout.Infinite);
            return JsValue.From((double)id);
        }
    }

    private JsValue PostScheduledTask(JsValue[] args)
    {
        if (Arg(args, 0).Data is not JsFunction callback) throw TypeError("scheduler.postTask callback must be a function");
        var promise = _engine.CreatePromise(out var resolve, out var reject);
        var delay = 0;
        if (args.Length > 1 && args[1].Data is JsObject options)
        {
            var value = options.Get("delay").ToNumber();
            if (double.IsFinite(value) && value > 0) delay = (int)Math.Min(value, int.MaxValue);
        }
        if (delay == 0)
        {
            if (!PostTask("scheduler.postTask", () => { try { resolve(_engine.Invoke(callback, JsValue.From(_window), [])); } catch (JsException e) { reject(e.Value); } }))
                reject(Error("AbortError", "The task was aborted."));
        }
        else
        {
            ScheduleSpecial("scheduler.postTask", callback, delay, (fn, _) =>
            {
                try { resolve(_engine.Invoke(fn, JsValue.From(_window), [])); } catch (JsException e) { reject(e.Value); }
            });
        }
        return promise;
    }

    private static int ToId(JsValue value) => value.Type is JsType.Number && double.IsFinite(value.ToNumber()) ? (int)value.ToNumber() : 0;
}
