// Copyright (c) 2026 Shone
// SPDX-License-Identifier: MIT

using ShoneJs;
using ShoneJs.Parsing;
using ShoneJs.Runtime;
using System.Diagnostics;

namespace ShoneJs.Tests;

public class ClassTests
{
    [Theory]
    [InlineData("class Counter { value = 2; constructor(start) { this.value = start; } inc() { return ++this.value; } } let c = new Counter(4); c.inc() + c.value", 10d)]
    [InlineData("class Box { static count = 3; static twice(x) { return x * 2; } } Box.count + Box.twice(4)", 11d)]
    [InlineData("let C = class Inner { static self = Inner; value = 7; get() { return this.value; } }; new C().get() + (C.self === C ? 1 : 0)", 8d)]
    [InlineData("class Base { value = 5; read() { return this.value; } } class Derived extends Base { extra = 2; readBoth() { return super.read() + this.extra; } } let d = new Derived(); d.readBoth() + (d instanceof Base ? 1 : 0)", 8d)]
    [InlineData("class Base { value = 1; } class Derived extends Base { update(v) { super.value = v; return this.value; } } new Derived().update(9)", 9d)]
    [InlineData("let keyCalls = 0; let key = () => { keyCalls++; return 'x'; }; class C { [key()] = 3; } let a = new C(); let b = new C(); a.x + b.x + keyCalls", 7d)]
    [InlineData("let x; class C { static { x = 1; } } x", 1d)]
    public void EvaluatesClassSemantics(string source, double expected) =>
        Assert.Equal(expected, new JsEngine().Evaluate(source).ToNumber());

    [Theory]
    [InlineData("class C { get #value() { return 1; } get #value() { return 2; } }")]
    [InlineData("class C { get #value() { return 1; } set #value(v) {} static set #value(v) {} }")]
    [InlineData("class C { #value; get #value() { return 1; } }")]
    [InlineData("class C { set #value() {} }")]
    public void RejectsInvalidPrivateAccessorDeclarations(string source)
    {
        Assert.Throws<JsSyntaxException>(() => new JsEngine().ParseScript(source));
    }

    [Theory]
    [InlineData("class C { #value = 3; read() { return this.#value; } write(v) { this.#value = v; return this.#value; } has(o) { return #value in o; } } let c = new C(); c.write(8) + (c.has(c) ? 1 : 0)", 9d)]
    [InlineData("class Base { #value = 2; read() { return this.#value; } } class Derived extends Base { #value = 5; readOwn() { return this.#value; } } let d = new Derived(); d.read() + d.readOwn()", 7d)]
    [InlineData("class C { static #value = 4; static read() { return this.#value; } } C.read()", 4d)]
    [InlineData("class C { #value = (this.#value = 6); read() { return this.#value; } } new C().read()", 6d)]
    [InlineData("class C { #read() { return 7; } value() { return this.#read(); } } new C().value()", 7d)]
    public void PrivateFieldsHaveBrandsAndLexicalIdentity(string source, double expected) =>
        Assert.Equal(expected, new JsEngine().Evaluate(source).ToNumber());

    [Theory]
    [InlineData("class C { #value = 2; get #double() { return this.#value * 2; } set #double(v) { this.#value = v / 2; } read() { return this.#double; } write(v) { this.#double = v; } } let c = new C(); c.write(14); c.read()", 14d)]
    [InlineData("class C { static #value = 3; static get #double() { return this.#value * 2; } static set #double(v) { this.#value = v / 2; } static read() { return this.#double; } static write(v) { this.#double = v; } } C.write(18); C.read()", 18d)]
    public void PrivateAccessorsReadWriteThroughPrivateBrand(string source, double expected) =>
        Assert.Equal(expected, new JsEngine().Evaluate(source).ToNumber());

    [Theory]
    [InlineData("class C { set #x(v) {} read() { return this.#x; } } new C().read()")]
    [InlineData("class C { get #x() { return 1; } write() { this.#x = 2; } } new C().write()")]
    public void MissingPrivateAccessorThrows(string source) =>
        Assert.Equal("TypeError", Assert.Throws<JsException>(() => new JsEngine().Evaluate(source)).ErrorName);

    [Fact]
    public void PrivateFieldsAreNotOrdinaryPropertiesAndWrongBrandThrows()
    {
        var engine = new JsEngine();
        engine.Evaluate("class C { #value = 1; has(o) { return #value in o; } read() { return this.#value; } } let c = new C();");
        Assert.Equal(0d, engine.Evaluate("Object.keys(c).length").ToNumber());
        Assert.False(engine.Evaluate("c.has({})").ToBoolean());
        var error = Assert.Throws<JsException>(() => engine.Evaluate("c.read.call({})"));
        Assert.Equal("TypeError", error.ErrorName);
    }

    [Fact]
    public void NodeV8AgreesWithPrivateFieldBrandAndInheritanceBehavior()
    {
        const string source = "class A { #x = 2; read() { return this.#x; } has(o) { return #x in o; } } " +
            "class B extends A { #x = 5; own() { return this.#x; } } let b = new B(); " +
            "[b.read(), b.own(), b.has(b), b.has({}), Object.keys(b).length].join('|')";
        var actual = new JsEngine().Evaluate(source).ToJsString();
        Assert.Equal("2|5|true|false|0", actual);
        var node = RunNode($"console.log(eval({System.Text.Json.JsonSerializer.Serialize(source)}));");
        if (node is not null) Assert.Equal(actual, node);
    }

    [Theory]
    [InlineData("class C { read() { return this.#missing; } }")]
    [InlineData("class C { read() { return #missing in this; } }")]
    public void RejectsPrivateNamesNotDeclaredInAnyEnclosingClass(string source)
    {
        Assert.Throws<JsSyntaxException>(() => new JsEngine().ParseScript(source));
        var node = RunNode($"try {{ Function({System.Text.Json.JsonSerializer.Serialize(source)}); console.log('accepted'); }} catch (error) {{ console.log(error.name); }}");
        if (node is not null) Assert.Equal("SyntaxError", node);
    }

    [Fact]
    public void NestedClassesCanResolvePrivateNamesFromAnEnclosingClass()
    {
        var source = "class Outer { #value = 4; Inner = class { read(o) { return o.#value; } } } " +
            "let outer = new Outer(); new outer.Inner().read(outer)";
        Assert.Equal(4d, new JsEngine().Evaluate(source).ToNumber());
    }

    [Fact]
    public void PrivateMethodsCannotBeOverwrittenAndMatchV8()
    {
        const string source = "class C { #run() { return 1; } replace() { this.#run = 2; } } " +
            "let c = new C(); try { c.replace(); 'accepted'; } catch (error) { error.name; }";
        var actual = new JsEngine().Evaluate(source).ToJsString();
        Assert.Equal("TypeError", actual);
        var node = RunNode($"console.log(eval({System.Text.Json.JsonSerializer.Serialize(source)}));");
        if (node is not null) Assert.Equal(actual, node);
    }

    [Theory]
    [InlineData("class Base { value = 3; constructor(add) { this.value += add; } } class Derived extends Base { extra = this.value + 2; constructor(add) { super(add); this.after = this.value + this.extra; } } let item = new Derived(4); item.value + item.extra + item.after", "32")]
    [InlineData("class Base {} class Derived extends Base { constructor() { super(); return this; } } new Derived() instanceof Base", "true")]
    public void DerivedConstructorsInitializeBaseAndDerivedState(string source, string expected) =>
        Assert.Equal(expected, new JsEngine().Evaluate(source).ToJsString());

    [Fact]
    public void ErrorPrototypesExposeWritableNamesForCustomErrors()
    {
        Assert.True(new JsEngine().Evaluate("""
            'use strict';
            function ClientError() { this.name = 'ClientError'; }
            ClientError.prototype = Object.create(Error.prototype);
            let descriptor = Object.getOwnPropertyDescriptor(Error.prototype, 'name');
            let error = new ClientError();
            let locked = Object.create(Object.defineProperty({}, 'name', {value:'protected'}));
            let rejected = false;
            try { locked.name = 'changed'; } catch (e) { rejected = e instanceof TypeError; }
            descriptor.writable && descriptor.configurable && !descriptor.enumerable &&
              Error.prototype.name === 'Error' && TypeError.prototype.name === 'TypeError' &&
              error.name === 'ClientError' && error.hasOwnProperty('name') && rejected;
            """).ToBoolean());
    }

    [Fact]
    public void DerivedConstructorsCanExtendNativeArrayAndError()
    {
        var engine = new JsEngine();
        Assert.Equal("true|2|7|true|Oops", engine.Evaluate("class List extends Array { constructor() { super(2); this[0] = 7; } } class Problem extends Error { constructor(message) { super(message); this.code = 9; } } let list = new List(); let error = new Problem('Oops'); String(list instanceof List) + '|' + list.length + '|' + list[0] + '|' + String(error instanceof Problem) + '|' + error.message").ToJsString());
    }

    [Fact]
    public void DerivedSuperCallWorksThroughArrowWithoutLeakingThisIntoHelpers()
    {
        var result = new JsEngine().Evaluate("function readsGlobal() { return this === globalThis; } class Base {} class Derived extends Base { constructor() { const initialize = () => super(); initialize(); this.helper = readsGlobal(); this.value = this instanceof Derived; } } let item = new Derived(); String(item.helper) + '|' + String(item.value)");
        Assert.Equal("true|true", result.ToJsString());
    }

    [Fact]
    public void MostDerivedNewTargetIsPreservedWhenExtendingNativeArray()
    {
        var result = new JsEngine().Evaluate("class Middle extends Array { constructor(length) { super(length); } } class Leaf extends Middle { constructor(length) { super(length); } } let item = new Leaf(3); String(item instanceof Leaf) + '|' + String(item instanceof Middle) + '|' + String(item instanceof Array) + '|' + item.length");
        Assert.Equal("true|true|true|3", result.ToJsString());
    }

    [Fact]
    public void DerivedConstructorCannotAccessThisBeforeSuper()
    {
        var error = Assert.Throws<JsException>(() => new JsEngine().Evaluate("class Base {} class Derived extends Base { constructor() { this.value = 1; super(); } } new Derived()"));
        Assert.Equal("ReferenceError", error.ErrorName);
    }

    [Fact]
    public void StaticInitializationBlocksRunInSourceOrderWithClassThisAndPrivateAccess()
    {
        const string source = "let trace = ''; class C { static #value = 2; static { this.first = this.#value; trace += 'a'; } " +
            "static { this.#value += 3; trace += 'b'; } static get value() { return this.#value; } } " +
            "C.first + C.value + ':' + trace";
        Assert.Equal("7:ab", new JsEngine().Evaluate(source).ToJsString());
    }

    [Fact]
    public void ClassGetterAndSetterUseAccessorDescriptors()
    {
        var engine = new JsEngine();
        Assert.Equal(7d, engine.Evaluate("class C { get value() { return this._value; } set value(v) { this._value = v; } } let c = new C(); c.value = 7; c.value").ToNumber());
    }

    [Fact]
    public void DerivedClassExtendingNullCannotBeConstructed()
    {
        var error = Assert.Throws<JsException>(() => new JsEngine().Evaluate("new (class extends null {})()"));
        Assert.Equal("TypeError", error.ErrorName);
    }

    [Fact]
    public void DeleteSuperThrowsWithoutDeletingReceiverOrPrototypeProperties()
    {
        var engine = new JsEngine();
        engine.Evaluate("class Base { own = 2; } Base.prototype.inherited = 3; class Derived extends Base { remove() { return delete super.inherited; } } let instance = new Derived();");
        var error = Assert.Throws<JsException>(() => engine.Evaluate("instance.remove()"));
        Assert.Equal("ReferenceError", error.ErrorName);
        Assert.True(engine.Evaluate("instance.own === 2 && Base.prototype.inherited === 3").ToBoolean());
    }

    [Fact]
    public void ClassConstructorHasNameAndLengthFromItsParameters()
    {
        var nameAndLength = new JsEngine().Evaluate("class Widget { constructor(first, second = 1) {} } Widget.name + ':' + Widget.length");
        Assert.Equal("Widget:1", nameAndLength.ToJsString());
    }

    [Fact]
    public void ClassFieldInitializersResolveSuperAgainstTheirHomeObject()
    {
        var result = new JsEngine().Evaluate("class Base {} Base.prototype.value = 6; Base.staticValue = 9; class Derived extends Base { value = super.value; static parentValue = super.staticValue; } new Derived().value + Derived.parentValue");
        Assert.Equal(15d, result.ToNumber());
    }

    [Fact]
    public void StaticMethodsAreInstalledBeforeStaticFieldsRunInSourceOrder()
    {
        var result = new JsEngine().Evaluate("let trace = ''; class C { static first = (trace += 'a', this.later()); static later() { trace += 'm'; return 1; } static second = (trace += 'b', 2); } trace");
        Assert.Equal("amb", result.ToJsString());
    }

    [Fact]
    public void AsyncClassMethodsUseTheAsyncFunctionRuntime()
    {
        var engine = new JsEngine();
        engine.Evaluate("class A { async run() { return 4; } } new A().run().then(value => globalThis.classResult = value);");
        engine.DrainJobs();
        Assert.Equal(4d, engine.Evaluate("classResult").ToNumber());
    }

    [Fact]
    public void ClassMethodsStayStrictInsideSloppyScriptsAndMatchV8()
    {
        const string source = "class C { constructor() { classConstructorLeak = 1; } receiver() { return this === undefined; } leak() { classMethodLeak = 1; } } " +
            "let detached = C.prototype.receiver; let receiverIsUndefined = detached(); " +
            "let constructorError; try { new C(); } catch (error) { constructorError = error.name; } " +
            "let assignmentError; try { C.prototype.leak(); } catch (error) { assignmentError = error.name; } " +
            "let objectMethod = ({ receiver() { return this === globalThis; } }).receiver; " +
            "String(receiverIsUndefined) + '|' + constructorError + '|' + assignmentError + '|' + objectMethod()";
        var actual = new JsEngine().Evaluate(source).ToJsString();
        Assert.Equal("true|ReferenceError|ReferenceError|true", actual);
        var node = RunNode($"console.log(eval({System.Text.Json.JsonSerializer.Serialize(source)}));");
        if (node is not null) Assert.Equal(actual, node);
    }

    [Fact]
    public void AsyncClassMethodsRejectImplicitGlobalAssignmentsAndMatchV8()
    {
        var engine = new JsEngine();
        engine.Evaluate("class C { async leak() { classAsyncLeak = 1; } } " +
            "new C().leak().catch(error => globalThis.classAsyncError = error.name);");
        engine.DrainJobs();
        var actual = engine.Evaluate("classAsyncError").ToJsString();
        Assert.Equal("ReferenceError", actual);
        var node = RunNode("(async () => { class C { async leak() { classAsyncLeak = 1; } } " +
            "try { await new C().leak(); } catch (error) { console.log(error.name); } })() ");
        if (node is not null) Assert.Equal(actual, node);
    }

    private static string? RunNode(string source)
    {
        var start = new ProcessStartInfo("node", ["--input-type=commonjs", "-e", source])
        {
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            UseShellExecute = false
        };
        try
        {
            using var process = Process.Start(start);
            if (process is null) return null;
            var output = process.StandardOutput.ReadToEnd().Trim();
            process.WaitForExit();
            return process.ExitCode == 0 ? output : throw new InvalidOperationException($"Node/V8 oracle failed: {process.StandardError.ReadToEnd().Trim()}");
        }
        catch (System.ComponentModel.Win32Exception)
        {
            return null;
        }
    }

    [Fact]
    public void ClassDeclarationIsInTheTemporalDeadZoneUntilEvaluated()
    {
        var error = Assert.Throws<JsException>(() => new JsEngine().Evaluate("C; class C {}"));
        Assert.Equal("ReferenceError", error.ErrorName);
    }
}
