using ShoneJs;
using ShoneJs.Runtime;
using ShoneJs.Parsing;

namespace ShoneJs.Tests;

public sealed class LabelledStatementTests
{
    [Theory]
    [InlineData("let n=0; outer: for(let i=0;i<4;i++){ for(let j=0;j<4;j++){ if(j===1) continue outer; n++; } } n", "4")]
    [InlineData("let n=0; outer: inner: for(let i=0;i<5;i++){ n++; if(i===2) break outer; } n", "3")]
    [InlineData("let n=0; done: { n++; break done; n++; } n", "1")]
    [InlineData("let n=0; done: switch(2){case 1:n=1;break;case 2:n=2;break done;default:n=3;} n", "2")]
    [InlineData("let i=0,n=0; outer: while(i<3){ try { i++; continue outer; } finally { n+=10; } } n", "30")]
    [InlineData("let n=0; outer: { n++; inner: while(n<5){ n++; break outer; } n++; } n", "2")]
    [InlineData("label: { n; var n=7; } n", "7")]
    [InlineData("let n=0; outer: for(let i=0;i<3;i++){ switch(i){case 1: continue outer;} n++; } n", "2")]
    public void ExecutesLabelledBreakAndContinue(string source, string expected) =>
        Assert.Equal(expected, new JsEngine().Evaluate(source).ToJsString());

    [Fact]
    public void AsyncLabelledContinueSurvivesAwaitAndFinally()
    {
        var engine = new JsEngine();
        engine.Evaluate("let result=0; async function run(){ outer: for(let i=0;i<3;i++){ try { await Promise.resolve(); continue outer; } finally { result++; } } } run();");
        engine.DrainJobs();
        Assert.Equal("3", engine.Evaluate("result").ToJsString());

        engine.Evaluate("let stopped=0; async function stop(){ outer: while(true){ try { await Promise.resolve(); break outer; } finally { stopped++; } } } stop();");
        engine.DrainJobs();
        Assert.Equal("1", engine.Evaluate("stopped").ToJsString());
    }

    [Fact]
    public void ParsesAwaitInsideAsyncClassMethods()
    {
        var parsed = new JsEngine().ParseScript("class A { async run() { await Promise.resolve(); } }");
        Assert.NotNull(parsed);
    }

    [Theory]
    [InlineData("break missing;")]
    [InlineData("continue missing;")]
    [InlineData("again: again: while(false){}")]
    [InlineData("block: { continue block; }")]
    [InlineData("outer: { function inner(){ break outer; } }")]
    [InlineData("outer: while(false){ function inner(){ continue outer; } }")]
    public void RejectsInvalidLabelTargets(string source) => Assert.Throws<JsSyntaxException>(() => new JsEngine().ParseScript(source));
}
