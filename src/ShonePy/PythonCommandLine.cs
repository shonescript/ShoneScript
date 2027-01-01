// Copyright (c) 2026 Shone
// SPDX-License-Identifier: MIT

using System.Diagnostics;
using System.Text;

namespace ShonePy;

/// <summary>Options used by <see cref="PythonCommandLine.Run"/>.</summary>
public sealed class PythonCommandLineOptions
{
    /// <summary>Receives values printed by the interpreted script.</summary>
    public TextWriter Output { get; init; } = Console.Out;

    /// <summary>Receives diagnostics and command-line errors.</summary>
    public TextWriter Error { get; init; } = Console.Error;

    /// <summary>Provides script input when no source argument is supplied.</summary>
    public TextReader Input { get; init; } = Console.In;

    /// <summary>Options forwarded to each newly created <see cref="PythonEngine"/>.</summary>
    public PythonOptions EngineOptions { get; init; } = new();
}

/// <summary>The captured result of a command launched through the host process API.</summary>
public sealed record ExternalProcessResult(int ExitCode, string StandardOutput, string StandardError);

/// <summary>
/// Implements the commonly used, in-process part of the Python command line.
/// The supported forms are equivalent to <c>python -c code</c>,
/// <c>python script.py</c>, and reading a script from standard input. Commands
/// that are outside the interpreter, such as pip, can be launched with
/// <see cref="RunExternal"/>.
/// </summary>
public static class PythonCommandLine
{
    private static readonly UTF8Encoding Utf8 = new(encoderShouldEmitUTF8Identifier: true, throwOnInvalidBytes: true);

    /// <summary>Returns true when a command name denotes a Python interpreter invocation.</summary>
    public static bool IsPythonCommand(string? command) => command is not null &&
        (string.Equals(command, "python", StringComparison.OrdinalIgnoreCase) ||
         string.Equals(command, "python3", StringComparison.OrdinalIgnoreCase) ||
         string.Equals(command, "py", StringComparison.OrdinalIgnoreCase));

    /// <summary>
    /// Runs a Python command without starting another interpreter process. The argument
    /// list may include the interpreter name as its first item.
    /// </summary>
    public static int Run(IReadOnlyList<string> arguments, PythonCommandLineOptions? options = null)
    {
        ArgumentNullException.ThrowIfNull(arguments);
        options ??= new PythonCommandLineOptions();
        var engineOptions = CloneEngineOptions(options.EngineOptions, options.Output);

        int offset = arguments.Count != 0 && IsPythonCommand(arguments[0]) ? 1 : 0;
        var commandArguments = arguments.Skip(offset).ToArray();
        if (commandArguments is ["-h" or "--help"])
        {
            options.Output.WriteLine("Usage: python [-c <code> | -e <code> | <script.py>]");
            return 0;
        }
        if (commandArguments is ["--version" or "-V"])
        {
            options.Output.WriteLine("ShonePy (Python 3.15 target, partial implementation)");
            return 0;
        }

        string? source;
        string fileName;
        if (commandArguments is ["-c" or "-e", var inlineSource, ..])
        {
            source = inlineSource;
            fileName = "<command>";
            engineOptions.ScriptName = "-c";
            foreach (var argument in commandArguments.Skip(2)) engineOptions.Arguments.Add(argument);
        }
        else if (commandArguments.Length == 0)
        {
            source = ReadInput(options.Input, options.Error, out fileName);
            if (source is null) return 1;
            engineOptions.ScriptName = "-";
        }
        else if (commandArguments[0].StartsWith('-', StringComparison.Ordinal))
        {
            options.Error.WriteLine("python: unsupported option '" + commandArguments[0] + "'");
            return 2;
        }
        else
        {
            fileName = commandArguments[0];
            try { source = File.ReadAllText(fileName, Utf8); }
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
            engineOptions.SearchPaths.Add(Path.GetDirectoryName(Path.GetFullPath(fileName))!);
            engineOptions.ScriptName = fileName;
            foreach (var argument in commandArguments.Skip(1)) engineOptions.Arguments.Add(argument);
        }

        try
        {
            var engine = new PythonEngine(engineOptions);
            // Python's command line does not print the completion value of a
            // top-level expression. It only emits output explicitly written by
            // the script through print or another stream operation.
            var result = engine.Evaluate(source!, fileName);
            return 0;
        }
        catch (PythonException error)
        {
            var location = error.Line > 0 ? $"{error.FileName ?? fileName}:{error.Line}:{error.Column}: " : $"{fileName}: ";
            options.Error.WriteLine($"{location}{error.ErrorName}: {error.Message}");
            return 1;
        }
    }

    /// <summary>Runs an external command such as pip and captures both output streams.</summary>
    public static ExternalProcessResult RunExternal(string fileName, IEnumerable<string>? arguments = null,
        string? workingDirectory = null, CancellationToken cancellationToken = default) =>
        RunExternalAsync(fileName, arguments, workingDirectory, cancellationToken).GetAwaiter().GetResult();

    /// <summary>
    /// Dispatches a command to the in-process Python runner when it is a Python
    /// interpreter command. Other commands are started through
    /// <see cref="System.Diagnostics.Process"/> and their captured streams are
    /// forwarded to the supplied writers.
    /// </summary>
    public static int RunCommand(IReadOnlyList<string> command, PythonCommandLineOptions? options = null,
        string? workingDirectory = null)
    {
        ArgumentNullException.ThrowIfNull(command);
        options ??= new PythonCommandLineOptions();
        if (command.Count != 0 && IsPythonCommand(command[0]))
        {
            // Module tools such as `python -m pip` belong to the external
            // process boundary. Script execution itself remains in-process.
            if (command.Count < 2 || (command[1] != "-m" && command[1] != "--module"))
                return Run(command, options);
        }
        if (command.Count == 0)
        {
            options.Error.WriteLine("No command specified.");
            return 2;
        }
        var result = RunExternal(command[0], command.Skip(1), workingDirectory,
            options.EngineOptions.CancellationToken);
        if (result.StandardOutput.Length != 0) options.Output.Write(result.StandardOutput);
        if (result.StandardError.Length != 0) options.Error.Write(result.StandardError);
        return result.ExitCode;
    }

    /// <summary>Asynchronously runs an external command such as pip.</summary>
    public static async Task<ExternalProcessResult> RunExternalAsync(string fileName,
        IEnumerable<string>? arguments = null, string? workingDirectory = null,
        CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(fileName);
        using var process = new Process
        {
            StartInfo = new ProcessStartInfo(fileName)
            {
                UseShellExecute = false,
                RedirectStandardOutput = true,
                RedirectStandardError = true,
                CreateNoWindow = true,
                WorkingDirectory = string.IsNullOrWhiteSpace(workingDirectory) ? Environment.CurrentDirectory : workingDirectory
            }
        };
        if (arguments is not null)
            foreach (var argument in arguments) process.StartInfo.ArgumentList.Add(argument);
        if (!process.Start()) throw new InvalidOperationException($"Could not start external command '{fileName}'.");

        using var registration = cancellationToken.Register(static state =>
        {
            try { ((Process)state!).Kill(entireProcessTree: true); } catch { }
        }, process);
        Task<string> output = process.StandardOutput.ReadToEndAsync(cancellationToken);
        Task<string> error = process.StandardError.ReadToEndAsync(cancellationToken);
        await process.WaitForExitAsync(cancellationToken).ConfigureAwait(false);
        return new ExternalProcessResult(process.ExitCode, await output.ConfigureAwait(false), await error.ConfigureAwait(false));
    }

    private static string? ReadInput(TextReader input, TextWriter error, out string fileName)
    {
        fileName = "<stdin>";
        try { return input.ReadToEnd(); }
        catch (DecoderFallbackException)
        {
            error.WriteLine("<stdin>: source is not valid UTF-8.");
            return null;
        }
    }

    private static PythonOptions CloneEngineOptions(PythonOptions source, TextWriter output)
    {
        var clone = new PythonOptions
        {
            Output = output,
            MaximumSteps = source.MaximumSteps,
            MaximumCallDepth = source.MaximumCallDepth,
            CancellationToken = source.CancellationToken,
            ScriptName = source.ScriptName
        };
        foreach (var path in source.SearchPaths) clone.SearchPaths.Add(path);
        foreach (var argument in source.Arguments) clone.Arguments.Add(argument);
        return clone;
    }
}
