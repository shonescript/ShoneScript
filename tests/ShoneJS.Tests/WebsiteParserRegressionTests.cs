using ShoneJs.Parsing;

namespace ShoneJs.Tests;

public sealed class WebsiteParserRegressionTests
{
    [Theory]
    [InlineData("for(var x in a=1,b){}")]
    [InlineData("for(var x in (a,b)){}")]
    [InlineData("for(var x=(\"flags\" in {});false;){}")]
    [InlineData("for(var x=function(){return \"flags\" in {};};false;){}")]
    [InlineData("for(var x=()=>{return \"flags\" in {};};false;){}")]
    [InlineData("for(var x=[\"flags\" in {}];false;){}")]
    [InlineData("for(var x={value:\"flags\" in {}};false;){}")]
    [InlineData("for(var x=f(\"flags\" in {});false;){}")]
    [InlineData("for(var x=a[\"flags\" in {}];false;){}")]
    [InlineData("for(var x=true ? \"flags\" in {} : false;false;){}")]
    public void AcceptsWebsiteExpressionContexts(string source)
    {
        Assert.NotEmpty(new Parser(new Lexer(source)).Parse());
        Assert.NotEmpty(new Parser(new Lexer(source), ParseGoal.Module).Parse());
    }

    [Theory]
    [InlineData("for(var x of a,b){}")]
    [InlineData("for(let x=1 in {}){}")]
    [InlineData("for(const x=1 in {}){}")]
    [InlineData("for(var x,y in {}){}")]
    [InlineData("for(var x=1 of []){}")]
    [InlineData("for(var x=()=>\"flags\" in {};false;){}")]
    [InlineData("class X { f(){with(o){}} }")]
    [InlineData("class X { f(a,a){} }")]
    [InlineData("class X { f(eval){} }")]
    [InlineData("class X { x=010 }")]
    [InlineData("class {}")]
    [InlineData("class eval {}")]
    [InlineData("import();")]
    [InlineData("import(...sources);")]
    [InlineData("import('x',{},{});")]
    [InlineData("import.meta;")]
    [InlineData("import.other;")]
    public void RejectsInvalidWebsiteContextSyntax(string source) =>
        Assert.Throws<JsSyntaxException>(() => new Parser(new Lexer(source)).Parse());

    [Theory]
    [InlineData("const stream = async function*() { yield* source; };")]
    [InlineData("async function* stream() { yield* source; }")]
    public void ParsesAsyncGeneratorYieldExpressions(string source) =>
        Assert.NotEmpty(new Parser(new Lexer(source)).Parse());

    [Theory]
    [InlineData("debugger;")]
    [InlineData("function f() { debugger; }")]
    [InlineData("if (enabled) debugger")]
    public void ParsesDebuggerStatements(string source) =>
        Assert.NotEmpty(new Parser(new Lexer(source)).Parse());

    [Theory]
    [InlineData("let x=class X{};")]
    [InlineData("let x=class{};")]
    public void ParsesClassExpressions(string source) =>
        Assert.Single(new Parser(new Lexer(source)).Parse());

    [Theory]
    [InlineData("import('x');")]
    [InlineData("import('x',);")]
    [InlineData("import('x',{});")]
    [InlineData("import('x',{},);")]
    public void PreservesExistingDynamicImportSyntaxParsing(string source) =>
        Assert.Single(new Parser(new Lexer(source)).Parse());

    [Theory]
    [InlineData(ParseGoal.Script)]
    [InlineData(ParseGoal.Module)]
    public void DynamicImportConstructorRestrictionPreservesParenthesizedExpressions(ParseGoal goal)
    {
        Assert.Throws<JsSyntaxException>(() => new Parser(new Lexer("new import('./dep.js');"), goal).Parse());
        var statement = Assert.Single(new Parser(new Lexer("new (import('./dep.js'));"), goal).Parse());
        Assert.IsType<NewExpr>(Assert.IsType<ExprStmt>(statement).Expression);
    }

    [Theory]
    [InlineData("const \\u0275prov = {\\u0275inj: null}; \\u0275prov.\\u0275inj")]
    [InlineData("const a = { ...options }; a.value")]
    public void ParsesEscapedIdentifiersAndWebsiteObjectSpread(string source) =>
        Assert.NotEmpty(new Parser(new Lexer(source), ParseGoal.Module).Parse());

    [Fact]
    public void ClassStrictnessDoesNotEscapeToTheContainingScript()
    {
        var parser = new Parser(new Lexer("class X{} function f(a,a){}"));
        Assert.Equal(2, parser.Parse().Count);
        Assert.False(parser.IsStrict);
    }
}
