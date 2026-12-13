using ShoneJs.Parsing;
using ShoneJs.Runtime;

namespace ShoneJs.Tests;

public sealed class DefaultParameterTests
{
    [Theory]
    [InlineData("function f(a=3){return a;} f();", "3")]
    [InlineData("function f(a=3){return a;} f(undefined);", "3")]
    [InlineData("function f(a=3){return a;} f(null);", "null")]
    [InlineData("let f=function(a=4){return a;};f();", "4")]
    [InlineData("let f=(a=5)=>a;f();", "5")]
    [InlineData("let o={f(a=6){return a;}};o.f();", "6")]
    [InlineData("function f(a=1,b=a+1){return a+':'+b;}f();", "1:2")]
    [InlineData("function f(a=1,b=a){return b;}f(undefined,9);", "9")]
    [InlineData("function f(a=1,...rest){return a+':'+rest.join(',');}f(undefined,2,3);", "1:2,3")]
    [InlineData("let f=(a=1,...rest)=>a+rest.length;f(undefined,2,3);", "3")]
    [InlineData("function f(a=()=>b,b=8){return a();}f();", "8")]
    [InlineData("function f(a=()=>b,b=8){return a();}f(undefined,9);", "9")]
    [InlineData("let x=1;function f(a=()=>x){var x=2;return a();}f();", "1")]
    [InlineData("function f(a=arguments[1]){return a;}f(undefined,12);", "12")]
    [InlineData("function f(a=arguments.length){return a;}f(undefined,4,5);", "3")]
    [InlineData("function f(z=0){let g=(a=arguments[0])=>a;return g();}f(15);", "15")]
    [InlineData("function f(a=1){return f.length;}f();", "0")]
    [InlineData("function f(a=1){function g(x=2){return x;}return a;}f();", "1")]
    [InlineData("let o={f(a=1){function g(x=2){return x;}return a;}};o.f();", "1")]
    [InlineData("let f=function(a=1){function g(x=2){return x;}return a;};f();", "1")]
    [InlineData("function f(a,b=1,c){}f.length;", "1")]
    public void EvaluatesIdentifierDefaults(string source, string expected)
    {
        var value = new JsEngine().Evaluate(source);
        Assert.Equal(expected, value.ToJsString());
    }

    [Theory]
    [InlineData("function f(a=b,b=2){return a;}f();")]
    [InlineData("function f(a=1){'use strict';return a;}")]
    [InlineData("let f=(a=1)=>{'use strict';return a;};")]
    [InlineData("function f(a=1,a){}")]
    [InlineData("let f=(a=1,a)=>a;")]
    public void RejectsParameterTemporalDeadZoneAndNonSimpleStrictDirective(string source)
    {
        if (source.Contains("b=2")) Assert.Throws<JsException>(() => new JsEngine().Evaluate(source));
        else Assert.Throws<JsSyntaxException>(() => new JsEngine().ParseScript(source));
    }

    [Theory]
    [InlineData("async function f(a=7){await 0;return a;} f().then(value=>result=value);", "7")]
    [InlineData("let f=async(a=8)=>{await 0;return a;}; f().then(value=>result=value);", "8")]
    [InlineData("let o={async f(a=9){await 0;return a;}}; o.f().then(value=>result=value);", "9")]
    [InlineData("async function f(a=arguments[1]){await 0;return a;} f(undefined,17).then(value=>result=value);", "17")]
    public void BindsDefaultsInAsyncFunctionsAndArrows(string source, string expected)
    {
        var engine = new JsEngine();
        engine.Evaluate("let result;" + source);
        engine.DrainJobs();
        Assert.Equal(expected, engine.GetGlobal("result").ToJsString());
    }
}
