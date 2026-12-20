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

    [Fact]
    public void TaggedTemplatePassesFrozenRawAndCookedArraysWithStableSiteIdentity()
    {
        var result = new JsEngine().Evaluate("""
            let last;
            const tag = { name: 'receiver', read(strings, value) {
              if (this.name !== 'receiver' || !Array.isArray(strings) || !Array.isArray(strings.raw) ||
                  !Object.isFrozen(strings) || !Object.isFrozen(strings.raw) ||
                  Object.getOwnPropertyDescriptor(strings, 'raw').enumerable || value !== 42 ||
                  strings[0] !== 'a\n' || strings.raw[0] !== 'a\\n' || strings[1] !== 'b' || strings.raw[1] !== 'b')
                throw new Error('Invalid template object');
              const same = last === strings;
              last = strings;
              return same;
            }};
            const evaluateSite = () => tag.read`a\n${42}b`;
            !evaluateSite() && evaluateSite() && !tag.read`a\n${42}b`;
            """);
        Assert.True(result.ToBoolean());
    }

    [Theory]
    [InlineData("class A{ get #x(){ return 1; } }")]
    [InlineData("class A{ static { this.ready = true; } }")]
    public void ParsesPrivateAccessorsAndStaticInitializationBlocks(string source) =>
        Assert.NotNull(new JsEngine().ParseScript(source));
}
