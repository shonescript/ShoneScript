using System.Diagnostics;
using System.Runtime.CompilerServices;
using AngleSharp.Dom;
using ShoneJs.Runtime;

namespace ShoneHtml;

internal sealed partial class HtmlScriptHost
{
    private readonly ConditionalWeakTable<JsObject, Dictionary<string, List<Listener>>> _listeners = new();
    private readonly JsObject _eventTargetPrototype;
    private JsObject _eventPrototype = null!;
    private JsObject _mouseEventPrototype = null!;

    private bool _viewportScrollQueued;

    internal void QueueViewportScroll()
    {
        _dedicatedJs?.QueueViewportScroll();
        if (_viewportScrollQueued || _page.Lifetime.IsCancellationRequested) return;
        _viewportScrollQueued = true;
        if (!PostLoadingTask("scroll", () =>
        {
            _viewportScrollQueued = false;
            // Top-level scroll targets the Document and bubbles to Window. Never
            // call listeners during a paint or native scroll-controller update.
            Dispatch(GetWrapper(_page.Document), NewEvent("scroll", bubbles: true, cancelable: false));
        })) _viewportScrollQueued = false;
    }

    private void BindEvent()
    {
        BindListeners(_eventTargetPrototype);
        Constructor("EventTarget", 0, _ => JsValue.From(NewEventTarget()), _eventTargetPrototype);
        var eventHandlerNames = new[] { "click", "dblclick", "change", "input", "beforeinput", "submit", "reset", "load", "error", "focus", "blur", "focusin", "focusout", "keydown", "keyup", "mousedown", "mouseup", "mousemove", "mouseover", "mouseout", "mouseenter", "mouseleave", "pointerdown", "pointerup", "scroll" };
        foreach (var type in eventHandlerNames)
            _elementPrototype.DefineOwnProperty("on" + type, PropertyDescriptor.Data(JsValue.Null, writable: true, configurable: true));
        foreach (var type in eventHandlerNames)
            _window.DefineOwnProperty("on" + type, PropertyDescriptor.Data(JsValue.Null, writable: true, configurable: true));
        _documentPrototype.DefineOwnProperty("onscroll", PropertyDescriptor.Data(JsValue.Null, writable: true, configurable: true));
        _eventPrototype = NewObject();
        Accessor(_eventPrototype, "type", e => JsValue.From(Event(e).Type));
        // Delegated listeners compare the event's creation time to performance.now() at registration.
        Accessor(_eventPrototype, "timeStamp", e => JsValue.From(Stopwatch.GetElapsedTime(_performanceOrigin, Event(e).CreatedAt).TotalMilliseconds));
        Accessor(_eventPrototype, "target", e => Event(e).Target);
        Accessor(_eventPrototype, "currentTarget", e => Event(e).Current);
        Accessor(_eventPrototype, "bubbles", e => JsValue.From(Event(e).Bubbles));
        Accessor(_eventPrototype, "cancelable", e => JsValue.From(Event(e).Cancelable));
        Accessor(_eventPrototype, "composed", e => JsValue.From(Event(e).Composed));
        Accessor(_eventPrototype, "isTrusted", e => JsValue.From(Event(e).TrustedUserActivation));
        Accessor(_eventPrototype, "defaultPrevented", e => JsValue.From(Event(e).Prevented));
        Accessor(_eventPrototype, "eventPhase", e => JsValue.From((double)Event(e).Phase));
        Method(_eventPrototype, "preventDefault", 0, (e, _) =>
        {
            var evt = Event(e);
            if (evt.Cancelable && !evt.Passive) evt.Prevented = true;
            return JsValue.Undefined;
        });
        Method(_eventPrototype, "stopPropagation", 0, (e, _) =>
        {
            Event(e).Stopped = true;
            return JsValue.Undefined;
        });
        Method(_eventPrototype, "stopImmediatePropagation", 0, (e, _) =>
        {
            Event(e).Stopped = Event(e).Immediate = true;
            return JsValue.Undefined;
        });
        Constructor("Event", 1, args => JsValue.From(new DomEvent(RequiredEventType(args),
            Option(Arg(args, 1), "bubbles"), Option(Arg(args, 1), "cancelable"))
            { Prototype = _eventPrototype, Composed = Option(Arg(args, 1), "composed") }), _eventPrototype);
        Method(_eventPrototype, "initEvent", 3, (receiver, args) =>
        {
            var evt = Event(receiver);
            if (evt.Dispatching) return JsValue.Undefined;
            evt.Initialize(args);
            return JsValue.Undefined;
        });
        BindMouseEvent();
        BindErrorEvent();
        var customPrototype = new JsObject { Prototype = _eventPrototype };
        Accessor(customPrototype, "detail", e => e.Data is DomEvent { Detail: { } detail } ? detail : throw TypeError("Expected a CustomEvent"));
        Constructor("CustomEvent", 1, args =>
        {
            var type = RequiredEventType(args);
            var options = Arg(args, 1);
            var detail = (options.Data as JsObject)?.Get("detail") ?? JsValue.Undefined;
            return JsValue.From(new DomEvent(type, Option(options, "bubbles"), Option(options, "cancelable"))
            {
                Prototype = customPrototype,
                Detail = detail.Type == JsType.Undefined ? JsValue.Null : detail
            });
        }, customPrototype);
        var togglePrototype = new JsObject { Prototype = _eventPrototype };
        Accessor(togglePrototype, "oldState", e => ((DomEvent)e.Data!).OldState);
        Accessor(togglePrototype, "newState", e => ((DomEvent)e.Data!).NewState);
        Accessor(togglePrototype, "source", e => ((DomEvent)e.Data!).Source);
        Constructor("ToggleEvent", 1, args =>
        {
            var type = RequiredEventType(args);
            var options = Arg(args, 1).Data as JsObject;
            return JsValue.From(new DomEvent(type, Option(Arg(args, 1), "bubbles"), Option(Arg(args, 1), "cancelable"))
            {
                Prototype = togglePrototype,
                OldState = options?.Get("oldState") ?? JsValue.From(""),
                NewState = options?.Get("newState") ?? JsValue.From(""),
                Source = options?.Get("source") ?? JsValue.Null
            });
        }, togglePrototype);
    }

    private void BindMouseEvent()
    {
        var prototype = _mouseEventPrototype = new JsObject { Prototype = _eventPrototype };
        static DomMouseEvent Mouse(JsValue value) => value.Data as DomMouseEvent ?? throw TypeError("Expected a MouseEvent");
        Constructor("MouseEvent", 1, args =>
        {
            var type = RequiredEventType(args);
            var options = Arg(args, 1);
            if (options.Type is not (JsType.Undefined or JsType.Null) && options.Data is not JsObject)
                throw TypeError("Expected a MouseEventInit dictionary");
            var evt = new DomMouseEvent(type, Option(options, "bubbles"), Option(options, "cancelable"))
            {
                Prototype = prototype, Composed = Option(options, "composed")
            };
            evt.SetMouseFields((name, _) => (options.Data as JsObject)?.Get(name) ?? JsValue.Undefined);
            return JsValue.From(evt);
        }, prototype);
        Method(prototype, "initMouseEvent", 1, (receiver, args) =>
        {
            var evt = Mouse(receiver);
            if (evt.Dispatching) return JsValue.Undefined;
            evt.Initialize(args);
            evt.SetMouseFields((_, index) => index < 0 ? JsValue.Undefined : Arg(args, index));
            return JsValue.Undefined;
        });
        Accessor(prototype, "view", e => Mouse(e).View);
        Accessor(prototype, "detail", e => JsValue.From(Mouse(e).ClickCount));
        Accessor(prototype, "screenX", e => JsValue.From(Mouse(e).ScreenX));
        Accessor(prototype, "screenY", e => JsValue.From(Mouse(e).ScreenY));
        foreach (var key in new[] { "clientX", "x", "pageX" }) Accessor(prototype, key, e => JsValue.From(Mouse(e).ClientX));
        foreach (var key in new[] { "clientY", "y", "pageY" }) Accessor(prototype, key, e => JsValue.From(Mouse(e).ClientY));
        Accessor(prototype, "button", e => JsValue.From(Mouse(e).Button));
        Accessor(prototype, "buttons", e => JsValue.From(Mouse(e).Buttons));
        Accessor(prototype, "which", e => JsValue.From(Mouse(e).Button + 1));
        Accessor(prototype, "relatedTarget", e => Mouse(e).RelatedTarget);
        Accessor(prototype, "ctrlKey", e => JsValue.From(Mouse(e).Ctrl));
        Accessor(prototype, "altKey", e => JsValue.From(Mouse(e).Alt));
        Accessor(prototype, "shiftKey", e => JsValue.From(Mouse(e).Shift));
        Accessor(prototype, "metaKey", e => JsValue.From(Mouse(e).Meta));
        Method(prototype, "getModifierState", 1, (e, args) => JsValue.From(Arg(args, 0).ToJsString() switch
        {
            "Control" => Mouse(e).Ctrl, "Alt" => Mouse(e).Alt, "Shift" => Mouse(e).Shift, "Meta" => Mouse(e).Meta,
            _ => false
        }));
    }

    private void BindErrorEvent()
    {
        var prototype = new JsObject { Prototype = _eventPrototype };
        static DomErrorEvent Get(JsValue value) => value.Data as DomErrorEvent ?? throw TypeError("Expected an ErrorEvent");
        Accessor(prototype, "message", e => JsValue.From(Get(e).Message));
        Accessor(prototype, "filename", e => JsValue.From(Get(e).Filename));
        Accessor(prototype, "lineno", e => JsValue.From(Get(e).Line));
        Accessor(prototype, "colno", e => JsValue.From(Get(e).Column));
        Accessor(prototype, "error", e => Get(e).Error);
        Constructor("ErrorEvent", 1, args =>
        {
            var type = RequiredEventType(args);
            var options = Arg(args, 1);
            if (options.Type is not (JsType.Undefined or JsType.Null) && options.Data is not JsObject)
                throw TypeError("Expected an ErrorEventInit dictionary");
            JsValue Read(string key) => (options.Data as JsObject)?.Get(key) ?? JsValue.Undefined;
            return JsValue.From(new DomErrorEvent(type, Option(options, "bubbles"), Option(options, "cancelable"))
            {
                Prototype = prototype,
                Column = UnsignedLong(Read("colno")),
                Error = Read("error") is { Type: not JsType.Undefined } error ? error : JsValue.Null,
                Filename = Read("filename") is { Type: not JsType.Undefined } file ? file.ToJsString() : "",
                Line = UnsignedLong(Read("lineno")),
                Message = Read("message") is { Type: not JsType.Undefined } message ? message.ToJsString() : ""
            });
        }, prototype);

        static double UnsignedLong(JsValue value)
        {
            var number = value.ToNumber();
            return double.IsFinite(number) ? unchecked((uint)(long)(number % 4294967296d)) : 0;
        }
    }

    private void BindListeners(JsObject target)
    {
        Method(target, "addEventListener", 2, (receiver, args) =>
        {
            var owner = ListenerTarget(receiver);
            if (Arg(args, 1).Data is not JsObject callback) return JsValue.Undefined;
            var type = Arg(args, 0).ToJsString();
            var options = Arg(args, 2);
            var capture = options.Data is JsObject ? Option(options, "capture") : options.ToBoolean();
            var byType = _listeners.GetOrCreateValue(owner);
            if (!byType.TryGetValue(type, out var list)) byType.Add(type, list = []);
            if (!list.Any(entry => ReferenceEquals(entry.Callback, callback) && entry.Capture == capture))
                list.Add(new Listener(callback, capture, Option(options, "once"), Option(options, "passive")));
            if (owner is MediaQueryList query && type == "change") ObserveMedia(query);
            return JsValue.Undefined;
        });
        Method(target, "removeEventListener", 2, (receiver, args) =>
        {
            var owner = ListenerTarget(receiver);
            var options = Arg(args, 2);
            var capture = options.Data is JsObject ? Option(options, "capture") : options.ToBoolean();
            if (_listeners.TryGetValue(owner, out var types) && types.TryGetValue(Arg(args, 0).ToJsString(), out var list) &&
                list.Find(entry => ReferenceEquals(entry.Callback, Arg(args, 1).Data) && entry.Capture == capture) is { } entry)
                Remove(list, entry);
            if (owner is MediaQueryList query) ObserveMedia(query);
            return JsValue.Undefined;
        });
        Method(target, "dispatchEvent", 1, (receiver, args) => JsValue.From(Dispatch(ListenerTarget(receiver), Event(Arg(args, 0)))));
    }

    private JsObject ListenerTarget(JsValue value) => value.Data is NodeObject or StandaloneEventTarget or AbortSignal or MessagePort
        ? (JsObject)value.Data : value.Type == JsType.Undefined || ReferenceEquals(value.Data, _window) ? _window : throw TypeError("Expected an event target");

    private static string RequiredEventType(JsValue[] args) => args.Length != 0 ? args[0].ToJsString() : throw TypeError("Expected an event type");
    private class StandaloneEventTarget : JsObject
    {
        public override string HostObjectTag => "EventTarget";
    }

    private DomEvent NewEvent(string type, bool bubbles, bool cancelable, bool trustedUserActivation = false) =>
        new(type, bubbles, cancelable) { Prototype = _eventPrototype, TrustedUserActivation = trustedUserActivation };
    private static DomEvent Event(JsValue value) => value.Data as DomEvent ?? throw TypeError("Expected an Event");
    private static bool Option(JsValue options, string name) => options.Data is JsObject obj && obj.Get(name).ToBoolean();

    private void DispatchImageEvent(AngleSharp.Dom.IElement image, bool loaded) =>
        Dispatch(GetWrapper(image), NewEvent(loaded ? "load" : "error", bubbles: false, cancelable: false));

    public void DispatchMouseBoundary(IElement target, string type, IElement? relatedTarget, double x, double y)
    {
        var bubbles = type is "mouseout" or "mouseover";
        var evt = new DomMouseEvent(type, bubbles, cancelable: bubbles)
        {
            Prototype = _mouseEventPrototype, RelatedTarget = Wrap(relatedTarget), ClientX = x, ClientY = y
        };
        DispatchHostEvent(GetWrapper(target), evt);
        _dedicatedJs?.DispatchMouseBoundary(target, type, relatedTarget, x, y);
    }

    private bool DispatchHostEvent(JsObject target, DomEvent evt)
    {
        if (_page.Lifetime.IsCancellationRequested) return true;
        BeginIndependentCheckpoint();
        var result = Dispatch(target, evt);
        if (_dispatchDepth == 0)
        {
            DrainJobs(evt.Type);
            _page.PublishChanges();
        }
        return result;
    }

    private JsValue _currentEvent = JsValue.Undefined;
    private bool _openedWindowDuringActivation;

    private bool Dispatch(JsObject target, DomEvent evt)
    {
        if (evt.Dispatching || evt.Type.Length == 0) throw TypeError("Event is not dispatchable");
        if (_dispatchDepth >= 64) throw TypeError("Event dispatch depth exceeded");
        var path = new List<JsObject> { target };
        if (target is NodeObject wrapper)
        {
            for (var node = wrapper.Node.Parent; node is not null; node = node.Parent)
                path.Add(GetWrapper(node));
            // Document's event parent is null for load: a subresource load must
            // not start Window load handlers (including capturing listeners).
            if (evt.Type != "load" && ReferenceEquals(((NodeObject)path[^1]).Node, _page.Document)) path.Add(_window);
        }
        evt.Target = JsValue.From(target);
        evt.Dispatching = true;
        var previousEvent = _currentEvent;
        _currentEvent = JsValue.From(evt);
        _dispatchDepth++;
        if (evt.TrustedUserActivation && _trustedUserActivationDepth++ == 0) _openedWindowDuringActivation = false;
        try
        {
            for (var i = path.Count - 1; i > 0 && !evt.Stopped; i--)
                InvokeListeners(path[i], evt, 1, true);
            if (!evt.Stopped)
            {
                var targetListeners = Snapshot(target, evt.Type);
                InvokeListeners(target, evt, 2, true, targetListeners);
                if (!evt.Immediate) InvokeListeners(target, evt, 2, false, targetListeners);
            }
            if (evt.Bubbles)
                for (var i = 1; i < path.Count && !evt.Stopped; i++)
                    InvokeListeners(path[i], evt, 3, false);
            return !evt.Prevented;
        }
        finally
        {
            _currentEvent = previousEvent;
            _dispatchDepth--;
            if (evt.TrustedUserActivation) _trustedUserActivationDepth--;
            evt.Current = JsValue.Null;
            evt.Phase = 0;
            evt.Passive = evt.Stopped = evt.Immediate = evt.Dispatching = false;
        }
    }

    private (List<Listener> List, Listener[] Copy)? Snapshot(JsObject target, string type) =>
        _listeners.TryGetValue(target, out var types) && types.TryGetValue(type, out var list) ? (list, list.ToArray()) : null;

    private void InvokeListeners(JsObject target, DomEvent evt, int phase, bool capture, (List<Listener> List, Listener[] Copy)? snapshot = null)
    {
        evt.Current = JsValue.From(target);
        evt.Phase = phase;
        var arguments = new[] { JsValue.From(evt) };
        var errorKind = evt.Type == "message" ? MessageListenerKind(target) : HtmlScriptErrorKind.Other;
        if ((snapshot ?? Snapshot(target, evt.Type)) is { } listeners)
        {
            foreach (var entry in listeners.Copy)
            {
                if (evt.Immediate) break;
                if (entry.Removed || entry.Capture != capture) continue;
                if (entry.Once) Remove(listeners.List, entry);
                evt.Passive = entry.Passive;
                Run(evt.Type, () =>
                {
                    if (entry.Callback is JsFunction function) _engine.Invoke(function, evt.Current, arguments);
                    else if (entry.Callback.Get("handleEvent").Data is JsFunction handler)
                        _engine.Invoke(handler, JsValue.From(entry.Callback), arguments);
                }, kind: errorKind);
                evt.Passive = false;
            }
        }
        if (!capture && !evt.Immediate)
            Run(evt.Type, () =>
            {
                var name = "on" + evt.Type;
                if (ReadScriptProperty(target, name).Data is not JsFunction handler) return;
                // Only Window's onerror IDL handler uses the legacy five-argument signature.
                // Event listeners (and ordinary/resource error events) receive the Event object.
                if (ReferenceEquals(target, _window) && evt is DomErrorEvent error && evt.Type == "error")
                {
                    if (_engine.Invoke(handler, evt.Current, [JsValue.From(error.Message), JsValue.From(error.Filename),
                            JsValue.From(error.Line), JsValue.From(error.Column), error.Error]).Equals(JsValue.From(true)) && evt.Cancelable)
                        evt.Prevented = true;
                }
                else if (_engine.Invoke(handler, evt.Current, arguments).Equals(JsValue.From(false)) && evt.Cancelable)
                    evt.Prevented = true;
            }, kind: errorKind);
    }

    private static void Remove(List<Listener> list, Listener entry)
    {
        entry.Removed = true;
        list.Remove(entry);
    }

    private sealed class Listener(JsObject callback, bool capture, bool once, bool passive)
    {
        public JsObject Callback { get; } = callback;
        public bool Capture { get; } = capture;
        public bool Once { get; } = once;
        public bool Passive { get; } = passive;
        public bool Removed { get; set; }
    }

    private sealed class DomMouseEvent(string type, bool bubbles, bool cancelable) : DomEvent(type, bubbles, cancelable)
    {
        public override string HostObjectTag => "MouseEvent";
        public JsValue View = JsValue.Null, RelatedTarget = JsValue.Null;
        public double ClickCount, Button, Buttons;
        public double ScreenX, ScreenY, ClientX, ClientY;
        public bool Ctrl, Alt, Shift, Meta;

        // Both APIs use the same conversions. The index is the legacy initMouseEvent argument position.
        public void SetMouseFields(Func<string, int, JsValue> read)
        {
            static JsValue OrNull(JsValue value) => value.Type == JsType.Undefined ? JsValue.Null : value;
            static int Integer(JsValue value) => unchecked((int)DomUnsignedLong(value));
            View = OrNull(read("view", 3));
            ClickCount = Integer(read("detail", 4));
            ScreenX = Integer(read("screenX", 5));
            ScreenY = Integer(read("screenY", 6));
            ClientX = Integer(read("clientX", 7));
            ClientY = Integer(read("clientY", 8));
            Ctrl = read("ctrlKey", 9).ToBoolean();
            Alt = read("altKey", 10).ToBoolean();
            Shift = read("shiftKey", 11).ToBoolean();
            Meta = read("metaKey", 12).ToBoolean();
            Button = unchecked((short)Integer(read("button", 13)));
            RelatedTarget = OrNull(read("relatedTarget", 14));
            Buttons = unchecked((ushort)Integer(read("buttons", -1)));
        }
    }

    private sealed class DomErrorEvent(string type, bool bubbles, bool cancelable) : DomEvent(type, bubbles, cancelable)
    {
        public required string Message { get; init; }
        public required string Filename { get; init; }
        public double Line { get; init; }
        public double Column { get; init; }
        public JsValue Error { get; init; }
    }

    private class DomEvent(string type, bool bubbles, bool cancelable) : JsObject
    {
        public long CreatedAt { get; } = Stopwatch.GetTimestamp();
        public string Type { get; internal set; } = type;
        public bool Bubbles { get; internal set; } = bubbles;
        public bool Cancelable { get; internal set; } = cancelable;
        public bool Composed { get; init; }

        public void Initialize(JsValue[] args)
        {
            Type = RequiredEventType(args);
            Bubbles = Arg(args, 1).ToBoolean();
            Cancelable = Arg(args, 2).ToBoolean();
            Target = JsValue.Null;
            Stopped = Immediate = Prevented = TrustedUserActivation = false;
        }

        public JsValue? Detail { get; init; }
        public JsValue OldState { get; init; } = JsValue.From("");
        public JsValue NewState { get; init; } = JsValue.From("");
        public JsValue Source { get; init; } = JsValue.Null;
        public JsValue Target = JsValue.Null;
        public JsValue Current = JsValue.Null;
        public int Phase;
        public bool Dispatching, Stopped, Immediate, Prevented, Passive, TrustedUserActivation;
    }
}
