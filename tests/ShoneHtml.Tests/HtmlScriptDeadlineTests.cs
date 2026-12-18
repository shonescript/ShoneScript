namespace ShoneHtml.Tests;

public sealed class HtmlScriptDeadlineTests
{
    [Theory]
    [InlineData(JsEngineEnum.ClearScriptV8, "while (true) {}")]
    [InlineData(JsEngineEnum.ClearScriptV8, "function spin(){queueMicrotask(spin)} spin()")]
    [InlineData(JsEngineEnum.ClearScriptV8, "function spin(){Promise.resolve().then(spin)} spin()")]
    [InlineData(JsEngineEnum.ClearScriptV8, "addEventListener('load', () => {while(true){}})")]
    [InlineData(JsEngineEnum.ShoneJs, "while (true) {}")]
    [InlineData(JsEngineEnum.ShoneJs, "function spin(){queueMicrotask(spin)} spin()")]
    public async Task RunawayScriptIsBoundedAndTheRealmRemainsUsable(JsEngineEnum engine, string script)
    {
        await Task.Run(() =>
        {
            var errors = new List<HtmlScriptError>();
            using var page = HtmlPage.Parse($"<script>{script}</script><script>document.title = 'next'</script>", new()
            {
                ScriptEngine = engine,
                ScriptTimeout = TimeSpan.FromMilliseconds(250),
                OnScriptError = errors.Add
            });
            Assert.Equal("next", page.Title);
            var error = Assert.Single(errors);
            Assert.True(error.IsBudgetExceeded, error.Exception.ToString());
        }).WaitAsync(TimeSpan.FromSeconds(6));
    }

    [Fact]
    public void V8MicrotasksDoNotInvokePagePromiseSpecies()
    {
        var errors = new List<HtmlScriptError>();
        using var page = HtmlPage.Parse("""
            <script>
              const trace = [];
              // A Promise polyfill may itself use queueMicrotask when settling each new promise.
              Promise.prototype.constructor = { [Symbol.species]: class extends Promise {
                constructor(executor) { super(executor); trace.push('species'); queueMicrotask(() => {}); }
              }};
              queueMicrotask(() => trace.push('microtask'));
              trace.push('sync');
            </script>
            <script>document.title = trace.join(',')</script>
            """, new() { ScriptEngine = JsEngineEnum.ClearScriptV8, ScriptTimeout = TimeSpan.FromMilliseconds(500), OnScriptError = errors.Add });
        Assert.Empty(errors);
        Assert.Equal("sync,microtask", page.Title);
    }

    [Fact]
    public async Task PageBudgetStopsFurtherScriptsWithoutBlockingLoadCompletion()
    {
        var errors = new List<HtmlScriptError>();
        using var browser = new HtmlBrowser(new()
        {
            ScriptMode = HtmlBrowserScriptMode.TrustedInProcess,
            ScriptOptions = new()
            {
                ScriptEngine = JsEngineEnum.ClearScriptV8,
                PageScriptTimeout = TimeSpan.FromMilliseconds(200),
                OnScriptError = errors.Add
            }
        });
        await browser.LoadHtmlAsync("<title>original</title><script>while(true){}</script><script>document.title='unexpected'</script>")
            .WaitAsync(TimeSpan.FromSeconds(5));
        Assert.Equal("original", browser.Page!.Title);
        Assert.False(browser.IsLoading);
        Assert.IsType<TimeoutException>(Assert.Single(errors).Exception);
    }

    [Fact]
    public async Task StopInterruptsActiveScriptBeforeTheOwnerThreadCanPump()
    {
        var entered = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var errors = new List<HtmlScriptError>();
        using var browser = new HtmlBrowser(new()
        {
            ScriptMode = HtmlBrowserScriptMode.TrustedInProcess,
            ScriptOptions = new()
            {
                ScriptEngine = JsEngineEnum.ClearScriptV8,
                ScriptTimeout = TimeSpan.FromSeconds(10),
                OnDomContentLoaded = () => entered.TrySetResult(),
                OnScriptError = errors.Add
            }
        });
        var load = browser.LoadHtmlAsync("<script>addEventListener('DOMContentLoaded', () => {while(true){}})</script>");
        await entered.Task.WaitAsync(TimeSpan.FromSeconds(5));
        await Task.Delay(100);
        await Task.Run(browser.Stop).WaitAsync(TimeSpan.FromSeconds(3));
        await load.WaitAsync(TimeSpan.FromSeconds(3));
        Assert.Empty(errors);
        Assert.False(browser.IsLoading);
    }

    [Theory]
    [InlineData(JsEngineEnum.ClearScriptV8)]
    [InlineData(JsEngineEnum.ShoneJs)]
    public void WindowLoadDoesNotCaptureElementLoad(JsEngineEnum engine)
    {
        var errors = new List<HtmlScriptError>();
        using var page = HtmlPage.Parse("""
            <script>
              const record = Function.prototype.call.bind(String.prototype.toLowerCase);
              document.title = '';
              window.addEventListener('load', () => document.title += record('W'), true);
              document.addEventListener('load', () => document.title += record('D'), true);
              document.currentScript.dispatchEvent(new Event('load'));
            </script>
            """, new() { ScriptEngine = engine, OnScriptError = errors.Add });
        Assert.Empty(errors);
        Assert.Equal("dw", page.Title);
    }

    [Fact]
    public void TrustedHtmlUsesLargerBoundedRegexAndSplitCeilings()
    {
        var errors = new List<HtmlScriptError>();
        using var page = HtmlPage.Parse("""
            <script>
              const regexInput = 'a'.repeat(300000);
              const splitInput = 'a,'.repeat(40000);
              document.title = /a$/.test(regexInput) + '|' + splitInput.split(',').length;
            </script>
            """, new() { ScriptEngine = JsEngineEnum.ShoneJs, OnScriptError = errors.Add });
        Assert.Empty(errors);
        Assert.Equal("true|40001", page.Title);
    }

    [Fact]
    public void CapacityGuardsAreBudgetErrorsButUserRangeErrorsAreNot()
    {
        var errors = new List<HtmlScriptError>();
        using var page = HtmlPage.Parse("""
            <script>const chunk = 'a'.repeat(1000000); /a/.test(chunk + chunk + chunk + chunk + chunk)</script>
            <script>('a,'.repeat(300000)).split(',')</script>
            <script>throw new RangeError('String split result limit exceeded')</script>
            """, new() { ScriptEngine = JsEngineEnum.ShoneJs, OnScriptError = errors.Add });
        Assert.Equal(3, errors.Count);
        Assert.All(errors.Take(2), error => Assert.True(error.IsBudgetExceeded));
        Assert.False(errors[2].IsBudgetExceeded);
    }

    [Fact]
    public void InterpreterStepLimitIsReportedAsBudget()
    {
        var errors = new List<HtmlScriptError>();
        using var page = HtmlPage.Parse("<script>while(true){}</script>", new() { ScriptEngine = JsEngineEnum.ShoneJs, MaximumExecutionSteps = 30, OnScriptError = errors.Add });
        Assert.True(Assert.Single(errors).IsBudgetExceeded);
    }
}
