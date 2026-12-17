using AngleSharp.Dom;
using ShoneJs.Runtime;

namespace ShoneHtml;

internal sealed partial class HtmlScriptHost
{
    private sealed class ScriptMutationObserver(JsFunction callback) : JsObject
    {
        public JsFunction Callback { get; } = callback;
        public MutationObserver Native { get; set; } = null!;
        public List<IMutationRecord> Pending { get; } = [];
        public bool DeliveryPosted { get; set; }
        public bool Disposed { get; set; }
    }

    private readonly HashSet<ScriptMutationObserver> _mutationObservers = [];

    private void BindMutationObserver()
    {
        var prototype = NewObject();
        Constructor("MutationObserver", 1, args =>
        {
            if (Arg(args, 0).Data is not JsFunction callback)
                throw TypeError("MutationObserver callback must be a function");
            var observer = new ScriptMutationObserver(callback) { Prototype = prototype };
            observer.Native = new MutationObserver((records, _) => QueueMutationRecords(observer, records));
            return JsValue.From(observer);
        }, prototype);

        static ScriptMutationObserver Observer(JsValue receiver) => receiver.Data as ScriptMutationObserver
            ?? throw TypeError("Expected a MutationObserver receiver");

        Method(prototype, "observe", 2, (receiver, args) =>
        {
            var observer = Observer(receiver);
            if (observer.Disposed) throw TypeError("MutationObserver has been disposed");
            var target = Node(Arg(args, 0));
            var options = Arg(args, 1).Data as JsObject ?? throw TypeError("MutationObserver options must be an object");
            if (!ReferenceEquals(target is IDocument document ? document : target.Owner, _page.Document))
                throw TypeError("MutationObserver target belongs to another document");

            bool? OptionalBoolean(string name)
            {
                var value = ReadScriptProperty(options, name);
                return value.Type == JsType.Undefined ? null : value.ToBoolean();
            }

            var childList = OptionalBoolean("childList");
            var subtree = OptionalBoolean("subtree") ?? false;
            var attributes = OptionalBoolean("attributes");
            var characterData = OptionalBoolean("characterData");
            var attributeOldValue = OptionalBoolean("attributeOldValue");
            var characterDataOldValue = OptionalBoolean("characterDataOldValue");
            var filterValue = ReadScriptProperty(options, "attributeFilter");
            string[]? filter = null;
            if (filterValue.Type != JsType.Undefined && filterValue.Type != JsType.Null)
            {
                if (filterValue.Data is not JsObject array || ReadScriptProperty(array, "length").ToNumber() is not (>= 0 and <= 4096) )
                    throw TypeError("Invalid attributeFilter");
                filter = Enumerable.Range(0, (int)ReadScriptProperty(array, "length").ToNumber())
                    .Select(i => ReadScriptProperty(array, i.ToString()).ToJsString()).ToArray();
            }

            if (attributeOldValue == true || filter is not null)
            {
                if (attributes == false) throw TypeError("attributeOldValue and attributeFilter require attributes");
                attributes = true;
            }
            if (characterDataOldValue == true)
            {
                if (characterData == false) throw TypeError("characterDataOldValue requires characterData");
                characterData = true;
            }
            if (childList != true && attributes != true && characterData != true)
                throw TypeError("At least one mutation type must be observed");

            observer.Native.Connect(target, childList == true, subtree, attributes, characterData,
                attributeOldValue, characterDataOldValue, filter);
            _mutationObservers.Add(observer);
            return JsValue.Undefined;
        });
        Method(prototype, "disconnect", 0, (receiver, _) =>
        {
            var observer = Observer(receiver);
            observer.Native.Disconnect();
            _mutationObservers.Remove(observer);
            observer.Pending.Clear();
            observer.DeliveryPosted = false;
            return JsValue.Undefined;
        });
        Method(prototype, "takeRecords", 0, (receiver, _) =>
        {
            var observer = Observer(receiver);
            observer.Pending.AddRange(observer.Native.Flush());
            var records = ToMutationRecords(observer.Pending);
            observer.Pending.Clear();
            return JsValue.From(records);
        });
    }

    private void QueueMutationRecords(ScriptMutationObserver observer, IMutationRecord[] records)
    {
        if (observer.Disposed || records.Length == 0) return;
        observer.Pending.AddRange(records);
        observer.DeliveryPosted = true;
    }

    private void FlushMutationObservers(string source)
    {
        foreach (var observer in _mutationObservers.ToArray())
            if (!observer.Disposed)
            {
                var records = observer.Native.Flush().ToArray();
                if (records.Length != 0) QueueMutationRecords(observer, records);
            }
        foreach (var observer in _mutationObservers.ToArray())
        {
            if (!observer.DeliveryPosted) continue;
            observer.DeliveryPosted = false;
            if (observer.Disposed || observer.Pending.Count == 0) continue;
            var batch = observer.Pending.ToArray();
            observer.Pending.Clear();
            var self = JsValue.From(observer);
            Run($"{source} MutationObserver", () => _engine.Invoke(observer.Callback, self, [JsValue.From(ToMutationRecords(batch)), self]));
        }
    }

    private JsArray ToMutationRecords(IEnumerable<IMutationRecord> records)
    {
        var result = NewArray();
        foreach (var record in records)
        {
            var item = NewObject();
            item.DefineOwnProperty("type", PropertyDescriptor.Data(JsValue.From(record.Type), enumerable: true));
            item.DefineOwnProperty("target", PropertyDescriptor.Data(Wrap(record.Target), enumerable: true));
            var added = NewArray();
            foreach (var node in record.Added) added.Add(Wrap(node));
            item.DefineOwnProperty("addedNodes", PropertyDescriptor.Data(JsValue.From(added), enumerable: true));
            var removed = NewArray();
            foreach (var node in record.Removed) removed.Add(Wrap(node));
            item.DefineOwnProperty("removedNodes", PropertyDescriptor.Data(JsValue.From(removed), enumerable: true));
            item.DefineOwnProperty("previousSibling", PropertyDescriptor.Data(Wrap(record.PreviousSibling), enumerable: true));
            item.DefineOwnProperty("nextSibling", PropertyDescriptor.Data(Wrap(record.NextSibling), enumerable: true));
            item.DefineOwnProperty("attributeName", PropertyDescriptor.Data(NullableString(record.AttributeName), enumerable: true));
            item.DefineOwnProperty("attributeNamespace", PropertyDescriptor.Data(NullableString(record.AttributeNamespace), enumerable: true));
            item.DefineOwnProperty("oldValue", PropertyDescriptor.Data(NullableString(record.PreviousValue), enumerable: true));
            result.Add(JsValue.From(item));
        }
        return result;
    }

    private void DisposeMutationObservers()
    {
        foreach (var observer in _mutationObservers)
        {
            observer.Native.Disconnect();
            observer.Pending.Clear();
            observer.Disposed = true;
        }
        _mutationObservers.Clear();
    }
}
