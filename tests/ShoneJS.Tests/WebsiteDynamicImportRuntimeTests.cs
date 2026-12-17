// Copyright (c) 2026 Shone
// SPDX-License-Identifier: MIT

using ShoneJs.Runtime;

namespace ShoneJs.Tests;

public sealed class WebsiteDynamicImportRuntimeTests
{
    [Fact]
    public void MissingReferrerAndInvalidSpecifierRejectPromises()
    {
        var engine = new JsEngine();
        engine.Evaluate("""
            var caught = 0;
            import('./chunk.js').catch(e => { if (e instanceof TypeError) caught++; });
            import(Symbol('bad')).catch(e => { if (e instanceof TypeError) caught++; });
            """);
        Assert.Equal(0, engine.GetGlobal("caught").ToNumber());
        engine.DrainJobs();
        Assert.Equal(2, engine.GetGlobal("caught").ToNumber());
    }

    [Fact]
    public void DynamicImportsUseDefinitionUrlAndShareEvaluation()
    {
        var engine = new JsEngine();
        var url = new Uri("https://fixture.test/scripts/main.js");
        engine.RegisterModule(new Uri(url, "chunk.js"), engine.ParseModule("globalThis.count++; export const value = 42;"));
        engine.EvaluateScript("var count = 0; async function load() { return import(await './chunk.js'); }", url);
        engine.Evaluate("Promise.all([load(), load()]).then(([a,b]) => globalThis.result = a === b && a.value === 42);");
        Assert.Equal(0, engine.GetGlobal("count").ToNumber());
        engine.DrainJobs();
        Assert.Equal(1, engine.GetGlobal("count").ToNumber());
        Assert.True(engine.GetGlobal("result").ToBoolean());
    }

    [Fact]
    public void DynamicImportInAnAsyncFunctionRejectsWithoutEscapingTheJobCheckpoint()
    {
        var engine = new JsEngine();
        engine.Evaluate("""
            (async function () {
                return await import('./chunk.js');
            })().catch(error => {
                globalThis.dynamicImportError = error;
            });
            """);

        engine.DrainJobs();

        Assert.Equal("TypeError", engine.Evaluate("dynamicImportError.name").ToJsString());
        Assert.Contains("chunk.js", engine.Evaluate("dynamicImportError.message").ToJsString());
    }

    [Fact]
    public void DynamicImportInAModuleRejectsItsEvaluationPromise()
    {
        var engine = new JsEngine();
        var url = new Uri("https://fixture.test/dynamic-import.js");
        engine.RegisterModule(url, engine.ParseModule("await import('./chunk.js');"));

        engine.SetGlobal("evaluation", engine.EvaluateModule(url));
        engine.Evaluate("evaluation.catch(error => { globalThis.dynamicImportError = error; });");
        engine.DrainJobs();

        Assert.Equal("TypeError", engine.Evaluate("dynamicImportError.name").ToJsString());
        Assert.Contains("https://fixture.test/chunk.js", engine.Evaluate("dynamicImportError.message").ToJsString());
    }
}
