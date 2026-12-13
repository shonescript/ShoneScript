// Copyright (c) 2026 Shone
// SPDX-License-Identifier: MIT

using ShoneJs.Runtime;

namespace ShoneJs.Tests;

public sealed class WebsiteDynamicImportRuntimeTests
{
    [Fact]
    public void DynamicImportInScriptThrowsAnIdentifiableUnsupportedError()
    {
        var error = Assert.Throws<JsException>(() => new JsEngine().Evaluate("import('./chunk.js');"));

        Assert.Equal("TypeError", error.ErrorName);
        Assert.Contains("Dynamic import is not supported", error.Message);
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
        Assert.Contains("Dynamic import is not supported", engine.Evaluate("dynamicImportError.message").ToJsString());
    }

    [Fact]
    public void DynamicImportInAModuleRejectsItsEvaluationPromise()
    {
        var engine = new JsEngine();
        var url = new Uri("https://fixture.test/dynamic-import.js");
        engine.RegisterModule(url, engine.ParseModule("import('./chunk.js');"));

        engine.SetGlobal("evaluation", engine.EvaluateModule(url));
        engine.Evaluate("evaluation.catch(error => { globalThis.dynamicImportError = error; });");
        engine.DrainJobs();

        Assert.Equal("TypeError", engine.Evaluate("dynamicImportError.name").ToJsString());
        Assert.Contains("Dynamic import is not supported", engine.Evaluate("dynamicImportError.message").ToJsString());
    }
}
