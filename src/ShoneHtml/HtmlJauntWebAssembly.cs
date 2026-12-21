using System.Collections.Concurrent;
using System.Linq.Expressions;
using System.Reflection;
using System.Reflection.Emit;
using System.Runtime.CompilerServices;
using ShoneJs.Runtime;
using WebAssembly;
using WebAssembly.Runtime;
using WebAssembly.Runtime.Compilation;

namespace ShoneHtml;

internal sealed partial class HtmlScriptHost
{
    // Browser bundles such as the AwA.Arc gallery reserve over 100 MiB of linear
    // memory. Keep the ceiling bounded, but large enough for a real UI runtime.
    private const int MaximumWasmBytes = 256 * 1024 * 1024;
    private const uint MaximumWasmPages = MaximumWasmBytes / WebAssembly.Memory.PageSize;
    private readonly List<IDisposable> _wasmInstances = [];
    private readonly List<UnmanagedMemory> _wasmMemories = [];
    private readonly List<int> _wasmImportIds = [];
    private static readonly ConcurrentDictionary<int, ImportCallback> WasmImportCallbacks = new();
    private static readonly ConditionalWeakTable<JsFunction, Delegate> WasmTableFunctions = new();
    private static int _nextWasmImportCallback;
    private JsObject? _wasmObject;
    private JsObject? _wasmMemoryPrototype;
    private JsObject? _wasmGlobalPrototype;
    private JsObject? _wasmInstancePrototype;
    private JsObject? _wasmTablePrototype;

    private void BindJauntWebAssembly()
    {
        if (_engine is not HtmlJauntScriptHost jaunt) return;

        var wasm = NewObject();
        _wasmObject = wasm;
        var modulePrototype = NewObject();
        var instancePrototype = _wasmInstancePrototype = NewObject();
        var moduleConstructor = HostConstructor("Module", 1, args =>
            JsValue.From(ReadModule(jaunt, Arg(args, 0))), modulePrototype);
        Method(moduleConstructor, "exports", 1, (_, args) => JsValue.From(ModuleDescriptors(AsModule(Arg(args, 0)).Module, exports: true)));
        Method(moduleConstructor, "imports", 1, (_, args) => JsValue.From(ModuleDescriptors(AsModule(Arg(args, 0)).Module, exports: false)));
        wasm.DefineOwnProperty("Module", PropertyDescriptor.Data(JsValue.From(moduleConstructor), enumerable: true));

        var instanceConstructor = HostConstructor("Instance", 2, args =>
            JsValue.From(Instantiate(jaunt, AsModule(Arg(args, 0)), Arg(args, 1))), instancePrototype);
        Accessor(instancePrototype, "exports", value => JsValue.From(AsInstance(value).Exports));
        wasm.DefineOwnProperty("Instance", PropertyDescriptor.Data(JsValue.From(instanceConstructor), enumerable: true));

        var memoryPrototype = _wasmMemoryPrototype = NewObject();
        Accessor(memoryPrototype, "buffer", receiver => AsMemory(receiver).CreateBuffer(jaunt));
        Method(memoryPrototype, "grow", 1, (receiver, args) => JsValue.From((double)AsMemory(receiver).Grow(Arg(args, 0))));
        var memoryConstructor = HostConstructor("Memory", 1, args => CreateMemory(Arg(args, 0)), memoryPrototype);
        wasm.DefineOwnProperty("Memory", PropertyDescriptor.Data(JsValue.From(memoryConstructor), enumerable: true));

        var globalPrototype = _wasmGlobalPrototype = NewObject();
        Accessor(globalPrototype, "value", receiver => AsGlobal(receiver).Value,
            (receiver, value) => AsGlobal(receiver).Set(value));
        Method(globalPrototype, "valueOf", 0, (receiver, _) => AsGlobal(receiver).Value);
        var globalConstructor = HostConstructor("Global", 2, args => CreateGlobal(Arg(args, 0), Arg(args, 1)), globalPrototype);
        wasm.DefineOwnProperty("Global", PropertyDescriptor.Data(JsValue.From(globalConstructor), enumerable: true));

        var tablePrototype = _wasmTablePrototype = NewObject();
        Accessor(tablePrototype, "length", receiver => JsValue.From((double)AsTable(receiver).Length));
        Method(tablePrototype, "get", 1, (receiver, args) => AsTable(receiver).Get(Arg(args, 0)));
        Method(tablePrototype, "set", 2, (receiver, args) => { AsTable(receiver).Set(Arg(args, 0), Arg(args, 1)); return JsValue.Undefined; });
        Method(tablePrototype, "grow", 2, (receiver, args) => JsValue.From((double)AsTable(receiver).Grow(Arg(args, 0), Arg(args, 1))));
        var tableConstructor = HostConstructor("Table", 1, args => CreateTable(Arg(args, 0)), tablePrototype);
        wasm.DefineOwnProperty("Table", PropertyDescriptor.Data(JsValue.From(tableConstructor), enumerable: true));

        Method(wasm, "validate", 1, (_, args) =>
        {
            try { var ignored = ReadModule(jaunt, Arg(args, 0)); return JsValue.From(ignored is not null); }
            catch (Exception error) when (IsWasmInputError(error)) { return JsValue.From(false); }
        });
        Method(wasm, "compile", 1, (_, args) => StartWasmPromise(jaunt, (resolve, reject) =>
        {
            try { resolve(JsValue.From(ReadModule(jaunt, Arg(args, 0)))); }
            catch (JsException error) { reject(error.Value); }
            catch (Exception error) when (IsWasmInputError(error) || error is TargetInvocationException) { reject(WasmError("CompileError", RootMessage(error))); }
        }));
        Method(wasm, "instantiate", 2, (_, args) => StartWasmPromise(jaunt, (resolve, reject) =>
        {
            try
            {
                var input = Arg(args, 0);
                if (input.Data is WasmModuleObject module)
                {
                    var instance = Instantiate(jaunt, module, Arg(args, 1));
                    var result = NewObject();
                    result.DefineOwnProperty("module", PropertyDescriptor.Data(input, enumerable: true));
                    result.DefineOwnProperty("instance", PropertyDescriptor.Data(JsValue.From(instance), enumerable: true));
                    resolve(JsValue.From(result));
                }
                else
                {
                    var compiled = ReadModule(jaunt, input);
                    resolve(InstanceResult(compiled, Instantiate(jaunt, compiled, Arg(args, 1))));
                }
            }
            catch (JsException error) { reject(error.Value); }
            catch (Exception error) when (IsWasmInputError(error) || error is InvalidOperationException or TargetInvocationException)
            { reject(WasmError(error is InvalidOperationException or TargetInvocationException ? "LinkError" : "CompileError", RootMessage(error))); }
        }));
        Method(wasm, "instantiateStreaming", 2, (_, args) => InstantiateStreaming(jaunt, Arg(args, 0), Arg(args, 1)));
        Method(wasm, "compileStreaming", 1, (_, args) => CompileStreaming(jaunt, Arg(args, 0)));
        _engine.SetGlobal("WebAssembly", JsValue.From(wasm));
    }

    private JsFunction HostConstructor(string name, int arity, Func<JsValue[], JsValue> create, JsObject prototype)
    {
        var function = new JsFunction((_, _) => throw TypeError($"Use new {name}()"), arity, create)
        {
            Prototype = _functionPrototype
        };
        function.DefineOwnProperty("name", PropertyDescriptor.Data(JsValue.From(name), configurable: true));
        function.DefineOwnProperty("prototype", PropertyDescriptor.Data(JsValue.From(prototype)));
        prototype.DefineOwnProperty("constructor", PropertyDescriptor.Data(JsValue.From(function), writable: true, configurable: true));
        _projected?.RegisterConstructor(function, create);
        return function;
    }

    private static bool IsWasmInputError(Exception error) => error is ArgumentException or FormatException or IOException or
        OverflowException or WebAssembly.ModuleLoadException or WebAssembly.Runtime.CompilerException;

    private static string RootMessage(Exception error)
    {
        while (error is TargetInvocationException { InnerException: not null } invocation) error = invocation.InnerException!;
        return error.Message;
    }

    private JsValue WasmError(string name, string message) => JsValue.From(new JsError(name, message));

    private JsValue StartWasmPromise(HtmlJauntScriptHost jaunt, Action<Action<JsValue>, Action<JsValue>> action)
    {
        var promise = jaunt.CreatePromise(out var resolve, out var reject);
        if (_page.Lifetime.IsCancellationRequested)
        {
            reject(WasmError("RuntimeError", "The page has been released"));
            return promise;
        }
        try { action(resolve, reject); }
        catch (JsException error) { reject(error.Value); }
        catch (Exception error) when (IsWasmInputError(error) || error is TargetInvocationException or InvalidOperationException)
        { reject(WasmError("CompileError", RootMessage(error))); }
        return promise;
    }

    private JsValue CompileStreaming(HtmlJauntScriptHost jaunt, JsValue response) => StartWasmPromise(jaunt, (resolve, reject) =>
    {
        try { resolve(JsValue.From(ReadStreamingModule(jaunt, response))); }
        catch (JsException error) { reject(error.Value); }
        catch (Exception error) when (IsWasmInputError(error) || error is TargetInvocationException) { reject(WasmError("CompileError", RootMessage(error))); }
    });

    private JsValue InstantiateStreaming(HtmlJauntScriptHost jaunt, JsValue response, JsValue imports) => StartWasmPromise(jaunt, (resolve, reject) =>
    {
        try
        {
            var module = ReadStreamingModule(jaunt, response);
            resolve(InstanceResult(module, Instantiate(jaunt, module, imports)));
        }
        catch (JsException error) { reject(error.Value); }
        catch (Exception error) when (IsWasmInputError(error) || error is InvalidOperationException or TargetInvocationException)
        { reject(WasmError(error is InvalidOperationException or TargetInvocationException ? "LinkError" : "CompileError", RootMessage(error))); }
    });

    private WasmModuleObject ReadStreamingModule(HtmlJauntScriptHost jaunt, JsValue response)
    {
        if (response.Data is not ResponseObject fetchResponse) throw TypeError("Expected a Fetch Response");
        if (fetchResponse.Used) throw TypeError("Response body has already been consumed");
        if (!string.Equals(fetchResponse.Headers.Fields.GetValueOrDefault("content-type")?.Split(';', 2)[0].Trim(),
            "application/wasm", StringComparison.OrdinalIgnoreCase))
            throw TypeError("WebAssembly response has an invalid MIME type; expected application/wasm");
        fetchResponse.Used = true;
        return ReadModule(jaunt, jaunt.CreateUint8Array(fetchResponse.Bytes ?? []));
    }

    private JsValue InstanceResult(WasmModuleObject module, WasmInstanceObject instance)
    {
        var result = NewObject();
        result.DefineOwnProperty("module", PropertyDescriptor.Data(JsValue.From(module), enumerable: true));
        result.DefineOwnProperty("instance", PropertyDescriptor.Data(JsValue.From(instance), enumerable: true));
        return JsValue.From(result);
    }

    private WasmModuleObject ReadModule(HtmlJauntScriptHost jaunt, JsValue bytes)
    {
        var buffer = jaunt.ReadBuffer(bytes, MaximumWasmBytes)
            ?? throw TypeError("WebAssembly bytes must be a Uint8Array or ArrayBuffer");
        using var stream = new MemoryStream(buffer, writable: false);
        var module = WebAssembly.Module.ReadFromBinary(stream);
        ValidateMemoryLimits(module);
        var creator = Compile(module);
        return new WasmModuleObject(module, creator)
        {
            Prototype = _wasmObject?.Get("Module").Data is JsFunction constructor ? constructor.Get("prototype").Data as JsObject : null
        };
    }

    private WasmInstanceObject Instantiate(HtmlJauntScriptHost jaunt, WasmModuleObject module, JsValue importsValue)
    {
        var imports = new ImportDictionary();
        var instanceMemories = new List<WasmMemoryObject>();
        var importsObject = importsValue.Type == JsType.Undefined ? NewObject() : importsValue.Data as JsObject
            ?? throw TypeError("WebAssembly imports must be an object");
        var importMetadata = module.Module.Imports;
        foreach (var item in importMetadata)
        {
            switch (item)
            {
                case WebAssembly.Import.Function function:
                {
                    var namespaceValue = importsObject.Get(function.Module);
                    if (namespaceValue.Data is not JsObject namespaceObject) throw WasmLinkError($"Missing import module '{function.Module}'");
                    var imported = namespaceObject.Get(function.Field);
                    if (imported.Data is not JsFunction callback) throw WasmLinkError($"Import '{function.Module}.{function.Field}' is not a function");
                    var signature = module.Module.Types[checked((int)function.TypeIndex)];
                    var parameters = signature.Parameters.Select(ToClrType).ToArray();
                    var result = signature.Returns.Count switch
                    {
                        0 => typeof(void),
                        1 => ToClrType(signature.Returns[0]),
                        _ => throw WasmLinkError("Multi-value JS function imports are not supported by this host")
                    };
                    var delegateType = Expression.GetDelegateType([.. parameters, result]);
                    var callbackId = Interlocked.Increment(ref _nextWasmImportCallback);
                    WasmImportCallbacks[callbackId] = new(this, callback, parameters, result, jaunt, instanceMemories);
                    _wasmImportIds.Add(callbackId);
                    var thunk = CreateImportThunk(delegateType, callbackId, parameters, result);
                    imports.Add(function.Module, function.Field, new FunctionImport(thunk));
                    break;
                }
                case WebAssembly.Import.Memory memoryImport:
                {
                    var memory = GetImport(importsObject, memoryImport.Module, memoryImport.Field).Data as WasmMemoryObject
                        ?? throw WasmLinkError($"Import '{memoryImport.Module}.{memoryImport.Field}' must be a WebAssembly.Memory");
                    var limits = memoryImport.Type?.ResizableLimits ?? throw WasmLinkError($"Import '{memoryImport.Module}.{memoryImport.Field}' has no memory limits");
                    if (memory.Memory.Current < limits.Minimum || limits.Maximum is { } max && memory.Memory.Current > max)
                        throw WasmLinkError($"Import '{memoryImport.Module}.{memoryImport.Field}' has incompatible memory limits");
                    instanceMemories.Add(memory);
                    imports.Add(memoryImport.Module, memoryImport.Field, new MemoryImport(() => memory.Memory));
                    break;
                }
                case WebAssembly.Import.Table tableImport:
                {
                    var table = GetImport(importsObject, tableImport.Module, tableImport.Field).Data as WasmTableObject
                        ?? throw WasmLinkError($"Import '{tableImport.Module}.{tableImport.Field}' must be a WebAssembly.Table");
                    imports.Add(tableImport.Module, tableImport.Field, table.Native);
                    break;
                }
                case WebAssembly.Import.Global globalImport:
                {
                    var global = GetImport(importsObject, globalImport.Module, globalImport.Field).Data as WasmGlobalObject
                        ?? throw WasmLinkError($"Import '{globalImport.Module}.{globalImport.Field}' must be a WebAssembly.Global");
                    if (global.Mutable != globalImport.IsMutable || global.ValueType != globalImport.ContentType)
                        throw WasmLinkError($"Import '{globalImport.Module}.{globalImport.Field}' has incompatible global type");
                    imports.Add(globalImport.Module, globalImport.Field, CreateRuntimeGlobal(global, globalImport.ContentType));
                    break;
                }
                default:
                    throw WasmLinkError($"Import '{item.Module}.{item.Field}' has an unsupported host reference type");
            }
        }

        var instance = (IDisposable)module.Creator.GetType().GetMethod("Invoke")!.Invoke(module.Creator, [imports])!;
        _wasmInstances.Add(instance);
        var exportsInstance = instance.GetType().GetProperty("Exports")!.GetValue(instance)!;
        var nativeToJsFunctions = new Dictionary<Delegate, JsFunction>();
        JsValue WrapInstanceFunction(Delegate callback) => nativeToJsFunctions.TryGetValue(callback, out var function)
            ? JsValue.From(function) : WrapTableFunction(callback, instanceMemories, jaunt);
        var exports = NewObject();
        foreach (var export in module.Module.Exports)
        {
            if (export.Kind == ExternalKind.Memory)
            {
                var memories = exportsInstance.GetType().GetFields(BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic)
                    .Where(field => field.FieldType == typeof(UnmanagedMemory)).ToArray();
                var memory = export.Index < memories.Length ? memories[export.Index].GetValue(exportsInstance) as UnmanagedMemory : null;
                if (memory is null) throw WasmLinkError($"Memory export '{export.Name}' could not be resolved");
                var memoryObject = new WasmMemoryObject(memory) { Prototype = _wasmMemoryPrototype };
                instanceMemories.Add(memoryObject);
                exports.DefineOwnProperty(export.Name, PropertyDescriptor.Data(JsValue.From(memoryObject), enumerable: true));
                continue;
            }
            if (export.Kind == ExternalKind.Table)
            {
                var property = exportsInstance.GetType().GetProperty(export.Name, BindingFlags.Instance | BindingFlags.Public)
                    ?? throw WasmLinkError($"Table export '{export.Name}' could not be resolved");
                var nativeTable = property.GetValue(exportsInstance) as FunctionTable
                    ?? throw WasmLinkError($"Table export '{export.Name}' has an unsupported reference type");
                exports.DefineOwnProperty(export.Name, PropertyDescriptor.Data(
                    JsValue.From(new WasmTableObject(nativeTable, WrapInstanceFunction) { Prototype = _wasmTablePrototype }), enumerable: true));
                continue;
            }
            if (export.Kind == ExternalKind.Global)
            {
                var property = exportsInstance.GetType().GetProperty(export.Name, BindingFlags.Instance | BindingFlags.Public)
                    ?? throw WasmLinkError($"Global export '{export.Name}' could not be resolved");
                var type = GlobalType(module.Module, export.Index);
                JsValue Read() => FromClrValue(property.GetValue(exportsInstance), property.PropertyType);
                void Write(JsValue value) => property.SetValue(exportsInstance, ToClrValue(value, property.PropertyType));
                var mutable = GlobalMutable(module.Module, export.Index);
                var wrapper = new WasmGlobalObject(type, mutable, Read(), Read, mutable ? Write : null)
                    { Prototype = _wasmGlobalPrototype };
                exports.DefineOwnProperty(export.Name, PropertyDescriptor.Data(JsValue.From(wrapper), enumerable: true));
                continue;
            }
            if (export.Kind != ExternalKind.Function) throw WasmLinkError($"Export '{export.Name}' has an unsupported host reference type");
            var method = exportsInstance.GetType().GetMethod(export.Name, BindingFlags.Instance | BindingFlags.Public)
                ?? throw WasmLinkError($"Export '{export.Name}' could not be resolved");
            var jsFunction = new JsFunction((_, args) =>
            {
                if (_page.Lifetime.IsCancellationRequested) throw TypeError("WebAssembly instance has been released");
                if (args.Length != method.GetParameters().Length) throw TypeError("WebAssembly function argument count mismatch");
                var values = args.Select((value, index) => ToClrValue(value, method.GetParameters()[index].ParameterType)).ToArray();
                foreach (var memory in instanceMemories) memory.SyncToNative(jaunt);
                try { return FromClrValue(method.Invoke(exportsInstance, values), method.ReturnType); }
                catch (TargetInvocationException error) { throw WasmRuntimeError(RootMessage(error)); }
                finally { foreach (var memory in instanceMemories) memory.SyncFromNative(jaunt); }
            }, method.GetParameters().Length)
            {
                Prototype = _functionPrototype
            };
            var nativeDelegate = Delegate.CreateDelegate(Expression.GetDelegateType([.. method.GetParameters().Select(parameter => parameter.ParameterType), method.ReturnType]), exportsInstance, method);
            WasmTableFunctions.Add(jsFunction, nativeDelegate);
            nativeToJsFunctions[nativeDelegate] = jsFunction;
            exports.DefineOwnProperty(export.Name, PropertyDescriptor.Data(JsValue.From(jsFunction), enumerable: true));
        }
        var instanceObject = new WasmInstanceObject(exports, instance) { Prototype = _wasmInstancePrototype };
        return instanceObject;
    }

    private static void ValidateMemoryLimits(WebAssembly.Module module)
    {
        foreach (var memory in module.Memories)
        {
            var limits = memory.ResizableLimits;
            if (memory.Is64Bit || limits.Minimum > MaximumWasmPages || limits.Maximum is { } maximum && maximum > MaximumWasmPages)
                throw new FormatException("WebAssembly memory limits exceed the host limit");
        }
        foreach (var memory in module.Imports.OfType<WebAssembly.Import.Memory>())
        {
            var limits = memory.Type?.ResizableLimits ?? throw new FormatException("WebAssembly memory import has no limits");
            if (limits.Is64Bit || limits.Minimum > MaximumWasmPages || limits.Maximum is { } maximum && maximum > MaximumWasmPages)
                throw new FormatException("WebAssembly memory limits exceed the host limit");
        }
    }

    private static int FunctionTypeIndex(WebAssembly.Module module, uint functionIndex)
    {
        uint importedCount = 0;
        foreach (var import in module.Imports)
        {
            if (import is WebAssembly.Import.Function function)
            {
                if (importedCount++ == functionIndex) return checked((int)function.TypeIndex);
            }
        }
        var localIndex = checked((int)(functionIndex - importedCount));
        return checked((int)module.Functions[localIndex].Type);
    }

    private object Compile(WebAssembly.Module module)
    {
        var compilationModule = module;
        if (module.Exports.Any(item => item.Kind == ExternalKind.Memory))
        {
            using var copy = new MemoryStream();
            module.WriteToBinary(copy);
            copy.Position = 0;
            compilationModule = WebAssembly.Module.ReadFromBinary(copy);
            foreach (var export in compilationModule.Exports.Where(item => item.Kind == ExternalKind.Memory).ToArray())
                compilationModule.Exports.Remove(export);
        }
        var exportFunctions = compilationModule.Exports.Where(item => item.Kind == ExternalKind.Function).ToArray();
        var assembly = AssemblyBuilder.DefineDynamicAssembly(new AssemblyName("ShoneHtml.WebAssembly"), AssemblyBuilderAccess.Run);
        var typeModule = assembly.DefineDynamicModule("WasmExports");
        var builder = typeModule.DefineType("Exports_" + Guid.NewGuid().ToString("N"),
            TypeAttributes.Public | TypeAttributes.Abstract | TypeAttributes.Class);
        foreach (var export in exportFunctions)
        {
            var signature = compilationModule.Types[FunctionTypeIndex(compilationModule, export.Index)];
            var parameters = signature.Parameters.Select(ToClrType).ToArray();
            var result = signature.Returns.Count switch
            {
                0 => typeof(void),
                1 => ToClrType(signature.Returns[0]),
                _ => throw WasmLinkError($"Export '{export.Name}' has an unsupported multi-value signature")
            };
            builder.DefineMethod(export.Name, MethodAttributes.Public | MethodAttributes.Abstract | MethodAttributes.Virtual |
                MethodAttributes.HideBySig | MethodAttributes.NewSlot, result, parameters);
        }
        var exportsType = builder.CreateType()!;
        return typeof(WebAssembly.Module).GetMethod("Compile")!.MakeGenericMethod(exportsType).Invoke(module, null)!;
    }

    private Delegate CreateImportThunk(Type delegateType, int callbackId, Type[] parameters, Type result)
    {
        var method = delegateType.GetMethod("Invoke")!;
        var dynamic = new DynamicMethod("WasmImport_" + callbackId, method.ReturnType,
            method.GetParameters().Select(parameter => parameter.ParameterType).ToArray(), typeof(HtmlScriptHost).Module, skipVisibility: true);
        var il = dynamic.GetILGenerator();
        il.Emit(OpCodes.Ldc_I4, callbackId);
        il.Emit(OpCodes.Ldc_I4, parameters.Length);
        il.Emit(OpCodes.Newarr, typeof(object));
        for (var i = 0; i < parameters.Length; i++)
        {
            il.Emit(OpCodes.Dup);
            il.Emit(OpCodes.Ldc_I4, i);
            il.Emit(OpCodes.Ldarg, i);
            if (parameters[i].IsValueType) il.Emit(OpCodes.Box, parameters[i]);
            il.Emit(OpCodes.Stelem_Ref);
        }
        il.Emit(OpCodes.Call, typeof(HtmlScriptHost).GetMethod(nameof(InvokeWasmImport), BindingFlags.Static | BindingFlags.NonPublic)!);
        if (result == typeof(void)) il.Emit(OpCodes.Pop);
        else if (result.IsValueType) il.Emit(OpCodes.Unbox_Any, result);
        else il.Emit(OpCodes.Castclass, result);
        il.Emit(OpCodes.Ret);
        return dynamic.CreateDelegate(delegateType);
    }

    private static object? InvokeWasmImport(int id, object[] arguments)
    {
        if (!WasmImportCallbacks.TryGetValue(id, out var callback)) throw new ObjectDisposedException("WebAssembly import callback");
        var jsArgs = arguments.Select((argument, index) => FromClrValue(argument, callback.Parameters[index])).ToArray();
        foreach (var memory in callback.Memories) memory.SyncFromNative(callback.Jaunt);
        try
        {
            var value = callback.Jaunt.Invoke(callback.Function, JsValue.Undefined, jsArgs);
            return ToClrValue(value, callback.Result);
        }
        finally { foreach (var memory in callback.Memories) memory.SyncToNative(callback.Jaunt); }
    }

    private sealed record ImportCallback(HtmlScriptHost Host, JsFunction Function, Type[] Parameters, Type Result,
        HtmlJauntScriptHost Jaunt, List<WasmMemoryObject> Memories);

    private JsValue GetImport(JsObject imports, string moduleName, string fieldName)
    {
        var namespaceValue = imports.Get(moduleName);
        if (namespaceValue.Data is not JsObject namespaceObject) throw WasmLinkError($"Missing import module '{moduleName}'");
        return namespaceObject.Get(fieldName);
    }

    private JsValue CreateMemory(JsValue descriptorValue)
    {
        if (descriptorValue.Data is not JsObject descriptor) throw TypeError("WebAssembly.Memory descriptor required");
        var initial = CheckedLimit(descriptor.Get("initial"), MaximumWasmPages, "initial");
        var maximum = descriptor.Get("maximum").Type == JsType.Undefined ? MaximumWasmPages : CheckedLimit(descriptor.Get("maximum"), MaximumWasmPages, "maximum");
        if (maximum is { } max && max < initial) throw TypeError("WebAssembly memory maximum is less than initial");
        var memory = new UnmanagedMemory(initial, maximum);
        _wasmMemories.Add(memory);
        return JsValue.From(new WasmMemoryObject(memory) { Prototype = _wasmMemoryPrototype });
    }

    private uint CheckedLimit(JsValue value, uint maximum, string name)
    {
        var number = value.ToNumber();
        if (!double.IsFinite(number) || number < 0 || number > maximum || Math.Truncate(number) != number)
            throw TypeError($"Invalid WebAssembly memory {name} limit");
        return (uint)number;
    }

    private JsValue CreateTable(JsValue descriptorValue)
    {
        if (descriptorValue.Data is not JsObject descriptor) throw TypeError("WebAssembly.Table descriptor required");
        if (descriptor.Get("element").ToJsString() is not ("anyfunc" or "funcref" or "externref"))
            throw TypeError("Unsupported WebAssembly.Table element type");
        var initial = CheckedLimit(descriptor.Get("initial"), 100_000, "table initial");
        var maximum = descriptor.Get("maximum").Type == JsType.Undefined ? 100_000u : CheckedLimit(descriptor.Get("maximum"), 100_000, "table maximum");
        if (maximum < initial) throw TypeError("WebAssembly table maximum is less than initial");
        if (descriptor.Get("element").ToJsString() == "externref") throw TypeError("WebAssembly.Table externref is not supported by this host");
        var table = new WasmTableObject(new FunctionTable(initial, maximum), callback => WrapTableFunction(callback));
        table.Prototype = _wasmTablePrototype;
        return JsValue.From(table);
    }

    private JsValue WrapTableFunction(Delegate callback, IReadOnlyList<WasmMemoryObject>? memories = null, HtmlJauntScriptHost? jaunt = null)
    {
        var invoke = callback.GetType().GetMethod("Invoke")!;
        var parameters = invoke.GetParameters();
        var function = new JsFunction((_, args) =>
        {
            if (args.Length != parameters.Length) throw TypeError("WebAssembly table function argument count mismatch");
            var values = args.Select((value, index) => ToClrValue(value, parameters[index].ParameterType)).ToArray();
            if (memories is not null && jaunt is not null) foreach (var memory in memories) memory.SyncToNative(jaunt);
            try { return FromClrValue(callback.DynamicInvoke(values), invoke.ReturnType); }
            catch (TargetInvocationException error) { throw WasmRuntimeError(RootMessage(error)); }
            finally { if (memories is not null && jaunt is not null) foreach (var memory in memories) memory.SyncFromNative(jaunt); }
        }, parameters.Length) { Prototype = _functionPrototype };
        WasmTableFunctions.Add(function, callback);
        return JsValue.From(function);
    }

    private JsValue CreateGlobal(JsValue descriptorValue, JsValue initialValue)
    {
        if (descriptorValue.Data is not JsObject descriptor) throw TypeError("WebAssembly.Global descriptor required");
        var typeName = descriptor.Get("value").ToJsString();
        var valueType = typeName switch
        {
            "i32" => WebAssemblyValueType.Int32,
            "i64" => WebAssemblyValueType.Int64,
            "f32" => WebAssemblyValueType.Float32,
            "f64" => WebAssemblyValueType.Float64,
            _ => throw TypeError("Unsupported WebAssembly.Global value type")
        };
        return JsValue.From(new WasmGlobalObject(valueType, IsTruthy(descriptor.Get("mutable")), NormalizeGlobalValue(initialValue, valueType))
            { Prototype = _wasmGlobalPrototype });
    }

    private static bool IsTruthy(JsValue value) => value.ToBoolean();

    private static JsValue NormalizeGlobalValue(JsValue value, WebAssemblyValueType type) => type switch
    {
        WebAssemblyValueType.Int32 => JsValue.From((double)unchecked((int)value.ToNumber())),
        WebAssemblyValueType.Int64 => JsValue.From(new Sdcb.Arithmetic.BigInt(ToI64(value))),
        WebAssemblyValueType.Float32 => JsValue.From((double)(float)value.ToNumber()),
        WebAssemblyValueType.Float64 => JsValue.From(value.ToNumber()),
        _ => throw TypeError("Unsupported WebAssembly.Global value type")
    };

    private Type ClrType(WebAssemblyValueType type) => type switch
    {
        WebAssemblyValueType.Int32 => typeof(int),
        WebAssemblyValueType.Int64 => typeof(long),
        WebAssemblyValueType.Float32 => typeof(float),
        WebAssemblyValueType.Float64 => typeof(double),
        _ => throw WasmLinkError($"Unsupported WebAssembly global type '{type}'")
    };

    private WebAssemblyValueType GlobalType(WebAssembly.Module module, uint index)
    {
        uint imported = 0;
        foreach (var item in module.Imports)
        {
            if (item is WebAssembly.Import.Global global)
            {
                if (imported++ == index) return global.ContentType;
            }
        }
        return module.Globals[checked((int)(index - imported))].ContentType;
    }

    private bool GlobalMutable(WebAssembly.Module module, uint index)
    {
        uint imported = 0;
        foreach (var item in module.Imports)
        {
            if (item is WebAssembly.Import.Global global)
            {
                if (imported++ == index) return global.IsMutable;
            }
        }
        return module.Globals[checked((int)(index - imported))].IsMutable;
    }

    private RuntimeImport CreateRuntimeGlobal(WasmGlobalObject global, WebAssemblyValueType type) => type switch
    {
        WebAssemblyValueType.Int32 => new GlobalImport((Func<int>)(() => unchecked((int)global.Value.ToNumber())), global.Mutable ? (Action<int>)(value => global.Set(JsValue.From((double)value))) : null),
        WebAssemblyValueType.Int64 => new GlobalImport((Func<long>)(() => ToI64(global.Value)), global.Mutable ? (Action<long>)(value => global.Set(JsValue.From(new Sdcb.Arithmetic.BigInt(value)))) : null),
        WebAssemblyValueType.Float32 => new GlobalImport((Func<float>)(() => (float)global.Value.ToNumber()), global.Mutable ? (Action<float>)(value => global.Set(JsValue.From((double)value))) : null),
        WebAssemblyValueType.Float64 => new GlobalImport((Func<double>)(() => global.Value.ToNumber()), global.Mutable ? (Action<double>)(value => global.Set(JsValue.From(value))) : null),
        _ => throw WasmLinkError("Unsupported WebAssembly.Global import type")
    };

    private JsArray ModuleDescriptors(WebAssembly.Module module, bool exports)
    {
        var result = NewArray();
        if (exports)
        {
            foreach (var item in module.Exports)
            {
                var descriptor = NewObject();
                descriptor.DefineOwnProperty("name", PropertyDescriptor.Data(JsValue.From(item.Name), enumerable: true));
                descriptor.DefineOwnProperty("kind", PropertyDescriptor.Data(JsValue.From(KindName(item.Kind)), enumerable: true));
                result.Add(JsValue.From(descriptor));
            }
        }
        else
        {
            foreach (var item in module.Imports)
            {
                var descriptor = NewObject();
                descriptor.DefineOwnProperty("module", PropertyDescriptor.Data(JsValue.From(item.Module), enumerable: true));
                descriptor.DefineOwnProperty("name", PropertyDescriptor.Data(JsValue.From(item.Field), enumerable: true));
                descriptor.DefineOwnProperty("kind", PropertyDescriptor.Data(JsValue.From(KindName(item.Kind)), enumerable: true));
                result.Add(JsValue.From(descriptor));
            }
        }
        return result;
    }

    private static string KindName(ExternalKind kind) => kind switch
    {
        ExternalKind.Function => "function",
        ExternalKind.Memory => "memory",
        ExternalKind.Table => "table",
        ExternalKind.Global => "global",
        ExternalKind.Tag => "tag",
        _ => "unknown"
    };

    private Type ToClrType(WebAssemblyValueType type) => type switch
    {
        WebAssemblyValueType.Int32 => typeof(int),
        WebAssemblyValueType.Int64 => typeof(long),
        WebAssemblyValueType.Float32 => typeof(float),
        WebAssemblyValueType.Float64 => typeof(double),
        _ => throw WasmLinkError($"Unsupported JS WebAssembly value type '{type}'")
    };

    private static long ToI64(JsValue value)
    {
        if (value.Type != JsType.BigInt) throw TypeError("WebAssembly i64 values must be BigInt");
        var integer = System.Numerics.BigInteger.Parse(value.ToJsString(), System.Globalization.CultureInfo.InvariantCulture);
        return unchecked((long)(ulong)(integer & ((System.Numerics.BigInteger.One << 64) - 1)));
    }

    private static ulong ToU64(JsValue value)
    {
        if (value.Type != JsType.BigInt) throw TypeError("WebAssembly i64 values must be BigInt");
        var integer = System.Numerics.BigInteger.Parse(value.ToJsString(), System.Globalization.CultureInfo.InvariantCulture);
        return (ulong)(integer & ((System.Numerics.BigInteger.One << 64) - 1));
    }

    private static object? ToClrValue(JsValue value, Type target)
    {
        if (target == typeof(void)) return null;
        if (target == typeof(long)) return ToI64(value);
        if (target == typeof(ulong)) return ToU64(value);
        var number = value.ToNumber();
        if (target == typeof(int)) return unchecked((int)number);
        if (target == typeof(uint)) return unchecked((uint)number);
        if (target == typeof(float)) return (float)number;
        if (target == typeof(double)) return number;
        throw TypeError("Unsupported WebAssembly JS value conversion");
    }

    private static JsValue FromClrValue(object? value, Type source) => source == typeof(void) ? JsValue.Undefined :
        value switch
        {
            int number => JsValue.From((double)number), uint number => JsValue.From((double)number),
            long number => JsValue.From(new Sdcb.Arithmetic.BigInt(number)), ulong number => JsValue.From(new Sdcb.Arithmetic.BigInt(number)),
            float number => JsValue.From((double)number), double number => JsValue.From(number),
            _ => throw TypeError("Unsupported WebAssembly CLR value conversion")
        };

    private WasmModuleObject AsModule(JsValue value) => value.Data as WasmModuleObject ?? throw TypeError("Expected a WebAssembly.Module");
    private static WasmMemoryObject AsMemory(JsValue value) => value.Data as WasmMemoryObject ?? throw TypeError("Expected a WebAssembly.Memory");
    private static WasmGlobalObject AsGlobal(JsValue value) => value.Data as WasmGlobalObject ?? throw TypeError("Expected a WebAssembly.Global");
    private static WasmTableObject AsTable(JsValue value) => value.Data as WasmTableObject ?? throw TypeError("Expected a WebAssembly.Table");
    private static WasmInstanceObject AsInstance(JsValue value) => value.Data as WasmInstanceObject ?? throw TypeError("Expected a WebAssembly.Instance");
    private JsException WasmLinkError(string message) => new(WasmError("LinkError", message));
    private JsException WasmRuntimeError(string message) => new(WasmError("RuntimeError", message));

    private void DisposeWasmInstances()
    {
        foreach (var instance in _wasmInstances) instance.Dispose();
        _wasmInstances.Clear();
        foreach (var memory in _wasmMemories) memory.Dispose();
        _wasmMemories.Clear();
        foreach (var id in _wasmImportIds) WasmImportCallbacks.TryRemove(id, out _);
        _wasmImportIds.Clear();
    }

    private sealed class WasmMemoryObject(UnmanagedMemory memory) : JsObject
    {
        public UnmanagedMemory Memory { get; } = memory;
        private JsValue _backingView = JsValue.Undefined;
        public uint Grow(JsValue value)
        {
            var pages = value.ToNumber();
            if (!double.IsFinite(pages) || pages < 0 || pages > uint.MaxValue || Math.Truncate(pages) != pages)
                throw new JsException(JsValue.From(new JsError("RangeError", "Invalid WebAssembly memory growth")));
            var previous = Memory.Grow((uint)pages);
            if (previous == uint.MaxValue) throw new JsException(JsValue.From(new JsError("RangeError", "WebAssembly memory limit exceeded")));
            return previous;
        }
        public JsValue CreateBuffer(HtmlJauntScriptHost jaunt)
        {
            if (Memory.Size > MaximumWasmBytes) throw new JsException(JsValue.From(new JsError("RangeError", "WebAssembly memory exceeds the host buffer limit")));
            if (_backingView.Type == JsType.Undefined || jaunt.Uint8Length(_backingView) != Memory.Size)
            {
                var bytes = new byte[checked((int)Memory.Size)];
                if (bytes.Length != 0) System.Runtime.InteropServices.Marshal.Copy(Memory.Start, bytes, 0, bytes.Length);
                _backingView = jaunt.CreateUint8Array(bytes);
            }
            return _backingView.Data is JsObject view ? view.Get("buffer") : JsValue.Undefined;
        }
        public void SyncToNative(HtmlJauntScriptHost jaunt)
        {
            if (_backingView.Type == JsType.Undefined) return;
            var bytes = jaunt.ReadBuffer(_backingView, MaximumWasmBytes);
            if (bytes is null || (long)bytes.Length != Memory.Size) return;
            if (bytes.Length != 0) System.Runtime.InteropServices.Marshal.Copy(bytes, 0, Memory.Start, bytes.Length);
        }
        public void SyncFromNative(HtmlJauntScriptHost jaunt)
        {
            if (_backingView.Type == JsType.Undefined || Memory.Size > MaximumWasmBytes) return;
            var bytes = new byte[checked((int)Memory.Size)];
            if (bytes.Length != 0) System.Runtime.InteropServices.Marshal.Copy(Memory.Start, bytes, 0, bytes.Length);
            if (_backingView.Type == JsType.Undefined || jaunt.Uint8Length(_backingView) != bytes.Length) _backingView = jaunt.CreateUint8Array(bytes);
            else jaunt.WriteUint8(_backingView, bytes);
        }
    }

    private sealed class WasmTableObject(FunctionTable native, Func<Delegate, JsValue> wrap) : JsObject
    {
        private readonly Dictionary<Delegate, JsValue> _functions = [];
        public FunctionTable Native { get; } = native;
        public int Length => checked((int)Native.Length);
        public JsValue Get(JsValue index)
        {
            var callback = Native[CheckedIndex(index)];
            if (callback is null) return JsValue.Null;
            if (_functions.TryGetValue(callback, out var existing)) return existing;
            var value = wrap(callback);
            _functions.Add(callback, value);
            return value;
        }
        public void Set(JsValue index, JsValue value)
        {
            Delegate? callback = null;
            if (value.Type is not (JsType.Null or JsType.Undefined))
            {
                if (value.Data is not JsFunction function || !WasmTableFunctions.TryGetValue(function, out callback))
                    throw new JsException(JsValue.From(new JsError("TypeError", "Only WebAssembly functions can be stored in this table")));
            }
            Native[CheckedIndex(index)] = callback;
            if (callback is not null && value.Data is JsFunction) _functions[callback] = value;
        }
        public int Grow(JsValue deltaValue, JsValue value)
        {
            var delta = deltaValue.ToNumber();
            if (!double.IsFinite(delta) || delta < 0 || delta > uint.MaxValue || Math.Truncate(delta) != delta)
                throw new JsException(JsValue.From(new JsError("RangeError", "WebAssembly table limit exceeded")));
            Delegate? callback = null;
            if (value.Type is not (JsType.Null or JsType.Undefined))
            {
                if (value.Data is not JsFunction function || !WasmTableFunctions.TryGetValue(function, out callback))
                    throw new JsException(JsValue.From(new JsError("TypeError", "Only WebAssembly functions can be stored in this table")));
            }
            var previous = Native.Grow(callback, (uint)delta);
            if (previous == uint.MaxValue) throw new JsException(JsValue.From(new JsError("RangeError", "WebAssembly table limit exceeded")));
            if (callback is not null && value.Data is JsFunction)
                for (uint i = previous; i < previous + (uint)delta; i++) _functions[callback] = value;
            return checked((int)previous);
        }
        private int CheckedIndex(JsValue value)
        {
            var index = value.ToNumber();
            if (!double.IsFinite(index) || index < 0 || index >= Native.Length || Math.Truncate(index) != index)
                throw new JsException(JsValue.From(new JsError("RangeError", "WebAssembly table index out of range")));
            return (int)index;
        }
    }

    private sealed class WasmGlobalObject(WebAssemblyValueType valueType, bool mutable, JsValue value,
        Func<JsValue>? readExternal = null, Action<JsValue>? writeExternal = null) : JsObject
    {
        private JsValue _value = value;
        public WebAssemblyValueType ValueType { get; } = valueType;
        public bool Mutable { get; } = mutable;
        public JsValue Value => readExternal?.Invoke() ?? _value;
        public void Set(JsValue value)
        {
            if (!Mutable) throw new JsException(JsValue.From(new JsError("TypeError", "WebAssembly.Global is immutable")));
            _value = NormalizeGlobalValue(value, ValueType);
            writeExternal?.Invoke(_value);
        }
    }

    private sealed class WasmModuleObject(WebAssembly.Module module, object creator) : JsObject
    {
        public WebAssembly.Module Module { get; } = module;
        public object Creator { get; } = creator;
    }

    private sealed class WasmInstanceObject(JsObject exports, IDisposable instance) : JsObject
    {
        public JsObject Exports { get; } = exports;
        public IDisposable Instance { get; } = instance;
    }
}
