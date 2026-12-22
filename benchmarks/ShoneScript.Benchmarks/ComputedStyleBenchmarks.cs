// Copyright (c) 2026 Shone
// SPDX-License-Identifier: MIT

using AngleSharp.Dom;
using BenchmarkDotNet.Attributes;
using ShoneHtml;

namespace ShoneScript.Benchmarks;

[MemoryDiagnoser]
public class ComputedStyleBenchmarks
{
    private HtmlPage _page = null!;
    private IElement _button = null!;
    private HtmlScriptError? _error;

    [Params(0, 512)]
    public int CustomProperties { get; set; }

    [GlobalSetup]
    public void Setup()
    {
        // Isolate the JS projection from selector matching, layout and CSS parsing.
        var style = new Dictionary<string, string> { ["position"] = "absolute", ["margin-top"] = "4px" };
        for (int i = 0; i < CustomProperties; i++) style.Add($"--theme-token-{i}", "1px");
        _page = HtmlPage.Parse("""
            <button></button><script>
                const button = document.querySelector('button');
                button.onclick = () => {
                    for (let i = 0; i < 4; i++) {
                        if (getComputedStyle(button).position !== 'absolute') throw new Error('Wrong position');
                    }
                };
                document.title = 'ready';
            </script>
            """, new() { ScriptEngine = JsEngineEnum.Jaunt, GetComputedStyle = _ => style, OnScriptError = error => _error = error });
        _button = _page.Document.QuerySelector("button")!;
        ReadPosition();
        if (_page.Title != "ready") throw new InvalidOperationException("Computed style setup failed.");
    }

    [Benchmark(OperationsPerInvoke = 4)]
    public void ReadPosition()
    {
        _page.ClickElement(_button);
        if (_error is not null) throw _error.Exception;
    }

    [GlobalCleanup]
    public void Cleanup() => _page.Dispose();
}
