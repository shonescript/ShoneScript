using System.Text.RegularExpressions;
using Microsoft.ClearScript;
using ShoneJs.Parsing;
using ShoneJs.Runtime;

namespace ShoneHtml.JsDiff;

/// <summary>Maps engine-specific exceptions onto a comparable error class name.</summary>
public static partial class ErrorSupport
{
    public static string Classify(Exception error) => error switch
    {
        ScriptEngineException v8 => ClassifyV8Message(v8.ErrorDetails ?? v8.Message),
        JsSyntaxException => "SyntaxError",
        JsException js => js.ErrorName ?? "Error",
        _ => StripExceptionSuffix(error.GetType().Name)
    };

    /// <summary>Collapses engine-specific diagnostics to a stable one-line string.</summary>
    public static string Message(Exception error)
    {
        var text = error is ScriptEngineException v8 && !string.IsNullOrWhiteSpace(v8.ErrorDetails)
            ? v8.ErrorDetails
            : error.Message;
        return Message(text);
    }

    public static string Message(string text)
    {
        var line = (text ?? "").Split('\n')[0].Trim();
        line = LineColumnSuffix().Replace(line, "");
        line = Whitespace().Replace(line, " ");
        return line.Length <= 240 ? line : line[..240] + "…";
    }

    private static string ClassifyV8Message(string message)
    {
        var match = JsErrorName().Match(message ?? "");
        return match.Success ? match.Value : "Error";
    }

    private static string StripExceptionSuffix(string name) =>
        name.EndsWith("Exception", StringComparison.Ordinal) ? name[..^9] : name;

    [GeneratedRegex(@"\b(?:SyntaxError|TypeError|ReferenceError|RangeError|URIError|EvalError|AggregateError|Error)\b")]
    private static partial Regex JsErrorName();

    [GeneratedRegex(@"\s*\(\d+:\d+\)\s*$")]
    private static partial Regex LineColumnSuffix();

    [GeneratedRegex(@"\s+")]
    private static partial Regex Whitespace();
}
