using ShoneJs.Runtime;

namespace ShoneHtml;

internal sealed partial class HtmlScriptHost
{
    private sealed class MessagePort : JsObject
    {
        public MessagePort? Peer;
        public JsValue Handler = JsValue.Null;
        public readonly Queue<JsValue> Waiting = new();
        public bool Started, Closed;
    }

    private int _waitingMessages;

    private sealed class BroadcastChannel(string name) : StandaloneEventTarget
    {
        public string Name { get; } = name;
        public bool Closed;
    }

    // Only communicate within this realm. Never share host objects across pages or origins.
    private void BindBroadcastChannel()
    {
        var prototype = new JsObject { Prototype = _eventTargetPrototype };
        var channels = new List<BroadcastChannel>();
        static BroadcastChannel Channel(JsValue value) => value.Data as BroadcastChannel ?? throw TypeError("Expected a BroadcastChannel");
        Constructor("BroadcastChannel", 1, args =>
        {
            if (args.Length == 0) throw TypeError("Expected a channel name");
            if (channels.Count >= 1024) throw BudgetError("Page broadcast channel limit exceeded");
            var channel = new BroadcastChannel(args[0].ToJsString()) { Prototype = prototype };
            channels.Add(channel);
            return JsValue.From(channel);
        }, prototype);
        Accessor(prototype, "name", e => JsValue.From(Channel(e).Name));
        Method(prototype, "close", 0, (e, _) =>
        {
            var channel = Channel(e);
            channel.Closed = true;
            channels.Remove(channel);
            return JsValue.Undefined;
        });
        Method(prototype, "postMessage", 1, (e, args) =>
        {
            if (args.Length == 0) throw TypeError("Expected a message");
            var sender = Channel(e);
            if (sender.Closed) throw new JsException(NewDomException("InvalidStateError", "Channel is closed"));
            var data = SnapshotMessage(args[0]);
            var origin = _window.Get("origin").ToJsString();
            foreach (var target in channels)
                if (target != sender && target.Name == sender.Name) QueueMessage(target, data, origin);
            return JsValue.Undefined;
        });
    }

    private void BindMessaging()
    {
        BindBroadcastChannel();
        _window.DefineOwnProperty("onmessage", PropertyDescriptor.Data(JsValue.Null, writable: true, configurable: true));
        Global("postMessage", 1, (_, args) =>
        {
            if (MatchesWindowMessageOrigin(Arg(args, 1)))
                QueueMessage(_window, SnapshotMessage(Arg(args, 0)), _window.Get("origin").ToJsString());
            return JsValue.Undefined;
        });

        var portPrototype = new JsObject { Prototype = _eventTargetPrototype };
        Constructor("MessagePort", 0, _ => throw TypeError("Illegal constructor"), portPrototype);
        var channelPrototype = NewObject();
        Constructor("MessageChannel", 0, _ =>
        {
            var first = new MessagePort { Prototype = portPrototype };
            var second = new MessagePort { Prototype = portPrototype, Peer = first };
            first.Peer = second;
            var channel = new JsObject { Prototype = channelPrototype };
            channel.DefineOwnProperty("port1", PropertyDescriptor.Data(JsValue.From(first)));
            channel.DefineOwnProperty("port2", PropertyDescriptor.Data(JsValue.From(second)));
            return JsValue.From(channel);
        }, channelPrototype);

        static MessagePort Port(JsValue value) => value.Data as MessagePort ?? throw TypeError("Expected a MessagePort");
        Accessor(portPrototype, "onmessage", e => Port(e).Handler, (e, value) =>
        {
            var port = Port(e);
            port.Handler = value.Data is JsFunction ? value : JsValue.Null;
            if (value.Data is JsFunction) Start(port);
        });
        Method(portPrototype, "start", 0, (e, _) => { Start(Port(e)); return JsValue.Undefined; });
        Method(portPrototype, "close", 0, (e, _) =>
        {
            var port = Port(e);
            port.Closed = true;
            if (port.Peer is { } peer) peer.Peer = null;
            port.Peer = null;
            _waitingMessages -= port.Waiting.Count;
            port.Waiting.Clear();
            return JsValue.Undefined;
        });
        Method(portPrototype, "postMessage", 1, (e, args) =>
        {
            if (Port(e).Peer is not { } target) return JsValue.Undefined;
            var data = SnapshotMessage(Arg(args, 0));
            if (target.Started) QueueMessage(target, data);
            else if (!target.Closed)
            {
                if (_waitingMessages >= 1024) throw BudgetError("Page message queue limit exceeded");
                target.Waiting.Enqueue(data);
                _waitingMessages++;
            }
            return JsValue.Undefined;
        });

        void Start(MessagePort port)
        {
            port.Started = true;
            while (port.Waiting.TryDequeue(out var data))
            {
                _waitingMessages--;
                QueueMessage(port, data);
            }
        }
    }

    private HtmlScriptErrorKind MessageListenerKind(JsObject target) => target switch
    {
        MessagePort => HtmlScriptErrorKind.MessagePortListener,
        _ when ReferenceEquals(target, _window) => HtmlScriptErrorKind.WindowMessageListener,
        _ => HtmlScriptErrorKind.Other
    };

    private bool MatchesWindowMessageOrigin(JsValue destination)
    {
        if (destination.Data is JsObject options) destination = options.Get("targetOrigin");
        var expected = destination.Type == JsType.Undefined ? "/" : destination.ToJsString();
        if (expected is "*" or "/") return true;
        if (!Uri.TryCreate(expected, UriKind.Absolute, out var address)) throw TypeError("Invalid target origin");
        return _page.Address is { } current && HtmlResources.SameOrigin(current, address);
    }

    private void PostFrameWindowMessage(FrameWindowObject target, JsValue[] args)
    {
        if (!IsFrameWindowActive(target) || !MatchesWindowMessageOrigin(Arg(args, 1))) return;
        QueueMessage(target, SnapshotMessage(Arg(args, 0)), _window.Get("origin").ToJsString());
    }

    private void QueueMessage(JsObject target, JsValue data, string origin = "") =>
        PostTask(target is MessagePort ? "MessagePort message" : "Window message", () =>
        {
            if (target is MessagePort { Closed: true } or BroadcastChannel { Closed: true } ||
                target is FrameWindowObject frame && !IsFrameWindowActive(frame)) return;
            if (target is BroadcastChannel) data = SnapshotMessage(data);
            var evt = NewEvent("message", false, false);
            evt.DefineOwnProperty("data", PropertyDescriptor.Data(data));
            evt.DefineOwnProperty("origin", PropertyDescriptor.Data(JsValue.From(origin)));
            evt.DefineOwnProperty("source", PropertyDescriptor.Data(target == _window || target is FrameWindowObject ? JsValue.From(_window) : JsValue.Null));
            evt.DefineOwnProperty("ports", PropertyDescriptor.Data(JsValue.From(NewArray())));
            Dispatch(target, evt);
        }, MessageListenerKind(target));

    // Snapshot ordinary data without exposing a live sender-side object to a later task.
    private JsValue SnapshotMessage(JsValue value)
    {
        var copies = new Dictionary<JsObject, JsObject>(ReferenceEqualityComparer.Instance);
        var remaining = BrowserOptions?.MaximumDocumentNodes ?? 20_000;
        return Copy(value, 0);

        JsValue Copy(JsValue item, int depth)
        {
            if (--remaining < 0 || depth > 64) throw BudgetError("Message size or depth limit exceeded");
            if (item.Data is not JsObject source) return item;
            if (source is JsFunction or MessagePort or BroadcastChannel or NodeObject or FrameWindowObject || source == _window)
                throw new JsException(Error("DataCloneError", "Cannot clone message value"));
            if (copies.TryGetValue(source, out var copy)) return JsValue.From(copy);
            copy = source is JsArray ? NewArray() : NewObject();
            copies.Add(source, copy);
            foreach (var key in source.OwnPropertyKeys())
                if (source.GetOwnProperty(key)?.Enumerable == true)
                    copy.DefineOwnProperty(key, PropertyDescriptor.Data(Copy(source.Get(key), depth + 1), writable: true, enumerable: true, configurable: true));
            return JsValue.From(copy);
        }
    }
}
