// Copyright (c) 2026 Shone
// SPDX-License-Identifier: MIT

using System.Text;
using ShoneJs;
using ShoneJs.Parsing;
using ShoneJs.Runtime;
using ShoneLisp;
using ShoneLisp.Parsing;
using ShoneLisp.Runtime;
using ShoneLua;
using ShonePy;
using ShoneProlog;

const string usage = """
    Usage: ShoneScript [--ts] [--bigfloat] [-e <script>]
           TypeScript syntax is enabled by default; --ts is retained as a compatibility flag.
           ShoneScript --py [-e <script>]
           ShoneScript --lisp [-e <script>]
           ShoneScript --lua [-e <script>]
           ShoneScript --prolog [-e <query>] [<file>]
           ShoneScript node [-e <script> | <file.js>]
           ShoneScript python [-c <script> | <file.py>]
           ShoneScript -h | --help
    Pipe a complete script to stdin or use the JavaScript prompt with no arguments.
    """;

Console.OutputEncoding = new UTF8Encoding(encoderShouldEmitUTF8Identifier: false);

var language = args is ["--py" or "--lisp" or "--lua" or "--prolog", ..] ? args[0] : null;
if (language is not null) args = args[1..];

bool enableBigFloat = false;
if (language is null)
{
    int optionCount = 0;
    while (optionCount < args.Length)
    {
        if (args[optionCount] == "--ts")
        {
            optionCount++;
            continue;
        }
        if (enableBigFloat || args[optionCount] != "--bigfloat") break;
        enableBigFloat = true;
        optionCount++;
    }
    args = args[optionCount..];
}

if (args is ["-h" or "--help"])
{
    Console.WriteLine(usage);
    return 0;
}

// Keep the familiar `python script.py` spelling available for agents that
// invoke this host as a command runner. Python source is interpreted in the
// current process. Package managers and other tools remain external commands.
if (args.Length > 0 && PythonCommandLine.IsPythonCommand(args[0]))
    return PythonCommandLine.RunCommand(args);
if (args.Length > 0 && NodeCommandLine.IsNodeCommand(args[0]))
    return NodeCommandLine.RunCommand(args);

if (language is not null)
{
    if (language == "--prolog")
    {
        if (args is ["-e", var query]) return EvaluateProlog(query, "<command>");
        if (args.Length == 0 && Console.IsInputRedirected)
            return EvaluateInput(EvaluateProlog);
        if (args is [var file]) return EvaluateInput(EvaluateProlog, file);
    }
    else
    {
        if (args is ["-e", var script]) return EvaluateScript(language, script, "<command>");
        if (args.Length == 0 && Console.IsInputRedirected)
            return EvaluateInput((source, fileName) => EvaluateScript(language, source, fileName));
        if (language == "--py" && args is [var file])
            return PythonCommandLine.Run(["python", file]);
    }
    Console.Error.WriteLine(usage);
    return 2;
}

var engine = new JsEngine(new JsEngineOptions { EnableBigFloat = enableBigFloat });

if (args is ["-e", var source])
    return Evaluate(engine, source);

if (args.Length != 0)
{
    Console.Error.WriteLine(usage);
    return 2;
}

if (Console.IsInputRedirected)
    return EvaluateInput((source, _) => Evaluate(engine, source));

Console.WriteLine("ShoneJs. Enter one script per line. Type .exit to quit.");
while (true)
{
    Console.Write("js> ");
    var line = Console.ReadLine();
    if (line is null || line.Trim() == ".exit")
        return 0;
    if (!string.IsNullOrWhiteSpace(line))
        Evaluate(engine, line);
}

static int EvaluateInput(Func<string, string, int> evaluate, string? file = null)
{
    var fileName = file ?? "<stdin>";
    string source;
    try
    {
        var encoding = new UTF8Encoding(encoderShouldEmitUTF8Identifier: true, throwOnInvalidBytes: true);
        using var reader = file is null
            ? new StreamReader(Console.OpenStandardInput(), encoding, detectEncodingFromByteOrderMarks: false)
            : new StreamReader(file, encoding, detectEncodingFromByteOrderMarks: false);
        source = reader.ReadToEnd();
    }
    catch (DecoderFallbackException)
    {
        Console.Error.WriteLine($"{fileName}: Source is not valid UTF-8.");
        return 1;
    }
    catch (Exception error) when (error is IOException or UnauthorizedAccessException)
    {
        Console.Error.WriteLine($"{fileName}: {error.Message}");
        return 1;
    }
    return evaluate(source, fileName);
}

static int EvaluateProlog(string source, string fileName)
{
    try
    {
        var engine = new PrologEngine();
        var result = engine.Evaluate(source, fileName);
        if (!result.Succeeded) { Console.WriteLine("false."); return 1; }
        foreach (var solution in result.Solutions)
            Console.WriteLine(solution.Bindings.Count == 0 ? "true." : string.Join(", ", solution.Bindings.Select(binding => $"{binding.Key} = {binding.Value}")) + ".");
        return 0;
    }
    catch (PrologParseException error)
    {
        return ReportDiagnostic(error.FileName ?? fileName, error.Position, "SyntaxError", error.Message);
    }
    catch (PrologRuntimeException error)
    {
        Console.Error.WriteLine($"{fileName}: RuntimeError: {error.Message}");
        return 1;
    }
}

static int EvaluateScript(string language, string source, string fileName)
{
    try
    {
        switch (language)
        {
            case "--lisp":
                var lisp = new LispEngine(output: Console.Out).Execute(source, fileName);
                if (!lisp.IsUnspecified) Console.WriteLine(lisp);
                return 0;
            case "--lua":
                var lua = new LuaEngine(output: Console.Out).Execute(source, fileName);
                if (lua.HasReturnValue) Console.WriteLine(lua.Value);
                return 0;
            default:
                return EvaluatePython(source, fileName);
        }
    }
    catch (LispParseException error)
    {
        return ReportDiagnostic(error.FileName ?? fileName, error.Position, "SyntaxError", error.Message);
    }
    catch (LuaParseException error)
    {
        return ReportDiagnostic(error.FileName ?? fileName, error.Position, "SyntaxError", error.Message);
    }
    catch (LispRuntimeException error)
    {
        return ReportDiagnostic(error.FileName ?? fileName, error.Position, "RuntimeError", error.Message);
    }
    catch (LuaRuntimeException error)
    {
        return ReportDiagnostic(error.FileName ?? fileName, error.Position, "RuntimeError", error.Message);
    }
}

static int ReportDiagnostic(string fileName, SourcePosition position, string kind, string message)
{
    Console.Error.WriteLine($"{fileName}:{position.Line}:{position.Column}: {kind}: {message}");
    return 1;
}

static int EvaluatePython(string source, string fileName)
{
    try
    {
        var engine = new PythonEngine(new PythonOptions { Output = Console.Out });
        var result = engine.Evaluate(source, fileName);
        if (result.Type != PyType.None) Console.WriteLine(result);
        return 0;
    }
    catch (PythonException error)
    {
        var location = error.Line > 0 ? $"{error.FileName ?? fileName}:{error.Line}:{error.Column}: " : "";
        Console.Error.WriteLine($"{location}{error.ErrorName}: {error.Message}");
        return 1;
    }
}

// Keep script evaluation and job draining together so promise jobs finish before the result is printed.
static int Evaluate(JsEngine engine, string source)
{
    try
    {
        var result = engine.Evaluate(source);
        engine.DrainJobs();
        Console.WriteLine(result.ToString());
        return 0;
    }
    catch (JsSyntaxException error)
    {
        Console.Error.WriteLine($"SyntaxError: {error.Message}");
    }
    catch (JsException error)
    {
        Console.Error.WriteLine(error.ErrorName is { } name
            ? $"{name}: {error.Message}"
            : $"Uncaught: {error.Message}");
    }
    catch (InvalidOperationException error)
    {
        Console.Error.WriteLine(error.Message);
    }

    return 1;
}
