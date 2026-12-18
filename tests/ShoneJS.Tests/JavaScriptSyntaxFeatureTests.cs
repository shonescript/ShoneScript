using ShoneJs;
using ShoneJs.Parsing;

namespace ShoneJs.Tests;

public sealed class JavaScriptSyntaxFeatureTests
{
    public static IEnumerable<object[]> ModernSyntaxSamples =>
    [
        ["destructuring", "function f(){ var [a,b]=[1,2]; var {c}={c:1}; }"],
        ["spread", "function f(){ return [...[1,2]]; }"],
        ["default parameters", "function f(a=1){}"],
        ["rest parameters", "function f(...a){}"],
        ["class", "class A{}"],
        ["generator", "function* g(){}"],
        ["for await", "async function f(){ for await (var x of []){} }"],
        ["class field", "class A{ x=1 }"],
        ["class static block", "class A{ static { } }"],
        ["private class field", "class A{ #x=1; read(){ return this.#x; } }"],
        ["private class method", "class A{ #m(){} call(){ this.#m(); } }"],
        ["dynamic import", "function f(){ return import('x'); }"],
        ["named capture", "function f(){ return /(?<a>1)/; }"],
        ["lookbehind", "function f(){ return /(?<=a)b/; }"],
        ["regexp indices", "function f(){ return /a/d; }"],
        ["regexp unicode sets", "function f(){ return /[\\p{L}--[a-z]]/v; }"],
        ["regexp unicode property", "function f(){ return /\\p{L}/u; }"],
        ["tagged template", "function f(){ return t`a`; }"],
        ["using", "function f(){ using x = null; }"]
    ];

    [Theory]
    [MemberData(nameof(ModernSyntaxSamples))]
    public void ParsesModernSyntaxFeature(string _, string source)
    {
        var parsed = new JsEngine().ParseScript(source);
        Assert.NotNull(parsed);
    }

    [Theory]
    [InlineData("class A{ get #x(){ return 1; } }")]
    [InlineData("class A{ static { this.ready = true; } }")]
    public void ParsesPrivateAccessorsAndStaticInitializationBlocks(string source) =>
        Assert.NotNull(new JsEngine().ParseScript(source));
}
