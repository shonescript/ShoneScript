using ShoneJs;
using ShoneJs.Runtime;
using ShoneJs.Parsing;

namespace ShoneJs.Tests;

public sealed class WithStatementTests
{
    [Fact]
    public void ReadsWritesDeletesAndCallsWithObjectReceiver()
    {
        var engine = new JsEngine();
        Assert.Equal(20d, engine.Evaluate("var x=2; var o={x:7, f:function(){return this.x}}; with(o){ x += 3; f() + x }").ToNumber());
        Assert.Equal(2d, engine.Evaluate("x").ToNumber());
        Assert.Equal(10d, engine.Evaluate("o.x").ToNumber());
        Assert.True(engine.Evaluate("with(o){ delete x }").ToBoolean());
        Assert.False(engine.Evaluate("'x' in o").ToBoolean());
    }

    [Fact]
    public void ObjectEnvironmentShadowsOuterAndFallsThroughToLexicalBindings()
    {
        var engine = new JsEngine();
        Assert.Equal(18d, engine.Evaluate("let x=10; var o={x:3}; with(o){ x * 6 }").ToNumber());
        Assert.Equal(10d, engine.Evaluate("x").ToNumber());
        Assert.Equal(12d, engine.Evaluate("let y=4; var p={}; with(p){ y * 3 }").ToNumber());
    }

    [Fact]
    public void NestedWithAndClosuresCaptureObjectEnvironment()
    {
        var engine = new JsEngine();
        Assert.Equal(8d, engine.Evaluate("var outer={x:5}; var inner={x:8}; var f; with(outer){ with(inner){ f=function(){return x}; } } f()").ToNumber());
        Assert.Equal(13d, engine.Evaluate("var outer={x:5}; var inner={y:8}; var f; with(outer){ with(inner){ f=function(){return x+y}; } } f()").ToNumber());
    }

    [Fact]
    public void InheritedPropertiesAndAssignmentsUseWithObjectAsReceiver()
    {
        var engine = new JsEngine();
        Assert.Equal(4d, engine.Evaluate("var p={x:4}; var o=Object.create(p); with(o){ x }").ToNumber());
        Assert.Equal(9d, engine.Evaluate("var p={x:4}; var o=Object.create(p); with(o){ x=9; }; o.x").ToNumber());
        Assert.False(engine.Evaluate("p.x===9").ToBoolean());
    }

    [Fact]
    public void BoxesPrimitivesAndThrowsOnNullishValues()
    {
        var engine = new JsEngine();
        Assert.Equal(1d, engine.Evaluate("with('a'){ length }").ToNumber());
        Assert.Equal("1.00", engine.Evaluate("with(1){ toFixed(2) }").ToJsString());
        Assert.Equal("TypeError", Assert.Throws<JsException>(() => engine.Evaluate("with(null) 1")).ErrorName);
        Assert.Equal("TypeError", Assert.Throws<JsException>(() => engine.Evaluate("with(undefined) 1")).ErrorName);
    }

    [Fact]
    public void RejectsWithInStrictScriptsAndModules()
    {
        var engine = new JsEngine();
        Assert.Throws<JsSyntaxException>(() => engine.ParseScript("'use strict'; with({}) 1"));
        Assert.Throws<JsSyntaxException>(() => engine.ParseScript("with({}) 1", forceStrict: true));
        Assert.Throws<JsSyntaxException>(() => engine.ParseModule("with({}) 1"));
    }

    [Fact]
    public void RejectsProxyEnvironmentBecauseHasTrapSemanticsAreUnsupported()
    {
        var engine = new JsEngine();
        Assert.Equal("TypeError", Assert.Throws<JsException>(() => engine.Evaluate("with(new Proxy({},{})) 1")).ErrorName);
    }
}
