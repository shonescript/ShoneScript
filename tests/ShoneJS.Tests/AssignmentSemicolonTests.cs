using ShoneJs.Parsing;
using ShoneJs.Runtime;

namespace ShoneJs.Tests;

public sealed class AssignmentSemicolonTests
{
    [Theory]
    [InlineData("let x=0; x = 3; x", 3)]
    [InlineData("let x=0; x += 3; x", 3)]
    [InlineData("let x; [x] = [3]; x", 3)]
    [InlineData("let x=0; x = 3", 3)]
    [InlineData("let x=0; x += 3", 3)]
    [InlineData("let x=0; if (true) { x = 3 } x", 3)]
    [InlineData("let x=0; function f() { x = 3 } f(); x", 3)]
    [InlineData("let x=0; const f = () => { x = 3 }; f(); x", 3)]
    public void AssignmentStatementsAllowJavaScriptAutomaticSemicolonInsertion(string source, int expected) =>
        Assert.Equal((double)expected, new JsEngine().Evaluate(source).ToNumber());

    [Theory]
    [InlineData("let x; x = 3; x")]
    [InlineData("let x=1; x += 2; x")]
    [InlineData("let x; [x] = [3]; x")]
    [InlineData("let x; ({x} = {x:3}); x")]
    [InlineData("let x; if (true) { x = 3; } x")]
    [InlineData("let x; function f() { x = 3; } f(); x")]
    [InlineData("let x; for(x=0; x<3; x+=1) {} x")]
    [InlineData("let x; const f=()=>x=3; f()")]
    [InlineData("let x; function f() { return x=3 } f()")]
    [InlineData("let x; function f(v) { return v } f(x=3)")]
    public void AssignmentExpressionsRemainValid(string source) =>
        Assert.Equal(3d, new JsEngine().Evaluate(source).ToNumber());

    [Fact]
    public void EvalAndModuleAllowAssignmentsWithoutSemicolons()
    {
        var engine = new JsEngine();
        Assert.Equal(3d, engine.Evaluate("let x=0; eval('x=3'); x").ToNumber());
        Assert.NotNull(engine.ParseModule("let x; x=3"));
    }
}
