// Copyright (c) 2026 Shone
// SPDX-License-Identifier: MIT

namespace ShoneJs.Tests;

public class FunctionBuiltinTests
{
    [Theory]
    [InlineData("Function.prototype[Symbol.hasInstance].length === 1")]
    [InlineData("class A{}; ({}) instanceof A === false")]
    [InlineData("class A{}; new A() instanceof A")]
    [InlineData("function A(){}; new A() instanceof A.bind(null)")]
    [InlineData("const x = {[Symbol.hasInstance](v){return v === 7}}; 7 instanceof x")]
    [InlineData("function A(){}; Object.defineProperty(A, Symbol.hasInstance, {value: x => x === 7}); 7 instanceof A.bind(null)")]
    [InlineData("const x = {[Symbol.hasInstance]: 1}; try { 7 instanceof x; false } catch(e) { e instanceof TypeError }")]
    public void ImplementsFunctionHasInstance(string script) =>
        Assert.True(new JsEngine().Evaluate(script).ToBoolean(), script);

    [Theory]
    [InlineData("let random = Math.random; let x = random(); random === Math.random && x >= 0 && x < 1 && random.length === 0")]
    [InlineData("let now = Date.now; now === Date.now && now.name === 'now' && now.call(null) > 0 && now.apply({}, []) > 0")]
    [InlineData("let tag = Object.prototype.toString; tag.call([]) === '[object Array]' && tag.apply(null) === '[object Null]' && tag.call() === '[object Undefined]'")]
    [InlineData("Object.prototype.toString.call(new Date(0)) === '[object Date]' && Object.prototype.toString.call(new Number(1)) === '[object Number]'")]
    [InlineData("let getSize = Object.getOwnPropertyDescriptor(Map.prototype, 'size').get; getSize.call(new Map()) === 0")]
    [InlineData("let f = Math.random; typeof f.apply(null) === 'number' && typeof f.call(null) === 'number'")]
    [InlineData("let own = Object.prototype.hasOwnProperty; let o = Object.create({x: 1}); o.y = 2; !own.call(o, 'x') && own.apply(o, {0: 'y', length: 1})")]
    [InlineData("let includes = String.prototype.includes; includes === 'x'.includes && includes.call('abc', 'b') && !includes.apply('abc', ['b', 2])")]
    [InlineData("'abc'.includes('', Infinity) && 'abc'.includes('a', -1) && String.prototype.includes.call(1234, 23)")]
    [InlineData("let lower = 'ABC'.toLowerCase; lower.call('OTHER') === 'other' && lower.apply('JS', null) === 'js'")]
    [InlineData("let slice = Array.prototype.slice; slice.call({0: 'a', 1: 'b', length: 2}, 1).join() === 'b'")]
    [InlineData("let call = Function.prototype.call; call.call(Object.prototype.hasOwnProperty, {x: 1}, 'x')")]
    [InlineData("let f = Math.round; Object.getPrototypeOf(f) === Function.prototype && !f.hasOwnProperty('apply') && f.apply(null, [1.6]) === 2")]
    [InlineData("function f(x, y) {return this.n + x + y;} f.call({n: 1}, 2, 3) === 6 && f.apply({n: 4}, [2, 3]) === 9")]
    [InlineData("function f() { 'use strict'; return this; } f.apply(undefined) === undefined && f.call(null) === null")]
    [InlineData("let desc = Object.getOwnPropertyDescriptor(Function.prototype, 'call'); desc.writable && desc.configurable && !desc.enumerable && desc.value.length === 1 && Function.prototype.apply.length === 2")]
    [InlineData("let f = Math.random; f.call = () => 42; f.call() === 42 && delete f.call && f.call === Function.prototype.call")]
    [InlineData("function f( x ){ /* note */ return x; } f.toString() === 'function f( x ){ /* note */ return x; }'")]
    [InlineData("(function(){return 1;}).toString() === 'function(){return 1;}'")]
    [InlineData("(x => x * 2).toString() === 'x => x * 2'")]
    [InlineData("class C { m() { return 0; } } C.prototype.m.toString() === 'm() { return 0; }'")]
    [InlineData("String.prototype[Symbol.iterator].call(new String('a')).next().value === 'a'")]
    [InlineData("new Boolean(false).valueOf() === false && (true).toString() === 'true'")]
    [InlineData("BigInt.prototype.valueOf.call(Object(12n)) === 12n && (255n).toString(16) === 'ff'")]
    [InlineData("Math.imul(0xffffffff, 5) === -5 && Math.clz32(1) === 31")]
    [InlineData("ArrayBuffer.isView(Uint8Array.of(1, 2)) && Uint8Array.from('23', x=>+x).join() === '2,3'")]
    [InlineData("' (x)/-'.replace(/[\\s-()/.]/g, '') === 'x'")]
    [InlineData("Object.prototype.toString.call(/x/) === '[object RegExp]'")]
    [InlineData("(255).toString(16) === 'ff' && (-35).toString(36) === '-z' && (0.5).toString(2) === '0.1'")]
    [InlineData("Number.isSafeInteger(9007199254740991) && !Number.isSafeInteger(9007199254740992) && !Number.isSafeInteger('1')")]
    [InlineData("String.fromCharCode(-1, 65537) === '\\uffff\\u0001' && String.fromCodePoint(0xd800).codePointAt(0) === 0xd800")]
    [InlineData("[...new Set('aab')].join('') === 'ab' && [...new Uint8Array([1, 2])].join() === '1,2'")]
    [InlineData("let m = new Map([['a', 2]]); [...m][0].join() === 'a,2' && new Map(m).get('a') === 2")]
    [InlineData("new Array(4).fill(7, -3, -1).join() === ',7,7,'")]
    public void BuiltinsAreFirstClassFunctions(string script) =>
        Assert.True(new JsEngine().Evaluate(script).ToBoolean());

    [Theory]
    [InlineData("function e(i, x){return this.n + i + x;} let f = e.bind({n:1}, 2); f.call({n:100}, 3) === 6 && f.apply(null, [4]) === 7")]
    [InlineData("function f(x,y){return this.n+x+y;} let g=f.bind({n:1}, 2).bind({n:10}, 3); g()===6 && g.length===0 && g.name==='bound bound f'")]
    [InlineData("let own = Function.prototype.call.bind(Object.prototype.hasOwnProperty); own({x:1}, 'x') && !own({}, 'x')")]
    [InlineData("let includes = String.prototype.includes.bind('abcdef', 'b'); includes() && !includes(2) && includes.name === 'bound includes'")]
    [InlineData("let round = Math.round.bind(null); round.length === 1 && round(1.8) === 2 && !Object.hasOwn(round, 'prototype') && round instanceof Function")]
    [InlineData("function C(a,b){ this.v=a+b; } let x={}; let B=C.bind(x, 2); let b = new B(3); b.v===5 && !('v' in x) && b instanceof C && b instanceof B && !Object.hasOwn(B,'prototype')")]
    [InlineData("class C { constructor(n){this.n=n;} } let B=C.bind(null, 5); let b=new B(); b.n===5 && b instanceof C && b instanceof B")]
    [InlineData("let D=Date.bind(null, 0); let d=new D(); d.valueOf()===0 && d instanceof Date && d instanceof D")]
    [InlineData("function A(n){this.n=n;} function B(){} let v=Reflect.construct(A.bind(null, 5), [], B); v.n===5 && v instanceof B && !(v instanceof A)")]
    [InlineData("function f(){} Object.defineProperty(f, 'length', {value: 5.9}); f.bind(null, 1, 2).length === 3")]
    [InlineData("let d=Object.getOwnPropertyDescriptor(Function.prototype, 'bind'); !d.enumerable && d.writable && d.configurable && d.value.length===1")]
    public void BindsReceiverArgumentsAndConstructor(string script) =>
        Assert.True(new JsEngine().Evaluate(script).ToBoolean());

    [Theory]
    [InlineData("Function.prototype.bind.call({})")]
    [InlineData("let f = Math.random.bind(null); new f()")]
    [InlineData("let arrow = (() => 1).bind(null); new arrow()")]
    [InlineData("Function.prototype.call.call({})")]
    [InlineData("Function.prototype.apply.call({}, null, [])")]
    [InlineData("Math.round.apply(null, '1')")]
    [InlineData("String.prototype.includes.call(null, 'x')")]
    [InlineData("String.prototype.includes.call('abc', /a/)")]
    [InlineData("let includes = 'abc'.includes; includes('a')")]
    public void RejectsInvalidInvocation(string script) =>
        Assert.True(new JsEngine().Evaluate($"try {{ {script}; false; }} catch (err) {{ err instanceof TypeError; }}").ToBoolean());

    [Fact]
    public void ExtractedDateNowReturnsCurrentUnixMilliseconds()
    {
        var before = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds();
        var time = new JsEngine().Evaluate("let now = Date.now; now()").ToNumber();
        Assert.Equal(Math.Truncate(time), time);
        Assert.InRange(time, before, DateTimeOffset.UtcNow.ToUnixTimeMilliseconds());
    }

    [Fact]
    public void FunctionPrototypeIsIsolatedPerInterpreter()
    {
        var first = new JsEngine();
        var second = new JsEngine();
        first.Evaluate("Function.prototype.call = () => 123;");
        Assert.Equal(123, first.Evaluate("Math.round.call(null, 3.8)").ToNumber());
        Assert.Equal(4, second.Evaluate("Math.round.call(null, 3.8)").ToNumber());
    }
}
