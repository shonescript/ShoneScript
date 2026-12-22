using System.Runtime.CompilerServices;
using ShoneJs.Runtime;
using ShoneJs.Runtime.Builtins;
using Value = Jaunt.JsValue;

namespace ShoneHtml;

/// <summary>One managed Jaunt realm per trusted page. Only opaque handles cross into the binding factory.</summary>
internal sealed partial class HtmlJauntScriptHost : IProjectedScriptRuntime
{
    private readonly Jaunt.JsEngine _engine;
    private readonly CancellationToken _lifetime;
    private readonly Jaunt.JsExecutionOptions _executionOptions;
    private readonly Jaunt.JsCompileOptions _compileOptions;
    internal bool IsFaulted => _engine.IsFaulted;
    private CancellationToken _executionToken;
    private bool _disposePending;
    private bool _bindingsInstalled;
    private string? _currentScriptAddress;
    private readonly Jaunt.JsFunction _bridge;
    private readonly Dictionary<string, JsObject> _prototypes = [];
    private readonly Dictionary<JsFunction, Func<JsValue[], JsValue>> _constructors = [];
    private readonly Dictionary<int, JsObject> _hosts = [];
    private readonly Dictionary<int, WeakReference<JsObject>> _records = [];
    private readonly Queue<Action> _microtasks = new();
    private readonly ConditionalWeakTable<JsObject, Binding> _bindings = new();
    private sealed record Binding(Value Script, bool Weak = false);
    private int _nextId;
    public JsObject Window { get; } = new();

    private static readonly Jaunt.JsScript Bootstrap = Jaunt.JsCompiler.CompileScript("""
        ((factory, codec) => {
            const send = globalThis.__bind;
            delete globalThis.__bind;
            const api = factory((id, op, receiver, args) => send(id, op, receiver, ...args));
            const cleanup = new FinalizationRegistry(id => send(id, 'release'));
            const register = cleanup.register.bind(cleanup);
            const deref = WeakRef.prototype.deref, keys = Object.keys, apply = Reflect.apply;
            const Uint8 = Uint8Array, Buffer = ArrayBuffer, isView = Buffer.isView;
            // DOMRect is a fixed snapshot. Project all coordinates in one trip rather
            // than exporting nine host functions and crossing back for each read.
            function rect(x, y, width, height) {
                const obj = {};
                api.accessor(obj, 'x', () => x, undefined, false, false);
                api.accessor(obj, 'y', () => y, undefined, false, false);
                api.accessor(obj, 'top', () => y, undefined, false, false);
                api.accessor(obj, 'right', () => x + width, undefined, false, false);
                api.accessor(obj, 'bottom', () => y + height, undefined, false, false);
                api.accessor(obj, 'left', () => x, undefined, false, false);
                api.accessor(obj, 'width', () => width, undefined, false, false);
                api.accessor(obj, 'height', () => height, undefined, false, false);
                api.data(obj, 'toJSON', () => rect(x, y, width, height), true, false, true);
                return obj;
            }
            const helpers = {
                rect,
                byteView(value) {
                    if (value instanceof Buffer) return new Uint8(value);
                    if (isView(value)) return new Uint8(value.buffer, value.byteOffset, value.byteLength);
                },
                remember(obj, id) { register(obj, id); return api.remember(obj, id); },
                record(obj, id) { register(obj, id); api.track(obj, id); },
                deref: weak => apply(deref, weak, []),
                get: (obj, key) => obj[key], keys,
                set: (obj, key, value) => { obj[key] = value; return true; },
                delete: (obj, key) => delete obj[key],
                has: (obj, key) => key in obj,
                jsonObject: () => api.json,
                setGlobal(name, value) { globalThis[name] = value; return true; },
                invoke(fn, receiver, ...args) {
                    try { return {value: apply(fn, receiver, args), failed: false}; }
                    catch (value) { return {value, failed: true}; }
                },
                writeBytes: (data, offset, encoded) => data.set(Uint8.fromBase64(encoded), offset),
                readBytes: (data, offset, length) => new Uint8(data.buffer, data.byteOffset + offset, length).toBase64(),
                preventExtensions: obj => Object.preventExtensions(obj),
                isExtensible: obj => Object.isExtensible(obj),
                ownDescriptor: (obj, key) => Object.getOwnPropertyDescriptor(obj, key),
                hasOwn: (obj, key) => Object.hasOwn(obj, key),
                getPrototypeOf: obj => Object.getPrototypeOf(obj)
            };
            const methods = {...api, ...helpers, ...codec};
            return (name, ...args) => apply(methods[name], undefined, args);
        })(
        """ + BrowserScriptBindings.Bootstrap + "," + WorkerCodec + ")");

    private static readonly Jaunt.JsScript MicrotaskBootstrap = Jaunt.JsCompiler.CompileScript("""
        ((report, TypeError) => {
            delete globalThis.__reportMicrotaskError;
            // Await a primitive via the intrinsic job queue. Calling Promise.resolve().then()
            // can recurse synchronously when a Promise polyfill schedules work using queueMicrotask.
            Object.defineProperty(globalThis, 'queueMicrotask', {
                configurable: true, enumerable: true, writable: true,
                value: {queueMicrotask(callback) {
                    if (typeof callback !== 'function') throw new TypeError('Expected a function');
                    (async () => {
                        await 0;
                        try { callback(); } catch (error) { report(error); }
                    })();
                }}.queueMicrotask
            });
        })(globalThis.__reportMicrotaskError, TypeError);
        """);

    public HtmlJauntScriptHost(CancellationToken lifetime, Jaunt.JsEngineOptions? options = null, long maxInstructions = 0,
        Action<HtmlScriptError>? report = null)
    {
        _lifetime = lifetime;
        _executionOptions = new() { MaxInstructions = maxInstructions };
        _compileOptions = options?.CompileOptions ?? Jaunt.JsCompileOptions.Default;
        _engine = new Jaunt.JsEngine(options);
        try
        {
            _engine.SetFunction("__bind", Dispatch);
            _bridge = Jaunt.JsFunction.FromValue(_engine, _engine.Evaluate(Bootstrap, lifetime));
            _engine.SetFunction("__reportMicrotaskError", (ref Jaunt.JsCallContext context) =>
            {
                var error = Jaunt.JsException.FromThrownValue(context[0]);
                report?.Invoke(new HtmlScriptError("queueMicrotask", error)
                {
                    ScriptStack = GetDiagnosticStack(error),
                    PostMessageReceiverCategory = GetPostMessageReceiverCategory(error)
                });
                return default;
            });
            _engine.Evaluate(MicrotaskBootstrap, lifetime);
            _bindings.Add(Window, new(Bridge("window", 0)));
            _hosts.Add(0, Window);
        }
        catch { _engine.Dispose(); throw; }
    }

    public JsObject Prototype(string name)
    {
        if (_prototypes.TryGetValue(name, out var prototype)) return prototype;
        prototype = new JsObject();
        _bindings.Add(prototype, new(Bridge("prototype", name)));
        return _prototypes[name] = prototype;
    }

    public JsValue GetGlobal(string name) => name == "JSON" ? Import(Bridge("jsonObject")) : Window.Get(name);
    public void SetGlobal(string name, JsValue value)
    {
        Window.Set(name, value);
        if (!_bindingsInstalled) return;
        var exported = Export(value);
        if (_callback != 0) Callback.Call(_bridge.Value, default, ["setGlobal", name, exported]);
        else Bridge("setGlobal", name, exported);
    }
    public void RegisterConstructor(JsFunction function, Func<JsValue[], JsValue> create) => _constructors.Add(function, create);
    public void InstallBindings()
    {
        DefineProperties(Window, ExportObject(Window));
        _bindingsInstalled = true;
        Bridge("installIterators");
        Bridge("installHandlers");
        if (Window.Prototype is { } names) Bridge("installWindowNames", ExportObject(names));
    }

    public void RunWithCancellation(Action action, CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        _executionToken = token;
        try { action(); }
        finally
        {
            _executionToken = default;
            if (_disposePending) Dispose();
        }
    }

    public void Dispose()
    {
        if (_engine.IsExecuting) { _disposePending = true; return; }
        _engine.Dispose();
    }

    // JsEngine rejects re-entry. DOM code can synchronously invoke JS (events, accessors,
    // promises), so those calls must go through the current stack-only JsCallContext.
    private nint _callback;
    private unsafe Value Dispatch(ref Jaunt.JsCallContext context)
    {
        // The local copy lives on this stack frame. No async work or other thread uses
        // this pointer, and a nested dispatch restores the enclosing frame on return.
        var current = context;
        var previous = _callback;
        _callback = (nint)Unsafe.AsPointer(ref current);
        try
        {
            _executionToken.ThrowIfCancellationRequested();
            _lifetime.ThrowIfCancellationRequested();
            int id = current.GetInt32(0);
            var op = current[1].AsString();
            if (op == "release")
            {
                _hosts.Remove(id);
                _records.Remove(id);
                return default;
            }
            var target = _hosts[id];
            if (target is JsFunction fn)
            {
                var args = new JsValue[current.ArgumentCount - 3];
                for (int i = 0; i < args.Length; i++) args[i] = Import(current[i + 3]);
                return Export(op == "new" ? _constructors[fn](args) : fn.Call(Import(current[2]), args));
            }
            if (op == "styleProperties" && target is HtmlScriptHost.DeferredComputedStyle)
            {
                DefineProperties(target, current[2]);
                return default;
            }
            var key = current[2].AsString();
            return op switch
            {
                "get" => Export(target.Get(key)),
                "set" => SetHostProperty(target, key, Import(current[3])),
                "delete" => target.Delete(key),
                "has" => target.HasProperty(key),
                "keys" => current.CreateArray(target.OwnPropertyKeys().Select(Value.From).ToArray()),
                "descriptor" => target.GetOwnProperty(key) is { } p ? Bridge("descriptor", Export(p.Value ?? target.Get(key)),
                    p.Enumerable == true, p.Writable == true || p.Set?.Data is JsFunction) : Value.Undefined,
                _ => throw new InvalidOperationException("Unknown host operation.")
            };
        }
        catch (JsException error) { return Bridge("failure", Export(error.Value)); }
        finally { _callback = previous; }
    }

    private Value SetHostProperty(JsObject target, string key, JsValue value)
    {
        var success = target.Set(key, value, JsValue.From(target));
        if (success) PinBinding(target);
        return success;
    }

    private void PinBinding(JsObject target)
    {
        if (!_bindings.TryGetValue(target, out var binding) || !binding.Weak) return;
        var script = Bridge("deref", binding.Script);
        if (!script.IsUndefined) _bindings.AddOrUpdate(target, new(script, Weak: false));
    }

    private unsafe ref Jaunt.JsCallContext Callback => ref Unsafe.AsRef<Jaunt.JsCallContext>((void*)_callback);

    private Value Bridge(string name, params ReadOnlySpan<Value> arguments)
    {
        Value[] call = [name, .. arguments];
        if (_callback != 0) return Callback.Call(_bridge.Value, default, call);
        using var scope = _engine.BeginExecution(_executionToken.CanBeCanceled ? _executionOptions : null, _executionToken);
        var result = scope.Invoke(_bridge, call);
        scope.Complete();
        return result;
    }

    public void Execute(string documentName, string source) => ExecuteWithReferrer(documentName, source, null);

    // Only immutable, realm-independent templates are shared, on one browser's
    // owner thread. Always fetch and validate the response before comparing text.
    internal sealed class ClassicScriptCache
    {
        private const int MaxChars = 2 * 1024 * 1024;
        private readonly LinkedList<(string Text, Jaunt.JsScript Script)> _recent = new();
        private int _chars;

        internal Jaunt.JsScript? Find(string name, string text)
        {
            for (var node = _recent.First; node is not null; node = node.Next)
            {
                if (node.Value.Script.SourceName != name || node.Value.Text != text) continue;
                _recent.Remove(node);
                _recent.AddFirst(node);
                return node.Value.Script;
            }
            return null;
        }

        internal void Add(string text, Jaunt.JsScript script)
        {
            var size = text.Length + script.SourceName.Length;
            if (size > MaxChars || text.Length < 4096) return;
            while (_recent.Count >= 32 || _chars + size > MaxChars)
            {
                var last = _recent.Last!.Value;
                _chars -= last.Text.Length + last.Script.SourceName.Length;
                _recent.RemoveLast();
            }
            _recent.AddFirst((text, script));
            _chars += size;
        }

        internal void Clear()
        {
            _recent.Clear();
            _chars = 0;
        }
    }

    // The compiler is stateless and thread-safe; this method reads only immutable
    // options. The engine and all host bindings remain on the document thread.
    internal Jaunt.JsScript CompileClassic(string name, string text, TimeSpan? timeout, CancellationToken token) =>
        Jaunt.JsCompiler.CompileScript(text, new()
        {
            SourceName = name,
            Timeout = timeout,
            MaxSourceLength = _compileOptions.MaxSourceLength
        }, token);

    internal void ExecuteWithReferrer(string documentName, string source, Uri? referrer, ClassicScriptCache? cache = null,
        Jaunt.JsScript? compiled = null)
    {
        if (_callback != 0) Callback.EvaluateScript(source);
        else
        {
            var previousReferrer = _currentScriptAddress;
            _currentScriptAddress = referrer?.AbsoluteUri;
            try
            {
                using var execution = _engine.BeginExecution(_executionOptions, _executionToken);
                var script = compiled ?? cache?.Find(documentName, source);
                if (script is null)
                {
                    script = CompileClassic(documentName, source, _compileOptions.Timeout, _executionToken);
                    cache?.Add(source, script);
                }
                execution.Evaluate(script);
                execution.Complete();
            }
            finally { _currentScriptAddress = previousReferrer; }
        }
    }

    internal string? CurrentScriptAddress => _currentScriptAddress;

    internal void DispatchLegacyPageEvent(string eventName)
    {
        if (_engine.IsFaulted || _lifetime.IsCancellationRequested) return;
        using var execution = _engine.BeginExecution(_executionOptions, _executionToken.CanBeCanceled ? _executionToken : _lifetime);
        execution.Evaluate($"if (typeof globalThis.sj_evt?.fire === 'function') globalThis.sj_evt.fire({System.Text.Json.JsonSerializer.Serialize(eventName)});");
        execution.Complete();
    }

    internal void RunContinuation(Action action)
    {
        using var execution = _engine.BeginExecution(_executionOptions, _executionToken.CanBeCanceled ? _executionToken : _lifetime);
        action();
        execution.Complete();
    }

    public JsValue Invoke(JsFunction function, JsValue receiver, JsValue[] arguments) => function.Call(receiver, arguments);
    public JsValue GetHandler(JsObject target, string name) => Import(Bridge("get", ExportObject(target), name));
    public void UpgradeElement(JsObject element, JsFunction constructor, JsObject prototype)
    {
        try { Bridge("upgradeElement", ExportObject(element), ExportObject(constructor), ExportObject(prototype)); }
        catch (Jaunt.JsException error) { throw new JsException(Import(error.ThrownValue), error.Message); }
    }

    public JsValue CreatePromise(out Action<JsValue> resolve, out Action<JsValue> reject)
    {
        var deferred = Bridge("defer");
        var fulfill = Bridge("get", deferred, "resolve");
        var fail = Bridge("get", deferred, "reject");
        resolve = value => Bridge("apply", fulfill, Value.Undefined, Export(value));
        reject = value => Bridge("apply", fail, Value.Undefined, Export(value));
        return Import(Bridge("get", deferred, "promise"));
    }

    public void EnqueueMicrotask(Action action)
    {
        if (_microtasks.Count >= 1024) throw new InvalidOperationException("Microtask queue limit exceeded.");
        _microtasks.Enqueue(action);
    }

    public void DrainJobs()
    {
        int count = 0;
        while (_microtasks.TryDequeue(out var action))
        {
            if (++count > 1024) throw new InvalidOperationException("Microtask checkpoint limit exceeded.");
            action();
        }
    }

    private Value Export(JsValue value) => value.Type switch
    {
        JsType.Undefined => Value.Undefined,
        JsType.Null => Value.Null,
        JsType.Boolean => (bool)value.Data!,
        JsType.Number => (double)value.Data!,
        JsType.String => (string)value.Data!,
        JsType.BigInt => Value.FromBigInteger(System.Numerics.BigInteger.Parse(((Sdcb.Arithmetic.BigInt)value.Data!).ToString(), System.Globalization.CultureInfo.InvariantCulture)),
        JsType.Object or JsType.Function => ExportObject((JsObject)value.Data!),
        _ => value.ToJsString()
    };

    private Value ExportObject(JsObject obj)
    {
        if (_bindings.TryGetValue(obj, out var binding))
        {
            if (!binding.Weak) return binding.Script;
            var existing = Bridge("deref", binding.Script);
            if (!existing.IsUndefined) return existing;
        }
        var id = ++_nextId;
        Value result = obj switch
        {
            JsFunction fn => Bridge("callable", id, _constructors.ContainsKey(fn), ReferenceEquals(fn, Window.Get("HTMLElement").Data)),
            JsArray => Bridge("array"),
            HtmlScriptHost.DeferredComputedStyle => Bridge("computedStyle", id),
            HtmlScriptHost.RectSnapshot { Rect: var rect } => Bridge("rect", rect.X, rect.Y, rect.Width, rect.Height),
            JsError error => Bridge("error", error.Name, error.Message),
            TypedArrayBuiltins.ViewObject pixels => ExportPixels(pixels.GetClampedBytes()),
            _ => Bridge("object", id, obj.Prototype is { } p ? ExportObject(p) : Value.Null,
                obj is ILiveScriptObject, obj.HostObjectTag is { } tag ? Value.From(tag) : Value.Null)
        };
        // Register before walking descriptors: constructors and prototypes are cyclic.
        _hosts.Add(id, obj);
        // Keep only a weak realm reference. The managed object owns expandos and
        // handlers through the host dispatch table; retaining every script proxy here
        // would keep detached DOM subtrees alive for the whole page lifetime.
        var remembered = Bridge("remember", result, id);
        // DOM and host event objects can be observed again from asynchronous native
        // callbacks. Keep their realm wrapper stable; ordinary records remain weak.
        var strong = NeedsStableWrapper(obj);
        _bindings.AddOrUpdate(obj, new(strong ? result : remembered, Weak: !strong));
        if (obj is JsFunction { Prototype: JsFunction parent }) Bridge("setPrototype", result, ExportObject(parent));
        if (obj is not (TypedArrayBuiltins.ViewObject or JsError or ILiveScriptObject or HtmlScriptHost.DeferredComputedStyle or HtmlScriptHost.RectSnapshot))
            DefineProperties(obj, result);
        if (!obj.IsExtensible) Bridge("preventExtensions", result);
        return result;
    }

    private static bool NeedsStableWrapper(JsObject obj)
    {
        // SVG and XML nodes are DOM event targets too, even without an HTML* tag.
        if (obj is ILiveScriptObject or HtmlScriptHost.NodeObject) return true;
        var tag = obj.HostObjectTag;
        return tag == "EventTarget" || tag?.StartsWith("HTML", StringComparison.Ordinal) == true;
    }

    private void DefineProperties(JsObject source, Value target)
    {
        foreach (var key in source.OwnPropertyKeys())
        {
            var p = source.GetOwnProperty(key)!;
            if (p.IsDataDescriptor)
                Bridge("data", target, key, Export(p.Value!.Value), p.Writable == true, p.Enumerable == true, p.Configurable == true);
            else
                Bridge("accessor", target, key, Export(p.Get ?? JsValue.Undefined), Export(p.Set ?? JsValue.Undefined),
                    p.Enumerable == true, p.Configurable == true);
        }
    }

    internal JsValue ImportThrownValue(Jaunt.JsException error) => Import(error.ThrownValue);

    private JsValue Import(Value value)
    {
        if (value.IsNull) return JsValue.Null;
        if (value.IsBoolean) return JsValue.From(value.AsBoolean());
        if (value.IsNumber) return JsValue.From(value.AsNumber());
        if (value.IsString) return JsValue.From(value.AsString());
        if (value.IsBigInt) return JsValue.From(Sdcb.Arithmetic.BigInt.Parse(value.AsBigInteger().ToString(System.Globalization.CultureInfo.InvariantCulture), 10));
        if (!value.IsObject) return JsValue.Undefined;
        var known = Bridge("lookup", value);
        if (known.IsNumber)
        {
            int handle = known.AsInt32();
            if (_hosts.TryGetValue(handle, out var host)) return JsValue.From(host);
            if (_records.TryGetValue(handle, out var weak) && weak.TryGetTarget(out var record)) return JsValue.From(record);
        }
        JsObject obj = value.IsFunction ? new JsFunction((receiver, args) => Call(value, receiver, args))
            : value.IsArray ? new JsArray() : new ScriptRecord(this, value);
        var id = ++_nextId;
        _bindings.Add(obj, new(value));
        _records.Add(id, new(obj));
        Bridge("record", value, id);
        if (obj is JsArray array)
        {
            int count = Bridge("get", value, "length").AsInt32();
            for (var i = 0; i < count; i++) array.Add(Import(Bridge("get", value, i)));
        }
        return JsValue.From(obj);
    }

    private JsValue Call(Value function, JsValue receiver, JsValue[] args)
    {
        // Capture throws inside the realm so describing them never invokes page getters.
        Value[] call = [function, Export(receiver), .. args.Select(Export)];
        var result = Bridge("invoke", call);
        var raw = Bridge("get", result, "value");
        if (Bridge("get", result, "failed").AsBoolean())
        {
            var thrown = Import(raw);
            // DOMException exposes name/message through Web IDL accessors. Read the
            // underlying host record, never arbitrary script-defined getters.
            var diagnostic = Jaunt.JsException.FromThrownValue(raw);
            var message = thrown.Data is HtmlScriptHost.DomExceptionObject dom
                ? $"{dom.Name}: {dom.Message}" : diagnostic.Message;
            var error = new JsException(thrown, message);
            if (GetDiagnosticStack(diagnostic) is { } stack) error.Data[ScriptStackKey] = stack;
            if (GetPostMessageReceiverCategory(diagnostic) is { } category) error.Data[ReceiverCategoryKey] = category;
            throw error;
        }
        return Import(raw);
    }

    private static readonly object ScriptStackKey = new(), ReceiverCategoryKey = new();

    internal static string? GetDiagnosticStack(Exception error) => error switch
    {
        Jaunt.JsException { JsStackTrace.Length: > 0 } jaunt => jaunt.JsStackTrace[..Math.Min(2048, jaunt.JsStackTrace.Length)],
        JsException js => js.Data[ScriptStackKey] as string,
        _ => null
    };

    internal static string? GetPostMessageReceiverCategory(Exception error) => error switch
    {
        // The VM does not expose the receiver itself. Its "object" class includes
        // native JS objects, DOM wrappers, proxies and shadowed window methods.
        Jaunt.JsException { Name: "TypeError", ErrorMessage: "object.postMessage is not a function" } => "unclassified-object",
        Jaunt.JsException { Name: "TypeError", ErrorMessage: "string.postMessage is not a function" } => "string",
        JsException js => js.Data[ReceiverCategoryKey] as string,
        _ => null
    };

    private sealed class ScriptRecord(HtmlJauntScriptHost runtime, Value source) : JsObject
    {
        public override JsObject? GetPrototypeOf()
        {
            var prototype = runtime.Bridge("getPrototypeOf", source);
            return prototype.IsNull ? null : runtime.Import(prototype).Data as JsObject;
        }

        public override bool SetPrototypeOf(JsObject? prototype) =>
            runtime.Bridge("setPrototypeOf", source, prototype is null ? Value.Null : runtime.ExportObject(prototype)).AsBoolean();

        public override bool IsExtensible => runtime.Bridge("isExtensible", source).AsBoolean();
        public override bool PreventExtensions() => runtime.Bridge("preventExtensions", source).AsBoolean();
        public override bool HasProperty(string key) => runtime.Bridge("has", source, key).AsBoolean();
        public override JsValue Get(string key, JsValue receiver) => runtime.Import(runtime.Bridge("get", source, key));
        public override bool Set(string key, JsValue value, JsValue receiver) =>
            runtime.Bridge("set", source, key, runtime.Export(value)).AsBoolean();
        public override bool Delete(string key) => runtime.Bridge("delete", source, key).AsBoolean();
        public override IEnumerable<string> OwnPropertyKeys()
        {
            var keys = runtime.Bridge("ownKeys", source);
            var count = runtime.Bridge("get", keys, "length").AsInt32();
            for (int i = 0; i < count; i++) yield return runtime.Bridge("get", keys, i).AsString();
        }
        public override PropertyDescriptor? GetOwnProperty(string key)
        {
            var descriptor = runtime.Bridge("ownDescriptor", source, key);
            if (descriptor.IsUndefined) return null;
            bool enumerable = runtime.Bridge("get", descriptor, "enumerable").AsBoolean();
            bool configurable = runtime.Bridge("get", descriptor, "configurable").AsBoolean();
            if (runtime.Bridge("hasOwn", descriptor, "get").AsBoolean())
            {
                var get = runtime.Import(runtime.Bridge("get", descriptor, "get"));
                var set = runtime.Import(runtime.Bridge("get", descriptor, "set"));
                return PropertyDescriptor.Accessor(get, set, enumerable, configurable);
            }
            var value = runtime.Import(runtime.Bridge("get", descriptor, "value"));
            var writable = runtime.Bridge("get", descriptor, "writable").AsBoolean();
            return PropertyDescriptor.Data(value, writable, enumerable, configurable);
        }
        public override bool DefineOwnProperty(string key, PropertyDescriptor descriptor)
        {
            var value = new JsObject();
            if (descriptor.Value is { } propertyValue) value.DefineOwnProperty("value", PropertyDescriptor.Data(propertyValue));
            if (descriptor.Writable is { } writable) value.DefineOwnProperty("writable", PropertyDescriptor.Data(JsValue.From(writable)));
            if (descriptor.Get is { } getter) value.DefineOwnProperty("get", PropertyDescriptor.Data(getter));
            if (descriptor.Set is { } setter) value.DefineOwnProperty("set", PropertyDescriptor.Data(setter));
            if (descriptor.Enumerable is { } enumerable) value.DefineOwnProperty("enumerable", PropertyDescriptor.Data(JsValue.From(enumerable)));
            if (descriptor.Configurable is { } configurable) value.DefineOwnProperty("configurable", PropertyDescriptor.Data(JsValue.From(configurable)));
            return runtime.Bridge("defineProperty", source, key, runtime.ExportObject(value)).AsBoolean();
        }
    }

    public bool BindClampedPixels(JsObject source, TypedArrayBuiltins.ViewObject view)
    {
        var data = ExportObject(source);
        if (!Bridge("isClamped", data).AsBoolean() || Bridge("get", data, "length").AsInt32() != view.Length) return false;
        _bindings.Add(view, new(data));
        return true;
    }

    // Jaunt does not expose a raw typed-array span. Batch bytes across the host boundary.
    private const int ChunkSize = 4_194_304;
    public JsValue CreateUint8Array(byte[] bytes)
    {
        var data = Bridge("bytes", bytes.Length);
        WriteBytes(data, bytes);
        return Import(data);
    }

    public JsValue CreateArrayBuffer(byte[] bytes)
    {
        var view = CreateUint8Array(bytes);
        return view.Data is JsObject objectView ? objectView.Get("buffer") : JsValue.Undefined;
    }

    public byte[]? ReadBuffer(JsValue source, int maximumLength)
    {
        if (source.Data is not ScriptRecord) return null;
        var data = Bridge("byteView", Export(source));
        if (data.IsUndefined) return null;
        int length = Bridge("get", data, "length").AsInt32();
        if ((uint)length > maximumLength) throw new JsException(JsValue.From(new JsError("RangeError", "Byte input exceeds the configured limit")));
        var bytes = new byte[length];
        ReadBytes(data, bytes);
        return bytes;
    }

    public int Uint8Length(JsValue destination)
    {
        var data = Export(destination);
        if (!Bridge("isUint8", data).AsBoolean()) throw new JsException(JsValue.From(new JsError("TypeError", "Destination must be a Uint8Array")));
        return Bridge("get", data, "length").AsInt32();
    }

    public void WriteUint8(JsValue destination, ReadOnlySpan<byte> bytes) => WriteBytes(Export(destination), bytes);

    private Value ExportPixels(ReadOnlySpan<byte> bytes)
    {
        var data = Bridge("pixels", bytes.Length);
        // createImageData commonly exports large blank buffers. A newly allocated
        // Uint8ClampedArray is already zero-filled, so no base64 transfer is needed.
        if (bytes.ContainsAnyExcept((byte)0)) WriteBytes(data, bytes);
        return data;
    }

    private void WriteBytes(Value data, ReadOnlySpan<byte> bytes)
    {
        for (int i = 0; i < bytes.Length; i += ChunkSize)
            Bridge("writeBytes", data, i, Convert.ToBase64String(bytes.Slice(i, Math.Min(ChunkSize, bytes.Length - i))));
    }

    public void ReadPixels(JsValue data, Span<byte> bytes) => ReadBytes(Export(data), bytes);

    private void ReadBytes(Value script, Span<byte> bytes)
    {
        for (int i = 0; i < bytes.Length; i += ChunkSize)
        {
            var chunk = Bridge("readBytes", script, i, Math.Min(ChunkSize, bytes.Length - i)).AsString();
            Convert.FromBase64String(chunk).CopyTo(bytes[i..]);
        }
    }
}
