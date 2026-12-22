using System.Text;
using ShoneJs.Runtime;

namespace ShoneHtml;

internal sealed partial class HtmlScriptHost
{
    // Classic scripts from this document's object URL store only. A separate engine
    // owns all worker objects. Tasks run cooperatively on the owner queue, under
    // the page deadline, without installing DOM, network or nested worker bindings.
    private sealed class BlobWorker : StandaloneEventTarget
    {
        internal Jaunt.JsEngine? Engine;
        internal Jaunt.JsFunction? Deliver;
        internal bool Closed;
    }

    private readonly HashSet<BlobWorker> _blobWorkers = [];
    private int _queuedWorkerChars;

    private void BindBlobWorker(HtmlJauntScriptHost parent)
    {
        var prototype = new JsObject { Prototype = _eventTargetPrototype };
        Constructor("Worker", 1, args =>
        {
            var url = Arg(args, 0).ToJsString();
            var type = (Arg(args, 1).Data as JsObject)?.Get("type") ?? JsValue.Undefined;
            if (type.Type != JsType.Undefined && type.ToJsString() != "classic")
                throw new JsException(NewDomException("NotSupportedError", "Only classic blob workers are supported"));
            if (!_objectUrls.TryGetValue(url, out var blob) || !IsJavaScriptMediaType(blob.Mime))
                throw new JsException(NewDomException("SecurityError", "Expected a local JavaScript object URL"));
            if (_blobWorkers.Count >= 8 || ++_scriptCount > MaximumScripts) throw BudgetError("Page worker limit exceeded");
            var target = new BlobWorker { Prototype = prototype };
            _blobWorkers.Add(target);
            if (!PostTask("Worker script", () =>
            {
                if (target.Closed) return;
                try
                {
                    var engine = target.Engine = new Jaunt.JsEngine(new Jaunt.JsEngineOptions
                    {
                        TimeZone = TimeZoneInfo.Local,
                        Limits = new()
                        {
                            Timeout = _options.ScriptTimeout, MaxInstructions = _options.MaximumExecutionSteps,
                            MaxPendingJobs = 1024, MaxTrackedBytes = 16 * 1024 * 1024, MaxStringLength = 4 * 1024 * 1024
                        },
                        CompileOptions = new() { Timeout = _options.ScriptTimeout, MaxSourceLength = MaximumModuleBytes, SourceName = "blob worker" }
                    });
                    InstallWorkerTimers(target, engine);
                    engine.SetFunction("__send", (ref Jaunt.JsCallContext context) =>
                    {
                        var wire = context[0].AsString();
                        EnqueueWorkerMessage(target, wire, () =>
                        {
                            var evt = NewEvent("message", false, false);
                            evt.DefineOwnProperty("data", PropertyDescriptor.Data(parent.DecodeWorkerMessage(wire)));
                            evt.DefineOwnProperty("origin", PropertyDescriptor.Data(JsValue.From("")));
                            evt.DefineOwnProperty("source", PropertyDescriptor.Data(JsValue.Null));
                            evt.DefineOwnProperty("ports", PropertyDescriptor.Data(JsValue.From(NewArray())));
                            Dispatch(target, evt);
                        });
                        return default;
                    });
                    using var execution = engine.BeginExecution(null, _activeScript);
                    var setup = Jaunt.JsFunction.FromValue(engine, execution.Evaluate(WorkerBootstrap));
                    target.Deliver = Jaunt.JsFunction.FromValue(engine, execution.Invoke(setup,
                        _page.Browser?.Options.UserAgent ?? HtmlBrowser.DefaultUserAgent, HtmlBrowser.Platform, Environment.ProcessorCount));
                    execution.Evaluate(Encoding.UTF8.GetString(blob.Bytes));
                    execution.Complete();
                }
                catch
                {
                    CloseWorker(target);
                    throw;
                }
            })) CloseWorker(target);
            return JsValue.From(target);
        }, prototype);

        static BlobWorker Worker(JsValue receiver) => receiver.Data as BlobWorker ?? throw TypeError("Expected a Worker");
        Method(prototype, "terminate", 0, (receiver, _) =>
        {
            CloseWorker(Worker(receiver));
            return JsValue.Undefined;
        });
        Method(prototype, "postMessage", 1, (receiver, args) =>
        {
            var target = Worker(receiver);
            if (args.Length == 0) throw TypeError("Expected a message");
            if (target.Closed) return JsValue.Undefined;
            var wire = parent.EncodeWorkerMessage(args[0], Arg(args, 1));
            EnqueueWorkerMessage(target, wire, () =>
            {
                if (target.Engine is not { } engine || target.Deliver is not { } deliver) return;
                try
                {
                    using var execution = engine.BeginExecution(null, _activeScript);
                    execution.Invoke(deliver, wire);
                    execution.Complete();
                }
                finally { if (engine.IsFaulted) CloseWorker(target); }
            });
            return JsValue.Undefined;
        });
    }

    private void InstallWorkerTimers(BlobWorker target, Jaunt.JsEngine engine)
    {
        // Reuse the page timer slots and deadline. Never pass a cross-realm JS
        // function to the parent: the managed thunk invokes it only in its owner.
        engine.SetFunction("__timer", (ref Jaunt.JsCallContext context) =>
        {
            var callback = Jaunt.JsFunction.FromValue(engine, context[0]);
            var thunk = new JsFunction((_, _) =>
            {
                if (target.Closed) return JsValue.Undefined;
                try
                {
                    using var execution = engine.BeginExecution(null, _activeScript);
                    execution.Invoke(callback);
                    execution.Complete();
                }
                finally { if (engine.IsFaulted) CloseWorker(target); }
                return JsValue.Undefined;
            });
            return ScheduleTimer([JsValue.From(thunk), JsValue.From(context[1].AsNumber())], repeat: false, worker: target).ToNumber();
        });
        engine.SetFunction("__clear", (ref Jaunt.JsCallContext context) =>
        {
            ClearTimer(context.GetInt32(0), target);
            return default;
        });
    }

    private void EnqueueWorkerMessage(BlobWorker target, string wire, Action deliver)
    {
        if (wire.Length > 1_048_576 || _queuedWorkerChars > 4_194_304 - wire.Length)
            throw BudgetError("Worker message size limit exceeded");
        _queuedWorkerChars += wire.Length;
        if (!PostTask("Worker message", () =>
        {
            _queuedWorkerChars -= wire.Length;
            if (!target.Closed) deliver();
        })) _queuedWorkerChars -= wire.Length;
    }

    private void CloseWorker(BlobWorker worker)
    {
        worker.Closed = true;
        _blobWorkers.Remove(worker);
        lock (_timers)
            foreach (var (id, owner) in _workerTimerOwners.ToArray())
                if (owner == worker) ClearTimer(id, worker);
        worker.Engine?.Dispose();
        worker.Engine = null;
        worker.Deliver = null;
    }

    private static readonly Jaunt.JsScript WorkerBootstrap = Jaunt.JsCompiler.CompileScript("""
        ((send, timer, clear, codec) => (userAgent, platform, hardwareConcurrency) => {
            delete globalThis.__send;
            delete globalThis.__timer;
            delete globalThis.__clear;
            globalThis.navigator = Object.freeze({userAgent, platform, hardwareConcurrency});
            globalThis.setTimeout = (fn, delay, ...args) => {
                if (typeof fn !== 'function') throw new TypeError('Expected a timer function');
                return timer(() => fn(...args), Number(delay) || 0);
            };
            globalThis.clearTimeout = id => clear(id | 0);
            globalThis.self = globalThis;
            globalThis.onmessage = null;
            const handlers = new Set();
            globalThis.addEventListener = (type, fn) => { if (type === 'message' && typeof fn === 'function') handlers.add(fn); };
            globalThis.removeEventListener = (type, fn) => { if (type === 'message') handlers.delete(fn); };
            globalThis.postMessage = (value, options) => send(codec.pack(value, options));
            return wire => {
                const event = {type:'message', data:codec.unpack(wire), origin:'', source:null, ports:[], target:self};
                if (typeof self.onmessage === 'function') self.onmessage(event);
                for (const fn of [...handlers]) fn.call(self,event);
            };
        })(globalThis.__send, globalThis.__timer, globalThis.__clear,
        """ + HtmlJauntScriptHost.WorkerCodec + ")");
}

internal sealed partial class HtmlJauntScriptHost
{
    internal string EncodeWorkerMessage(JsValue value, JsValue options) => Bridge("pack", Export(value), Export(options)).AsString();
    internal JsValue DecodeWorkerMessage(string wire) => Import(Bridge("unpack", wire));

    // Only immutable strings cross the engine boundary. Use explicit types and
    // back-references, not JSON.stringify on the original (possibly cyclic) data.
    internal const string WorkerCodec = """
        (() => {
            const types = [Uint8Array, Uint8ClampedArray, Int8Array, Uint16Array, Int16Array,
                           Uint32Array, Int32Array, Float32Array, Float64Array, DataView];
            const Buffer = ArrayBuffer, bytes = Uint8Array, keys = Object.keys,
                  apply = Reflect.apply, transfer = Buffer.prototype.transfer,
                  detached = Object.getOwnPropertyDescriptor(Buffer.prototype,'detached').get,
                  proto = Object.getPrototypeOf, plain = Object.prototype, define = Object.defineProperty,
                  stringify = JSON.stringify, parse = JSON.parse, isArray = Array.isArray;
            function fail() { const e = new Error('Unsupported worker message or transfer'); e.name = 'DataCloneError'; throw e; }
            function pack(value, options) {
                const transfers = isArray(options) ? options : options?.transfer ?? [];
                if (!isArray(transfers) || transfers.length > 256) fail();
                const buffers = new Set();
                for (const b of transfers) {
                    if (!(b instanceof Buffer) || apply(detached,b,[]) || buffers.has(b)) fail();
                    buffers.add(b);
                }
                const seen = new Map();
                let size = 0, count = 0, elements = 0;
                function charge(n) { if ((size += n) > 1048576) fail(); }
                function copy(v, depth) {
                    if (++count > 16384 || depth > 64) fail();
                    if (typeof v === 'string') { charge(v.length); return v; }
                    if (v === null || typeof v === 'boolean') return v;
                    if (typeof v === 'number') return Number.isFinite(v) && !Object.is(v,-0) ? v : ['n', Object.is(v,-0) ? '-0' : String(v)];
                    if (typeof v === 'undefined') return ['u'];
                    if (typeof v !== 'object') fail();
                    if (seen.has(v)) return ['r',seen.get(v)];
                    const id = seen.size; seen.set(v,id);
                    if (v instanceof Buffer) {
                        charge(v.byteLength * 2);
                        return ['b',id,new bytes(v).toBase64()];
                    }
                    if (Buffer.isView(v)) {
                        const kind = types.findIndex(t => v instanceof t);
                        if (kind < 0) fail();
                        return ['v',id,kind,copy(v.buffer,depth+1),v.byteOffset,kind === 9 ? v.byteLength : v.length];
                    }
                    const arr = isArray(v);
                    if (arr ? (elements += v.length) > 16384 : proto(v) !== plain && proto(v) !== null) fail();
                    const props = [];
                    for (const k of keys(v)) { charge(k.length); props.push([k,copy(v[k],depth+1)]); }
                    return ['o',id,arr ? v.length : -1,props];
                }
                const wire = stringify(copy(value,0));
                if (wire.length > 1048576) fail();
                // A getter encountered while packing may have detached a transfer.
                // Validate again before changing any of the sender's buffers.
                for (const b of buffers) if (apply(detached,b,[])) fail();
                for (const b of buffers) apply(transfer,b,[0]);
                return wire;
            }
            function unpack(wire) {
                // Treat the wire as untrusted even though pack normally creates it:
                // a sender can replace builtins such as Array.prototype.toJSON.
                const refs = [];
                let nodes = 0, elements = 0;
                function read(v, depth = 0) {
                    if (++nodes > 16384 || depth > 64) fail();
                    if (!isArray(v)) {
                        if (typeof v === 'object' && v !== null) fail();
                        return v;
                    }
                    const id = v[1];
                    if (v[0] !== 'u' && v[0] !== 'n' && (!Number.isInteger(id) || id < 0 || id >= 16384)) fail();
                    switch (v[0]) {
                        case 'u': return undefined;
                        case 'n': return Number(id);
                        case 'r': return refs[id];
                        case 'b': return refs[id] = bytes.fromBase64(v[2]).buffer;
                        case 'v': {
                            if (!Number.isInteger(v[2]) || v[2] < 0 || v[2] >= types.length) fail();
                            const buffer = read(v[3],depth+1);
                            if (!(buffer instanceof Buffer)) fail();
                            return refs[id] = new types[v[2]](buffer,v[4],v[5]);
                        }
                        case 'o': {
                            if (!Number.isInteger(v[2]) || v[2] < -1 || (elements += Math.max(v[2],0)) > 16384) fail();
                            const result = refs[id] = v[2] < 0 ? {} : new Array(v[2]);
                            for (const [k,x] of v[3]) {
                                if (typeof k !== 'string' || (v[2] >= 0 && Number(k) >= v[2])) fail();
                                define(result,k,{value:read(x,depth+1),writable:true,enumerable:true,configurable:true});
                            }
                            return result;
                        }
                        default: fail();
                    }
                }
                return read(parse(wire));
            }
            return {pack,unpack};
        })()
        """;
}
