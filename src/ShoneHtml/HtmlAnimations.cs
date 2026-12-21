using System.Globalization;
using System.Text;
using AngleSharp.Dom;
using ShoneJs.Runtime;

namespace ShoneHtml;

// Minimal Web Animations surface for trusted pages. It covers the subset used in
// practice by animation libraries (Element.animate, Animation, KeyframeEffect):
// keyframe interpolation, play/pause/finish/cancel, finish/cancel events and
// finished promises. Animated values are composed over the authored inline style.
internal sealed partial class HtmlScriptHost
{
    private readonly Dictionary<IElement, WaapiElementState> _waapiElements = new(ReferenceEqualityComparer.Instance);
    private readonly List<WaapiAnimation> _waapiAnimations = [];
    internal int RunningWaapiAnimationCount => _waapiAnimations.Count(static a => a.State == "running");
    private bool _waapiStyleWriting;
    private JsObject _animationPrototype = null!;
    private JsObject _cssAnimationPrototype = null!;
    private readonly System.Runtime.CompilerServices.ConditionalWeakTable<HtmlAnimationTimeline.Slot, WaapiAnimation> _cssAnimations = new();
    private JsObject _keyframeEffectPrototype = null!;
    private JsObject _documentTimelineObject = null!;
    private JsObject _documentTimelinePrototype = null!;

    private sealed class WaapiElementState(IElement element)
    {
        public IElement Element { get; } = element;
        public string BaseStyle { get; set; } = element.GetAttribute("style") ?? "";
        public List<WaapiAnimation> Animations { get; } = [];
    }

    private sealed class WaapiTrack(string name)
    {
        public string Name { get; } = name;
        public List<WaapiFrame> Frames { get; } = [];
    }

    private sealed record WaapiFrame(double Offset, string Value, string? Easing);

    private sealed class WaapiTiming
    {
        public double Duration;
        public double Delay;
        public double EndDelay;
        public double Iterations = 1;
        public double IterationStart;
        public string Direction = "normal";
        public string Easing = "linear";
        public string Fill = "none";
        public string Composite = "replace";
        public string? PseudoElement;

        public double ActiveDuration => Duration <= 0 || Iterations <= 0 ? 0 :
            double.IsPositiveInfinity(Iterations) ? double.PositiveInfinity : Duration * Iterations;

        public double EndTime => Delay + ActiveDuration + EndDelay;
    }

    private sealed class WaapiEffectData
    {
        public IElement? Target;
        public WaapiTiming Timing = new();
        public List<WaapiTrack> Tracks = [];
    }

    private sealed class WaapiEffect : JsObject
    {
        public required WaapiEffectData Data;
        public HtmlAnimationTimeline.Slot? CssSlot;
    }

    private sealed class WaapiAnimation(HtmlScriptHost host) : StandaloneEventTarget
    {
        private readonly HtmlScriptHost _host = host;
        private string _state = "idle";
        private double _pausedTime;
        private double _startTimelineTime;
        private double _finishedTime;
        private double _playbackRate = 1;
        private bool _finishEventFired;
        private bool _cancelEventFired;
        private bool _cancelEventQueued;
        private JsValue _finishedPromise = JsValue.Undefined;
        private Action<JsValue>? _resolveFinished;
        private Action<JsValue>? _rejectFinished;
        private bool _finishedPromiseSettled;
        private bool _finishedPromiseRejected;
        private bool _inHost;

        public WaapiEffect? Effect;
        public WaapiEffectData Data = new();
        public Dictionary<string, string> Declarations = new(StringComparer.Ordinal);
        public string Id = "";

        internal HtmlScriptHost Host => _host;
        internal string State { get => _state; set => _state = value; }
        internal double PlaybackRateValue { get => _playbackRate; set => _playbackRate = value; }
        internal bool InHost { get => _inHost; set => _inHost = value; }

        internal void SetRunningTime(double time)
        {
            _pausedTime = time;
            if (_playbackRate != 0) _startTimelineTime = _host.SchedulingTime - time / _playbackRate;
        }

        internal void SetStartTime(double start)
        {
            if (_state == "running") _startTimelineTime = start;
        }
        internal bool FinishEventFired => _finishEventFired;
        internal bool CancelEventFired => _cancelEventFired;

        internal double CurrentTimeValue
        {
            get
            {
                if (_state == "running") return _playbackRate == 0 ? _pausedTime : (_host.SchedulingTime - _startTimelineTime) * _playbackRate;
                if (_state == "paused") return _pausedTime;
                if (_state == "finished") return _finishedTime;
                return 0;
            }
            set
            {
                if (!double.IsFinite(value)) throw TypeError("Animation currentTime must be finite");
                if (_state == "running")
                {
                    if (_playbackRate == 0) _pausedTime = value;
                    else _startTimelineTime = _host.SchedulingTime - value / _playbackRate;
                }
                else if (_state == "paused")
                {
                    _pausedTime = value;
                }
                else if (_state == "finished")
                {
                    _state = "paused";
                    _pausedTime = value;
                }
                else
                {
                    _pausedTime = value;
                    return;
                }
                _host.RefreshWaapi(this, value);
            }
        }

        internal JsValue EnsureFinishedPromise()
        {
            if (_finishedPromise.Type != JsType.Undefined) return _finishedPromise;
            _finishedPromise = _host._engine.CreatePromise(out _resolveFinished, out _rejectFinished);
            if (_finishedPromiseSettled)
            {
                if (_finishedPromiseRejected) _rejectFinished?.Invoke(Error("AbortError", "The animation was cancelled"));
                else _resolveFinished?.Invoke(JsValue.From(this));
            }
            return _finishedPromise;
        }

        internal void ResolveFinished()
        {
            if (_finishedPromiseSettled) return;
            _finishedPromiseSettled = true;
            _resolveFinished?.Invoke(JsValue.From(this));
        }

        internal void RejectFinished()
        {
            if (_finishedPromiseSettled) return;
            _finishedPromiseSettled = true;
            _finishedPromiseRejected = true;
            _rejectFinished?.Invoke(Error("AbortError", "The animation was cancelled"));
        }

        internal void ApplyDeclarations(Dictionary<string, string> next, ICollection<IElement>? dirty)
        {
            if (SameDeclarations(Declarations, next)) return;
            Declarations = new Dictionary<string, string>(next, StringComparer.Ordinal);
            if (Data.Target is not { } target) return;
            if (dirty is not null) dirty.Add(target);
            else _host.RecomposeWaapiElement(target);
        }

        private static bool SameDeclarations(Dictionary<string, string> a, Dictionary<string, string> b)
        {
            if (a.Count != b.Count) return false;
            foreach (var pair in a)
                if (!b.TryGetValue(pair.Key, out var value) || value != pair.Value) return false;
            return true;
        }

        internal void StartRunning(double initialTime = 0)
        {
            _state = "running";
            _pausedTime = initialTime;
            _finishedTime = 0;
            _startTimelineTime = _host.SchedulingTime - (_playbackRate == 0 ? 0 : initialTime / _playbackRate);
            _finishEventFired = false;
            _cancelEventFired = false;
            _host.AttachWaapi(this);
            _host.RefreshWaapi(this, initialTime);
        }

        internal void Pause()
        {
            if (_state == "running")
            {
                _pausedTime = CurrentTimeValue;
                _state = "paused";
                _host.RefreshWaapi(this, _pausedTime);
            }
            else if (_state == "idle")
            {
                _state = "paused";
                _pausedTime = 0;
            }
        }

        internal void Play()
        {
            if (_state == "running") return;
            var start = _state == "finished" ? (_playbackRate < 0 ? FinishBoundary : 0) :
                _state == "idle" && _playbackRate < 0 ? FinishBoundary : _pausedTime;
            if (_state == "finished")
            {
                _finishEventFired = false;
                _cancelEventFired = false;
                _cancelEventQueued = false;
                _finishedPromise = JsValue.Undefined;
                _finishedPromiseSettled = false;
                _finishedPromiseRejected = false;
            }
            _state = "running";
            _startTimelineTime = _host.SchedulingTime - (_playbackRate == 0 ? 0 : start / _playbackRate);
            _pausedTime = start;
            _host.AttachWaapi(this);
            _host.RefreshWaapi(this, start);
        }

        internal void FinishNow() => FinishAtBoundary();

        internal void FinishAtBoundary()
        {
            var timing = Data.Timing;
            _finishedTime = FinishBoundary;
            _state = "finished";
            var sampleTime = _playbackRate < 0 ? 0 : double.IsPositiveInfinity(timing.ActiveDuration) ? timing.Delay : timing.Delay + timing.ActiveDuration;
            _host.AttachWaapi(this);
            ApplyDeclarations(Sample(sampleTime, out _), null);
            ResolveFinished();
            _host.QueueWaapiFinish(this);
        }

        internal double FinishBoundary => _playbackRate < 0 ? 0 : Data.Timing.EndTime;
        internal bool IsAtFinishBoundary(double localTime) => _playbackRate < 0 ? localTime <= 0 :
            _playbackRate > 0 && double.IsFinite(Data.Timing.EndTime) && localTime >= Data.Timing.EndTime;

        internal void Cancel()
        {
            var wasActive = _state is "running" or "paused" or "finished";
            _state = "idle";
            _pausedTime = 0;
            _finishedTime = 0;
            Declarations.Clear();
            _host.DetachWaapi(this);
            if (Data.Target is { } target) _host.RecomposeWaapiElement(target);
            RejectFinished();
            if (wasActive && !_cancelEventFired && !_cancelEventQueued)
            {
                _cancelEventQueued = true;
                _host.QueueWaapiCancel(this);
            }
        }

        internal bool TickAt(double now, ICollection<IElement> dirty)
        {
            var localTime = CurrentTimeValue;
            var declarations = Sample(localTime, out _);
            ApplyDeclarations(declarations, dirty);
            if (!IsAtFinishBoundary(localTime)) return false;
            _finishedTime = FinishBoundary;
            _state = "finished";
            return true;
        }

        internal void SampleAt(double localTime_s, ICollection<IElement>? dirty)
        {
            ApplyDeclarations(Sample(localTime_s, out _), dirty);
        }

        // Keep the original name used for clarity at call sites.
        internal void Refresh(double localTime, ICollection<IElement>? dirty) => SampleAt(localTime, dirty);

        internal Dictionary<string, string> Sample(double localTime, out bool finished)
        {
            var timing = Data.Timing;
            finished = false;
            var result = new Dictionary<string, string>(StringComparer.Ordinal);
            if (Data.Tracks.Count == 0) return result;
            var activeDuration = timing.ActiveDuration;
            var endTime = timing.EndTime;
            var fillBackwards = timing.Fill is "backwards" or "both";
            var fillForwards = timing.Fill is "forwards" or "both";
            if (double.IsFinite(activeDuration) && (_playbackRate < 0 && localTime <= 0 || _playbackRate >= 0 && localTime >= endTime))
            {
                finished = true;
                if (_playbackRate < 0)
                {
                    if (fillBackwards) SampleAtProgress(BeforeProgress(timing), result);
                }
                else if (fillForwards) SampleAtProgress(AfterProgress(timing), result);
                return result;
            }
            if (localTime < timing.Delay)
            {
                if (fillBackwards) SampleAtProgress(BeforeProgress(timing), result);
                return result;
            }
            if (activeDuration <= 0)
            {
                if (fillForwards) SampleAtProgress(AfterProgress(timing), result);
                return result;
            }
            var elapsed = localTime - timing.Delay;
            if (elapsed >= activeDuration)
            {
                if (fillForwards) SampleAtProgress(AfterProgress(timing), result);
                return result;
            }
            var raw = elapsed / timing.Duration + timing.IterationStart;
            var iteration = Math.Floor(raw);
            var simple = raw - iteration;
            SampleAtProgress(ApplyDirection(simple, iteration, timing.Direction), result);
            return result;
        }

        private static double BeforeProgress(WaapiTiming timing) => ApplyDirection(0, (long)Math.Floor(timing.IterationStart), timing.Direction);

        private static double AfterProgress(WaapiTiming timing)
        {
            if (double.IsPositiveInfinity(timing.Iterations)) return 1;
            var lastIteration = Math.Max(0, (long)Math.Ceiling(timing.IterationStart + timing.Iterations) - 1);
            return ApplyDirection(1, lastIteration, timing.Direction);
        }

        private static double ApplyDirection(double simple, double iteration, string direction)
        {
            var reversed = direction switch
            {
                "reverse" => true,
                "alternate" => ((long)iteration & 1) == 1,
                "alternate-reverse" => ((long)iteration & 1) == 0,
                _ => false
            };
            return reversed ? 1 - simple : simple;
        }

        private void SampleAtProgress(double progress, Dictionary<string, string> result)
        {
            progress = Math.Clamp(progress, 0, 1);
            foreach (var track in Data.Tracks)
            {
                if (track.Frames.Count == 0) continue;
                if (track.Frames.Count == 1)
                {
                    result[track.Name] = track.Frames[0].Value;
                    continue;
                }
                var frames = track.Frames;
                if (progress <= frames[0].Offset)
                {
                    result[track.Name] = frames[0].Value;
                    continue;
                }
                if (progress >= frames[^1].Offset)
                {
                    result[track.Name] = frames[^1].Value;
                    continue;
                }
                var index = 0;
                while (index < frames.Count - 2 && progress > frames[index + 1].Offset) index++;
                var from = frames[index];
                var to = frames[index + 1];
                var span = to.Offset - from.Offset;
                var local = span <= 0 ? 1 : (progress - from.Offset) / span;
                var eased = EaseValue(from.Easing ?? Data.Timing.Easing, Math.Clamp(local, 0, 1));
                result[track.Name] = InterpolateValue(from.Value, to.Value, eased, track.Name);
            }
        }

        internal void FireEvent(string type, string handlerName)
        {
            var evt = _host.NewEvent(type, false, false);
            _host.Run("Animation." + type, () => _host.DispatchHostEvent(this, evt));
        }

        internal void MarkFinishFired() => _finishEventFired = true;
        internal void MarkCancelFired() => (_cancelEventFired, _cancelEventQueued) = (true, false);
        internal void MarkCancelEventDispatched() => _cancelEventQueued = false;
    }

    private void BindAnimations()
    {
        _documentTimelinePrototype = new JsObject { Prototype = _engine.Prototype("Object") };
        _documentTimelineObject = new JsObject { Prototype = _documentTimelinePrototype };
        _animationPrototype = new JsObject { Prototype = _eventTargetPrototype };
        _keyframeEffectPrototype = new JsObject { Prototype = _engine.Prototype("Object") };

        Accessor(_documentTimelinePrototype, "currentTime", _ => JsValue.From(SchedulingTime));
        Accessor(_documentTimelinePrototype, "phase", _ => JsValue.From("running"));
        Constructor("DocumentTimeline", 0, _ => JsValue.From(new JsObject { Prototype = _documentTimelinePrototype }), _documentTimelinePrototype);
        _documentPrototype.DefineOwnProperty("timeline", PropertyDescriptor.Data(JsValue.From(_documentTimelineObject), writable: false, configurable: true));

        Accessor(_keyframeEffectPrototype, "target", e => Effect(e).Data.Target is { } target ? Wrap(target) : JsValue.Null);
        Accessor(_keyframeEffectPrototype, "pseudoElement", e => Effect(e).Data.Timing.PseudoElement is { } pseudo ? JsValue.From(pseudo) : JsValue.Null);
        Accessor(_keyframeEffectPrototype, "timing", e => JsValue.From(TimingObject(Effect(e).Data.Timing)));
        Method(_keyframeEffectPrototype, "getTiming", 0, (e, _) => JsValue.From(TimingObject(Effect(e).Data.Timing)));
        Method(_keyframeEffectPrototype, "getComputedTiming", 0, (e, _) =>
        {
            var effect = Effect(e);
            var timing = effect.Data.Timing;
            var animation = _waapiAnimations.FirstOrDefault(item => ReferenceEquals(item.Effect, effect));
            var localTime = effect.CssSlot is { } slot ? CssCurrentTime(slot) : animation?.CurrentTimeValue;
            var result = TimingObject(timing);
            result.DefineOwnProperty("endTime", PropertyDescriptor.Data(JsValue.From(timing.EndTime), enumerable: true));
            result.DefineOwnProperty("activeDuration", PropertyDescriptor.Data(JsValue.From(timing.ActiveDuration), enumerable: true));
            result.DefineOwnProperty("localTime", PropertyDescriptor.Data(localTime is { } value ? JsValue.From(value) : JsValue.Null, enumerable: true));
            double? iteration = null;
            var progress = localTime is { } time ? ComputedProgress(timing, time, out iteration) : null;
            result.DefineOwnProperty("progress", PropertyDescriptor.Data(progress is { } progressValue ? JsValue.From(progressValue) : JsValue.Null, enumerable: true));
            result.DefineOwnProperty("currentIteration", PropertyDescriptor.Data(iteration is { } iterationValue ? JsValue.From(iterationValue) : JsValue.Null, enumerable: true));
            return JsValue.From(result);
        });
        Method(_keyframeEffectPrototype, "getKeyframes", 0, (e, _) =>
        {
            var effect = Effect(e).Data;
            var offsets = effect.Tracks.SelectMany(track => track.Frames.Select(frame => frame.Offset)).Distinct().Order().ToArray();
            var result = NewArray();
            foreach (var offset in offsets)
            {
                var frame = NewObject();
                frame.DefineOwnProperty("offset", PropertyDescriptor.Data(JsValue.From(offset), enumerable: true));
                foreach (var track in effect.Tracks)
                {
                    var value = track.Frames.FirstOrDefault(item => Math.Abs(item.Offset - offset) < 0.000001);
                    if (value is not null) frame.DefineOwnProperty(track.Name, PropertyDescriptor.Data(JsValue.From(value.Value), enumerable: true));
                    if (value?.Easing is { } easing) frame.DefineOwnProperty("easing", PropertyDescriptor.Data(JsValue.From(easing), enumerable: true));
                }
                result.Add(JsValue.From(frame));
            }
            return JsValue.From(result);
        });
        Method(_keyframeEffectPrototype, "updateTiming", 1, (e, args) =>
        {
            if (Arg(args, 0).Data is JsObject options) UpdateWaapiTiming(Effect(e).Data.Timing, options);
            return JsValue.Undefined;
        });
        Method(_keyframeEffectPrototype, "setKeyframes", 1, (e, args) =>
        {
            ParseWaapiKeyframes(Arg(args, 0), Effect(e).Data);
            return JsValue.Undefined;
        });
        Constructor("KeyframeEffect", 2, args =>
        {
            if (Arg(args, 0).Type is not (JsType.Null or JsType.Undefined) && Arg(args, 0).Data is not NodeObject)
                throw TypeError("KeyframeEffect target must be an Element or null");
            var data = new WaapiEffectData { Target = Arg(args, 0).Data is NodeObject node ? node.Node as IElement : null };
            ParseWaapiKeyframes(Arg(args, 1), data);
            var options = Arg(args, 2);
            if (options.Data is JsObject timingOptions) UpdateWaapiTiming(data.Timing, timingOptions);
            else if (options.Type == JsType.Number) data.Timing.Duration = Math.Max(0, options.ToNumber());
            return JsValue.From(new WaapiEffect { Prototype = _keyframeEffectPrototype, Data = data });
        }, _keyframeEffectPrototype);

        Accessor(_animationPrototype, "id", e => JsValue.From(Anim(e).Id), (e, value) => Anim(e).Id = value.ToJsString());
        Accessor(_animationPrototype, "playState", e => JsValue.From(Anim(e).State));
        Accessor(_animationPrototype, "pending", _ => JsValue.From(false));
        Accessor(_animationPrototype, "replaceState", _ => JsValue.From("active"));
        Accessor(_animationPrototype, "currentTime", e => JsValue.From(Anim(e).CurrentTimeValue), (e, value) => Anim(e).CurrentTimeValue = value.ToNumber());
        Accessor(_animationPrototype, "playbackRate", e => JsValue.From(Anim(e).PlaybackRateValue), (e, value) => SetWaapiPlaybackRate(Anim(e), value.ToNumber()));
        Accessor(_animationPrototype, "startTime", e => JsValue.From(Anim(e).State == "running" ? SchedulingTime - Anim(e).CurrentTimeValue / NonZeroRate(Anim(e)) : double.NaN), (e, value) =>
        {
            var anim = Anim(e);
            if (value.Type is JsType.Null or JsType.Undefined) return;
            var start = value.ToNumber();
            if (!double.IsFinite(start)) throw TypeError("Animation startTime must be finite");
            anim.SetStartTime(start);
        });
        Accessor(_animationPrototype, "effect", e => Anim(e).Effect is { } effect ? JsValue.From(effect) : JsValue.Null);
        Accessor(_animationPrototype, "timeline", _ => JsValue.From(_documentTimelineObject));
        Accessor(_animationPrototype, "finished", e => Anim(e).EnsureFinishedPromise());
        Accessor(_animationPrototype, "ready", _ => ResolvedPromise());
        foreach (var name in new[] { "onfinish", "oncancel", "onremove" })
            _animationPrototype.DefineOwnProperty(name, PropertyDescriptor.Data(JsValue.Null, writable: true, configurable: true, enumerable: true));
        Method(_animationPrototype, "play", 0, (e, _) => { Anim(e).Play(); return JsValue.Undefined; });
        Method(_animationPrototype, "pause", 0, (e, _) => { Anim(e).Pause(); return JsValue.Undefined; });
        Method(_animationPrototype, "finish", 0, (e, _) => { Anim(e).FinishNow(); return JsValue.Undefined; });
        Method(_animationPrototype, "cancel", 0, (e, _) => { Anim(e).Cancel(); return JsValue.Undefined; });
        Method(_animationPrototype, "reverse", 0, (e, _) =>
        {
            var anim = Anim(e);
            var time = anim.CurrentTimeValue;
            SetWaapiPlaybackRate(anim, -anim.PlaybackRateValue);
            anim.CurrentTimeValue = anim.Data.Timing.EndTime - time;
            return JsValue.Undefined;
        });
        Method(_animationPrototype, "updatePlaybackRate", 1, (e, args) => { SetWaapiPlaybackRate(Anim(e), Arg(args, 0).ToNumber()); return JsValue.Undefined; });
        Method(_animationPrototype, "persist", 0, (_, _) => JsValue.Undefined);
        Method(_animationPrototype, "commitStyles", 0, (e, _) => { CommitWaapiStyles(Anim(e)); return JsValue.Undefined; });
        Constructor("Animation", 0, args =>
        {
            var anim = new WaapiAnimation(this) { Prototype = _animationPrototype };
            if (Arg(args, 0).Data is WaapiEffect effect)
            {
                anim.Effect = effect;
                anim.Data = effect.Data;
            }
            return JsValue.From(anim);
        }, _animationPrototype);

        Method(_elementPrototype, "animate", 2, (receiver, args) =>
        {
            var input = Arg(args, 0);
            if (input.Type is JsType.Undefined or JsType.Null || input.Data is not JsObject)
                throw TypeError("Keyframes must be an object or array");
            var data = new WaapiEffectData { Target = Element(receiver) };
            ParseWaapiKeyframes(input, data);
            var options = Arg(args, 1);
            if (options.Data is JsObject timingOptions) UpdateWaapiTiming(data.Timing, timingOptions);
            else if (options.Type == JsType.Number) data.Timing.Duration = Math.Max(0, options.ToNumber());
            var effect = new WaapiEffect { Prototype = _keyframeEffectPrototype, Data = data };
            var anim = new WaapiAnimation(this) { Prototype = _animationPrototype, Effect = effect, Data = data };
            if (data.Timing.PseudoElement is null or "")
                anim.StartRunning(0);
            return JsValue.From(anim);
        });
        _cssAnimationPrototype = new JsObject { Prototype = _animationPrototype };
        Constructor("CSSAnimation", 0, _ => throw TypeError("Illegal constructor"), _cssAnimationPrototype);
        static HtmlAnimationTimeline.Slot Slot(JsValue receiver) => Anim(receiver).Effect?.CssSlot ?? throw TypeError("Invalid CSSAnimation receiver");
        Accessor(_cssAnimationPrototype, "animationName", e => JsValue.From(Slot(e).Spec.Name));
        Accessor(_cssAnimationPrototype, "playState", e => JsValue.From(Slot(e).State(_page.CssTime(_page.GetCssTimeline()))));
        Accessor(_cssAnimationPrototype, "currentTime", e => JsValue.From(CssCurrentTime(Slot(e))));
        Accessor(_cssAnimationPrototype, "startTime", e => JsValue.From(Slot(e).Start * 1000));
        Method(_documentPrototype, "getAnimations", 0, (_, _) => GetAnimations(null));
        Method(_elementPrototype, "getAnimations", 0, (receiver, _) => GetAnimations(Element(receiver)));
    }

    private double CssCurrentTime(HtmlAnimationTimeline.Slot slot) =>
        Math.Min(slot.Elapsed(_page.CssTime(_page.GetCssTimeline())), Math.Max(0, slot.End)) * 1000;

    private JsValue GetAnimations(IElement? target)
    {
        var result = NewArray();
        var timeline = _page.GetCssTimeline();
        var now = _page.CssTime(timeline);
        foreach (var slot in timeline.Slots)
        {
            if (target is not null && !ReferenceEquals(slot.Element, target)) continue;
            var spec = slot.Spec;
            if (slot.State(now) == "finished" && spec.Fill is not (CssAnimationFill.Forwards or CssAnimationFill.Both)) continue;
            var css = _cssAnimations.GetValue(slot, key =>
            {
                var data = new WaapiEffectData { Target = key.Element };
                var effect = new WaapiEffect { Prototype = _keyframeEffectPrototype, Data = data, CssSlot = key };
                return new WaapiAnimation(this) { Prototype = _cssAnimationPrototype, Effect = effect, Data = data };
            });
            var timing = css.Data.Timing;
            timing.Duration = spec.Duration * 1000;
            timing.Delay = spec.Delay * 1000;
            timing.Iterations = spec.Iterations;
            timing.Fill = spec.Fill.ToString().ToLowerInvariant();
            timing.Direction = spec.Direction == CssAnimationDirection.AlternateReverse ? "alternate-reverse" : spec.Direction.ToString().ToLowerInvariant();
            result.Add(JsValue.From(css));
        }
        foreach (var anim in _waapiAnimations)
        {
            if (anim.Data.Target is not { } element || anim.State == "idle") continue;
            if (target is null ? element.Owner != _page.Document || !element.IsConnected() : !ReferenceEquals(element, target)) continue;
            if (anim.State == "finished" && anim.Data.Timing.Fill is not ("forwards" or "both")) continue;
            result.Add(JsValue.From(anim));
        }
        return JsValue.From(result);
    }

    private static double NonZeroRate(WaapiAnimation anim) => anim.PlaybackRateValue == 0 ? 1 : anim.PlaybackRateValue;

    private static WaapiEffect Effect(JsValue value) => value.Data as WaapiEffect ?? throw TypeError("Expected a KeyframeEffect");

    private static double? ComputedProgress(WaapiTiming timing, double localTime, out double? currentIteration)
    {
        currentIteration = null;
        if (timing.Duration <= 0 || timing.ActiveDuration <= 0 || localTime < timing.Delay || localTime >= timing.Delay + timing.ActiveDuration)
            return null;
        var raw = (localTime - timing.Delay) / timing.Duration + timing.IterationStart;
        currentIteration = Math.Floor(raw);
        var simple = raw - currentIteration.Value;
        return ApplyDirectionForTiming(simple, currentIteration.Value, timing.Direction);
    }

    private static double ApplyDirectionForTiming(double simple, double iteration, string direction) => direction switch
    {
        "reverse" => 1 - simple,
        "alternate" when ((long)iteration & 1) == 1 => 1 - simple,
        "alternate-reverse" when ((long)iteration & 1) == 0 => 1 - simple,
        _ => simple
    };

    private JsObject TimingObject(WaapiTiming timing)
    {
        var result = NewObject();
        result.DefineOwnProperty("delay", PropertyDescriptor.Data(JsValue.From(timing.Delay), enumerable: true));
        result.DefineOwnProperty("endDelay", PropertyDescriptor.Data(JsValue.From(timing.EndDelay), enumerable: true));
        result.DefineOwnProperty("iterationStart", PropertyDescriptor.Data(JsValue.From(timing.IterationStart), enumerable: true));
        result.DefineOwnProperty("iterations", PropertyDescriptor.Data(JsValue.From(timing.Iterations), enumerable: true));
        result.DefineOwnProperty("duration", PropertyDescriptor.Data(JsValue.From(timing.Duration), enumerable: true));
        result.DefineOwnProperty("direction", PropertyDescriptor.Data(JsValue.From(timing.Direction), enumerable: true));
        result.DefineOwnProperty("easing", PropertyDescriptor.Data(JsValue.From(timing.Easing), enumerable: true));
        result.DefineOwnProperty("fill", PropertyDescriptor.Data(JsValue.From(timing.Fill), enumerable: true));
        result.DefineOwnProperty("composite", PropertyDescriptor.Data(JsValue.From(timing.Composite), enumerable: true));
        return result;
    }

    private static WaapiAnimation Anim(JsValue value) => value.Data as WaapiAnimation ?? throw TypeError("Invalid Animation receiver");

    private void SetWaapiPlaybackRate(WaapiAnimation anim, double rate)
    {
        if (!double.IsFinite(rate)) throw TypeError("Animation playbackRate must be finite");
        var current = anim.CurrentTimeValue;
        anim.PlaybackRateValue = rate;
        if (anim.State == "running") anim.SetRunningTime(current);
    }

    private void UpdateWaapiTiming(WaapiTiming timing, JsObject options)
    {
        double Number(string key, double fallback)
        {
            var value = options.Get(key);
            if (value.Type is JsType.Undefined or JsType.Null) return fallback;
            if (value.Type == JsType.String)
            {
                var text = value.ToJsString().Trim();
                if (text.Equals("auto", StringComparison.OrdinalIgnoreCase)) return fallback;
                return double.TryParse(text, NumberStyles.Float, CultureInfo.InvariantCulture, out var parsed) ? parsed : fallback;
            }
            var number = value.ToNumber();
            return double.IsNaN(number) ? fallback : number;
        }
        if (options.Get("delay").Type is not (JsType.Undefined or JsType.Null)) timing.Delay = Number("delay", timing.Delay);
        if (options.Get("endDelay").Type is not (JsType.Undefined or JsType.Null)) timing.EndDelay = Number("endDelay", timing.EndDelay);
        if (options.Get("duration").Type is not (JsType.Undefined or JsType.Null)) timing.Duration = Math.Max(0, Number("duration", timing.Duration));
        if (options.Get("iterations").Type is not (JsType.Undefined or JsType.Null)) timing.Iterations = Math.Max(0, Number("iterations", timing.Iterations));
        if (options.Get("iterationStart").Type is not (JsType.Undefined or JsType.Null)) timing.IterationStart = Math.Max(0, Number("iterationStart", timing.IterationStart));
        var direction = options.Get("direction");
        if (direction.Type is not (JsType.Undefined or JsType.Null)) timing.Direction = direction.ToJsString();
        var easing = options.Get("easing");
        if (easing.Type is JsType.Undefined or JsType.Null) easing = options.Get("ease");
        if (easing.Type is not (JsType.Undefined or JsType.Null) && easing.Data is not JsArray) timing.Easing = easing.ToJsString();
        var fill = options.Get("fill");
        if (fill.Type is not (JsType.Undefined or JsType.Null)) timing.Fill = fill.ToJsString();
        var composite = options.Get("composite");
        if (composite.Type is not (JsType.Undefined or JsType.Null)) timing.Composite = composite.ToJsString();
        var pseudo = options.Get("pseudoElement");
        if (pseudo.Type is not (JsType.Undefined or JsType.Null)) timing.PseudoElement = pseudo.ToJsString();
    }

    private void ParseWaapiKeyframes(JsValue input, WaapiEffectData data)
    {
        data.Tracks.Clear();
        if (input.Type is JsType.Undefined or JsType.Null) return;
        if (input.Data is JsArray array)
        {
            ParseWaapiKeyframeArray(array, data);
            return;
        }
        if (input.Data is not JsObject obj) return;
        var perFrameEasing = ReadStringArray(obj.Get("easing"));
        var explicitOffsets = ReadNumberArray(obj.Get("offset"));
        foreach (var key in obj.OwnPropertyKeys())
        {
            if (key is "easing" or "offset" or "composite") continue;
            if (obj.GetOwnProperty(key) is { Enumerable: false }) continue;
            var name = NormalizeWaapiProperty(key);
            if (name.Length == 0) continue;
            var value = obj.Get(key);
            var values = new List<string>();
            if (value.Data is JsArray valueArray)
            {
                var count = (int)Math.Min(valueArray.ArrayLength, 4096);
                for (var i = 0; i < count; i++)
                {
                    var item = valueArray.Get(i.ToString(CultureInfo.InvariantCulture));
                    if (item.Type is JsType.Undefined or JsType.Null) continue;
                    values.Add(item.ToJsString());
                }
            }
            else if (value.Type is not (JsType.Undefined or JsType.Null))
            {
                values.Add(value.ToJsString());
            }
            if (values.Count == 0) continue;
            var track = new WaapiTrack(name);
            var frameCount = values.Count;
            for (var i = 0; i < frameCount; i++)
            {
                var offset = explicitOffsets is { Length: > 0 } && i < explicitOffsets.Length
                    ? explicitOffsets[i]
                    : frameCount == 1 ? 0 : (double)i / (frameCount - 1);
                offset = Math.Clamp(offset, 0, 1);
                var easing = perFrameEasing is { Length: > 0 } && i < perFrameEasing.Length ? perFrameEasing[i] : null;
                track.Frames.Add(new(offset, values[i], easing));
            }
            track.Frames.Sort((a, b) => a.Offset.CompareTo(b.Offset));
            data.Tracks.Add(track);
        }
    }

    private void ParseWaapiKeyframeArray(JsArray array, WaapiEffectData data)
    {
        var rawFrames = new List<(double? Offset, string? Easing, Dictionary<string, string> Values)>();
        var count = (int)Math.Min(array.ArrayLength, 4096);
        for (var i = 0; i < count; i++)
        {
            var item = array.Get(i.ToString(CultureInfo.InvariantCulture));
            if (item.Data is not JsObject frame) continue;
            var values = new Dictionary<string, string>(StringComparer.Ordinal);
            double? offset = null;
            string? easing = null;
            foreach (var key in frame.OwnPropertyKeys())
            {
                if (frame.GetOwnProperty(key) is { Enumerable: false }) continue;
                var value = frame.Get(key);
                if (key == "offset")
                {
                    var number = value.Type == JsType.Number ? value.ToNumber() : double.NaN;
                    if (double.IsFinite(number)) offset = Math.Clamp(number, 0, 1);
                    continue;
                }
                if (key == "easing")
                {
                    if (value.Type is not (JsType.Undefined or JsType.Null)) easing = value.ToJsString();
                    continue;
                }
                if (key is "composite" or "computedOffset") continue;
                if (value.Type is JsType.Undefined or JsType.Null) continue;
                var name = NormalizeWaapiProperty(key);
                if (name.Length == 0) continue;
                if (value.Data is JsArray valueArray)
                {
                    var last = JsValue.Undefined;
                    for (var j = 0; j < valueArray.ArrayLength; j++) last = valueArray.Get(j.ToString(CultureInfo.InvariantCulture));
                    if (last.Type is JsType.Undefined or JsType.Null) continue;
                    values[name] = last.ToJsString();
                }
                else values[name] = value.ToJsString();
            }
            if (values.Count > 0) rawFrames.Add((offset, easing, values));
        }
        for (var i = 0; i < rawFrames.Count; i++)
        {
            if (rawFrames[i].Offset is not null) continue;
            var offset = rawFrames.Count == 1 ? 0 : (double)i / (rawFrames.Count - 1);
            rawFrames[i] = rawFrames[i] with { Offset = offset };
        }
        var names = new HashSet<string>(StringComparer.Ordinal);
        foreach (var frame in rawFrames) foreach (var name in frame.Values.Keys) names.Add(name);
        foreach (var name in names)
        {
            var track = new WaapiTrack(name);
            foreach (var frame in rawFrames)
            {
                if (!frame.Values.TryGetValue(name, out var value)) continue;
                track.Frames.Add(new(frame.Offset ?? 0, value, frame.Easing));
            }
            if (track.Frames.Count > 0) data.Tracks.Add(track);
        }
    }

    private static string?[]? ReadStringArray(JsValue value)
    {
        if (value.Data is not JsArray array) return null;
        var length = (int)Math.Min(array.ArrayLength, 4096);
        var result = new string?[length];
        for (var i = 0; i < result.Length; i++)
        {
            var item = array.Get(i.ToString(CultureInfo.InvariantCulture));
            result[i] = item.Type is JsType.Undefined or JsType.Null ? null : item.ToJsString();
        }
        return result;
    }

    private static double[]? ReadNumberArray(JsValue value)
    {
        if (value.Data is not JsArray array) return null;
        var length = (int)Math.Min(array.ArrayLength, 4096);
        var result = new double[length];
        for (var i = 0; i < result.Length; i++)
            result[i] = array.Get(i.ToString(CultureInfo.InvariantCulture)).ToNumber();
        return result;
    }

    private static string NormalizeWaapiProperty(string key)
    {
        if (key.StartsWith("--", StringComparison.Ordinal)) return key;
        var sb = new StringBuilder(key.Length + 4);
        foreach (var ch in key)
        {
            if (ch is >= 'A' and <= 'Z') { sb.Append('-'); sb.Append(char.ToLowerInvariant(ch)); }
            else sb.Append(ch);
        }
        return HtmlStyles.NormalizePropertyName(sb.ToString());
    }

    private void AttachWaapi(WaapiAnimation anim)
    {
        if (anim.State == "running") EnsureFrame();
        if (anim.InHost) return;
        anim.InHost = true;
        _waapiAnimations.Add(anim);
        if (anim.Data.Target is { } target)
        {
            if (!_waapiElements.TryGetValue(target, out var state))
                _waapiElements.Add(target, state = new(target));
            if (!state.Animations.Contains(anim)) state.Animations.Add(anim);
        }
    }

    private void DetachWaapi(WaapiAnimation anim)
    {
        if (anim.InHost)
        {
            anim.InHost = false;
            _waapiAnimations.Remove(anim);
        }
        if (anim.Data.Target is { } target && _waapiElements.TryGetValue(target, out var state))
            state.Animations.Remove(anim);
    }

    private void RefreshWaapi(WaapiAnimation anim, double localTime)
    {
        if (anim.Data.Target is null) return;
        if (!_waapiElements.ContainsKey(anim.Data.Target)) return;
        anim.Refresh(localTime, null);
        if (anim.State is "running" or "paused" && anim.IsAtFinishBoundary(localTime)) anim.FinishAtBoundary();
    }

    private void CommitWaapiStyles(WaapiAnimation anim)
    {
        if (anim.Data.Target is not { } target || anim.Declarations.Count == 0) return;
        if (!_waapiElements.TryGetValue(target, out var state)) return;
        var declarations = ParseStyleDeclarations(state.BaseStyle);
        foreach (var pair in anim.Declarations)
        {
            var important = declarations.TryGetValue(pair.Key, out var existing) && existing.Important;
            declarations[pair.Key] = new(pair.Value, important);
        }
        state.BaseStyle = JoinStyleDeclarations(declarations);
        RecomposeWaapiElement(target);
    }

    private void QueueWaapiFinish(WaapiAnimation anim) => PostTask("Animation.finish", () => FireWaapiFinish(anim));
    private void QueueWaapiCancel(WaapiAnimation anim) => PostTask("Animation.cancel", () => FireWaapiCancel(anim));

    private void FireWaapiFinish(WaapiAnimation anim)
    {
        if (anim.State != "finished" || anim.FinishEventFired) return;
        anim.MarkFinishFired();
        anim.FireEvent("finish", "onfinish");
    }

    private void FireWaapiCancel(WaapiAnimation anim)
    {
        anim.MarkCancelEventDispatched();
        if (anim.CancelEventFired) return;
        anim.MarkCancelFired();
        anim.FireEvent("cancel", "oncancel");
    }

    private void TickWaapi()
    {
        if (_waapiAnimations.Count == 0 || _page.Lifetime.IsCancellationRequested) return;
        var dirty = new HashSet<IElement>(ReferenceEqualityComparer.Instance);
        var finishing = new List<WaapiAnimation>();
        foreach (var anim in _waapiAnimations.ToArray())
        {
            if (anim.State != "running") continue;
            if (anim.TickAt(SchedulingTime, dirty)) finishing.Add(anim);
        }
        foreach (var element in dirty) RecomposeWaapiElement(element);
        foreach (var anim in finishing)
        {
            if (anim.State != "finished" || anim.FinishEventFired) continue;
            anim.ResolveFinished();
            if (anim.State != "finished" || anim.FinishEventFired) continue;
            anim.MarkFinishFired();
            anim.FireEvent("finish", "onfinish");
        }
    }

    private void RecomposeWaapiElement(IElement element)
    {
        if (!_waapiElements.TryGetValue(element, out var state)) return;
        string css;
        if (state.Animations.Count == 0)
        {
            _waapiElements.Remove(element);
            css = state.BaseStyle;
        }
        else
        {
            var declarations = ParseStyleDeclarations(state.BaseStyle);
            foreach (var anim in state.Animations)
                foreach (var pair in anim.Declarations)
                    if (!declarations.TryGetValue(pair.Key, out var authored) || !authored.Important)
                        declarations[pair.Key] = new(pair.Value, false);
            css = JoinStyleDeclarations(declarations);
        }
        if ((element.GetAttribute("style") ?? "") == css) return;
        SetStyleRaw(element, css);
    }

    private void OnAuthorStyleSet(IElement element, string value)
    {
        if (!_waapiElements.TryGetValue(element, out var state)) return;
        state.BaseStyle = value;
        RecomposeWaapiElement(element);
    }

    // Script-visible inline style (style/cssText/getAttribute) reflects what the author
    // set; active animations only exist in the rendered style attribute.
    private string AuthorStyle(IElement element) =>
        _waapiElements.TryGetValue(element, out var state) ? state.BaseStyle : element.GetAttribute("style") ?? "";

    private void SetStyleRaw(IElement element, string value)
    {
        _waapiStyleWriting = true;
        try { SetStyle(element, value); }
        finally { _waapiStyleWriting = false; }
    }

    private static Dictionary<string, (string Value, bool Important)> ParseStyleDeclarations(string css)
    {
        var values = new Dictionary<string, (string Value, bool Important)>(StringComparer.Ordinal);
        if (css.Length == 0) return values;
        var start = 0;
        var nesting = 0;
        char quote = '\0';
        for (var i = 0; i <= css.Length; i++)
        {
            var ch = i < css.Length ? css[i] : ';';
            if (i < css.Length && ch == '\\') { i++; continue; }
            if (quote != '\0') { if (ch == quote) quote = '\0'; continue; }
            if (ch is '\'' or '"') { quote = ch; continue; }
            if (ch == '(') nesting++;
            if (ch == ')' && nesting > 0) nesting--;
            if (ch != ';' || nesting != 0) continue;
            var declaration = css.AsSpan(start, i - start);
            start = i + 1;
            var colon = declaration.IndexOf(':');
            if (colon <= 0) continue;
            var name = HtmlStyles.NormalizePropertyName(declaration[..colon].Trim().ToString());
            var value = declaration[(colon + 1)..].Trim().ToString();
            var important = value.EndsWith("!important", StringComparison.OrdinalIgnoreCase);
            if (important) value = value[..^10].TrimEnd();
            if (name.Length > 0 && value.Length > 0) values[name] = (value, important);
        }
        return values;
    }

    private static string JoinStyleDeclarations(Dictionary<string, (string Value, bool Important)> declarations)
    {
        if (declarations.Count == 0) return "";
        var sb = new StringBuilder();
        foreach (var pair in declarations)
        {
            if (sb.Length > 0) sb.Append(' ');
            sb.Append(pair.Key).Append(": ").Append(pair.Value.Value);
            if (pair.Value.Important) sb.Append(" !important");
            sb.Append(';');
        }
        return sb.ToString();
    }

    private static double EaseValue(string? easing, double progress)
    {
        if (progress <= 0 || progress >= 1 || string.IsNullOrWhiteSpace(easing)) return Math.Clamp(progress, 0, 1);
        var name = easing.Trim();
        if (name.Equals("linear", StringComparison.OrdinalIgnoreCase)) return progress;
        var mapped = name switch
        {
            "easeIn" => "ease-in",
            "easeOut" => "ease-out",
            "easeInOut" => "ease-in-out",
            _ => name
        };
        if (mapped.StartsWith("linear(", StringComparison.OrdinalIgnoreCase) && mapped.EndsWith(')'))
            return EaseLinearFunction(mapped[7..^1], progress);
        if (mapped.StartsWith("steps(", StringComparison.OrdinalIgnoreCase) && mapped.EndsWith(')'))
        {
            var body = mapped[6..^1].Split(',', StringSplitOptions.TrimEntries);
            if (body.Length > 0 && int.TryParse(body[0], NumberStyles.Integer, CultureInfo.InvariantCulture, out var steps) && steps > 0)
                return Math.Clamp(Math.Floor(progress * steps) / steps, 0, 1);
            return progress;
        }
        return CssTransform.Animation.Ease(progress, mapped);
    }

    private static double EaseLinearFunction(string body, double progress)
    {
        var tokens = body.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
        if (tokens.Length == 0) return progress;
        var points = new List<(double X, double Y)>();
        for (var i = 0; i < tokens.Length; i++)
        {
            var parts = tokens[i].Split(' ', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
            double x, y;
            if (parts.Length >= 2)
            {
                if (!TryLinearNumber(parts[0], out x) || !TryLinearNumber(parts[1], out y)) continue;
            }
            else
            {
                if (!TryLinearNumber(parts[0], out y)) continue;
                x = tokens.Length == 1 ? 0 : (double)i / (tokens.Length - 1);
            }
            points.Add((x, y));
        }
        if (points.Count == 0) return progress;
        if (points[0].X > 0) points.Insert(0, (0, points[0].Y));
        if (points[^1].X < 1) points.Add((1, points[^1].Y));
        if (progress <= points[0].X) return points[0].Y;
        for (var i = 1; i < points.Count; i++)
        {
            if (progress > points[i].X) continue;
            var span = points[i].X - points[i - 1].X;
            var p = span <= 0 ? 1 : (progress - points[i - 1].X) / span;
            return points[i - 1].Y + (points[i].Y - points[i - 1].Y) * p;
        }
        return points[^1].Y;

        static bool TryLinearNumber(string token, out double value)
        {
            var percent = token.EndsWith('%');
            var span = token.AsSpan(0, token.Length - (percent ? 1 : 0));
            if (!double.TryParse(span, NumberStyles.Float, CultureInfo.InvariantCulture, out value)) return false;
            if (percent) value /= 100;
            return double.IsFinite(value);
        }
    }

    private static string InterpolateValue(string from, string to, double progress, string property)
    {
        if (from == to) return from;
        if (progress <= 0) return from;
        if (progress >= 1) return to;
        if (TryParseNumberUnit(from, out var a, out var unitA) && TryParseNumberUnit(to, out var b, out var unitB))
        {
            var unit = unitB.Length > 0 ? unitB : unitA;
            if (unitA.Length == 0 || unitB.Length == 0 || unitA.Equals(unitB, StringComparison.OrdinalIgnoreCase))
                return FormatNumber(a + (b - a) * progress) + unit;
        }
        if (TryParseColor(from, out var ca) && TryParseColor(to, out var cb))
        {
            var r = (int)Math.Round(ca.R + (cb.R - ca.R) * progress);
            var g = (int)Math.Round(ca.G + (cb.G - ca.G) * progress);
            var bl = (int)Math.Round(ca.B + (cb.B - ca.B) * progress);
            var alpha = ca.A + (cb.A - ca.A) * progress;
            return Math.Abs(alpha - 1) < 0.0001
                ? $"rgb({r}, {g}, {bl})"
                : $"rgba({r}, {g}, {bl}, {FormatNumber(alpha)})";
        }
        var tokensA = TokenizeValue(from);
        var tokensB = TokenizeValue(to);
        if (tokensA.Count == tokensB.Count && tokensA.Count > 0)
        {
            var sb = new StringBuilder();
            var compatible = true;
            for (var i = 0; i < tokensA.Count; i++)
            {
                if (tokensA[i].Number && tokensB[i].Number)
                {
                    var unit = tokensA[i].Text.Length > 0 ? tokensA[i].Text : tokensB[i].Text;
                    if (tokensA[i].Text.Length > 0 && tokensB[i].Text.Length > 0 &&
                        !tokensA[i].Text.Equals(tokensB[i].Text, StringComparison.OrdinalIgnoreCase))
                    {
                        compatible = false;
                        break;
                    }
                    sb.Append(FormatNumber(tokensA[i].Value + (tokensB[i].Value - tokensA[i].Value) * progress)).Append(unit);
                }
                else if (!tokensA[i].Number && !tokensB[i].Number && tokensA[i].Text == tokensB[i].Text)
                {
                    sb.Append(tokensA[i].Text);
                }
                else
                {
                    compatible = false;
                    break;
                }
            }
            if (compatible) return sb.ToString();
        }
        return progress < 0.5 ? from : to;
    }

    private static bool TryParseNumberUnit(string text, out double value, out string unit)
    {
        value = 0;
        unit = "";
        text = text.Trim();
        if (text.Length == 0) return false;
        var end = 0;
        if (text[end] is '+' or '-') end++;
        var startDigits = end;
        while (end < text.Length && char.IsDigit(text[end])) end++;
        if (end < text.Length && text[end] == '.') { end++; while (end < text.Length && char.IsDigit(text[end])) end++; }
        if (end == startDigits) return false;
        if (end < text.Length && text[end] is 'e' or 'E')
        {
            var save = end;
            end++;
            if (end < text.Length && text[end] is '+' or '-') end++;
            var expStart = end;
            while (end < text.Length && char.IsDigit(text[end])) end++;
            if (end == expStart) end = save;
        }
        var numberText = text[..end];
        if (!double.TryParse(numberText, NumberStyles.Float, CultureInfo.InvariantCulture, out value)) return false;
        unit = text[end..];
        return unit.Length == 0 || unit.All(c => char.IsLetter(c) || c == '%');
    }

    private static string FormatNumber(double value)
    {
        if (Math.Abs(value) < 0.0000005) value = 0;
        return value.ToString("0.######", CultureInfo.InvariantCulture);
    }

    private readonly record struct ValueToken(bool Number, double Value, string Text);

    private static List<ValueToken> TokenizeValue(string text)
    {
        var tokens = new List<ValueToken>();
        var index = 0;
        while (index < text.Length)
        {
            if (char.IsDigit(text[index]) || text[index] == '.' && index + 1 < text.Length && char.IsDigit(text[index + 1]) ||
                (text[index] is '+' or '-' && index + 1 < text.Length && (char.IsDigit(text[index + 1]) || text[index + 1] == '.')))
            {
                var start = index;
                if (text[index] is '+' or '-') index++;
                while (index < text.Length && char.IsDigit(text[index])) index++;
                if (index < text.Length && text[index] == '.') { index++; while (index < text.Length && char.IsDigit(text[index])) index++; }
                if (index < text.Length && text[index] is 'e' or 'E')
                {
                    var save = index;
                    index++;
                    if (index < text.Length && text[index] is '+' or '-') index++;
                    var exp = index;
                    while (index < text.Length && char.IsDigit(text[index])) index++;
                    if (index == exp) index = save;
                }
                var number = text[start..index];
                if (double.TryParse(number, NumberStyles.Float, CultureInfo.InvariantCulture, out var parsed))
                {
                    while (index < text.Length && (char.IsLetter(text[index]) || text[index] == '%')) index++;
                    tokens.Add(new(true, parsed, text[start..index][number.Length..]));
                    continue;
                }
                index = start;
            }
            var literalStart = index;
            while (index < text.Length)
            {
                var ch = text[index];
                if (char.IsDigit(ch) || ch == '.' ||
                    ch is '+' or '-' && index + 1 < text.Length && (char.IsDigit(text[index + 1]) || text[index + 1] == '.'))
                    break;
                index++;
            }
            if (index == literalStart) index++;
            var literal = text[literalStart..index];
            if (literal.Length > 0)
            {
                if (tokens.Count > 0 && !tokens[^1].Number) tokens[^1] = new(false, 0, tokens[^1].Text + literal);
                else tokens.Add(new(false, 0, literal));
            }
        }
        return tokens;
    }

    private readonly record struct Rgba(int R, int G, int B, double A);

    private static bool TryParseColor(string text, out Rgba color)
    {
        color = default;
        text = text.Trim();
        if (text.Equals("transparent", StringComparison.OrdinalIgnoreCase))
        {
            color = new(0, 0, 0, 0);
            return true;
        }
        if (text.StartsWith('#'))
        {
            var hex = text[1..];
            if (hex.Length == 3) hex = string.Concat(hex.Select(c => new string(c, 2)));
            if (hex.Length == 6 || hex.Length == 8)
            {
                if (!int.TryParse(hex.AsSpan(0, 2), NumberStyles.HexNumber, CultureInfo.InvariantCulture, out var r) ||
                    !int.TryParse(hex.AsSpan(2, 2), NumberStyles.HexNumber, CultureInfo.InvariantCulture, out var g) ||
                    !int.TryParse(hex.AsSpan(4, 2), NumberStyles.HexNumber, CultureInfo.InvariantCulture, out var b)) return false;
                var a = 255;
                if (hex.Length == 8 && !int.TryParse(hex.AsSpan(6, 2), NumberStyles.HexNumber, CultureInfo.InvariantCulture, out a)) return false;
                color = new(r, g, b, a / 255d);
                return true;
            }
            return false;
        }
        if (text.StartsWith("rgb(", StringComparison.OrdinalIgnoreCase) || text.StartsWith("rgba(", StringComparison.OrdinalIgnoreCase))
        {
            var open = text.IndexOf('(');
            var close = text.LastIndexOf(')');
            if (open < 0 || close <= open) return false;
            var parts = text[(open + 1)..close].Split(new[] { ',', ' ', '/' }, StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
            if (parts.Length < 3) return false;
            if (!TryColorChannel(parts[0], out var r) || !TryColorChannel(parts[1], out var g) || !TryColorChannel(parts[2], out var b)) return false;
            var a = 1d;
            if (parts.Length > 3)
            {
                var alpha = parts[3].EndsWith('%');
                var span = parts[3].AsSpan(0, parts[3].Length - (alpha ? 1 : 0));
                if (!double.TryParse(span, NumberStyles.Float, CultureInfo.InvariantCulture, out a)) return false;
                if (alpha) a /= 100;
            }
            color = new(r, g, b, Math.Clamp(a, 0, 1));
            return true;

            static bool TryColorChannel(string token, out int value)
            {
                var percent = token.EndsWith('%');
                var span = token.AsSpan(0, token.Length - (percent ? 1 : 0));
                if (!double.TryParse(span, NumberStyles.Float, CultureInfo.InvariantCulture, out var number)) { value = 0; return false; }
                if (percent) number *= 2.55;
                value = (int)Math.Round(Math.Clamp(number, 0, 255));
                return true;
            }
        }
        return false;
    }
}
