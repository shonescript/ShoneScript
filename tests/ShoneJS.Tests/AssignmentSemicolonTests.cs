using ShoneJs.Parsing;
using ShoneJs.Runtime;

namespace ShoneJs.Tests;

public sealed class AssignmentSemicolonTests
{
    [Theory]
    [InlineData("x = 3")]
    [InlineData("x += 3")]
    [InlineData("x &&= 3")]
    [InlineData("x ??= 3")]
    [InlineData("obj.x = 3")]
    [InlineData("obj['x'] = 3")]
    [InlineData("[x] = [3]")]
    [InlineData("({x} = {x:3})")]
    [InlineData("(x = 3)")]
    [InlineData("x = 1, x += 2")]
    [InlineData("x = 3\nx")]
    [InlineData("x = 3 // ;")]
    [InlineData("x = 3 /* ; */")]
    [InlineData("if (true) { x = 3 }")]
    [InlineData("function f() { x = 3 }")]
    [InlineData("const f = () => { x = 3 }")]
    [InlineData("class C { static { x = 3 } }")]
    public void AssignmentStatementsRequireExplicitSemicolon(string source) =>
        Assert.Throws<JsSyntaxException>(() => new JsEngine().ParseScript(source));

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
    public void ExplicitStatementsAndAssignmentExpressionsRemainValid(string source) =>
        Assert.Equal(3d, new JsEngine().Evaluate(source).ToNumber());

    [Fact]
    public void EvalAndModuleUseTheSameStatementRule()
    {
        var engine = new JsEngine();
        Assert.Equal("SyntaxError", Assert.Throws<JsException>(() => engine.Evaluate("eval('x=3')")).ErrorName);
        Assert.Throws<JsSyntaxException>(() => engine.ParseModule("let x; x=3"));
        Assert.NotNull(engine.ParseModule("let x; x=3;"));
    }
}
