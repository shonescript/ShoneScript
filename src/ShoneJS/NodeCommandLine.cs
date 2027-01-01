// Copyright (c) 2026 Shone
// SPDX-License-Identifier: MIT

using System.Diagnostics;
using System.Text;
using ShoneJs.Parsing;
using ShoneJs.Runtime;

namespace ShoneJs;

/// <summary>Options for the in-process Node-compatible script runner.</summary>
public sealed class NodeCommandLineOptions
{
    public TextWriter Output { get; init; } = Console.Out;
    public TextWriter Error { get; init; } = Console.Error;
    public TextReader Input { get; init; } = Console.In;
    public JsEngineOptions EngineOptions { get; init; } = new();
    /// <summary>Optional root limiting file-system APIs exposed by the Node modules.</summary>
    public string? FileSystemRoot { get; init; }
    /// <summary>Enables network-backed core modules. It defaults to enabled for Node compatibility.</summary>
    public bool EnableNetworkAccess { get; init; } = true;
}

/// <summary>Captured output from an external command.</summary>
public sealed record NodeExternalProcessResult(int ExitCode, string StandardOutput, string StandardError);

internal sealed class NodeExitException(int code) : Exception
{
    public int Code { get; } = code;
}

/// <summary>Runs common <c>node</c> forms in-process and delegates other tools to Process.</summary>
public static class NodeCommandLine
{
    private static readonly UTF8Encoding Utf8 = new(encoderShouldEmitUTF8Identifier: true, throwOnInvalidBytes: true);

    public static bool IsNodeCommand(string? command) => command is not null &&
        (string.Equals(command, "node", StringComparison.OrdinalIgnoreCase) || string.Equals(command, "nodejs", StringComparison.OrdinalIgnoreCase));

    public static int Run(IReadOnlyList<string> arguments, NodeCommandLineOptions? options = null)
    {
        ArgumentNullException.ThrowIfNull(arguments);
        options ??= new NodeCommandLineOptions();
        int offset = arguments.Count != 0 && IsNodeCommand(arguments[0]) ? 1 : 0;
        var command = arguments.Skip(offset).ToArray();
        if (command is ["-h" or "--help"])
        {
            options.Output.WriteLine("Usage: node [-e <script> | <script.js>]");
            return 0;
        }
        if (command is ["--version" or "-v"])
        {
            options.Output.WriteLine("ShoneJs (Node-compatible runner)");
            return 0;
        }
        string source;
        string fileName = "<stdin>";
        bool isInline = false;
        try
        {
            if (command is ["-e" or "--eval", var inlineSource, ..])
            {
                source = inlineSource;
                fileName = "<command>";
                isInline = true;
            }
            else if (command is ["-p" or "--print", var expression, ..])
            {
                source = expression;
                fileName = "<command>";
                isInline = true;
            }
            else if (command.Length == 0)
            {
                source = options.Input.ReadToEnd();
                fileName = "<stdin>";
            }
            else if (command[0].StartsWith('-', StringComparison.Ordinal))
            {
                options.Error.WriteLine($"node: unsupported option '{command[0]}'");
                return 2;
            }
            else
            {
                fileName = command[0];
                source = File.ReadAllText(fileName, Utf8);
            }
        }
        catch (DecoderFallbackException)
        {
            options.Error.WriteLine($"{fileName}: source is not valid UTF-8.");
            return 1;
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException)
        {
            options.Error.WriteLine($"{fileName}: {error.Message}");
            return 1;
        }

        var engine = new JsEngine(options.EngineOptions);
        try
        {
            var scriptArguments = isInline ? command.Skip(2) : command.Skip(1);
            var args = (isInline ? new[] { "node" } : new[] { "node", fileName }).Concat(scriptArguments).Select(JsValue.From).ToArray();
            engine.SetGlobal("process", JsValue.From(CreateProcessObject(args, engine)));
            NodeCoreModules.Install(engine, options.FileSystemRoot, options.Output, options.Error, options.EnableNetworkAccess);
            InstallConsole(engine, options.Output, options.Error);
            var result = engine.EvaluateScript(source, fileName == "<stdin>" || fileName == "<command>" ? null : new Uri(Path.GetFullPath(fileName)));
            engine.DrainJobs();
            if (command.Length > 0 && command[0] is "-p" or "--print") options.Output.WriteLine(result);
            var exitCode = engine.GetGlobal("process").ObjectValue?.Get("exitCode").ToNumber() ?? 0;
            return double.IsFinite(exitCode) ? (int)Math.Clamp(Math.Truncate(exitCode), 0, 255) : 1;
        }
        catch (NodeExitException exit) { return Math.Clamp(exit.Code, 0, 255); }
        catch (JsSyntaxException error)
        {
            options.Error.WriteLine($"{fileName}:{error.Line}:{error.Column}: SyntaxError: {error.Message}");
            return 1;
        }
        catch (JsException error)
        {
            options.Error.WriteLine($"{fileName}: {error.ErrorName ?? "Error"}: {error.Message}");
            return 1;
        }
    }

    public static NodeExternalProcessResult RunExternal(string fileName, IEnumerable<string>? arguments = null,
        string? workingDirectory = null, CancellationToken cancellationToken = default) =>
        RunExternalAsync(fileName, arguments, workingDirectory, cancellationToken).GetAwaiter().GetResult();

    public static int RunCommand(IReadOnlyList<string> command, NodeCommandLineOptions? options = null, string? workingDirectory = null)
    {
        ArgumentNullException.ThrowIfNull(command);
        options ??= new NodeCommandLineOptions();
        if (command.Count != 0 && IsNodeCommand(command[0]))
            return Run(command, options);
        if (command.Count == 0) { options.Error.WriteLine("No command specified."); return 2; }
        var result = RunExternal(command[0], command.Skip(1), workingDirectory, options.EngineOptions.CancellationToken);
        options.Output.Write(result.StandardOutput);
        options.Error.Write(result.StandardError);
        return result.ExitCode;
    }

    public static async Task<NodeExternalProcessResult> RunExternalAsync(string fileName, IEnumerable<string>? arguments = null,
        string? workingDirectory = null, CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(fileName);
        using var process = new Process { StartInfo = new ProcessStartInfo(fileName)
        {
            UseShellExecute = false, RedirectStandardOutput = true, RedirectStandardError = true,
            CreateNoWindow = true, WorkingDirectory = string.IsNullOrWhiteSpace(workingDirectory) ? Environment.CurrentDirectory : workingDirectory
        }};
        if (arguments is not null) foreach (var argument in arguments) process.StartInfo.ArgumentList.Add(argument);
        if (!process.Start()) throw new InvalidOperationException($"Could not start external command '{fileName}'.");
        using var registration = cancellationToken.Register(static state => { try { ((Process)state!).Kill(true); } catch { } }, process);
        var output = process.StandardOutput.ReadToEndAsync(cancellationToken);
        var error = process.StandardError.ReadToEndAsync(cancellationToken);
        await process.WaitForExitAsync(cancellationToken).ConfigureAwait(false);
        return new NodeExternalProcessResult(process.ExitCode, await output.ConfigureAwait(false), await error.ConfigureAwait(false));
    }

    private static JsObject CreateProcessObject(JsValue[] argv, JsEngine engine)
    {
        var process = new JsObject();
        var args = new JsArray();
        foreach (var arg in argv) args.Add(arg);
        process.DefineOwnProperty("argv", PropertyDescriptor.Data(JsValue.From(args), writable: true, configurable: true));
        var environment = new JsObject();
        foreach (System.Collections.DictionaryEntry entry in Environment.GetEnvironmentVariables())
            if (entry.Key is string name && entry.Value is not null)
                environment.DefineOwnProperty(name, PropertyDescriptor.Data(JsValue.From(entry.Value.ToString()!), writable: true, enumerable: true, configurable: true));
        process.DefineOwnProperty("env", PropertyDescriptor.Data(JsValue.From(environment), writable: true, configurable: true));
        process.DefineOwnProperty("cwd", PropertyDescriptor.Data(JsValue.From(new JsFunction(_ => JsValue.From(Environment.CurrentDirectory))), writable: true, configurable: true));
        process.DefineOwnProperty("chdir", PropertyDescriptor.Data(JsValue.From(new JsFunction(args =>
        {
            if (args.Length == 0) throw new NodeExitException(1);
            Environment.CurrentDirectory = args[0].ToJsString();
            return JsValue.Undefined;
        })), writable: true, configurable: true));
        process.DefineOwnProperty("platform", PropertyDescriptor.Data(JsValue.From(Environment.OSVersion.Platform.ToString().ToLowerInvariant()), writable: false, configurable: true));
        process.DefineOwnProperty("version", PropertyDescriptor.Data(JsValue.From("v24.0.0-shone"), writable: false, configurable: true));
        process.DefineOwnProperty("pid", PropertyDescriptor.Data(JsValue.From((double)Environment.ProcessId), writable: false, configurable: true));
        process.DefineOwnProperty("nextTick", PropertyDescriptor.Data(JsValue.From(new JsFunction(args =>
        {
            if (args.FirstOrDefault().Data is JsFunction callback)
                engine.EnqueueMicrotask(() => callback.Call(JsValue.Undefined, args.Skip(1).ToArray()));
            return JsValue.Undefined;
        })), writable: true, configurable: true));
        process.DefineOwnProperty("exitCode", PropertyDescriptor.Data(JsValue.From(0d), writable: true, configurable: true));
        process.DefineOwnProperty("exit", PropertyDescriptor.Data(JsValue.From(new JsFunction(args =>
        {
            var value = args.Length == 0 ? 0 : (int)Math.Truncate(args[0].ToNumber());
            throw new NodeExitException(value);
        })), writable: true, configurable: true));
        return process;
    }

    private static void InstallConsole(JsEngine engine, TextWriter output, TextWriter error)
    {
        var console = new JsObject();
        JsValue Write(TextWriter writer, JsValue[] args)
        {
            writer.WriteLine(string.Join(" ", args.Select(value => value.ToJsString())));
            return JsValue.Undefined;
        }
        console.DefineOwnProperty("log", PropertyDescriptor.Data(JsValue.From(new JsFunction(args => Write(output, args))), writable: true, configurable: true));
        console.DefineOwnProperty("error", PropertyDescriptor.Data(JsValue.From(new JsFunction(args => Write(error, args))), writable: true, configurable: true));
        engine.SetGlobal("console", JsValue.From(console));
    }
}
