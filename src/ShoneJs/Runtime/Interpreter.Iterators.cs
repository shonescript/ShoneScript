// Copyright (c) 2026 Shone
// SPDX-License-Identifier: MIT

using System.Globalization;
using ShoneJs.Parsing;

namespace ShoneJs.Runtime;

public sealed partial class Interpreter
{
    private JsObject _iteratorPrototype = null!;
    private JsValue _arrayValues;

    private void InstallIterators()
    {
        _iteratorPrototype = GetGlobal("Iterator").ObjectValue!.Get("prototype").ObjectValue!;
        Define(_iteratorPrototype, new JsPropertyKey(JsSymbol.Iterator), 0, (receiver, _) => receiver);
        _generatorPrototype.Prototype = _iteratorPrototype;
        Define(_generatorPrototype, "next", 1, (receiver, args) => RunGuarded(() => ResumeGenerator(receiver, args, ResumeKind.Next)));
        Define(_generatorPrototype, "return", 1, (receiver, args) => RunGuarded(() => ResumeGenerator(receiver, args, ResumeKind.Return)));
        Define(_generatorPrototype, "throw", 1, (receiver, args) => RunGuarded(() => ResumeGenerator(receiver, args, ResumeKind.Throw)));
        Define(_arrayPrototype, "values", 0, (receiver, _) => ArrayIterator(receiver, "values"));
        Define(_arrayPrototype, "keys", 0, (receiver, _) => ArrayIterator(receiver, "keys"));
        Define(_arrayPrototype, "entries", 0, (receiver, _) => ArrayIterator(receiver, "entries"));
        _arrayValues = _arrayPrototype.Get("values");
        _arrayPrototype.DefineOwnProperty(new JsPropertyKey(JsSymbol.Iterator), _arrayPrototype.GetOwnProperty("values")!);
        Define(GetGlobal("Array").ObjectValue!, "from", 1, (_, args) => RunGuarded(() => ArrayFrom(args)));
        Define(GetGlobal("String").ObjectValue!.Get("prototype").ObjectValue!, new JsPropertyKey(JsSymbol.Iterator), 0, (receiver, _) =>
        {
            if (AbstractOperations.IsNullish(receiver)) throw JsException.TypeError("Invalid string iterator receiver");
            var text = AbstractOperations.ToPrimitive(receiver, preferString: true).ToJsString();
            var index = 0;
            return NativeIterator(() =>
            {
                if (index >= text.Length) return null;
                var start = index;
                index += char.IsSurrogatePair(text, start) ? 2 : 1;
                return JsValue.From(text[start..index]);
            });
        });

        void Define(JsObject target, JsPropertyKey key, int arity, Func<JsValue, JsValue[], JsValue> call)
        {
            var method = new JsFunction(call, arity) { Prototype = _objectPrototype };
            var name = key.IsSymbol ? "[Symbol.iterator]" : key.String!;
            method.DefineOwnProperty("name", PropertyDescriptor.Data(JsValue.From(name), configurable: true));
            target.DefineOwnProperty(key, PropertyDescriptor.Data(JsValue.From(method), writable: true, configurable: true));
        }
    }

    private JsValue NativeIterator(Func<JsValue?> advance)
    {
        var iterator = new JsObject { Prototype = _iteratorPrototype };
        var done = false;
        var next = new JsFunction((receiver, _) =>
        {
            if (!ReferenceEquals(receiver.Data, iterator)) throw JsException.TypeError("Invalid iterator receiver");
            ConsumeStep();
            var item = done ? null : advance();
            done = !item.HasValue;
            return IteratorResult(item ?? JsValue.Undefined, done);
        });
        iterator.DefineOwnProperty("next", PropertyDescriptor.Data(JsValue.From(next), writable: true, configurable: true));
        return JsValue.From(iterator);
    }

    private JsValue ArrayIterator(JsValue receiver, string kind)
    {
        var obj = _primitives.ToObject(receiver, _objectPrototype);
        long index = 0;
        return NativeIterator(() =>
        {
            if (!(index < Math.Truncate(AbstractOperations.ToPrimitive(obj.Get("length")).ToNumber()))) return null;
            var key = index++;
            if (kind == "keys") return JsValue.From((double)key);
            var value = obj.Get(key.ToString(CultureInfo.InvariantCulture));
            if (kind == "values") return value;
            var pair = new JsArray { Prototype = _arrayPrototype };
            pair.Add(JsValue.From((double)key));
            pair.Add(value);
            return JsValue.From(pair);
        });
    }

    private JsValue ArrayFrom(JsValue[] args)
    {
        var source = args.Length > 0 ? args[0] : JsValue.Undefined;
        var mapper = args.Length > 1 && args[1].Type != JsType.Undefined
            ? args[1].Data as JsFunction ?? throw JsException.TypeError("Array.from mapper is not callable") : null;
        var receiver = args.Length > 2 ? args[2] : JsValue.Undefined;
        var result = new JsArray { Prototype = _arrayPrototype };
        void Add(JsValue item) => result.Add(mapper is null ? item : mapper.Call(receiver, [item, JsValue.From((double)result.ArrayLength)]));
        var method = MemberReference(source, JsValue.From(JsSymbol.Iterator)).Read();
        if (!AbstractOperations.IsNullish(method)) ConsumeIterable(source, Add, method);
        else
        {
            var obj = _primitives.ToObject(source, _objectPrototype);
            var length = Math.Truncate(AbstractOperations.ToPrimitive(obj.Get("length")).ToNumber());
            if (length > uint.MaxValue) throw JsException.RangeError("Invalid array length");
            for (long i = 0; i < length; i++)
            {
                ConsumeIteration();
                Add(obj.Get(i.ToString(CultureInfo.InvariantCulture)));
            }
        }
        return JsValue.From(result);
    }

    private JsValue IteratorResult(JsValue value, bool done)
    {
        var result = new JsObject { Prototype = _objectPrototype };
        result.DefineOwnProperty("value", PropertyDescriptor.Data(value, writable: true, enumerable: true, configurable: true));
        result.DefineOwnProperty("done", PropertyDescriptor.Data(JsValue.From(done), writable: true, enumerable: true, configurable: true));
        return JsValue.From(result);
    }

    private IteratorRecord GetIterator(JsValue source, JsValue? method = null)
    {
        var factory = method ?? MemberReference(source, JsValue.From(JsSymbol.Iterator)).Read();
        if (factory.Data is not JsFunction create) throw JsException.TypeError("Value is not iterable");
        var iterator = create.Call(source, []).ObjectValue ?? throw JsException.TypeError("Iterator must be an object");
        if (iterator.Get("next").Data is not JsFunction next) throw JsException.TypeError("Iterator.next is not callable");
        return new IteratorRecord(this, iterator, next);
    }

    // Capture next once, but look up return/throw only at the abrupt completion that needs it.
    private sealed class IteratorRecord(Interpreter engine, JsObject iterator, JsFunction next)
    {
        private bool _done;
        public JsFunction? Method(string name)
        {
            var method = iterator.Get(name);
            if (AbstractOperations.IsNullish(method)) return null;
            return method.Data as JsFunction ?? throw JsException.TypeError($"Iterator.{name} is not callable");
        }

        public JsObject Invoke(JsFunction method, JsValue[] args) => method.Call(JsValue.From(iterator), args).ObjectValue
            ?? throw JsException.TypeError("Iterator result must be an object");

        public JsObject Next(JsValue[] args) => Invoke(next, args);

        public bool TryStep(out JsValue value, bool readValue = true)
        {
            value = JsValue.Undefined;
            if (_done) return false;
            // Errors while fetching a step are not consumer failures and do not call return.
            _done = true;
            var result = Next([]);
            if (result.Get("done").ToBoolean()) return false;
            engine.ConsumeIteration();
            if (readValue) value = result.Get("value");
            _done = false;
            return true;
        }

        public void Close(bool throwing = false)
        {
            if (_done) return;
            _done = true;
            try
            {
                if (Method("return") is { } close) Invoke(close, []);
            }
            catch (JsException) when (throwing) { } // The original JS throw takes priority.
        }
    }

    private void ConsumeIterable(JsValue source, Action<JsValue> consume, JsValue? method = null)
    {
        var iterator = GetIterator(source, method);
        while (iterator.TryStep(out var item))
        {
            try { consume(item); }
            catch (JsException) { iterator.Close(throwing: true); throw; }
        }
    }

    private async JsOperation<Completion> ForOf(ForOfStmt loop, bool resumable, IReadOnlyCollection<string>? labels = null)
    {
        var parent = _env;
        try
        {
            PrepareIterationScope(loop.Init, parent);
            var source = resumable ? await EvalAsync(loop.Iterable) : Eval(loop.Iterable);
            _env = parent;
            var iterator = GetIterator(source);
            var result = Completion.Normal(JsValue.Undefined);
            while (iterator.TryStep(out var value))
            {
                Completion completion;
                try
                {
                    BindIteration(loop.Init, value, parent);
                    completion = resumable ? await ExecAsync(loop.Body) : Exec(loop.Body);
                }
                catch (JsException) { iterator.Close(throwing: true); throw; }
                catch (GeneratorReturn) { iterator.Close(); throw; }
                finally { _env = parent; }
                var local = completion.Label is null || labels?.Contains(completion.Label) == true;
                if (completion.Kind == CompletionKind.Continue && local) continue;
                if (completion.IsAbrupt)
                {
                    iterator.Close();
                    return completion.Kind == CompletionKind.Break && local ? result : completion;
                }
                result = completion;
            }
            return result;
        }
        finally { _env = parent; }
    }
}
