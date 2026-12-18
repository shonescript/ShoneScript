namespace ShoneHtml.Tests;

public sealed class HtmlLanguageScriptTests
{
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task LanguageStateIsLocalButTitleIsLiveAcrossTags(bool browserMode)
    {
        var errors = new List<HtmlScriptError>();
        var output = new List<string>();
        var options = new HtmlPageOptions
        {
            OnScriptError = errors.Add,
            OnConsoleOutput = (level, message) => output.Add($"{level}:{message}"),
            ScriptTimeout = TimeSpan.FromSeconds(15)
        };
        const string html = """
            <title>start</title><div id="box"></div>
            <js>var nameInJs = 'J'; document.querySelector('#box').textContent = nameInJs;</js>
            <script>document.title += nameInJs; nameInJs += 'S';</script>
            <lua>value = 'L'; window.document.title = window.document.title .. value</lua>
            <py>value = 'P'
            window.document.title += value</py>
            <lisp>(define value "Lisp") (console-info (document-title) (location-href))</lisp>
            <prolog>fact(ok).</prolog>
            <cs>var value = "C"; window.document.title += value;</cs>
            <lua>console.warn(value, window.document.title)</lua>
            <py>console.log(value, window.location.href)</py>
            <lisp>(set-document-title! value)</lisp>
            <prolog>?- document_title(T), console_log(T), fact(X), set_document_title(X).</prolog>
            <cs>console.error(window.location.href); window.document.title += value;</cs>
            <js type="module" async defer>console.log(nameInJs); document.title += document.getElementById('box').textContent;</js>
            """;
        using var browser = browserMode ? new HtmlBrowser(new() { ScriptMode = HtmlBrowserScriptMode.TrustedInProcess, ScriptOptions = options }) : null;
        if (browser is not null) await browser.LoadHtmlAsync(html);
        using var parsed = browserMode ? null : HtmlPage.Parse(html, options);
        Assert.Empty(errors);
        Assert.Equal("okCJ", (parsed ?? browser!.Page!).Title);
        Assert.Equal(["info:startJLP about:blank", "warn:L startJLPC", "log:P about:blank", "log:Lisp", "error:about:blank", "log:JS"], output);
    }

    [Theory]
    [InlineData(JsEngineEnum.ShoneJs)]
    [InlineData(JsEngineEnum.Jaunt)]
    [InlineData(JsEngineEnum.ClearScriptV8)]
    public void ShoneRealmReceivesPageEventsAndHasItsOwnGlobalsForExternalEngines(JsEngineEnum engine)
    {
        var errors = new List<HtmlScriptError>();
        var ready = 0;
        using var page = HtmlPage.Parse("""
            <button id="target"></button>
            <js>var secret = 7; document.title = document.currentScript.localName;
            document.addEventListener('DOMContentLoaded', () => document.title += 'D');
            window.addEventListener('load', () => document.title += 'L');
            document.querySelector('button').addEventListener('click', () => document.title += secret);</js>
            <script>document.title += typeof secret;</script>
            <js>Promise.resolve().then(() => document.title += 'P');</js>
            """, new() { ScriptEngine = engine, OnScriptError = errors.Add, OnDomContentLoaded = () => ready++ });
        page.DispatchEvent(page.Document.GetElementById("target")!, "click");
        Assert.Empty(errors);
        Assert.Equal(1, ready);
        Assert.Equal(engine == JsEngineEnum.Jaunt ? "jsnumberPDL7" : "jsundefinedPDL7", page.Title);
    }

    [Fact]
    public void LanguageErrorsAreLocalAndSourcesNeverLoad()
    {
        var errors = new List<HtmlScriptError>();
        using var page = HtmlPage.Parse("""
            <js src="">document.title='bad'</js><lua src='bad'>document.title='bad'</lua>
            <py>window.location.href = 'bad'</py><lua>window.location.href = 'bad'</lua>
            <cs>window.document.title = System.Environment.UserName;</cs>
            <unknown>document.title = 'bad';</unknown><svg><js>document.title='bad'</js></svg>
            <js>document.title += 'ok'</js>
            """, new() { OnScriptError = errors.Add });
        Assert.Equal(["js[1]", "lua[2]", "py[3]", "lua[4]", "cs[5]"], errors.Select(e => e.Source));
        Assert.Equal("ok", page.Title);
    }

    [Fact]
    public void LanguageBodiesAreRawTextNotNestedMarkup()
    {
        var errors = new List<HtmlScriptError>();
        using var page = HtmlPage.Parse("""
            <!-- <js> --> <script>var example = '<lua>';</script>
            <JS data-test='>'>var n=2; if(1<n && n<3) document.title = '<b>&amp;</b>';</js >
            <py>document.title += '<script>document.title="bad"</script>'</py>
            <p id='after'>visible</p>
            """, new() { OnScriptError = errors.Add });
        Assert.Empty(errors);
        Assert.Equal("<b>&amp;</b><script>document.title=\"bad\"</script>", page.Title);
        Assert.Equal("visible", page.Document.GetElementById("after")!.TextContent);
    }

    [Fact]
    public void ScriptLimitsAreSharedAndCanBeDisabled()
    {
        var errors = new List<HtmlScriptError>();
        var html = string.Concat(Enumerable.Repeat("<lua>document.title='a'</lua><script>document.title='b'</script>", 128)) + "<js>document.title='bad'</js>";
        using var page = HtmlPage.Parse(html, new() { OnScriptError = errors.Add });
        Assert.True(Assert.Single(errors).IsBudgetExceeded);
        Assert.Equal("b", page.Title);
        using var disabled = HtmlPage.Parse(html, new() { EnableScripts = false });
        Assert.Empty(disabled.Title);
    }

    [Fact]
    public async Task BrowserPolicySuppressesAllLanguageTags()
    {
        using var browser = new HtmlBrowser(new() { ScriptMode = HtmlBrowserScriptMode.Disabled });
        await browser.LoadHtmlAsync("<title>safe</title><js>document.title='bad'</js><lua>document.title='bad'</lua>");
        Assert.Equal("safe", browser.Page!.Title);
    }

    [Fact]
    public void PageDeadlineStopsSubsequentScriptsAcrossRealms()
    {
        var errors = new List<HtmlScriptError>();
        using var page = HtmlPage.Parse("""
            <title>start</title><lua>console.log('wait'); document.title='late'</lua>
            <js>document.title='late'</js><script>document.title='late'</script>
            """, new()
            {
                ScriptEngine = JsEngineEnum.Jaunt,
                PageScriptTimeout = TimeSpan.FromMilliseconds(50),
                OnConsoleOutput = (_, _) => Thread.Sleep(150),
                OnScriptError = errors.Add
            });
        Assert.True(Assert.Single(errors).IsBudgetExceeded);
        Assert.Equal("start", page.Title);
    }

    [Fact]
    public void InterpreterStepBudgetsReportAndRecover()
    {
        var errors = new List<HtmlScriptError>();
        using var page = HtmlPage.Parse("""
            <lua>while true do end</lua>
            <py>while True:
                pass</py>
            <prolog>again :- again. ?- again.</prolog>
            <lisp>(define (f) (f)) (f)</lisp>
            <js>document.title='ok'</js>
            """, new() { ScriptEngine = JsEngineEnum.ShoneJs, MaximumExecutionSteps = 64, OnScriptError = errors.Add });
        Assert.Equal(4, errors.Count);
        Assert.All(errors, error => Assert.True(error.IsBudgetExceeded, error.Exception.ToString()));
        Assert.Equal("ok", page.Title);
    }
}
