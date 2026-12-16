// Copyright (c) 2026 Shone
// SPDX-License-Identifier: MIT

namespace ShoneJs.Tests;

public sealed class ArgumentsTests
{
    [Theory]
    [InlineData("function f(x){ return arguments.length + ':' + arguments[1]; } f('a', 2, 3)", "3:2")]
    [InlineData("(function(x){return arguments.length + ':' + arguments[0]})()", "0:undefined")]
    [InlineData("let o={f(){return [...arguments].join(',')}}; o.f(1,2,3)", "1,2,3")]
    [InlineData("function f(){return Object.keys(arguments).join(',')} f(1,2)", "0,1")]
    [InlineData("function f(){return arguments.callee===f && !Array.isArray(arguments)} f()", "true")]
    [InlineData("function f(){return ()=>()=>arguments[0]} f('outer')('middle')('inner')", "outer")]
    [InlineData("function f(){return (x=arguments[1])=>x} f(1,2)()", "2")]
    [InlineData("function f(){return function(){return arguments[0]}} f(1)(2)", "2")]
    [InlineData("function f(){return ()=>arguments} let get=f(1); get()===get()", "true")]
    [InlineData("function f(arguments){return ()=>arguments} f(9)()", "9")]
    [InlineData("function f(){let arguments=7; return arguments} f(1)", "7")]
    [InlineData("function f(){arguments=7; return arguments} f(1)", "7")]
    [InlineData("(()=>typeof arguments)()", "undefined")]
    [InlineData("function f(a){a=5; let n=arguments[0]; arguments[0]=6; return n+':'+a} f(2)", "5:6")]
    [InlineData("function f(a,a){arguments[0]=5; return a+':'+arguments[1]} f(1,2)", "2:2")]
    [InlineData("function f(a){delete arguments[0]; a=5; return arguments[0]} f(1)", "undefined")]
    [InlineData("function f(a){a=3; Object.defineProperty(arguments,'0',{writable:false}); a=4; return arguments[0]} f(1)", "3")]
    [InlineData("function f(a){'use strict'; a=5; return arguments[0]} f(2)", "2")]
    [InlineData("function f(a=1){arguments[0]=4; return a} f(2)", "2")]
    [InlineData("function f(a,...rest){a=4; return arguments[0]} f(2)", "2")]
    [InlineData("function f(){'use strict';try{return arguments.callee}catch(e){return e.name}} f()", "TypeError")]
    public void ResolvesArgumentsInItsDeclaringCall(string source, string expected) =>
        Assert.Equal(expected, new JsEngine().Evaluate(source).ToJsString());

    [Fact]
    public void AsyncArrowInheritsOrdinaryAsyncFunctionsArgumentsAfterAwait()
    {
        var engine = new JsEngine();
        engine.Evaluate("""
            let result;
            async function f() {
                await 0;
                let inner = async () => { await 0; return arguments[0]; };
                return inner(9);
            }
            f(17).then(value => result = value);
            """);
        engine.DrainJobs();
        Assert.Equal("17", engine.GetGlobal("result").ToJsString());
    }
}
