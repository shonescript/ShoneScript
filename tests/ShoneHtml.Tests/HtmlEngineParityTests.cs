namespace ShoneHtml.Tests;

public sealed class HtmlEngineParityTests
{
    [Fact]
    public void JauntProvidesIntlInPageScripts()
    {
        var errors = new List<HtmlScriptError>();
        using var page = HtmlPage.Parse("""
            <script>document.title = new Intl.NumberFormat('en-US').format(1234.5) + '|' + Intl.NumberFormat('zh-CN').format(1234)</script>
            """, new() { ScriptEngine = JsEngineEnum.Jaunt, OnScriptError = errors.Add });
        Assert.Empty(errors);
        Assert.Equal("1,234.5|1,234", page.Title);
    }

    [Fact]
    public void ShonePageUsesRealStructuredClone()
    {
        var errors = new List<HtmlScriptError>();
        using var page = HtmlPage.Parse("""
            <script>const item = {}; item.self = item; const copy = window.structuredClone(item);
            document.title = String(copy !== item && copy.self === copy);</script>
            """, new() { ScriptEngine = JsEngineEnum.ShoneJs, OnScriptError = errors.Add });
        Assert.Empty(errors);
        Assert.Equal("true", page.Title);
    }

    [Theory]
    [InlineData("new TypeError('bad receiver')", "TypeError: bad receiver")]
    [InlineData("{name:'FetchError',message:'offline'}", "FetchError: offline")]
    [InlineData("{get name(){ document.title='unexpected'; },message:'offline'}", "offline")]
    [InlineData("{code:404}", "code: 404")]
    public void JauntPreservesThrownDetailsAcrossCallbacksWithoutRunningGetters(string thrown, string message)
    {
        var errors = new List<HtmlScriptError>();
        using var page = HtmlPage.Parse($$"""
            <title>ok</title><script>addEventListener('DOMContentLoaded', () => { throw {{thrown}}; })</script>
            """, new() { ScriptEngine = JsEngineEnum.Jaunt, OnScriptError = errors.Add });
        Assert.Contains(message, Assert.Single(errors).Exception.Message);
        Assert.Equal("ok", page.Title);
    }

    [Theory]
    [InlineData("while (true) {}")]
    [InlineData("addEventListener('DOMContentLoaded', () => {while(true){}})")]
    [InlineData("function spin(){Promise.resolve().then(spin)} spin()")]
    public async Task JauntTimeoutEndsFaultedRealmWithoutCascadingErrors(string script)
    {
        await Task.Run(() =>
        {
            var errors = new List<HtmlScriptError>();
            using var page = HtmlPage.Parse($"<script>{script}</script>", new()
            {
                ScriptEngine = JsEngineEnum.Jaunt,
                ScriptTimeout = TimeSpan.FromMilliseconds(250),
                MaximumExecutionSteps = 0,
                OnScriptError = errors.Add
            });
            var error = Assert.Single(errors);
            Assert.True(error.IsBudgetExceeded);
            Assert.IsType<TimeoutException>(error.Exception);
        }).WaitAsync(TimeSpan.FromSeconds(8));
    }
}
