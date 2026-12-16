using ShoneJs;
using ShoneJs.Parsing;
using ShoneJs.Runtime;

namespace ShoneJs.Tests;

public sealed class DestructuringTests
{
    [Fact]
    public void ParsesMixedDeclarationsAndPreservesNestedBindingPatterns()
    {
        var statement = Assert.IsType<VarListStmt>(Assert.Single(new Parser(new Lexer("var x, [a, {b = 2}, ...tail] = source")).Parse()));

        Assert.Equal("x", statement.Declarations[0].Name);
        var array = Assert.IsType<ArrayBindingPattern>(statement.Declarations[1].Pattern);
        Assert.Equal(2, array.Elements.Count);
        Assert.IsType<IdentifierBindingPattern>(array.Elements[0]);
        var nestedObject = Assert.IsType<ObjectBindingPattern>(array.Elements[1]);
        Assert.IsType<DefaultBindingPattern>(nestedObject.Properties[0].Value);
        Assert.IsType<IdentifierBindingPattern>(array.Rest);
    }

    [Fact]
    public void ParsesArrayRestFormalParameterPattern()
    {
        var function = Assert.IsType<FunctionStmt>(Assert.Single(
            new Parser(new Lexer("function f(...[a]) {}" )).Parse()));
        Assert.IsType<ArrayBindingPattern>(Assert.Single(function.ParameterPatterns));
    }

    [Fact]
    public void ParsesArrayAndObjectArrowParameterPatterns()
    {
        var statement = Assert.IsType<VarStmt>(Assert.Single(new Parser(new Lexer("let f = ([a, ...rest], {x: y = 1}) => y")).Parse()));
        var arrow = Assert.IsType<ArrowFunctionExpr>(statement.Init);

        Assert.IsType<ArrayBindingPattern>(arrow.Parameters[0].Pattern);
        Assert.IsType<ObjectBindingPattern>(arrow.Parameters[1].Pattern);
        var propertyPattern = Assert.IsType<DefaultBindingPattern>(
            Assert.IsType<ObjectBindingPattern>(arrow.Parameters[1].Pattern).Properties[0].Value);
        Assert.Equal("y", Assert.IsType<IdentifierBindingPattern>(propertyPattern.Target).Name);
    }

    [Theory]
    [InlineData("let [a] = [1]; a", 1)]
    [InlineData("var x, {a: b = 2} = {}; b", 2)]
    [InlineData("const {x, ...rest} = {x: 1, y: 3}; x + rest.y", 4)]
    public void ExecutesDestructuringDeclarations(string source, double expected) =>
        Assert.Equal(expected, new JsEngine().Evaluate(source).ToNumber());

    [Theory]
    [InlineData("let [a] = null")]
    [InlineData("const {x} = undefined")]
    public void ThrowsCatchableErrorForNullishValues(string source) =>
        Assert.Equal("TypeError", Assert.Throws<JsException>(() => new JsEngine().Evaluate(source)).ErrorName);

    [Theory]
    [InlineData("let a,b; [a,b]=[2,3]; a+b", 5d)]
    [InlineData("let value,done; ({value,done}={value:4,done:1}); value+done", 5d)]
    [InlineData("let a; ([a]=[6])[0]", 6d)]
    public void ExecutesArrayAndObjectDestructuringAssignments(string source, double expected) =>
        Assert.Equal(expected, new JsEngine().Evaluate(source).ToNumber());

    [Theory]
    [InlineData("const f = ([x]) => x; f([1])")]
    [InlineData("function f({x}) { return x; } f({x: 1})")]
    public void InvokesDestructuringParameters(string source) =>
        Assert.Equal(1d, new JsEngine().Evaluate(source).ToNumber());
}
