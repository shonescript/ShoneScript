namespace ShoneHtml.Tests;

public sealed class HtmlMediaQueryTests
{
    [Theory]
    [InlineData(JsEngineEnum.Jaunt)]
    [InlineData(JsEngineEnum.ShoneJs)]
    [InlineData(JsEngineEnum.ClearScriptV8)]
    public Task MediaListsUseViewportAndNotifyOnlyOnTransitions(JsEngineEnum engine) => Task.Run(() =>
    {
        List<HtmlScriptError> errors = [];
        var width = 1280;
        using var page = HtmlPage.Parse("""
            <body><script>
            const single = matchMedia('(max-width: 593px)');
            document.title = [screen.width, screen.availHeight, single.matches,
                matchMedia('only screen and (min-width: 800px) and (orientation: landscape)').matches,
                matchMedia('print, (height: 900px)').matches, matchMedia('not screen and (width: 1280px)').matches,
                matchMedia('(display-mode: browser) and (color-gamut: srgb)').matches,
                matchMedia('(unknown-width: 1280px)').matches].join('|');
            function legacy(e) {
                document.title += ':' + [e.media, e.matches, single.matches, e.target === single].join(',');
                single.removeListener(legacy);
            }
            single.addListener(legacy);
            single.onchange = e => document.title += '/' + e.matches;
            matchMedia('(prefers-reduced-motion: reduce)').addEventListener('change', e => document.title += '/motion=' + e.matches);
            </script>
            """, new HtmlPageOptions { ScriptEngine = engine, GetLayoutMetrics = () => new(width, 900), OnScriptError = errors.Add });
        Assert.Empty(errors);
        const string initial = "1280|900|false|true|true|false|true|false";
        Assert.Equal(initial, page.Title);
        width = 593;
        page.PumpTasks();
        width = 440;
        page.PumpTasks();
        const string narrow = initial + ":(max-width: 593px),true,true,true/true";
        Assert.Empty(errors);
        Assert.Equal(narrow, page.Title);
        width = 594;
        page.PumpTasks();
        page.PrefersReducedMotion = true;
        page.PumpTasks();
        Assert.Empty(errors);
        Assert.Equal(narrow + "/false/motion=true", page.Title);
    });

    [Fact]
    public async Task BodyLoadWaitsForLastExternalScriptToOverridePerformance()
    {
        var errors = new System.Collections.Concurrent.ConcurrentQueue<HtmlScriptError>();
        await using var server = new BrowserHttpFixture(request => request.Target switch
        {
            "/app.js" => BrowserHttpFixture.Response.Text(
                "function Initialize(){ document.title = document.readyState + ':' + new Performance().value; }", "text/javascript"),
            "/performance.js" => BrowserHttpFixture.Response.Text("function Performance(){ this.value = 'site'; }", "text/javascript"),
            _ => BrowserHttpFixture.Response.Text("""
                <body onload="Initialize()"><script src="/app.js"></script><script src="/performance.js"></script></body>
                """)
        });
        using var browser = new HtmlBrowser(new HtmlBrowserOptions
        {
            ScriptMode = HtmlBrowserScriptMode.TrustedInProcess,
            ScriptOptions = new() { OnScriptError = errors.Enqueue }
        });
        await browser.NavigateAsync(server.Root).WaitAsync(TimeSpan.FromSeconds(10));
        Assert.Empty(errors);
        Assert.Equal("complete:site", browser.Page!.Title);
    }

    [Fact]
    public Task VolumeChangesCoalescePerElementAndAllowReentrantUpdates() => Task.Run(() =>
    {
        List<HtmlScriptError> errors = [];
        using var page = HtmlPage.Parse("""
            <body><script>
            const water = new Audio(), other = new Audio();
            water.addEventListener('volumechange', () => {
                document.title += 'v' + water.volume;
                if (!water.muted) water.muted = true;
            });
            other.onvolumechange = () => document.title += 'o';
            for (let i = 1; i <= 2000; i++) water.volume = Math.min(.75, Math.max(.05, i / 2000));
            other.volume = .25;
            </script>
            """, new HtmlPageOptions { OnScriptError = errors.Add });
        page.PumpTasks();
        Assert.Empty(errors);
        Assert.Equal("v0.75ov0.75", page.Title);
    });

    [Theory]
    [InlineData("-moz-image-set(url(hi.png) 2x, url(lo.png) 1x)", 1, "url(lo.png)", 1)]
    [InlineData("-webkit-image-set(url(hi.png) 2x, url(lo.png) 1x)", 1.5, "url(hi.png)", 2)]
    [InlineData("image-set('hi).png' type('image/png') 192dpi, url(no) 3x type('image/unsupported'), url(lo) 1dppx)", 3, "url('hi).png')", 2)]
    [InlineData("image-set(url(no) 0x, url(lo) 1dppx, url(no) 2x 1x)", 2, "url(lo)", 1)]
    public void ImageSetChoosesSupportedResolution(string image, double scale, string url, float density) =>
        Assert.Equal((url, density), HtmlStyles.SelectImageSet(image, scale));
}
