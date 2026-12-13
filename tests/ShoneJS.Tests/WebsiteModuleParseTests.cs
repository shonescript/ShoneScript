// Copyright (c) 2026 Shone
// SPDX-License-Identifier: MIT

using ShoneJs.Parsing;

namespace ShoneJs.Tests;

public class WebsiteModuleParseTests
{
    [Theory]
    [InlineData("import('_');")]
    [InlineData("import /* webpackIgnore: true */ ('./chunk.js');")]
    [InlineData("import\n('./chunk.js');")]
    [InlineData("import('./chunk.js',);")]
    [InlineData("import('./data.json', { with: { type: 'json' } });")]
    [InlineData("import('./data.json', { with: { type: 'json' } },);")]
    [InlineData("import(`./chunks/${name}.js`).then(module => module.default);")]
    [InlineData("import('./chunk.js'), import('./other.js');")]
    [InlineData("if (ready) import('./chunk.js');")]
    [InlineData("function load() { return import('./chunk.js'); }")]
    [InlineData("const load = () => import('./chunk.js');")]
    [InlineData("async function load() { return await import('./chunk.js'); }")]
    [InlineData("new (import('./chunk.js'))();")]
    public void ParsesDynamicImportsThroughScriptAndModuleEntryPoints(string source)
    {
        var engine = new JsEngine();
        engine.ParseScript(source);
        Assert.Empty(engine.ParseModule(source).RequestedModules);
        Assert.NotEmpty(new Parser(new Lexer(source).Scan(), ParseGoal.Script).Parse());
        Assert.NotEmpty(new Parser(new Lexer(source).Scan(), ParseGoal.Module).Parse());
    }

    [Theory]
    [InlineData("import.meta;")]
    [InlineData("import /* comment */ . /* comment */ meta.url;")]
    [InlineData("import\n.\nmeta.url;")]
    [InlineData("const url = new URL('./chunk.js', import.meta.url);")]
    [InlineData("function moduleUrl() { return import.meta.url; }")]
    [InlineData("await import('./chunk.js');")]
    [InlineData("import(import.meta.url);")]
    [InlineData("new import.meta.constructor();")]
    [InlineData("new (import.meta.constructor)();")]
    public void ParsesModuleOnlyImportExpressions(string source)
    {
        Assert.Empty(new JsEngine().ParseModule(source).RequestedModules);
        Assert.NotEmpty(new Parser(new Lexer(source).Scan(), ParseGoal.Module).Parse());
        Assert.Throws<JsSyntaxException>(() => new JsEngine().ParseScript(source));
    }

    [Fact]
    public void KeepsDynamicImportsSeparateFromStaticDependenciesInSourceOrder()
    {
        var module = new JsEngine().ParseModule("""
            import('./lazy-before.js');
            import './side-effect.js';
            import first, {value as renamed, default as second} from './values.js';
            import.meta.url;
            import * as namespace from './namespace.js';
            import './side-effect.js';
            import('./lazy-after.js');
            export {value} from './reexport.js';
            export * from './values.js';
            """);

        Assert.Equal(["./side-effect.js", "./values.js", "./namespace.js", "./reexport.js"], module.RequestedModules);
    }

    [Theory]
    [InlineData("import './dep.js';")]
    [InlineData("import value from './dep.js';")]
    [InlineData("import {} from './dep.js';")]
    [InlineData("import {value,} from './dep.js';")]
    [InlineData("import {default as value, 'display-name' as displayName} from './dep.js';")]
    [InlineData("import * as namespace from './dep.js';")]
    [InlineData("import value, * as namespace from './dep.js';")]
    [InlineData("import value, {other as renamed} from './dep.js';")]
    [InlineData("import\n{value}\nfrom\n'./dep.js';")]
    public void PreservesStaticImportDeclarations(string source)
    {
        Assert.Equal(["./dep.js"], new JsEngine().ParseModule(source).RequestedModules);
        Assert.Empty(new Parser(new Lexer(source).Scan(), ParseGoal.Module).Parse());
        Assert.Throws<JsSyntaxException>(() => new JsEngine().ParseScript(source));
    }

    [Theory]
    [InlineData("import;")]
    [InlineData("import value;")]
    [InlineData("import {value} './dep.js';")]
    [InlineData("import value from 1;")]
    [InlineData("import * namespace from './dep.js';")]
    [InlineData("import {'value'} from './dep.js';")]
    [InlineData("import {default} from './dep.js';")]
    [InlineData("import {value as await} from './dep.js';")]
    [InlineData("import eval from './dep.js';")]
    [InlineData("import arguments from './dep.js';")]
    [InlineData("import {value, value} from './dep.js';")]
    [InlineData("import value from './dep.js'; let value;")]
    [InlineData("import value from './dep.js'; var value;")]
    [InlineData("if (true) { import './dep.js'; }")]
    [InlineData("function load() { import value from './dep.js'; }")]
    [InlineData("import.meta = 1;")]
    [InlineData("import.meta++;")]
    [InlineData("import.other;")]
    [InlineData("import['meta'];")]
    [InlineData("import?.('./dep.js');")]
    [InlineData("import('./dep.js') = 1;")]
    [InlineData("new import('./dep.js');")]
    [InlineData("import();")]
    [InlineData("import(...['./dep.js']);")]
    [InlineData("import('./dep.js', {}, 3);")]
    public void RejectsMalformedImportDeclarationsAndExpressions(string source)
    {
        Assert.Throws<JsSyntaxException>(() => new JsEngine().ParseModule(source));
        Assert.Throws<JsSyntaxException>(() => new Parser(new Lexer(source).Scan(), ParseGoal.Module).Parse());
    }

    [Fact]
    public void PreservesStaticImportLiveBindingsAndModuleMetadataDuringEvaluation()
    {
        var engine = new JsEngine();
        var dependencyUrl = new Uri("https://fixture.test/dep.js");
        var mainUrl = new Uri("https://fixture.test/main.js");
        engine.RegisterModule(dependencyUrl, engine.ParseModule("""
            export let value = 1;
            export function increment() { value++; }
            export default 7;
            """));
        engine.RegisterModule(mainUrl, engine.ParseModule("""
            import.meta;
            import first, {value, increment} from './dep.js';
            import * as namespace from './dep.js';
            function metadata() { return import.meta; }
            false && import('./unrequested.js');
            increment();
            globalThis.moduleResult = `${first}:${value}:${namespace.value}:${import.meta.url}`;
            globalThis.sameMetadata = metadata() === import.meta;
            globalThis.moduleThis = this === undefined;
            export {value};
            """));

        engine.SetGlobal("evaluation", engine.EvaluateModule(mainUrl));
        engine.Evaluate("evaluation.then(namespace => { globalThis.exportedValue = namespace.value; });");
        engine.DrainJobs();

        Assert.Equal("7:2:2:https://fixture.test/main.js", engine.GetGlobal("moduleResult").ToJsString());
        Assert.True(engine.GetGlobal("sameMetadata").ToBoolean());
        Assert.True(engine.GetGlobal("moduleThis").ToBoolean());
        Assert.Equal(2, engine.GetGlobal("exportedValue").ToNumber());
    }
}
