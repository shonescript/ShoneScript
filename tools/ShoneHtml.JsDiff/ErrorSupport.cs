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
        Jaunt.JsCompileException compile => ClassifyJauntCode(compile.Code),
        Jaunt.JsException jaunt => string.IsNullOrWhiteSpace(jaunt.Name) ? "Error" : jaunt.Name,
        Jaunt.JsLimitExceededException limit => "BudgetExceeded:" + limit.Kind,
        _ => StripExceptionSuffix(error.GetType().Name)
    };

    // Jaunt exposes a stable Code for syntax/early errors and limit codes; keep it verbatim
    // so non-JS diagnostics stay distinguishable from ordinary SyntaxError rejections.
    private static string ClassifyJauntCode(string code) => code.Length == 0 ? "Error" : code;

    /// <summary>Collapses engine-specific diagnostics to a stable one-line string.</summary>
    public static string Message(Exception error)
    {
        var text = error switch
        {
            ScriptEngineException v8 when !string.IsNullOrWhiteSpace(v8.ErrorDetails) => v8.ErrorDetails,
            Jaunt.JsCompileException compile => compile.Description,
            Jaunt.JsException jaunt => jaunt.ErrorMessage,
            _ => error.Message
        };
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

    [GeneratedRegex(@"\s*\([^()]*\d+:\d+\)\s*$")]
    private static partial Regex LineColumnSuffix();

    [GeneratedRegex(@"\s+")]
    private static partial Regex Whitespace();
}
