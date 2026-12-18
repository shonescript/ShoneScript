// Copyright (c) 2026 Shone
// SPDX-License-Identifier: MIT

using ShoneJs.Parsing;
using ShoneJs.Runtime;

namespace ShoneJs.Tests;

public sealed class DocumentTests
{
    [Theory]
    [InlineData("item {}", "{\"type\":\"item\"}")]
    [InlineData("item.save { x: 5 }", "{\"type\":\"item\",\"name\":\"save\",\"x\":5}")]
    [InlineData("'item' {}", "{\"type\":\"item\"}")]
    [InlineData("'menu.item'.'save.as' { 'display text' \"Save\" }", "{\"type\":\"menu.item\",\"name\":\"save.as\",\"display text\":\"Save\"}")]
    [InlineData("\\u0070anel.保存 { 标题'概览', }", "{\"type\":\"panel\",\"name\":\"保存\",\"标题\":\"概览\"}")]
    [InlineData("item { 1 }", "{\"type\":\"item\",\"value\":1}")]
    [InlineData("item { '保存', }", "{\"type\":\"item\",\"value\":\"保存\"}")]
    [InlineData("p.'正文'", "{\"type\":\"p\",\"value\":\"正文\"}")]
    [InlineData("p.note'正文'", "{\"type\":\"p\",\"name\":\"note\",\"value\":\"正文\"}")]
    [InlineData("body { p'属性', p.'正文', p.note'说明' }", "{\"type\":\"body\",\"p\":\"属性\",\"children\":[{\"type\":\"p\",\"value\":\"正文\"},{\"type\":\"p\",\"name\":\"note\",\"value\":\"说明\"}]}")]
    [InlineData("'menu.item'.'save.as'\"保存\"", "{\"type\":\"menu.item\",\"name\":\"save.as\",\"value\":\"保存\"}")]
    public void EvaluatesStandaloneNodes(string source, string expected)
    {
        var engine = new JsEngine();
        engine.SetGlobal("documentValue", engine.Evaluate(source));
        Assert.Equal(expected, engine.Evaluate("JSON.stringify(documentValue)").ToJsString());
    }

    [Fact]
    public void SupportsMultipleRootNodesAndCliStyleAttributes()
    {
        var engine = new JsEngine();
        var value = engine.Evaluate("""
            line p1'0,0' p2'10,0';
            line p1'10,0' p2'10,10';

            line p1'10,10' p2'0,10';
            line p1'0,10' p2'0,0';
            """);
        engine.SetGlobal("nodes", value);
        Assert.Equal("[{\"type\":\"line\",\"p1\":\"0,0\",\"p2\":\"10,0\"},{\"type\":\"line\",\"p1\":\"10,0\",\"p2\":\"10,10\"},{\"type\":\"line\",\"p1\":\"10,10\",\"p2\":\"0,10\"},{\"type\":\"line\",\"p1\":\"0,10\",\"p2\":\"0,0\"}]",
            engine.Evaluate("JSON.stringify(nodes)").ToJsString());
    }

    [Fact]
    public void SupportsBlocksWithMultipleCliAttributesAndChildNodes()
    {
        var engine = new JsEngine();
        engine.SetGlobal("node", engine.Evaluate("""
            block pos'1,1' scale'1.5' angle'30'
            {
                line p1'0,0' p2'10,0';
                line p1'10,0' p2'10,10';
                line p1'10,10' p2'0,10';
                line p1'0,10' p2'0,0';
            }
            """));
        Assert.Equal("{\"type\":\"block\",\"pos\":\"1,1\",\"scale\":\"1.5\",\"angle\":\"30\",\"children\":[{\"type\":\"line\",\"p1\":\"0,0\",\"p2\":\"10,0\"},{\"type\":\"line\",\"p1\":\"10,0\",\"p2\":\"10,10\"},{\"type\":\"line\",\"p1\":\"10,10\",\"p2\":\"0,10\"},{\"type\":\"line\",\"p1\":\"0,10\",\"p2\":\"0,0\"}]}",
            engine.Evaluate("JSON.stringify(node)").ToJsString());
    }

    [Fact]
    public void BuildsOrderedChildrenAndSupportsDynamicValues()
    {
        var result = new JsEngine().Evaluate("""
            let trace = '';
            const mark = text => (trace += text, trace.length);
            const view = panel {
                title'概览',
                button.save { text'保存', order: mark('a') },
                count: mark('b'),
                button.cancel { text'取消' },
                group
                {
                    item { value: mark('c') },
                    item { value: [0x2a, +.5,], },
                },
            };
            trace === 'abc' && view.count === 2 && view.title === '概览' &&
                Object.getPrototypeOf(view) === Object.prototype && Array.isArray(view.children) &&
                view.children.length === 3 && view.children[0].name === 'save' &&
                view.children[0].text === '保存' && view.children[0].order === 1 &&
                view.children[1].name === 'cancel' && !view.children[1].hasOwnProperty('children') &&
                view.children[2].children[0].value === 3 && view.children[2].children[1].value[1] === .5;
            """);
        Assert.True(result.ToBoolean());
    }

    [Fact]
    public void CombinesStringFieldsCompactChildrenAndDefaultValueExpressions()
    {
        var result = new JsEngine().Evaluate("""
            const input = { number: 2 };
            const doc = panel {
                title'概览',
                button.save'保存',
                button.cancel'取消',
                group {
                    item { input.number * 2 },
                    item { input, },
                    item { { x: 3 } },
                },
            };
            doc.title === '概览' && doc.children.length === 3 &&
                doc.children[0].type === 'button' && doc.children[0].name === 'save' &&
                doc.children[0].value === '保存' && doc.children[1].value === '取消' &&
                doc.children[2].children[0].value === 4 &&
                doc.children[2].children[1].value === input &&
                doc.children[2].children[2].value.x === 3;
            """);
        Assert.True(result.ToBoolean());
    }

    [Fact]
    public void WorksInNestedExpressionContextsAndDefinesOrdinaryProperties()
    {
        var result = new JsEngine().Evaluate("""
            const build = x => [root { part: section { value: x in { yes: true }, __proto__: null } }];
            const section = build('yes')[0].part;
            section.type === 'section' && section.value && section.hasOwnProperty('__proto__') &&
                section.__proto__ === null && Object.getPrototypeOf(section) === Object.prototype;
            """);
        Assert.True(result.ToBoolean());
    }

    [Fact]
    public void EvaluatesAwaitAndYieldInsideNodes()
    {
        var engine = new JsEngine();
        var result = engine.Evaluate("""
            let answer = 0;
            async function build() {
                const existing = await { value: 2 };
                return panel { item { await Promise.resolve(existing.value + 3) } };
            }
            build().then(doc => answer = doc.children[0].value);
            function* values() {
                const existing = yield { value: 7 };
                return panel { item { value: yield existing } };
            }
            const iterator = values();
            iterator.next().value.value === 7 && iterator.next(8).value === 8 &&
                iterator.next(9).value.children[0].value === 9;
            """);
        engine.DrainJobs();
        Assert.True(result.ToBoolean());
        Assert.Equal(5, engine.GetGlobal("answer").ToNumber());
    }

    [Theory]
    [InlineData("panel { children: [] }")]
    [InlineData("panel { 'children' 'text' }")]
    [InlineData("panel { item { ch\\u0069ldren: [] } }")]
    [InlineData("panel.a.b {}")]
    [InlineData("panel { item.a.b {} }")]
    [InlineData("item { 1, 2 }")]
    [InlineData("item { 1, title'x' }")]
    [InlineData("item { title'x', 1 }")]
    [InlineData("item { section {}, 1 }")]
    [InlineData("panel { button.save\n'保存' }")]
    [InlineData("panel { button.\n'保存' }")]
    [InlineData("button'保存'")]
    [InlineData("panel { button.save.extra'保存' }")]
    [InlineData("panel { title 1 }")]
    [InlineData("panel { title'x' + 'y' }")]
    [InlineData("panel { title'x'\nitem {} }")]
    [InlineData("panel { a {},, b {} }")]
    public void RejectsInvalidDocumentSyntax(string source) =>
        Assert.Throws<JsSyntaxException>(() => new JsEngine().ParseScript(source));

    [Fact]
    public void JsonParseRemainsStrict()
    {
        var error = Assert.Throws<JsException>(() => new JsEngine().Evaluate("JSON.parse('panel {}')"));
        Assert.Equal("SyntaxError", error.ErrorName);
    }

    [Fact]
    public void PreservesAutomaticSemicolonInsertionAndStringDirectives()
    {
        var engine = new JsEngine();
        Assert.Equal(9, engine.Evaluate("let x = 0; const obj = { read: 1 }; obj.read\n{ x = 9; } x").ToNumber());
        Assert.Equal(8, engine.Evaluate("'label' /*\n*/ { x = 8; } x").ToNumber());
        Assert.Equal("string statement", engine.Evaluate("obj.read /*\n*/ 'string statement'").ToJsString());
        Assert.Throws<JsSyntaxException>(() => engine.ParseScript("'use strict'\n{ with ({}) {} }"));
    }

    [Fact]
    public void PreservesClassHeritageAndConstructorTargets()
    {
        var result = new JsEngine().Evaluate("""
            class Base {}
            const namespace = { Base };
            class Derived extends Base {}
            const Other = class extends namespace.Base {};
            function Factory() { return Base; }
            class Constructed extends new Factory {}
            new Derived instanceof Base && new Other instanceof Base && new Constructed instanceof Base;
            """);
        Assert.True(result.ToBoolean());
    }
}
