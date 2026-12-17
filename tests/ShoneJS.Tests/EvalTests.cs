using ShoneJs;
using ShoneJs.Runtime;

namespace ShoneJs.Tests;

public sealed class EvalTests
{
    [Fact]
    public void EvalIsAvailableAndReturnsNonStringArgumentsUnchanged()
    {
        var engine = new JsEngine();
        Assert.Equal("function", engine.Evaluate("typeof eval").ToJsString());
        Assert.Equal(3d, engine.Evaluate("eval('1 + 2')").ToNumber());
        Assert.Equal(12d, engine.Evaluate("eval(12)").ToNumber());
    }

    [Fact]
    public void DirectEvalUsesCallerLexicalAndVariableScopes()
    {
        var engine = new JsEngine();
        Assert.Equal("7|9|undefined", engine.Evaluate("""
            function f() { var local = 7; eval('var introduced = 9'); return local + '|' + introduced + '|' + typeof leaked; }
            f();
            """).ToJsString());
        Assert.Equal("11", engine.Evaluate("function f(){ let local=11; return eval('local'); } f()").ToJsString());
        Assert.Equal("3", engine.Evaluate("function f(){ { let blockValue=3; return eval('blockValue'); } } f()").ToJsString());
        Assert.Equal("undefined", engine.Evaluate("typeof introduced").ToJsString());
    }

    [Fact]
    public void IndirectEvalRunsInGlobalScopeWithIsolatedLexicalDeclarations()
    {
        var engine = new JsEngine();
        Assert.Equal("8", engine.Evaluate("(0, eval)('var indirectVar=8; let indirectLexical=4; indirectVar')").ToJsString());
        Assert.Equal("8", engine.Evaluate("indirectVar").ToJsString());
        Assert.Equal("undefined", engine.Evaluate("typeof indirectLexical").ToJsString());
        Assert.Equal("true", engine.Evaluate("(0, eval)('this === globalThis')").ToJsString());
        Assert.Equal("true", engine.Evaluate("eval.call(null, 'this === globalThis')").ToJsString());
    }

    [Fact]
    public void EvalPreservesStrictModeAndSyntaxErrorsAreCatchable()
    {
        var engine = new JsEngine();
        Assert.Equal("true", engine.Evaluate("function f(){ 'use strict'; return eval('this === undefined'); } f()").ToJsString());
        Assert.Equal("true", engine.Evaluate("try { eval('let = ;'); false; } catch (e) { e.name === 'SyntaxError'; }").ToJsString());
        Assert.Equal("undefined", engine.Evaluate("function f(){ 'use strict'; eval('var isolated = 1'); return typeof isolated; } f()").ToJsString());
    }

    [Fact]
    public void EvalHonorsEngineSourceLengthLimit()
    {
        var engine = new JsEngine(new JsEngineOptions { MaximumSourceLength = 8 });
        engine.SetGlobal("src", JsValue.From("123456789"));
        Assert.Throws<InvalidOperationException>(() => engine.Evaluate("eval(src)"));
    }

    [Fact]
    public void AsyncFunctionsRetainEvalScopeAndEnumerableSymbolsAfterAwait()
    {
        var engine = new JsEngine();
        engine.Evaluate("""
            async function test(){
                let local = 8, key = Symbol('k');
                await 0;
                const copy = {...{[key]: eval('local')}};
                globalThis.result = copy[key];
            }
            test();
            """);
        engine.DrainJobs();
        Assert.Equal(8d, engine.GetGlobal("result").ToNumber());
    }
}
