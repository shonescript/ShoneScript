// Copyright (c) 2026 Shone
// SPDX-License-Identifier: MIT

using System.Text;
using ShoneJs.Runtime;

namespace ShoneJs;

/// <summary>Installs the small, host-backed subset of Node core modules used by agents.</summary>
public static class NodeCoreModules
{
    /// <summary>Installs <c>require</c> with fs, path and os modules in the supplied realm.</summary>
    public static void Install(JsEngine engine, string? fileSystemRoot = null, TextWriter? output = null, TextWriter? error = null,
        bool enableNetworkAccess = true)
    {
        ArgumentNullException.ThrowIfNull(engine);
        var modules = new Dictionary<string, JsObject>(StringComparer.Ordinal)
        {
            ["fs"] = CreateFileSystemModule(engine, fileSystemRoot),
            ["path"] = CreatePathModule(),
            ["os"] = CreateOsModule()
        };
        output ??= Console.Out;
        error ??= Console.Error;
        InstallBuffer(engine);
        engine.SetGlobal("require", JsValue.From(new JsFunction(args =>
        {
            var name = args.Length == 0 ? "" : args[0].ToJsString();
            if (modules.TryGetValue(name, out var module)) return JsValue.From(module);
            if (enableNetworkAccess && name is "net" or "http" or "https") return NodeNetworking.Require(engine, name, output, error);
            throw Error("Error", $"Cannot find module '{name}'");
        })));
    }

    private static void InstallBuffer(JsEngine engine)
    {
        JsValue Make(JsValue[] args)
        {
            var bytes = new JsArray();
            if (args.Length != 0 && args[0].Type == JsType.Number)
            {
                var length = Math.Max(0, (int)Math.Truncate(args[0].ToNumber()));
                for (var i = 0; i < length; i++) bytes.Add(JsValue.From(0d));
            }
            else if (args.Length != 0)
            {
                foreach (var ch in Encoding.UTF8.GetBytes(args[0].ToJsString())) bytes.Add(JsValue.From((double)ch));
            }
            bytes.DefineOwnProperty("toString", PropertyDescriptor.Data(JsValue.From(new JsFunction((_, callArgs) =>
            {
                var encoding = callArgs.Length == 0 ? "utf8" : callArgs[0].ToJsString();
                var data = new byte[bytes.Length];
                for (var index = 0; index < data.Length; index++)
                    data[index] = (byte)Math.Clamp((int)Math.Truncate(bytes.Get(index.ToString()).ToNumber()), 0, 255);
                return JsValue.From(encoding.ToLowerInvariant() is "ascii" ? Encoding.ASCII.GetString(data) : Encoding.UTF8.GetString(data));
            })), writable: true, configurable: true));
            return JsValue.From(bytes);
        }
        var buffer = new JsFunction(Make);
        buffer.DefineOwnProperty("from", PropertyDescriptor.Data(JsValue.From(new JsFunction(Make)), writable: true, configurable: true));
        buffer.DefineOwnProperty("alloc", PropertyDescriptor.Data(JsValue.From(new JsFunction(Make)), writable: true, configurable: true));
        engine.SetGlobal("Buffer", JsValue.From(buffer));
    }

    private static JsObject CreateFileSystemModule(JsEngine engine, string? root)
    {
        var module = new JsObject();
        string Resolve(JsValue value)
        {
            var path = value.ToJsString();
            var full = Path.GetFullPath(path, string.IsNullOrWhiteSpace(root) ? Environment.CurrentDirectory : root!);
            if (!string.IsNullOrWhiteSpace(root))
            {
                var basePath = Path.GetFullPath(root!);
                var comparison = OperatingSystem.IsWindows() ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal;
                if (!full.Equals(basePath, comparison) && !full.StartsWith(basePath.TrimEnd(Path.DirectorySeparatorChar) + Path.DirectorySeparatorChar, comparison))
                    throw Error("Error", "Path is outside the configured file-system root");
            }
            return full;
        }
        string EncodingName(JsValue value) => value.Type == JsType.Undefined || value.Type == JsType.Null ? "utf8" : value.ToJsString();
        JsValue Read(JsValue[] args)
        {
            if (args.Length == 0) throw Error("TypeError", "fs.readFileSync requires a path");
            var path = Resolve(args[0]);
            var bytes = File.ReadAllBytes(path);
            return JsValue.From(Decode(bytes, EncodingName(args.Length > 1 ? args[1] : JsValue.Undefined)));
        }
        JsValue Write(JsValue[] args, bool append)
        {
            if (args.Length < 2) throw Error("TypeError", "fs.writeFileSync requires a path and data");
            var path = Resolve(args[0]);
            var text = args[1].ToJsString();
            var utf8 = new UTF8Encoding(encoderShouldEmitUTF8Identifier: false);
            if (append) File.AppendAllText(path, text, utf8);
            else File.WriteAllText(path, text, utf8);
            return JsValue.Undefined;
        }
        Add(module, "readFileSync", args => Read(args));
        Add(module, "writeFileSync", args => Write(args, append: false));
        Add(module, "appendFileSync", args => Write(args, append: true));
        Add(module, "existsSync", args => JsValue.From(args.Length != 0 && File.Exists(Resolve(args[0])) || args.Length != 0 && Directory.Exists(Resolve(args[0]))));
        Add(module, "unlinkSync", args => { File.Delete(Resolve(Require(args, 0))); return JsValue.Undefined; });
        Add(module, "renameSync", args => { if (args.Length < 2) throw Error("TypeError", "fs.renameSync requires two paths"); File.Move(Resolve(args[0]), Resolve(args[1]), overwrite: true); return JsValue.Undefined; });
        Add(module, "mkdirSync", args => { Directory.CreateDirectory(Resolve(Require(args, 0))); return JsValue.Undefined; });
        Add(module, "readdirSync", args =>
        {
            var directory = Resolve(Require(args, 0));
            var result = new JsArray();
            foreach (var entry in Directory.EnumerateFileSystemEntries(directory)) result.Add(JsValue.From(Path.GetFileName(entry)));
            return JsValue.From(result);
        });
        Add(module, "statSync", args =>
        {
            var path = Resolve(Require(args, 0));
            var info = new FileInfo(path);
            var result = new JsObject();
            Add(result, "isFile", _ => JsValue.From(File.Exists(path)));
            Add(result, "isDirectory", _ => JsValue.From(Directory.Exists(path)));
            Add(result, "size", _ => JsValue.From(Directory.Exists(path) ? 0d : info.Length));
            return JsValue.From(result);
        });
        Add(module, "readFile", args => CallbackRead(args, Read, Resolve));
        Add(module, "writeFile", args => CallbackWrite(args, Write, append: false));
        var promises = new JsObject();
        Add(promises, "readFile", args => PromiseCall(() => Read(args)));
        Add(promises, "writeFile", args => PromiseCall(() => Write(args, append: false)));
        Add(promises, "appendFile", args => PromiseCall(() => Write(args, append: true)));
        Add(promises, "mkdir", args => PromiseCall(() => { Directory.CreateDirectory(Resolve(Require(args, 0))); return JsValue.Undefined; }));
        Add(promises, "unlink", args => PromiseCall(() => { File.Delete(Resolve(Require(args, 0))); return JsValue.Undefined; }));
        Add(promises, "readdir", args => PromiseCall(() =>
        {
            var result = new JsArray();
            foreach (var entry in Directory.EnumerateFileSystemEntries(Resolve(Require(args, 0)))) result.Add(JsValue.From(Path.GetFileName(entry)));
            return JsValue.From(result);
        }));
        Add(promises, "stat", args => PromiseCall(() =>
        {
            var path = Resolve(Require(args, 0));
            var info = new FileInfo(path);
            var result = new JsObject();
            Add(result, "isFile", _ => JsValue.From(File.Exists(path)));
            Add(result, "isDirectory", _ => JsValue.From(Directory.Exists(path)));
            Add(result, "size", _ => JsValue.From(Directory.Exists(path) ? 0d : info.Length));
            return JsValue.From(result);
        }));
        module.DefineOwnProperty("promises", PropertyDescriptor.Data(JsValue.From(promises), writable: false, enumerable: true));
        return module;

        JsValue PromiseCall(Func<JsValue> action)
        {
            var promise = engine.CreatePromise(out var resolve, out var reject);
            try { resolve(action()); }
            catch (JsException exception) { reject(exception.Value); }
            catch (Exception exception) { reject(JsValue.From(new JsError("Error", exception.Message))); }
            return promise;
        }

        JsValue CallbackRead(JsValue[] args, Func<JsValue[], JsValue> read, Func<JsValue, string> resolve)
        {
            var callback = args.LastOrDefault(value => value.Data is JsFunction).Data as JsFunction;
            if (callback is null) return read(args);
            try { callback.Call(JsValue.Undefined, [JsValue.Null, read(args)]); }
            catch (Exception error) { callback.Call(JsValue.Undefined, [JsValue.From(error.Message), JsValue.Undefined]); }
            return JsValue.Undefined;
        }
        JsValue CallbackWrite(JsValue[] args, Func<JsValue[], bool, JsValue> write, bool append)
        {
            var callback = args.LastOrDefault(value => value.Data is JsFunction).Data as JsFunction;
            if (callback is null) return write(args, append);
            try { write(args, append); callback.Call(JsValue.Undefined, [JsValue.Null]); }
            catch (Exception error) { callback.Call(JsValue.Undefined, [JsValue.From(error.Message)]); }
            return JsValue.Undefined;
        }
    }

    private static JsObject CreatePathModule()
    {
        var module = new JsObject();
        Add(module, "join", args => JsValue.From(Path.Combine(args.Select(value => value.ToJsString()).ToArray())));
        Add(module, "resolve", args => JsValue.From(Path.GetFullPath(Path.Combine(args.Select(value => value.ToJsString()).ToArray()))));
        Add(module, "dirname", args => JsValue.From(Path.GetDirectoryName(args.Length == 0 ? "." : args[0].ToJsString()) ?? "."));
        Add(module, "basename", args => JsValue.From(Path.GetFileName(args.Length == 0 ? "" : args[0].ToJsString())));
        Add(module, "extname", args => JsValue.From(Path.GetExtension(args.Length == 0 ? "" : args[0].ToJsString())));
        Add(module, "sep", _ => JsValue.From(Path.DirectorySeparatorChar.ToString()));
        return module;
    }

    private static JsObject CreateOsModule()
    {
        var module = new JsObject();
        Add(module, "platform", _ => JsValue.From(Environment.OSVersion.Platform.ToString().ToLowerInvariant()));
        Add(module, "homedir", _ => JsValue.From(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile)));
        Add(module, "tmpdir", _ => JsValue.From(Path.GetTempPath().TrimEnd(Path.DirectorySeparatorChar)));
        Add(module, "cpus", _ =>
        {
            var cpus = new JsArray();
            for (var i = 0; i < Environment.ProcessorCount; i++) cpus.Add(JsValue.From(new JsObject()));
            return JsValue.From(cpus);
        });
        return module;
    }

    private static string Decode(byte[] bytes, string encoding) => encoding.ToLowerInvariant() switch
    {
        "utf8" or "utf-8" => Encoding.UTF8.GetString(bytes),
        "ascii" => Encoding.ASCII.GetString(bytes),
        "utf16le" or "utf-16le" => Encoding.Unicode.GetString(bytes),
        _ => Encoding.UTF8.GetString(bytes)
    };

    private static JsValue Require(JsValue[] args, int index) => args.Length > index ? args[index] : throw Error("TypeError", "Missing argument");
    private static JsException Error(string name, string message) => new(JsValue.From(new JsError(name, message)));
    private static void Add(JsObject target, string name, Func<JsValue[], JsValue> callback) =>
        target.DefineOwnProperty(name, PropertyDescriptor.Data(JsValue.From(new JsFunction(callback)), writable: true, enumerable: true, configurable: true));
}
