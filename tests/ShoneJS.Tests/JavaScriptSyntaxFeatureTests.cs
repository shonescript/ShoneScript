using ShoneJs;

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
        ["private field", "class A{ #x=1; get(){ return this.#x } }"],
        ["private method", "class A{ #m(){} }"],
        ["static block", "class A{ static { } }"],
        ["private in", "class A{ #x; static t(o){ return #x in o } }"],
        ["class field", "class A{ x=1 }"],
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
}
