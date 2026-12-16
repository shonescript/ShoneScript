using System.Diagnostics;
using ShoneJs;
using ShoneJs.Parsing;
using ShoneJs.Runtime;

namespace ShoneJs.Tests;

public sealed class GeneratorTests
{
    [Fact]
    public void ParsesGeneratorDeclarationAndYieldAssignmentAsGeneratorAst()
    {
        var program = new Parser(new Lexer("function* g(a) { const n = yield a; yield* [n]; }")).Parse();
        var function = Assert.IsType<FunctionStmt>(Assert.Single(program));
        Assert.True(function.IsGenerator);
        var declaration = Assert.IsType<VarStmt>(function.Body.Body[0]);
        var yielded = Assert.IsType<YieldExpr>(declaration.Init);
        Assert.False(yielded.IsDelegating);
        Assert.Equal("a", Assert.IsType<IdentifierExpr>(yielded.Value).Name);
        var delegation = Assert.IsType<YieldExpr>(Assert.IsType<ExprStmt>(function.Body.Body[1]).Expression);
        Assert.True(delegation.IsDelegating);
    }

    [Theory]
    [InlineData("function* g(){yield 1;} g();")]
    [InlineData("const g = function*(){const n=yield 1;}; g();")]
    [InlineData("const o = { *g(){ yield 1; } }; o.g();")]
    [InlineData("class C { *g(){ yield 1; } } new C().g();")]
    public void GeneratorCallsProduceResumableIteratorsInsteadOfExecutingAsOrdinaryFunctions(string source)
    {
        var iterator = Assert.IsAssignableFrom<JsObject>(new JsEngine().Evaluate(source).Data);
        var next = Assert.IsType<JsFunction>(iterator.Get("next").Data);
        var first = Assert.IsType<JsObject>(next.Call(JsValue.From(iterator), []).Data);
        Assert.Equal(1d, first.Get("value").ToNumber());
        Assert.False(first.Get("done").ToBoolean());
        var last = Assert.IsType<JsObject>(next.Call(JsValue.From(iterator), []).Data);
        Assert.True(last.Get("done").ToBoolean());
    }

    [Fact]
    public void OrdinaryFunctionsWithYieldNamedBindingsRemainUnaffected()
    {
        Assert.Equal(3d, new JsEngine().Evaluate("function f(yield) { return yield + 1; } f(2);").ToNumber());
        Assert.Equal(3d, new JsEngine().Evaluate("function f(a) { return a + 1; } f(2);").ToNumber());
    }

    [Fact]
    public void V8OracleConfirmsExpectedResumeAndFinallySequence()
    {
        const string oracle = """
            const log=[];
            function* g(){try{const x=yield 1; log.push('next:'+x); yield* [2,3];}catch(e){log.push('throw:'+e);}finally{log.push('finally');}}
            const i=g(); const a=i.next(); const b=i.next(7); const c=i.return(9);
            console.log(JSON.stringify([a,b,c,log]));
            """;
        var start = new ProcessStartInfo("node", ["--input-type=commonjs", "-e", oracle])
        {
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            UseShellExecute = false,
            CreateNoWindow = true
        };
        try
        {
            using var process = Process.Start(start);
            if (process is null) return;
            var output = process.StandardOutput.ReadToEnd().Trim();
            var error = process.StandardError.ReadToEnd();
            process.WaitForExit();
            Assert.True(process.ExitCode == 0, error);
            Assert.Equal("[{\"value\":1,\"done\":false},{\"value\":2,\"done\":false},{\"value\":9,\"done\":true},[\"next:7\",\"finally\"]]", output);
        }
        catch (System.ComponentModel.Win32Exception)
        {
            // Node.js is optional on test hosts without a V8 executable.
        }
    }
}
