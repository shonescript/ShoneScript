using System.Globalization;
using Microsoft.ClearScript;
using Microsoft.ClearScript.V8;
using ShoneJs;
using ShoneJs.Runtime;

namespace ShoneHtml.JsDiff;

/// <summary>A JS engine under comparison. Each probe gets a fresh adapter instance.</summary>
public interface IJsEngineAdapter : IDisposable
{
    string Name { get; }
    string Version { get; }
    EngineOutcome Probe(FeatureCase feature, string source);
}

/// <summary>ClearScript V8 adapter: compile = parse check, evaluate = runtime check.</summary>
public sealed class V8EngineAdapter : IJsEngineAdapter
{
    private readonly V8ScriptEngine _engine = new(V8ScriptEngineFlags.HideHostExceptions);

    public string Name => "ClearScript V8";
    public string Version => typeof(V8ScriptEngine).Assembly.GetName().Version?.ToString() ?? "unknown";

    public EngineOutcome Probe(FeatureCase feature, string source)
    {
        EngineOutcome parsed;
        try
        {
            using var compiled = _engine.Compile(feature.Id, source);
            parsed = EngineOutcome.Parsed(feature.IsRun);
        }
        catch (Exception error)
        {
            return EngineOutcome.ParseFailure(ErrorSupport.Classify(error), ErrorSupport.Message(error));
        }

        if (!feature.IsRun) return parsed;

        try
        {
            var value = _engine.Evaluate(feature.Id, source);
            return parsed with { ExecOk = true, Result = Canonicalize(value) };
        }
        catch (Exception error)
        {
            return parsed with
            {
                ExecOk = false,
                ExecErrorClass = ErrorSupport.Classify(error),
                ExecError = ErrorSupport.Message(error)
            };
        }
    }

    private static string Canonicalize(object? value) => value switch
    {
        null => "null",
        Undefined => "undefined",
        bool flag => flag ? "true" : "false",
        string text => text,
        double number => Number(number),
        float number => Number(number),
        int number => Number(number),
        long number => Number(number),
        uint number => Number(number),
        decimal number => Number((double)number),
        _ => value.ToString() ?? ""
    };

    private static string Number(double value) => value.ToString("R", CultureInfo.InvariantCulture);

    public void Dispose() => _engine.Dispose();
}

/// <summary>ShoneJs adapter: ParseScript = parse check, Execute = runtime check.</summary>
public sealed class ShoneJsEngineAdapter : IJsEngineAdapter
{
    private readonly JsEngine _engine = new(new JsEngineOptions
    {
        MaximumLoopIterations = 2_000_000,
        MaximumSteps = 20_000_000,
        MaximumPendingJobs = 10_000
    });

    public string Name => "ShoneJs";
    public string Version => typeof(JsEngine).Assembly.GetName().Version?.ToString() ?? "unknown";

    public EngineOutcome Probe(FeatureCase feature, string source)
    {
        JsParsedScript parsed;
        try
        {
            parsed = _engine.ParseScript(source);
        }
        catch (Exception error)
        {
            return EngineOutcome.ParseFailure(ErrorSupport.Classify(error), ErrorSupport.Message(error));
        }

        var outcome = EngineOutcome.Parsed(feature.IsRun);
        if (!feature.IsRun) return outcome;

        try
        {
            var value = _engine.Execute(parsed);
            return outcome with { ExecOk = true, Result = Canonicalize(value) };
        }
        catch (Exception error)
        {
            return outcome with
            {
                ExecOk = false,
                ExecErrorClass = ErrorSupport.Classify(error),
                ExecError = ErrorSupport.Message(error)
            };
        }
    }

    private static string Canonicalize(JsValue value) => value.Type switch
    {
        JsType.Symbol => value.ToString() ?? "Symbol()",
        _ => value.ToJsString()
    };

    public void Dispose() { }
}

/// <summary>Jaunt adapter: CompileScript = parse check, Evaluate(precompiled) = runtime check.</summary>
public sealed class JauntEngineAdapter : IJsEngineAdapter
{
    private readonly Jaunt.JsEngine _engine = new(new Jaunt.JsEngineOptions
    {
        Limits = new Jaunt.JsLimits
        {
            Timeout = TimeSpan.FromSeconds(20),
            MaxInstructions = 20_000_000
        }
    });

    public string Name => "Jaunt";
    public string Version => typeof(Jaunt.JsEngine).Assembly.GetName().Version?.ToString() ?? "unknown";

    public EngineOutcome Probe(FeatureCase feature, string source)
    {
        Jaunt.JsScript parsed;
        try
        {
            parsed = Jaunt.JsCompiler.CompileScript(source,
                new Jaunt.JsCompileOptions { SourceName = feature.Id });
        }
        catch (Exception error)
        {
            return EngineOutcome.ParseFailure(ErrorSupport.Classify(error), ErrorSupport.Message(error));
        }

        var outcome = EngineOutcome.Parsed(feature.IsRun);
        if (!feature.IsRun) return outcome;

        try
        {
            var value = _engine.Evaluate(parsed);
            return outcome with { ExecOk = true, Result = Canonicalize(value) };
        }
        catch (Exception error)
        {
            return outcome with
            {
                ExecOk = false,
                ExecErrorClass = ErrorSupport.Classify(error),
                ExecError = ErrorSupport.Message(error)
            };
        }
    }

    // Jaunt renders primitives like JS String(v) and objects as "[object X]" without running JS.
    private static string Canonicalize(Jaunt.JsValue value) => value.ToString();

    public void Dispose() => _engine.Dispose();
}
