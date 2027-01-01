// Copyright (c) 2026 Shone
// SPDX-License-Identifier: MIT

using ShonePy.Parsing;
using ShonePy.Runtime;

namespace ShonePy;

public sealed class PythonOptions
{
    public TextWriter Output { get; set; } = TextWriter.Null;
    public int MaximumSteps { get; set; } = 1_000_000;
    public int MaximumCallDepth { get; set; } = 128;
    public CancellationToken CancellationToken { get; set; }
    /// <summary>Explicit source module roots. An empty list prevents filesystem lookups, including for package children.</summary>
    public IList<string> SearchPaths { get; } = new List<string>();
    /// <summary>Command-line arguments exposed through <c>sys.argv</c>.</summary>
    public IList<string> Arguments { get; } = new List<string>();
    /// <summary>Script name exposed through <c>sys.argv[0]</c> when no arguments are supplied.</summary>
    public string ScriptName { get; set; } = "python";
}

public sealed class ParsedPythonScript
{
    internal ParsedPythonScript(ModuleSyntax syntax) => Syntax = syntax;
    internal ModuleSyntax Syntax { get; }
}

/// <summary>Interprets Python source in a persistent global environment.</summary>
public sealed class PythonEngine
{
    private readonly PyInterpreter _interpreter;
    public PythonOptions Options { get; }

    public PythonEngine(PythonOptions? options = null)
    {
        Options = options ?? new PythonOptions();
        _interpreter = new PyInterpreter(Options);
    }

    public ParsedPythonScript ParseScript(string source, string? fileName = null)
    {
        ArgumentNullException.ThrowIfNull(source);
        Options.CancellationToken.ThrowIfCancellationRequested();
        return new ParsedPythonScript(Parser.Parse(source, fileName));
    }

    public PyValue Execute(ParsedPythonScript script)
    {
        ArgumentNullException.ThrowIfNull(script);
        return _interpreter.Execute(script.Syntax);
    }

    public PyValue Evaluate(string source, string? fileName = null) => Execute(ParseScript(source, fileName));

    /// <summary>Runs a managed coroutine created by this engine to completion and returns its result.</summary>
    public PyValue RunCoroutine(PyValue coroutine) => _interpreter.RunCoroutine(coroutine);

    public void SetGlobal(string name, PyValue value) => _interpreter.SetGlobal(name, value);
    public PyValue GetGlobal(string name) => _interpreter.GetGlobal(name);
}
