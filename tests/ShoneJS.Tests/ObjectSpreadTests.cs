using System.Diagnostics;
using ShoneJs;
using ShoneJs.Parsing;

namespace ShoneJs.Tests;

public sealed class ObjectSpreadTests
{
    [Theory]
    [InlineData("const value={a:1,...{b:2},...null,c:3}; value.a+value.b+value.c", 6d)]
    [InlineData("const source={a:1}; const value={...source,a:4}; value.a", 4d)]
    [InlineData("const value={...{a:1}&&{b:2}}; value.b", 2d)]
    public void EvaluatesObjectSpread(string source, double expected) =>
        Assert.Equal(expected, new JsEngine().Evaluate(source).ToNumber());

    [Theory]
    [InlineData("(()=>{const value={...{value:1}, ...true&&{action:2}}; return value.action;})()", 2d)]
    [InlineData("(()=>{const value={...{value:1}, ...null}; return value.value;})()", 1d)]
    public void MatchesNodeForObjectSpread(string source, double expected)
    {
        Assert.Equal(expected, new JsEngine().Evaluate(source).ToNumber());
        var nodeValue = RunNode(source);
        if (nodeValue is not null)
            Assert.Equal(expected.ToString(System.Globalization.CultureInfo.InvariantCulture), nodeValue);
    }

    [Fact]
    public void ParsesCachedWebsiteObjectSpreadShapes()
    {
        Assert.NotEmpty(new Parser(new Lexer("const value={type:e, buffered:true, ...options};"), ParseGoal.Module).Parse());
        Assert.NotEmpty(new Parser(new Lexer("function p(e){return {...e.value&&{value:e.value},...form&&{formAction:form.action}}}"), ParseGoal.Module).Parse());
    }

    private static string? RunNode(string source)
    {
        var start = new ProcessStartInfo("node", ["--input-type=commonjs", "-e", $"console.log(({source}));"])
        {
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            UseShellExecute = false,
            CreateNoWindow = true
        };
        try
        {
            using var process = Process.Start(start);
            if (process is null) return "";
            var output = process.StandardOutput.ReadToEnd().Trim();
            var error = process.StandardError.ReadToEnd();
            process.WaitForExit();
            Assert.True(process.ExitCode == 0, error);
            return output;
        }
        catch (System.ComponentModel.Win32Exception)
        {
            return null;
        }
    }
}
