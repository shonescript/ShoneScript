// Copyright (c) 2026 Shone
// SPDX-License-Identifier: MIT

using ShoneJs.Runtime;

namespace ShoneJs.Tests;

public class SymbolPrototypeTests
{
    [Theory]
    [InlineData("let s = Symbol('x'); s.valueOf() === s && s.toString() === 'Symbol(x)' && s.description === 'x'")]
    [InlineData("Symbol().description === undefined && Symbol(undefined).toString() === 'Symbol()' && Symbol('').description === ''")]
    [InlineData("let s = Symbol.for('shared'); s.description === 'shared' && Symbol.keyFor(s.valueOf()) === 'shared'")]
    [InlineData("let s = Symbol('x'); let box = Object(s); box.valueOf() === s && box.description === 'x' && box.toString() === 'Symbol(x)'")]
    [InlineData("let s = Symbol(); Object.getPrototypeOf(s) === Symbol.prototype && Object(s) instanceof Symbol && s.constructor === Symbol")]
    [InlineData("let d = Object.getOwnPropertyDescriptor(Symbol.prototype, 'description'); !d.enumerable && d.configurable && d.set === undefined && Reflect.apply(d.get, Symbol(42), []) === '42'")]
    [InlineData("let s = Symbol('a'); Reflect.apply(Symbol.prototype.valueOf, s, []) === s && Reflect.apply(Symbol.prototype.toString, Object(s), []) === 'Symbol(a)'")]
    public void ReadsSymbolData(string script) => Assert.True(new JsEngine().Evaluate(script).ToBoolean());

    [Theory]
    [InlineData("Symbol.prototype.toString()")]
    [InlineData("Reflect.apply(Symbol.prototype.valueOf, {}, [])")]
    [InlineData("Object.create(Symbol.prototype).description")]
    [InlineData("new Symbol('invalid')")]
    [InlineData("'' + Symbol('x')")]
    public void RejectsInvalidSymbolUsage(string script) =>
        Assert.Equal("TypeError", Assert.Throws<JsException>(() => new JsEngine().Evaluate(script)).ErrorName);
}
