namespace ShoneHtml.Tests;

public sealed class HtmlJauntSchedulingTests
{
    [Fact]
    public void QueueMicrotaskDoesNotUseThePagePromiseOrSpecies()
    {
        var errors = new List<HtmlScriptError>();
        using var page = HtmlPage.Parse("""
            <script>
            const order = [];
            Promise.resolve().then(() => order.push('promise'));
            // A Promise shim may itself schedule jobs using queueMicrotask.
            Promise.resolve = () => {
                queueMicrotask(() => {});
                throw new Error('the shim must not be called by queueMicrotask');
            };
            Object.defineProperty(Promise, Symbol.species, {get() { throw new Error('unexpected species'); }});
            queueMicrotask(function () {
                'use strict';
                order.push(this === undefined ? 'microtask' : 'wrong receiver');
                queueMicrotask(() => order.push('nested'));
            });
            order.push('sync');
            </script>
            <script>document.title = order.join('|');</script>
            """, new() { ScriptEngine = JsEngineEnum.Jaunt, OnScriptError = errors.Add });

        Assert.Empty(errors);
        Assert.Equal("sync|promise|microtask|nested", page.Title);
    }

    [Fact]
    public void AThrowingMicrotaskIsReportedWithoutStoppingOtherJobs()
    {
        var errors = new List<HtmlScriptError>();
        using var page = HtmlPage.Parse("""
            <script>
            queueMicrotask(() => { throw new TypeError('callback failed'); });
            queueMicrotask(() => document.title = 'continued');
            </script>
            """, new() { ScriptEngine = JsEngineEnum.Jaunt, OnScriptError = errors.Add });

        var error = Assert.Single(errors);
        Assert.Equal("queueMicrotask", error.Source);
        Assert.Contains("callback failed", error.Exception.Message);
        Assert.False(error.IsBudgetExceeded);
        Assert.Equal("continued", page.Title);
    }

    [Theory]
    [InlineData("function recurse() { recurse(); } recurse();", Jaunt.JsLimitKind.StackDepth, 0)]
    [InlineData("while (true) {}", Jaunt.JsLimitKind.Instructions, 10_000)]
    public async Task ARealBudgetFaultPreservesTheDomAndIsOnlyReportedOnce(string runaway, Jaunt.JsLimitKind limit, int steps)
    {
        var errors = new List<HtmlScriptError>();
        using var browser = new HtmlBrowser(new()
        {
            ScriptMode = HtmlBrowserScriptMode.TrustedInProcess,
            ScriptOptions = new()
            {
                ScriptEngine = JsEngineEnum.Jaunt,
                MaximumExecutionSteps = steps,
                OnScriptError = errors.Add
            }
        });

        // postMessage creates an outer guarded task. A limit in its first listener must unwind
        // that task, not lead to another attempt to run Jaunt for the second listener.
        await browser.LoadHtmlAsync($$"""
            <title>rendered</title><body><p id="kept">still visible</p>
            <script>
            addEventListener('message', () => { {{runaway}} });
            addEventListener('message', () => document.title = 'unexpected');
            postMessage('start', '*');
            </script>
            """).WaitAsync(TimeSpan.FromSeconds(8));
        await browser.RunAsync(async () =>
        {
            using var deadline = new CancellationTokenSource(TimeSpan.FromSeconds(4));
            while (errors.Count == 0) await Task.Delay(10, deadline.Token);
            browser.Page!.PumpTasks();
        }).WaitAsync(TimeSpan.FromSeconds(5));

        Assert.False(browser.IsLoading);
        Assert.Equal("rendered", browser.Page!.Title);
        Assert.Equal("still visible", browser.Page.Document.QuerySelector("#kept")?.TextContent);
        var error = Assert.Single(errors);
        Assert.True(error.IsBudgetExceeded);
        Assert.Equal(limit, Assert.IsType<Jaunt.JsLimitExceededException>(error.Exception).Kind);
    }
}
