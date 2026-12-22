using System.Runtime.CompilerServices;
using Microsoft.ClearScript;
using Microsoft.ClearScript.JavaScript;
using Microsoft.ClearScript.V8;
using ShoneJs.Runtime;
using ShoneJs.Runtime.Builtins;

namespace ShoneHtml;

/// <summary>Projects the shared browser bindings into one trusted V8 realm. The page sees
/// native JavaScript objects and functions, never AngleSharp nodes or the bridge itself.</summary>
internal sealed partial class HtmlV8ScriptHost : IProjectedScriptRuntime
{
    private readonly V8ScriptEngine _engine = new(V8ScriptEngineFlags.HideHostExceptions | V8ScriptEngineFlags.EnableDynamicModuleImports);
    private readonly ScriptObject _bridge;
    private readonly Dictionary<string, JsObject> _prototypes = [];
    private readonly Dictionary<JsFunction, Func<JsValue[], JsValue>> _constructors = [];
    private readonly ConditionalWeakTable<JsObject, ScriptObject> _exports = new();
    private readonly ConditionalWeakTable<JsObject, ScriptObject> _imports = new();
    private readonly CancellationToken _lifetime;
    public JsObject Window { get; } = new();

    public HtmlV8ScriptHost(CancellationToken lifetime)
    {
        _lifetime = lifetime;
        try
        {
            _engine.DisableExtensionMethods = true;
            _engine.EnableRuntimeInterruptPropagation = true;
            _engine.ContinuationCallback = () => !lifetime.IsCancellationRequested && !_executionToken.IsCancellationRequested;
            using var factory = (ScriptObject)_engine.Evaluate("browser-bindings.js", BrowserScriptBindings.Bootstrap);
            _bridge = (ScriptObject)factory.Invoke(false, new Func<JsObject, string, object?, ScriptObject, object?>(Dispatch));
            _imports.Add(Window, (ScriptObject)_bridge.InvokeMethod("window", Window));
        }
        catch
        {
            _engine.Dispose();
            throw;
        }
    }

    public JsObject Prototype(string name)
    {
        if (_prototypes.TryGetValue(name, out var prototype)) return prototype;
        prototype = new JsObject();
        _imports.Add(prototype, (ScriptObject)_bridge.InvokeMethod("prototype", name));
        return _prototypes[name] = prototype;
    }

    public JsValue GetGlobal(string name) => name == "JSON" ? Import(_bridge.GetProperty("json")) : Window.Get(name);
    public void SetGlobal(string name, JsValue value) => Window.Set(name, value);
    public void RegisterConstructor(JsFunction function, Func<JsValue[], JsValue> create) => _constructors.Add(function, create);
    public void InstallBindings()
    {
        DefineProperties(Window, ExportObject(Window));
        _bridge.InvokeMethod("installIterators");
        _bridge.InvokeMethod("installHandlers");
        if (Window.Prototype is { } names) _bridge.InvokeMethod("installWindowNames", ExportObject(names));
    }
    private CancellationToken _executionToken;
    private bool _disposePending;

    public void RunWithCancellation(Action action, CancellationToken token)
    {
        _executionToken = token;
        var registration = token.UnsafeRegister(static engine => ((V8ScriptEngine)engine!).Interrupt(), _engine);
        try
        {
            token.ThrowIfCancellationRequested();
            action();
        }
        finally
        {
            // Wait out any concurrent Interrupt before this realm can run the next script.
            registration.Dispose();
            if (token.IsCancellationRequested) _engine.CancelInterrupt();
            _executionToken = default;
            if (_disposePending) Dispose();
        }
    }

    public void Execute(string documentName, string source) => _engine.Execute(documentName, source);
    public JsValue Invoke(JsFunction function, JsValue receiver, JsValue[] arguments) => function.Call(receiver, arguments);
    public JsValue GetHandler(JsObject target, string name) => Import(ExportObject(target).GetProperty(name));

    public void UpgradeElement(JsObject element, JsFunction constructor, JsObject prototype)
    {
        try { _bridge.InvokeMethod("upgradeElement", ExportObject(element), ExportObject(constructor), ExportObject(prototype)); }
        catch (ScriptEngineException error) { throw new JsException(Import(error.ScriptExceptionAsObject)); }
    }

    public JsValue CreatePromise(out Action<JsValue> resolve, out Action<JsValue> reject)
    {
        using var deferred = (ScriptObject)_bridge.InvokeMethod("defer");
        var fulfill = (ScriptObject)deferred.GetProperty("resolve");
        var fail = (ScriptObject)deferred.GetProperty("reject");
        // Enter through the realm's ordinary JS helper rather than invoking a native
        // V8 promise resolver directly from a nested ClearScript host callback.
        resolve = value => _bridge.InvokeMethod("apply", fulfill, Undefined.Value, Export(value));
        reject = value => _bridge.InvokeMethod("apply", fail, Undefined.Value, Export(value));
        return Import(deferred.GetProperty("promise"));
    }

    public void EnqueueMicrotask(Action action) => _bridge.InvokeMethod("enqueue", action);
    // V8 drains its own microtask queue when the outermost script call returns.
    public void DrainJobs() { }

    public bool BindClampedPixels(JsObject source, TypedArrayBuiltins.ViewObject view)
    {
        if (!_imports.TryGetValue(source, out var script) || script is not IArrayBufferView buffer ||
            buffer.Size != (ulong)view.Length || _bridge.InvokeMethod("isClamped", script) is not true) return false;
        _imports.Add(view, script);
        return true;
    }

    public JsValue CreateUint8Array(byte[] bytes)
    {
        var script = (ScriptObject)_bridge.InvokeMethod("bytes", bytes.Length);
        if (bytes.Length != 0) ((IArrayBufferView)script).WriteBytes(bytes, 0, (ulong)bytes.Length, 0);
        return Import(script);
    }

    public byte[]? ReadBuffer(JsValue source, int maximumLength)
    {
        if (source.Data is not JsObject obj || !_imports.TryGetValue(obj, out var script)) return null;
        if (script is not IArrayBufferView && script is not IArrayBuffer) return null;
        var size = script is IArrayBufferView view ? view.Size : ((IArrayBuffer)script).Size;
        if (size > (ulong)maximumLength) throw new JsException(JsValue.From(new JsError("RangeError", "Byte input exceeds the configured limit")));
        if (size == 0) return [];
        var bytes = new byte[(int)size];
        if (script is IArrayBufferView data) data.ReadBytes(0, size, bytes, 0);
        else ((IArrayBuffer)script).ReadBytes(0, size, bytes, 0);
        return bytes;
    }

    public int Uint8Length(JsValue destination) => Export(destination) is IArrayBufferView view &&
        _bridge.InvokeMethod("isUint8", view) is true ? (int)Math.Min(int.MaxValue, view.Size) : throw new JsException(JsValue.From(new JsError("TypeError", "Destination must be a Uint8Array")));

    public void WriteUint8(JsValue destination, ReadOnlySpan<byte> bytes)
    {
        if (!bytes.IsEmpty) ((IArrayBufferView)Export(destination)!).WriteBytes(bytes, 0, (ulong)bytes.Length, 0);
    }

    public void ReadPixels(JsValue data, Span<byte> bytes)
    {
        if (Export(data) is IArrayBufferView view) view.ReadBytes(0, (ulong)bytes.Length, bytes, 0);
    }

    private object? Dispatch(JsObject target, string operation, object? receiver, ScriptObject args)
    {
        _executionToken.ThrowIfCancellationRequested();
        _lifetime.ThrowIfCancellationRequested();
        try
        {
            if (target is JsFunction function)
            {
                var values = new JsValue[Convert.ToInt32(args.GetProperty("length"))];
                for (var i = 0; i < values.Length; i++) values[i] = Import(args.GetProperty(i));
                var result = operation == "new" ? _constructors[function](values) : function.Call(Import(receiver), values);
                return Export(result);
            }
            // Only objects with computed property names need a Proxy. Ordinary properties
            // (including JS expandos and event handlers) are kept entirely in V8.
            var key = (string)receiver!;
            switch (operation)
            {
                case "get": return Export(target.Get(key));
                case "set": return target.Set(key, Import(args.GetProperty(0)), JsValue.From(target));
                case "delete": return target.Delete(key);
                case "has": return target.HasProperty(key);
                case "descriptor":
                    var property = target.GetOwnProperty(key);
                    return property is null ? Undefined.Value : _bridge.InvokeMethod("descriptor", Export(property.Value ?? target.Get(key)),
                        property.Enumerable == true, property.Writable == true || property.Set?.Data is JsFunction);
                case "keys":
                    var keys = (ScriptObject)_bridge.InvokeMethod("array");
                    int index = 0;
                    foreach (var name in target.OwnPropertyKeys()) keys.SetProperty(index++, name);
                    return keys;
                default: throw new InvalidOperationException("Unknown host operation.");
            }
        }
        catch (JsException error)
        {
            return _bridge.InvokeMethod("failure", Export(error.Value));
        }
    }

    private object? Export(JsValue value) => value.Type switch
    {
        JsType.Undefined => Undefined.Value,
        JsType.Null => null,
        JsType.Object or JsType.Function => ExportObject((JsObject)value.Data!),
        JsType.Boolean or JsType.Number or JsType.String => value.Data,
        _ => value.ToJsString()
    };

    private ScriptObject ExportObject(JsObject obj)
    {
        if (_imports.TryGetValue(obj, out var original)) return original;
        if (_exports.TryGetValue(obj, out var weak) && weak.InvokeMethod("deref") is ScriptObject existing) return existing;
        ScriptObject result;
        if (obj is TypedArrayBuiltins.ViewObject pixels)
        {
            var bytes = pixels.GetClampedBytes();
            result = (ScriptObject)_bridge.InvokeMethod("pixels", bytes.Length);
            ((IArrayBufferView)result).WriteBytes(bytes, 0, (ulong)bytes.Length, 0);
        }
        else if (obj is JsError error)
            result = (ScriptObject)_bridge.InvokeMethod("error", error.Name, error.Message);
        else if (obj is JsFunction fn)
            result = (ScriptObject)_bridge.InvokeMethod("callable", fn, _constructors.ContainsKey(fn),
                ReferenceEquals(fn, Window.Get("HTMLElement").Data));
        else if (obj is JsArray)
            result = (ScriptObject)_bridge.InvokeMethod("array");
        else
            result = (ScriptObject)_bridge.InvokeMethod("object", obj, obj.Prototype is { } p ? ExportObject(p) : null,
                obj is ILiveScriptObject, obj.HostObjectTag);

        // Register before walking descriptors: constructors and prototypes refer to each other.
        _exports.AddOrUpdate(obj, (ScriptObject)_bridge.InvokeMethod("remember", result, obj));
        if (obj is JsFunction { Prototype: JsFunction parent }) _bridge.InvokeMethod("setPrototype", result, ExportObject(parent));
        if (obj is JsError { Prototype: { } errorPrototype }) _bridge.InvokeMethod("setPrototype", result, ExportObject(errorPrototype));
        if (obj is JsError jsError)
        {
            foreach (var key in jsError.OwnPropertyKeys().Where(key => key is not ("name" or "message")))
            {
                var descriptor = jsError.GetOwnProperty(key)!;
                if (descriptor.IsDataDescriptor)
                    _bridge.InvokeMethod("data", result, key, Export(descriptor.Value!.Value), descriptor.Writable == true,
                        descriptor.Enumerable == true, descriptor.Configurable == true);
            }
        }
        else if (obj is not (TypedArrayBuiltins.ViewObject or ILiveScriptObject)) DefineProperties(obj, result);
        return result;
    }

    private void DefineProperties(JsObject source, ScriptObject target)
    {
        foreach (var key in source.OwnPropertyKeys())
        {
            var descriptor = source.GetOwnProperty(key)!;
            if (descriptor.IsDataDescriptor)
                _bridge.InvokeMethod("data", target, key, Export(descriptor.Value!.Value), descriptor.Writable == true,
                    descriptor.Enumerable == true, descriptor.Configurable == true);
            else
                _bridge.InvokeMethod("accessor", target, key, Export(descriptor.Get ?? JsValue.Undefined),
                    Export(descriptor.Set ?? JsValue.Undefined), descriptor.Enumerable == true, descriptor.Configurable == true);
        }
    }

    private JsValue Import(object? value) => value switch
    {
        null => JsValue.Null,
        Undefined => JsValue.Undefined,
        string text => JsValue.From(text),
        bool flag => JsValue.From(flag),
        ScriptObject script => JsValue.From(ImportObject(script)),
        int or double or float or long or uint => JsValue.From(Convert.ToDouble(value)),
        _ => JsValue.Undefined
    };

    private JsObject ImportObject(ScriptObject script)
    {
        var known = _bridge.InvokeMethod("lookup", script);
        if (known is JsObject host) return host;
        if (known is WeakReference<JsObject> reference && reference.TryGetTarget(out var cached)) return cached;
        var kind = ((IJavaScriptObject)script).Kind;
        JsObject obj = kind switch
        {
            JavaScriptObjectKind.Function => new JsFunction((receiver, args) => Call(script, receiver, args)),
            JavaScriptObjectKind.Array => new JsArray(),
            _ => new ScriptRecord(this, script)
        };
        _imports.Add(obj, script);
        _bridge.InvokeMethod("track", script, new WeakReference<JsObject>(obj));
        if (obj is JsArray array)
        {
            var count = Convert.ToInt32(script.GetProperty("length"));
            for (var i = 0; i < count; i++) array.Add(Import(script.GetProperty(i)));
        }
        return obj;
    }

    private JsValue Call(ScriptObject callback, JsValue receiver, JsValue[] arguments)
    {
        var args = new object?[arguments.Length + 2];
        args[0] = callback;
        args[1] = Export(receiver);
        for (var i = 0; i < arguments.Length; i++) args[i + 2] = Export(arguments[i]);
        try { return Import(_bridge.InvokeMethod("apply", args)); }
        catch (ScriptEngineException error) { throw new JsException(Import(error.ScriptExceptionAsObject), error.Message); }
    }

    private sealed class ScriptRecord(HtmlV8ScriptHost runtime, ScriptObject source) : JsObject
    {
        public override JsValue Get(string key, JsValue receiver) => runtime.Import(source.GetProperty(key));
        public override IEnumerable<string> OwnPropertyKeys() => source.PropertyNames;
        public override PropertyDescriptor? GetOwnProperty(string key) =>
            PropertyDescriptor.Data(JsValue.Undefined, enumerable: true);
    }

    public void Dispose()
    {
        // A location change can synchronously stop the page from a host callback.
        // Unwind the outermost V8 call and unregister its interrupt before disposing.
        if (_executionToken.CanBeCanceled)
        {
            _disposePending = true;
            return;
        }
        _bridge.Dispose();
        _engine.Dispose();
    }

}

internal static class BrowserScriptBindings
{
    internal const string Bootstrap = """
        dispatch => {
            const bindings = new WeakMap(), failures = new WeakSet();
            const lookup = bindings.get.bind(bindings), track = bindings.set.bind(bindings);
            const define = Object.defineProperty, apply = Reflect.apply, create = Object.create;
            const setPrototype = Object.setPrototypeOf, NativeProxy = Proxy;
            const {get, set, ownKeys, getOwnPropertyDescriptor, defineProperty, deleteProperty, preventExtensions} = Reflect;
            const NativePromise = Promise, Weak = WeakRef, Bytes = Uint8ClampedArray, Uint8 = Uint8Array;
            const errors = {TypeError, RangeError, SyntaxError, Error};
            function call(host, op, receiver, args) {
                const result = dispatch(host, op, receiver, args);
                if (failures.has(result)) throw result.value;
                return result;
            }
            return {
                json: JSON, lookup, track, setPrototype,
                upgradeElement(element, ctor, prototype) {
                    setPrototype(element, prototype);
                    if (new ctor() !== element) throw new TypeError('Expected an HTMLElement subclass');
                },
                isClamped: value => value instanceof Bytes,
                bytes: length => new Uint8(length),
                isUint8: value => value instanceof Uint8,
                window(host) { track(globalThis, host); return globalThis; },
                installWindowNames(names) {
                    setPrototype(names, Object.getPrototypeOf(globalThis));
                    setPrototype(globalThis, names);
                },
                prototype: name => globalThis[name].prototype,
                remember(obj, host) { track(obj, host); return new Weak(obj); },
                failure(value) { const result = {value}; failures.add(result); return result; },
                error(name, message) {
                    const Ctor = Object.hasOwn(errors, name) ? errors[name] : errors.Error;
                    const error = new Ctor(message); error.name = name; return error;
                },
                data: (obj, key, value, writable, enumerable, configurable) => {
                    define(obj, key, {value, writable, enumerable, configurable});
                },
                accessor: (obj, key, get, set, enumerable, configurable) => {
                    define(obj, key, {get, set, enumerable, configurable});
                },
                callable(host, constructible, htmlElement) {
                    if (constructible) return function(...args) {
                        return call(host, new.target ? 'new' : 'call', this, htmlElement ? [new.target] : args);
                    };
                    return {invoke(...args) { return call(host, 'call', this, args); }}.invoke;
                },
                installHandlers() {
                    // Compile handler content in the page realm, not in the host. Body load
                    // handlers are reflected on Window, not dispatched as a second load.
                    const compile = Function, getAttribute = Element.prototype.getAttribute;
                    const states = new WeakMap();
                    for (const name of Object.getOwnPropertyNames(Element.prototype)) {
                        if (!/^on[a-z]+$/.test(name)) continue;
                        const descriptor = {
                            configurable: true, enumerable: true,
                            get() {
                                const owner = this === globalThis ? (name === 'onload' ? document.body : null) : this;
                                const source = owner && apply(getAttribute, owner, [name]);
                                const key = name === 'onload' && owner === document.body ? globalThis : this;
                                const old = states.get(key)?.[name];
                                if (old && old.source === source) return old.value;
                                if (source == null) return null;
                                const value = compile('event', source);
                                if (!states.has(key)) states.set(key, create(null));
                                states.get(key)[name] = {source, value};
                                return value;
                            },
                            set(value) {
                                const owner = this === globalThis ? (name === 'onload' ? document.body : null) : this;
                                const key = name === 'onload' && owner === document.body ? globalThis : this;
                                if (!states.has(key)) states.set(key, create(null));
                                states.get(key)[name] = {source: owner && apply(getAttribute, owner, [name]),
                                    value: typeof value === 'function' ? value : null};
                            }
                        };
                        define(Element.prototype, name, descriptor);
                        // GlobalEventHandlers is mixed into HTMLElement. Libraries wrap
                        // its own accessors with Object.getOwnPropertyDescriptor.
                        define(HTMLElement.prototype, name, descriptor);
                        // Window already exposes a null onload data property. Replace it so
                        // window.onload and body.onload share the same reflected handler.
                        if (name === 'onload' || !(name in globalThis)) define(globalThis, name, descriptor);
                    }
                },
                installIterators() {
                    define(URLSearchParams.prototype, Symbol.iterator, {value: URLSearchParams.prototype.entries, writable: true, configurable: true});
                    define(Headers.prototype, Symbol.iterator, {value: Headers.prototype.entries, writable: true, configurable: true});
                    for (const proto of [NodeList.prototype, HTMLCollection.prototype, DOMTokenList.prototype, StyleSheetList.prototype, CSSRuleList.prototype])
                        define(proto, Symbol.iterator, {value: Array.prototype.values, writable: true, configurable: true});
                    for (const name of ['entries', 'keys', 'values'])
                        define(NodeList.prototype, name, {value: Array.prototype[name], writable: true, configurable: true});
                },
                descriptor: (value, enumerable, writable) => ({value, enumerable, writable, configurable: true}),
                preventExtensions: obj => Object.preventExtensions(obj),
                isExtensible: obj => Object.isExtensible(obj),
                ownDescriptor: (obj, key) => Object.getOwnPropertyDescriptor(obj, key),
                hasOwn: (obj, key) => Object.hasOwn(obj, key),
                getPrototypeOf: obj => Object.getPrototypeOf(obj),
                setPrototypeOf: (obj, prototype) => Reflect.setPrototypeOf(obj, prototype),
                ownKeys: obj => Object.getOwnPropertyNames(obj),
                defineProperty: (obj, key, descriptor) => Reflect.defineProperty(obj, key, descriptor),
                // Jaunt: simple reads do not need thousands of getters. Before reflection
                // or mutation, put the original descriptors on the actual proxy target.
                computedStyle(host) {
                    const obj = {};
                    let ready = false;
                    function materialize() {
                        if (!ready) { call(host, 'styleProperties', obj, []); ready = true; }
                        return obj;
                    }
                    return new NativeProxy(obj, {
                        get(o, k, receiver) {
                            if (!ready && typeof k === 'string') {
                                const value = call(host, 'get', k, []);
                                if (value !== undefined) return value;
                            }
                            return get(o, k, receiver);
                        },
                        has: (o, k) => k in materialize(),
                        ownKeys: () => ownKeys(materialize()),
                        getOwnPropertyDescriptor: (o, k) => getOwnPropertyDescriptor(materialize(), k),
                        defineProperty: (o, k, d) => defineProperty(materialize(), k, d),
                        set: (o, k, v, r) => set(materialize(), k, v, r),
                        deleteProperty: (o, k) => deleteProperty(materialize(), k),
                        preventExtensions: () => preventExtensions(materialize())
                    });
                },
                object(host, prototype, live, tag) {
                    const obj = create(prototype ?? Object.prototype);
                    if (tag) define(obj, Symbol.toStringTag, {value: tag, configurable: true});
                    if (tag === 'URLSearchParams Iterator' || tag === 'Headers Iterator') define(obj, Symbol.iterator, {value() { return this; }, configurable: true});
                    if (!live) return obj;
                    // Keep expandos, symbols, prototype methods and event handlers in the realm.
                    // Only the legacy named/indexed properties come from the DOM host.
                    if (tag === 'Document' || tag === 'HTMLFormElement' || tag === 'WindowProperties') {
                        const {get, ownKeys, getOwnPropertyDescriptor: own} = Reflect;
                        const descriptor = (o, k) => own(o, k) ?? (typeof k === 'string' &&
                            !(tag === 'WindowProperties' && k in o) ? call(host, 'descriptor', k, []) : undefined);
                        return new Proxy(obj, {
                            get(o, k, receiver) {
                                if (typeof k === 'symbol' || own(o, k) || (tag === 'WindowProperties' && k in o)) return get(o, k, receiver);
                                const named = call(host, 'descriptor', k, []);
                                return named ? named.value : get(o, k, receiver);
                            },
                            has: (o, k) => k in o || !!descriptor(o, k),
                            ownKeys: o => [...new Set([...ownKeys(o), ...call(host, 'keys', '', [])])],
                            getOwnPropertyDescriptor: descriptor
                        });
                    }
                    const indexed = tag === 'NodeList' || tag === 'HTMLCollection' || tag === 'DOMTokenList' ||
                        tag === 'StyleSheetList' || tag === 'CSSRuleList';
                    return new Proxy(obj, {
                        get: (o, k, receiver) => typeof k !== 'string' || (indexed && k in o)
                            ? Reflect.get(o, k, receiver) : call(host, 'get', k, []),
                        set: (o, k, v) => typeof k === 'string' && call(host, 'set', k, [v]),
                        deleteProperty: (o, k) => typeof k !== 'string' || call(host, 'delete', k, []),
                        has: (o, k) => k in o || (typeof k === 'string' && call(host, 'has', k, [])),
                        ownKeys: () => call(host, 'keys', '', []),
                        getOwnPropertyDescriptor(o, k) {
                            return typeof k === 'string' ? call(host, 'descriptor', k, []) : Reflect.getOwnPropertyDescriptor(o, k);
                        }
                    });
                },
                array: () => [], pixels: length => new Bytes(length),
                apply: (fn, receiver, ...args) => apply(fn, receiver, args),
                defer() {
                    let resolve, reject;
                    const promise = new NativePromise((a, b) => {resolve = a; reject = b;});
                    return {promise, resolve, reject};
                },
                // A bound Promise.then still consults the receiver's constructor and
                // Symbol.species. Polyfills may schedule another queueMicrotask on every
                // resolution, creating an infinite feedback loop. Await a primitive via
                // the realm's intrinsic job queue instead, without exposing a promise.
                enqueue: action => { (async () => { await 0; action(); })(); }
            };
        }
        """;
}
