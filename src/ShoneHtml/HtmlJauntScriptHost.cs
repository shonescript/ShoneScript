using System.Runtime.CompilerServices;
using ShoneJs.Runtime;
using ShoneJs.Runtime.Builtins;
using Value = Jaunt.JsValue;

namespace ShoneHtml;

/// <summary>One managed Jaunt realm per trusted page. Only opaque handles cross into the binding factory.</summary>
internal sealed partial class HtmlJauntScriptHost : IProjectedScriptRuntime
{
    private readonly Jaunt.JsEngine _engine = new();
    private readonly CancellationToken _lifetime;
    private CancellationToken _executionToken;
    private bool _disposePending;
    private readonly Jaunt.JsFunction _bridge;
    private readonly Dictionary<string, JsObject> _prototypes = [];
    private readonly Dictionary<JsFunction, Func<JsValue[], JsValue>> _constructors = [];
    private readonly Dictionary<int, JsObject> _hosts = [];
    private readonly Dictionary<int, WeakReference<JsObject>> _records = [];
    private readonly ConditionalWeakTable<JsObject, Binding> _bindings = new();
    private sealed record Binding(Value Script, bool Weak = false);
    private int _nextId;
    public JsObject Window { get; } = new();

    private static readonly Jaunt.JsScript Bootstrap = Jaunt.JsCompiler.CompileScript("""
        (factory => {
            const send = globalThis.__bind;
            delete globalThis.__bind;
            const api = factory((id, op, receiver, args) => send(id, op, receiver, ...args));
            const cleanup = new FinalizationRegistry(id => send(id, 'release'));
            const register = cleanup.register.bind(cleanup);
            const deref = WeakRef.prototype.deref, keys = Object.keys, apply = Reflect.apply;
            const fromCode = String.fromCharCode, codeAt = String.prototype.charCodeAt;
            const Uint8 = Uint8Array, Buffer = ArrayBuffer, isView = Buffer.isView;
            const helpers = {
                byteView(value) {
                    if (value instanceof Buffer) return new Uint8(value);
                    if (isView(value)) return new Uint8(value.buffer, value.byteOffset, value.byteLength);
                },
                remember(obj, id) { register(obj, id); return api.remember(obj, id); },
                record(obj, id) { register(obj, id); api.track(obj, id); },
                deref: weak => apply(deref, weak, []),
                get: (obj, key) => obj[key], keys,
                jsonObject: () => api.json,
                invoke(fn, receiver, ...args) {
                    try { return {value: apply(fn, receiver, args), failed: false}; }
                    catch (value) { return {value, failed: true}; }
                },
                writeBytes: (data, offset, text) => {
                    for (let i = 0; i < text.length; i++) data[offset+i] = apply(codeAt, text, [i]);
                },
                readBytes: (data, offset, length) => {
                    let text = '';
                    for (let i = 0; i < length; i++) text += fromCode(data[offset+i]);
                    return text;
                }
            };
            const methods = {...api, ...helpers};
            return (name, ...args) => apply(methods[name], undefined, args);
        })(
        """ + BrowserScriptBindings.Bootstrap + ")");

    public HtmlJauntScriptHost(CancellationToken lifetime)
    {
        _lifetime = lifetime;
        try
        {
            _engine.SetFunction("__bind", Dispatch);
            _bridge = Jaunt.JsFunction.FromValue(_engine, _engine.Evaluate(Bootstrap, lifetime));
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
    public void SetGlobal(string name, JsValue value) => Window.Set(name, value);
    public void RegisterConstructor(JsFunction function, Func<JsValue[], JsValue> create) => _constructors.Add(function, create);
    public void InstallBindings()
    {
        DefineProperties(Window, ExportObject(Window));
        Bridge("installIterators");
        Bridge("installHandlers");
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
            var key = current[2].AsString();
            return op switch
            {
                "get" => Export(target.Get(key)),
                "set" => target.Set(key, Import(current[3]), JsValue.From(target)),
                "delete" => target.Delete(key),
                "has" => target.HasProperty(key),
                "keys" => current.CreateArray(target.OwnPropertyKeys().Select(Value.From).ToArray()),
                "descriptor" => target.GetOwnProperty(key) is { } p ? Bridge("descriptor", Export(target.Get(key)),
                    p.Enumerable == true, p.Writable == true || p.Set?.Data is JsFunction) : Value.Undefined,
                _ => throw new InvalidOperationException("Unknown host operation.")
            };
        }
        catch (JsException error) { return Bridge("failure", Export(error.Value)); }
        finally { _callback = previous; }
    }

    private unsafe ref Jaunt.JsCallContext Callback => ref Unsafe.AsRef<Jaunt.JsCallContext>((void*)_callback);

    private Value Bridge(string name, params ReadOnlySpan<Value> arguments)
    {
        Value[] call = [name, .. arguments];
        if (_callback != 0) return Callback.Call(_bridge.Value, default, call);
        using var scope = _engine.BeginExecution(cancellationToken: _executionToken);
        var result = scope.Invoke(_bridge, call);
        scope.Complete();
        return result;
    }

    public void Execute(string documentName, string source)
    {
        if (_callback != 0) Callback.EvaluateScript(source);
        else _engine.Evaluate(Jaunt.JsCompiler.CompileScript(source, new() { SourceName = documentName }, _executionToken), _executionToken);
    }

    public JsValue Invoke(JsFunction function, JsValue receiver, JsValue[] arguments) => function.Call(receiver, arguments);
    public JsValue GetHandler(JsObject target, string name) => Import(Bridge("get", ExportObject(target), name));
    public void UpgradeElement(JsObject element, JsFunction constructor, JsObject prototype)
    {
        try { Bridge("upgradeElement", ExportObject(element), ExportObject(constructor), ExportObject(prototype)); }
        catch (Jaunt.JsException error) { throw new JsException(Import(error.ThrownValue)); }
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

    public void EnqueueMicrotask(Action action) => Bridge("enqueue", ExportObject(new JsFunction((_, _) =>
    {
        action();
        return JsValue.Undefined;
    })));
    public void DrainJobs() { } // Jaunt drains jobs at the end of each root execution.

    private Value Export(JsValue value) => value.Type switch
    {
        JsType.Undefined => Value.Undefined,
        JsType.Null => Value.Null,
        JsType.Boolean => (bool)value.Data!,
        JsType.Number => (double)value.Data!,
        JsType.String => (string)value.Data!,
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
            JsError error => Bridge("error", error.Name, error.Message),
            TypedArrayBuiltins.ViewObject pixels => ExportPixels(pixels.GetClampedBytes()),
            _ => Bridge("object", id, obj.Prototype is { } p ? ExportObject(p) : Value.Null,
                obj is ILiveScriptObject, obj.HostObjectTag is { } tag ? Value.From(tag) : Value.Null)
        };
        // Register before walking descriptors: constructors and prototypes are cyclic.
        _hosts.Add(id, obj);
        _bindings.AddOrUpdate(obj, new(Bridge("remember", result, id), Weak: true));
        if (obj is JsFunction { Prototype: JsFunction parent }) Bridge("setPrototype", result, ExportObject(parent));
        if (obj is not (TypedArrayBuiltins.ViewObject or JsError or ILiveScriptObject)) DefineProperties(obj, result);
        return result;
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

    private JsValue Import(Value value)
    {
        if (value.IsNull) return JsValue.Null;
        if (value.IsBoolean) return JsValue.From(value.AsBoolean());
        if (value.IsNumber) return JsValue.From(value.AsNumber());
        if (value.IsString) return JsValue.From(value.AsString());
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
        // Nested Jaunt throws become public JsExceptions only after leaving the VM.
        // Capture them inside the realm so host APIs can reject promises with the original error.
        Value[] call = [function, Export(receiver), .. args.Select(Export)];
        var result = Bridge("invoke", call);
        var value = Import(Bridge("get", result, "value"));
        if (Bridge("get", result, "failed").AsBoolean()) throw new JsException(value);
        return value;
    }

    private sealed class ScriptRecord(HtmlJauntScriptHost runtime, Value source) : JsObject
    {
        public override JsValue Get(string key, JsValue receiver) => runtime.Import(runtime.Bridge("get", source, key));
        public override IEnumerable<string> OwnPropertyKeys()
        {
            var keys = runtime.Bridge("keys", source);
            var count = runtime.Bridge("get", keys, "length").AsInt32();
            for (int i = 0; i < count; i++) yield return runtime.Bridge("get", keys, i).AsString();
        }
        public override PropertyDescriptor? GetOwnProperty(string key) => PropertyDescriptor.Data(JsValue.Undefined, enumerable: true);
    }

    public bool BindClampedPixels(JsObject source, TypedArrayBuiltins.ViewObject view)
    {
        var data = ExportObject(source);
        if (!Bridge("isClamped", data).AsBoolean() || Bridge("get", data, "length").AsInt32() != view.Length) return false;
        _bindings.Add(view, new(data));
        return true;
    }

    // Jaunt does not expose a raw typed-array span. Batch bytes across the host boundary.
    private const int ChunkSize = 4096;
    public JsValue CreateUint8Array(byte[] bytes)
    {
        var data = Bridge("bytes", bytes.Length);
        WriteBytes(data, bytes);
        return Import(data);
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
        WriteBytes(data, bytes);
        return data;
    }

    private void WriteBytes(Value data, ReadOnlySpan<byte> bytes)
    {
        for (int i = 0; i < bytes.Length; i += ChunkSize)
            Bridge("writeBytes", data, i, System.Text.Encoding.Latin1.GetString(bytes.Slice(i, Math.Min(ChunkSize, bytes.Length - i))));
    }

    public void ReadPixels(JsValue data, Span<byte> bytes) => ReadBytes(Export(data), bytes);

    private void ReadBytes(Value script, Span<byte> bytes)
    {
        for (int i = 0; i < bytes.Length; i += ChunkSize)
        {
            var chunk = Bridge("readBytes", script, i, Math.Min(ChunkSize, bytes.Length - i)).AsString();
            System.Text.Encoding.Latin1.GetBytes(chunk, bytes[i..]);
        }
    }
}
