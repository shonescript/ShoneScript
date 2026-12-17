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

    [Fact]
    public void SupportsDistinctSymbolsAsPropertyKeysAndReflectionKeys() => Assert.True(new JsEngine().Evaluate(@"
        const first = Symbol('same'), second = Symbol('same'), object = {};
        object[first] = 1;
        Object.defineProperty(object, second, { value: 2, writable: true, enumerable: true, configurable: true });
        const keys = Reflect.ownKeys(object), symbols = Object.getOwnPropertySymbols(object);
        const spread = { ...object }, assigned = Object.assign({}, object), descriptors = Object.getOwnPropertyDescriptors(object);
        object[first] === 1 && object[second] === 2 && object.hasOwnProperty(first) &&
        Object.keys(object).length === 0 && Object.getOwnPropertyNames(object).length === 0 &&
        symbols.length === 2 && symbols[0] === first && symbols[1] === second &&
        keys.length === 2 && keys[0] === first && keys[1] === second &&
        Reflect.get(object, second) === 2 && descriptors[first].value === 1 && descriptors[second].value === 2 &&
        spread[first] === 1 && spread[second] === 2 && assigned[first] === 1 && assigned[second] === 2 &&
        Reflect.set(object, second, 3) && object[second] === 3 &&
        Reflect.deleteProperty(object, first) && !object.hasOwnProperty(first)").ToBoolean());

    [Fact]
    public void ReflectsArrayStringAndSymbolKeysInSeparateGroups() => Assert.True(new JsEngine().Evaluate(@"
        const symbol = Symbol('array'), array = [];
        array[2] = 'two'; array[0] = 'zero'; array[symbol] = 'symbol';
        const keys = Reflect.ownKeys(array), names = Object.getOwnPropertyNames(array), symbols = Object.getOwnPropertySymbols(array);
        keys.length === 4 && keys[0] === '0' && keys[1] === '2' && keys[2] === 'length' && keys[3] === symbol &&
        names.length === 3 && names[0] === '0' && names[1] === '2' && names[2] === 'length' &&
        symbols.length === 1 && symbols[0] === symbol && array[symbol] === 'symbol'").ToBoolean());

    [Fact]
    public void ExposesWellKnownSymbolsAndToStringTag() => Assert.True(new JsEngine().Evaluate(@"
        Symbol.iterator.description === 'iterator' && Symbol.asyncIterator.description === 'asyncIterator' && Symbol.toStringTag.description === 'toStringTag' &&
        Symbol.species.description === 'species' && Symbol.toPrimitive.description === 'toPrimitive' &&
        Object.prototype.toString.call({ [Symbol.toStringTag]: 'Widget' }) === '[object Widget]' &&
        Object.prototype.toString.call({ [Symbol.toStringTag]: 1 }) === '[object Object]'").ToBoolean());

    [Theory]
    [InlineData("Symbol.prototype.toString()")]
    [InlineData("Reflect.apply(Symbol.prototype.valueOf, {}, [])")]
    [InlineData("Object.create(Symbol.prototype).description")]
    [InlineData("new Symbol('invalid')")]
    [InlineData("'' + Symbol('x')")]
    public void RejectsInvalidSymbolUsage(string script) =>
        Assert.Equal("TypeError", Assert.Throws<JsException>(() => new JsEngine().Evaluate(script)).ErrorName);
}
