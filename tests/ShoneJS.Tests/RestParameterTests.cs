using ShoneJs.Parsing;

namespace ShoneJs.Tests;

public sealed class RestParameterTests
{
    [Theory]
    [InlineData("function f(a,...xs){return a+':'+xs.join(',');} f(1,2,3);", "1:2,3")]
    [InlineData("let f=function named(...xs){return xs.join(',');}; f(1,2);", "1,2")]
    [InlineData("let f=(a,...xs)=>a+':'+xs.join(','); f(1,2,3);", "1:2,3")]
    [InlineData("let f=(...xs)=>{return xs.length;}; f();", "0")]
    [InlineData("let o={f(a,...xs){return a+xs.length;}}; o.f(4,5,6);", "6")]
    [InlineData("function f(a,b,...xs){return typeof b+':'+xs.length;} f(1);", "undefined:0")]
    [InlineData("function f(...xs){return Array.isArray(xs)&&Object.getPrototypeOf(xs)===Array.prototype;} f();", "true")]
    [InlineData("function f(...xs){return xs;} let a=f(); let b=f(); a.push(1); a!==b&&b.length===0;", "true")]
    [InlineData("function f(...xs){return ()=>xs.join(',');} f(1,2)();", "1,2")]
    [InlineData("function F(a,...xs){this.value=a+xs.length;} new F(4,5,6).value;", "6")]
    [InlineData("function f(...xs){var xs; return xs.length;} f(1,2);", "2")]
    [InlineData("'use strict'; function f(...xs){return xs.length;} f(1,2);", "2")]
    [InlineData("let f=(a,...xs)=>xs; f.length;", "1")]
    [InlineData("function f(...xs){} f.length;", "0")]
    [InlineData("let f=function(a,b,...xs){}; f.length;", "2")]
    [InlineData("let o={f(a,...xs){}}; o.f.length;", "1")]
    [InlineData("async function f(a,...xs){} f.length;", "1")]
    [InlineData("let f=async(...xs)=>xs; f.length;", "0")]
    [InlineData("let o={async f(a,...xs){}}; o.f.length;", "1")]
    [InlineData("'use strict'; let f=(...xs)=>xs.length; f(1,2);", "2")]
    [InlineData("function f(...xs){'use\\x20strict';return xs.length;} f(1,2);", "2")]
    [InlineData("function f(...xs){('use strict');return xs.length;} f(1,2);", "2")]
    [InlineData("function f(...xs){function g(){'use strict';} return xs.length;} f(1,2);", "2")]
    [InlineData("function f(...xs){return function(...ys){return xs.join(',')+':'+ys.join(',');};} f(1,2)(3,4);", "1,2:3,4")]
    [InlineData("function f(a=(...xs)=>xs,...rest){return rest.length;} f(0,1,2);", "2")]
    public void BindsIdentifierRestParameters(string source, string expected) =>
        Assert.Equal(expected, new JsEngine().Evaluate(source).ToJsString());

    [Theory]
    [InlineData("function f(a=1,...xs){} f.length;", "0")]
    [InlineData("function f(a,b=1,...xs){} f.length;", "1")]
    [InlineData("let f=function(a,b=1,...xs){}; f.length;", "1")]
    [InlineData("async function f(a=1,...xs){} f.length;", "0")]
    [InlineData("let f=async function(a,b=1,...xs){}; f.length;", "1")]
    [InlineData("let o={f(a=1,...xs){}}; o.f.length;", "0")]
    [InlineData("let o={async f(a,b=1,...xs){}}; o.f.length;", "1")]
    [InlineData("function F(a=1,...xs){} new F().constructor.length;", "0")]
    [InlineData("function outer(a,b=1,...xs){function inner(x=2,y,...ys){}} outer.length;", "1")]
    [InlineData("function f(a,b=function(x=1,...ys){},...xs){} f.length;", "1")]
    [InlineData("function f(a,b=function(x,y,z){},...xs){} f.length;", "1")]
    [InlineData("function f(a=1,b){} f.length;", "0")]
    public void FunctionLengthStopsAtFirstDefaultParameter(string source, string expected) =>
        Assert.Equal(expected, new JsEngine().Evaluate(source).ToJsString());

    [Theory]
    [InlineData("async function f(a,...xs){await 0;return a+':'+xs.join(',');} f(1,2,3);", "1:2,3")]
    [InlineData("let f=async function(...xs){await 0;return xs.join(',');}; f(1,2);", "1,2")]
    [InlineData("let f=async(a,...xs)=>{await 0;return a+xs.length;}; f(1,2,3);", "3")]
    [InlineData("let f=async(...xs)=>xs.join(','); f(1,2);", "1,2")]
    [InlineData("let o={async f(...xs){await 0;return xs.length;}}; o.f(1,2);", "2")]
    public void BindsRestParametersAcrossAsyncSuspension(string source, string expected)
    {
        var engine = new JsEngine();
        engine.Evaluate("let result; " + source[..source.LastIndexOf(';')] + ".then(value=>result=value);");
        engine.DrainJobs();
        Assert.Equal(expected, engine.GetGlobal("result").ToJsString());
    }

    [Fact]
    public void ConcurrentAsyncCallsKeepSeparateRestArrays()
    {
        var engine = new JsEngine();
        engine.Evaluate("""
            let result='';
            async function f(...xs){await 0;xs.push(9);return xs.join(',');}
            f(1).then(value=>result+=value+';');
            f(2,3).then(value=>result+=value+';');
            """);
        engine.DrainJobs();
        Assert.Equal("1,9;2,3,9;", engine.GetGlobal("result").ToJsString());
    }

    [Theory]
    [InlineData("function f(...xs){}")]
    [InlineData("const f=(a,...xs)=>xs;")]
    [InlineData("const f=async(...xs)=>xs;")]
    [InlineData("const o={f(...xs){return xs;}};")]
    public void ParsesRestInStrictModuleGoal(string source) =>
        Assert.NotNull(new JsEngine().ParseModule(source));

    [Theory]
    [InlineData("function f(...a,b){}")]
    [InlineData("function f(...a,){}")]
    [InlineData("function f(...a=[]){}")]
    [InlineData("function f(...a,...b){}")]
    [InlineData("function f(a,a,...b){}")]
    [InlineData("function f(a,...a){}")]
    [InlineData("function f(...a){'use strict';}")]
    [InlineData("'use strict'; function f(...a){'use strict';}")]
    [InlineData("const f=(...a,b)=>{};")]
    [InlineData("const f=(...a,)=>{};")]
    [InlineData("const f=(...a=[])=>{};")]
    [InlineData("const f=(...a,...b)=>{};")]
    [InlineData("const f=(a,...a)=>{};")]
    [InlineData("const f=(...a)=>{'use strict';};")]
    [InlineData("const f=async(...await)=>{};")]
    [InlineData("async function f(...await){}")]
    [InlineData("'use strict'; function f(...eval){}")]
    [InlineData("'use strict'; const f=(...arguments)=>{};")]
    [InlineData("const o={set value(...a){}};")]
    [InlineData("const o={f(...a){'use strict';}};")]
    [InlineData("function f(...a){let a;}")]
    [InlineData("function f(...a){'other';'use strict';}")]
    [InlineData("const f=async(...a)=>{'use strict';};")]
    [InlineData("const o={get value(...a){}};")]
    [InlineData("function f(...[a]){}")]
    public void RejectsInvalidOrUnsupportedRestParameters(string source) =>
        Assert.Throws<JsSyntaxException>(() => new JsEngine().ParseScript(source));

    [Theory]
    [InlineData("function f(a: number,...xs: number[]): number {return a+xs.length;} f(1,2,3);", "3")]
    [InlineData("const f=(...xs: number[]): number=>xs.length; f(1,2);", "2")]
    [InlineData("const o={f(...xs: number[]){return xs.join(',');}}; o.f(1,2);", "1,2")]
    public void PreservesTypeScriptRestAnnotations(string source, string expected) =>
        Assert.Equal(expected, new JsEngine().EvaluateTypeScript(source).ToJsString());
}
