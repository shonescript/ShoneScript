using System.Text;
using System.Security.Authentication;
using AngleSharp.Dom;
using AngleSharp.Html.Dom;
using static ShoneHtml.Tests.BrowserHttpFixture;

namespace ShoneHtml.Tests;

public sealed class HtmlBrowserTests
{
    // Loopback fixtures are app-owned and use the explicitly trusted transport with scripts off.
    private static readonly HtmlBrowserOptions StaticFixture = new()
    {
        ScriptMode = HtmlBrowserScriptMode.TrustedInProcess, ScriptOptions = new() { EnableScripts = false }
    };

    [Fact]
    public async Task ScriptErrorStatusIncludesInnerTlsFailureDetails()
    {
        using var browser = new HtmlBrowser(StaticFixture);
        await browser.LoadHtmlAsync("<title>tls diagnostic</title>");
        var page = Assert.IsType<HtmlPage>(browser.Page);
        var error = new HttpRequestException("The SSL connection could not be established, see inner exception.",
            new AuthenticationException("TLS peer reset the connection."));

        await browser.RunAsync(() =>
        {
            browser.ReportScriptError(page, new HtmlScriptError("script[17]", error));
            return Task.CompletedTask;
        });

        Assert.Contains("script[17]", browser.Status);
        Assert.Contains("TLS peer reset the connection", browser.Status);
    }

    [Fact]
    public async Task OptionalRemoteScriptBudgetFailureDoesNotReplaceNavigationStatus()
    {
        using var browser = new HtmlBrowser(StaticFixture);
        await browser.LoadHtmlAsync("<title>bing-compatible</title>");
        var page = Assert.IsType<HtmlPage>(browser.Page);
        var before = browser.Status;
        await browser.RunAsync(() =>
        {
            browser.ReportScriptError(page, new HtmlScriptError(
                "script[26] (https://cn.bing.com/rp/p5FEdYrxIEuxYfzXnnTB9pKvt6U.br.js)",
                new TimeoutException("Script execution time budget exceeded.")) { IsBudgetExceeded = true });
            return Task.CompletedTask;
        });
        Assert.Equal(before, browser.Status);
    }

    [Theory]
    [InlineData(HtmlBrowserScriptMode.Auto, false)]
    [InlineData(HtmlBrowserScriptMode.Disabled, false)]
    [InlineData(HtmlBrowserScriptMode.Disabled, true)]
    [InlineData(HtmlBrowserScriptMode.Isolated, false)]
    [InlineData(HtmlBrowserScriptMode.Isolated, true)]
    public async Task PublicModesRefuseLoopbackBeforeSendingRequests(HtmlBrowserScriptMode mode, bool legacyTrustedOptIn)
    {
        var requests = 0;
        await using var server = new BrowserHttpFixture(_ =>
        {
            Interlocked.Increment(ref requests);
            return Response.Text("<script>document.title='unexpected';</script>");
        });
        using var browser = new HtmlBrowser(new HtmlBrowserOptions { ScriptMode = mode, EnableTrustedScripts = legacyTrustedOptIn });
        await browser.NavigateAsync(server.Root);
        Assert.Null(browser.Page);
        Assert.False(browser.IsLoading);
        Assert.Equal(0, requests);
    }

    [Fact]
    public async Task LoadsWebpFromNavigationMarkupAndDataUrls()
    {
        var bytes = Convert.FromBase64String(HtmlRasterTests.Webp);
        var requests = 0;
        await using var server = new BrowserHttpFixture(request => request.Target switch
        {
            "/" => Response.Text($"<img src='pixel.webp'><img src='data:image/webp;base64,{HtmlRasterTests.Webp}'>"),
            "/pixel.webp" => Webp(),
            _ => new("image/webp", bytes[..^1])
        });
        using var browser = new HtmlBrowser(StaticFixture);
        await browser.NavigateAsync(server.Root);
        Assert.Equal(2, browser.Page!.Document.QuerySelectorAll("img").Length);
        foreach (var image in browser.Page.Document.QuerySelectorAll("img"))
            Assert.Equal(bytes, browser.Page.GetImage(image));
        Assert.Equal(1, requests);

        await browser.NavigateAsync(server.Address("pixel.webp"));
        Assert.Equal(bytes, browser.Page!.GetImage(Assert.Single(browser.Page.Document.QuerySelectorAll("img"))));
        Assert.Equal(2, requests);

        await browser.NavigateAsync(server.Address("broken.webp"));
        Assert.Contains("Unsupported or invalid image", browser.Status);
        Assert.Null(browser.Page!.Document.QuerySelector("img"));

        Response Webp()
        {
            Interlocked.Increment(ref requests);
            return new("image/webp", bytes);
        }
    }

    private static readonly byte[] Pixel = Convert.FromBase64String(
        "iVBORw0KGgoAAAANSUhEUgAAAAEAAAABCAQAAAC1HAwCAAAAC0lEQVR42mP8/x8AAwMCAO+aX1sAAAAASUVORK5CYII=");

    [Theory]
    [InlineData(2, 1024, 2, 2)]
    [InlineData(1, 1024, 2, 1)]
    [InlineData(2, 80, 2, 1)]
    [InlineData(2, 1024, 1, 1)]
    public async Task TrustedMislabeledRastersUseTheirBytesAndRespectPageBudgets(int requests, int bytes, int pixels, int expected)
    {
        var webp = Convert.FromBase64String(HtmlRasterTests.Webp);
        await using var server = new BrowserHttpFixture(request => request.Target switch
        {
            "/" => Response.Text("<img src='/pixel.jpg'><img src='/asset'>"),
            "/pixel.jpg" => new("text/html;charset=UTF-8", Pixel),
            _ => new("application/octet-stream", webp)
        });
        using var browser = new HtmlBrowser(new()
        {
            ScriptMode = StaticFixture.ScriptMode, ScriptOptions = StaticFixture.ScriptOptions,
            MaximumPageResources = requests, MaximumPageResourceBytes = bytes, MaximumPageImagePixels = pixels
        });
        await browser.NavigateAsync(server.Root);
        var page = Assert.IsType<HtmlPage>(browser.Page);
        var images = page.Document.QuerySelectorAll("img");
        Assert.Equal(Pixel, page.GetImage(images[0]));
        Assert.Equal(expected, images.Count(image => page.GetImageSnapshot(image) is not null));
        if (expected == 2)
        {
            Assert.Equal(webp, page.GetImage(images[1]));
            Assert.Empty(page.ResourceFailures);
            Assert.Empty(page.ResourceStatus);
        }
        else
            Assert.Equal(HtmlResourceFailureCategory.Budget, Assert.Single(page.ResourceFailures).Category);
    }

    [Fact]
    public async Task TrustedDynamicAndLazyImagesDecodePngServedAsHtml()
    {
        await using var server = new BrowserHttpFixture(request => request.Target == "/"
            ? Response.Text("""
                <img loading=lazy src='/lazy.jpg'>
                <script>
                  const image = new Image();
                  document.body.appendChild(image);
                  image.src = '/dynamic.jpg';
                </script>
                """)
            : new Response("text/html;charset=UTF-8", Pixel));
        using var browser = new HtmlBrowser(new()
        {
            ScriptMode = HtmlBrowserScriptMode.TrustedInProcess,
            GetLayoutMetrics = () => new(100, 100), GetBoundingClientRect = _ => new(0, 0, 10, 10)
        });
        await browser.NavigateAsync(server.Root);
        var page = Assert.IsType<HtmlPage>(browser.Page);
        var finished = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        await browser.RunAsync(() =>
        {
            var images = page.Document.QuerySelectorAll("img");
            Assert.Equal(2, images.Length);
            void Check()
            {
                if (page.ResourceFailures.Count != 0 || images.All(page.HasDecodedImage)) finished.TrySetResult();
            }
            page.Changed += Check;
            Check();
            return Task.CompletedTask;
        });
        await finished.Task.WaitAsync(TimeSpan.FromSeconds(10));
        Assert.Empty(page.ResourceFailures);
        Assert.All(page.Document.QuerySelectorAll("img"), image => Assert.Equal(Pixel, page.GetImage(image)));
    }

    [Fact]
    public async Task MislabeledRastersRequireSuccessfulHttpAndFullDecodeAndCannotSubstituteForCss()
    {
        await using var server = new BrowserHttpFixture(request => request.Target switch
        {
            "/" => Response.Text("""
                <img src='/html.png'><img src='/text.png'><img src='/svg.png'>
                <img src='/truncated.png'><img src='/error.png'><link rel='stylesheet' href='/style.css'>
                """),
            "/html.png" => Response.Text("<html><body>Not found</body></html>"),
            "/text.png" => Response.Text("not an image", "text/plain"),
            "/svg.png" => Response.Text("<svg xmlns='http://www.w3.org/2000/svg' width='1' height='1'><rect width='1' height='1'/></svg>"),
            "/truncated.png" => new("text/html", Pixel[..24]),
            "/error.png" => new("text/html", Pixel, "404 Not Found"),
            _ => new("text/html", Pixel)
        });
        using var browser = new HtmlBrowser(StaticFixture);
        await browser.NavigateAsync(server.Root);
        var page = Assert.IsType<HtmlPage>(browser.Page);
        Assert.All(page.Document.QuerySelectorAll("img"), image => Assert.Null(page.GetImage(image)));
        Assert.Null(page.GetExternalStyle(page.Document.QuerySelector("link")!));
        Assert.Equal(new[] { HtmlResourceFailureCategory.ContentType, HtmlResourceFailureCategory.ContentType,
            HtmlResourceFailureCategory.ContentType, HtmlResourceFailureCategory.Decode, HtmlResourceFailureCategory.HttpStatus,
            HtmlResourceFailureCategory.ContentType }, page.ResourceFailures.Select(failure => failure.Category));
    }

    [Fact]
    public async Task PublicAndIsolatedPagesStillRequireImageContentTypeForValidRasters()
    {
        var origin = new Uri("https://example.com/");
        var image = new HtmlResource(new Uri(origin, "pixel.jpg"), System.Net.HttpStatusCode.OK, Pixel,
            "text/html;charset=UTF-8", new Dictionary<string, string>(), false);
        using var browser = new HtmlBrowser(new() { ScriptMode = HtmlBrowserScriptMode.Disabled });
        await browser.LoadHtmlAsync("<title>Public</title>");
        Assert.Null(browser.Page!.DecodePageImage(image, default));

        var renderer = new HtmlRendererDocument(new(), origin, false, (_, _) => Task.FromResult(image), _ => { }, () => { });
        var document = image with { Address = origin, Bytes = "<img src='/pixel.jpg'>"u8.ToArray() };
        using var page = await HtmlPage.LoadRendererDocumentAsync(renderer, new SynchronizationContext(), document, default);
        Assert.Equal(HtmlResourceFailureCategory.ContentType, Assert.Single(page.ResourceFailures).Category);
        Assert.Null(page.GetImage(page.Document.QuerySelector("img")!));
    }

    [Fact]
    public async Task RedirectEncodingBaseStylesAndRasterUseResolvedAddresses()
    {
        using var browser = new HtmlBrowser(StaticFixture);
        await using var server = new BrowserHttpFixture(request => request.Target switch
        {
            "/start" => Response.Redirect("/docs/index"),
            "/docs/index" => new("text/html", Encoding.Latin1.GetBytes("""
                <meta charset=windows-1252><title>Café</title><base href='../assets/'>
                <link rel=stylesheet href='theme.css'><img src='pixel.png'><img src='missing.png' alt='Missing'>
                <a href='../next'>Next</a><script>document.title = 'Remote script ran';</script>
                """)),
            "/assets/theme.css" => Response.Text("body { color: red; }", "text/css"),
            "/assets/pixel.png" => new("image/png", Pixel),
            _ => new("text/plain", [], "404 Not Found")
        });

        await browser.NavigateAsync(server.Address("start#anchor"));
        var page = Assert.IsType<HtmlPage>(browser.Page);
        Assert.Equal("Caf\u00e9", page.Title);
        Assert.Equal(server.Address("docs/index#anchor"), browser.Address);
        Assert.Equal("anchor", browser.ScrollFragment);
        Assert.Equal(server.Address("assets/"), page.BaseAddress);
        Assert.Equal(server.Address("next"), page.ResolveAddress("../next"));
        Assert.Equal("body { color: red; }", page.GetExternalStyle(page.Document.QuerySelector("link")!));
        Assert.Equal(Pixel, page.GetImage(page.Document.QuerySelector("img")!));
        Assert.Contains("unavailable", browser.Status);
    }

    [Fact]
    public async Task InitialAssetFailuresExposeResolvedAddressesAndCategories()
    {
        await using var server = new BrowserHttpFixture(request => request.Target switch
        {
            "/page" => Response.Text("<link rel=stylesheet href='/site.css'><img src='/valid.png'><img src='/missing.png'><img src='/broken.png'>"),
            "/site.css" => Response.Text("body { color: red; }", "text/css"),
            "/valid.png" => new("image/png", Pixel),
            "/missing.png" => new("text/plain", [], "404 Not Found"),
            "/broken.png" => new("image/png", "not an image"u8.ToArray()),
            _ => new("text/plain", [], "404 Not Found")
        });
        using var browser = new HtmlBrowser(StaticFixture);

        await browser.NavigateAsync(server.Address("page"));

        var page = Assert.IsType<HtmlPage>(browser.Page);
        Assert.Equal("body { color: red; }", page.GetExternalStyle(page.Document.QuerySelector("link")!));
        Assert.Equal(Pixel, page.GetImage(page.Document.QuerySelector("img[src='/valid.png']")!));
        Assert.Collection(page.ResourceFailures,
            failure =>
            {
                Assert.Equal(server.Address("missing.png"), failure.Address);
                Assert.Equal("image", failure.Kind);
                Assert.Equal(HtmlResourceFailureCategory.HttpStatus, failure.Category);
                Assert.Contains("404", failure.Message);
            },
            failure =>
            {
                Assert.Equal(server.Address("broken.png"), failure.Address);
                Assert.Equal("image", failure.Kind);
                Assert.Equal(HtmlResourceFailureCategory.Decode, failure.Category);
                Assert.Contains("decoded", failure.Message);
            });
        Assert.Equal(2, page.ResourceFailures.Count);
        Assert.Contains("2 page resource(s) unavailable (HttpStatus: 1, Decode: 1)", browser.Status);
    }

    [Fact]
    public async Task PublicModeRoutesExternalImagesThroughThePublicNetworkPolicy()
    {
        var requests = 0;
        await using var server = new BrowserHttpFixture(_ =>
        {
            Interlocked.Increment(ref requests);
            return new("image/png", Pixel);
        });
        using var browser = new HtmlBrowser(new HtmlBrowserOptions { ScriptMode = HtmlBrowserScriptMode.Disabled,
            ScriptOptions = new() { EnableScripts = false } });

        await browser.LoadHtmlAsync($"<img src='{server.Address("pixel.png")}'>");

        var page = Assert.IsType<HtmlPage>(browser.Page);
        var failure = Assert.Single(page.ResourceFailures);
        Assert.Equal(server.Address("pixel.png"), failure.Address);
        Assert.Equal("image", failure.Kind);
        Assert.Equal(HtmlResourceFailureCategory.Network, failure.Category);
        Assert.DoesNotContain("isolated renderer", failure.Message, StringComparison.OrdinalIgnoreCase);
        Assert.Contains("port", failure.Message, StringComparison.OrdinalIgnoreCase);
        Assert.Equal(0, requests);
    }

    [Fact]
    public async Task PublicModeDecodesEmbeddedPngAndSvgDuringLoadHtml()
    {
        await using var server = new BrowserHttpFixture(_ => Response.Text(""));
        using var browser = new HtmlBrowser(new HtmlBrowserOptions { ScriptMode = HtmlBrowserScriptMode.Disabled,
            ScriptOptions = new() { EnableScripts = false } });
        var svg = "data:image/svg+xml,%3Csvg%20xmlns=%22http://www.w3.org/2000/svg%22%20width=%221%22%20height=%221%22%3E%3Crect%20width=%221%22%20height=%221%22%20fill=%22%23ff0000%22/%3E%3C/svg%3E";

        await browser.LoadHtmlAsync($"<img id=png src='data:image/png;base64,{Convert.ToBase64String(Pixel)}'><img id=svg src='{svg}'>");

        var page = Assert.IsType<HtmlPage>(browser.Page);
        Assert.Equal(Pixel, page.GetImage(page.Document.GetElementById("png")!));
        Assert.NotNull(page.GetImage(page.Document.GetElementById("svg")!));
        Assert.Empty(page.ResourceFailures);
    }

    [Fact]
    public async Task DirectImageNavigationUsesTheResponseWithoutRefetching()
    {
        var requests = 0;
        await using var server = new BrowserHttpFixture(request =>
        {
            Interlocked.Increment(ref requests);
            return request.Target == "/pixel"
                ? new Response("image/png", Pixel)
                : new Response("image/svg+xml", "<svg/>"u8.ToArray());
        });
        using var browser = new HtmlBrowser(StaticFixture);
        await browser.NavigateAsync(server.Address("pixel"));
        var page = Assert.IsType<HtmlPage>(browser.Page);
        var image = Assert.Single(page.Document.QuerySelectorAll("img"));
        Assert.Equal(Pixel, page.GetImage(image));
        Assert.Null(page.Document.QuerySelector("pre"));
        Assert.Equal(1, requests);

        await browser.NavigateAsync(server.Address("unsupported"));
        Assert.Null(browser.Page!.Document.QuerySelector("img, pre"));
        Assert.Contains("Unsupported or invalid image", browser.Status);
    }

    [Fact]
    public async Task LoadsEmbeddedBase64RasterWithoutAllowingDataNavigation()
    {
        var requests = 0;
        var source = "data:image/png;base64," + Convert.ToBase64String(Pixel);
        await using var server = new BrowserHttpFixture(_ =>
        {
            Interlocked.Increment(ref requests);
            return Response.Text($"<img id=valid src='{source}'><img id=invalid src='data:image/png;base64,@@@@'>");
        });
        using var browser = new HtmlBrowser(StaticFixture);
        await browser.NavigateAsync(server.Root);
        var page = Assert.IsType<HtmlPage>(browser.Page);
        Assert.Equal(Pixel, page.GetImage(page.Document.GetElementById("valid")!));
        Assert.Null(page.GetImage(page.Document.GetElementById("invalid")!));
        Assert.Equal(1, requests);
        await browser.NavigateAsync(new Uri(source));
        Assert.Same(page, browser.Page);
    }

    [Fact]
    public async Task LoadsApplicationHtmlThroughTheNavigationAssetPipeline()
    {
        var requests = 0;
        const string svg = "data:image/svg+xml,%3Csvg%20xmlns='http://www.w3.org/2000/svg'%20viewBox='0%200%20120%2060'%3E%3Crect%20width='120'%20height='60'%20fill='%23245a88'/%3E%3Ccircle%20cx='60'%20cy='30'%20r='20'%20fill='%23ffcc44'/%3E%3C/svg%3E";
        await using var server = new BrowserHttpFixture(request =>
        {
            Interlocked.Increment(ref requests);
            return new Response("image/png", Pixel);
        });
        using var browser = new HtmlBrowser(StaticFixture);
        await browser.LoadHtmlAsync($"<img id=\"png\" src=\"{server.Address("pixel.png")}\"><img id=\"svg\" src=\"{svg}\">");

        var page = Assert.IsType<HtmlPage>(browser.Page);
        var pngElement = page.Document.GetElementById("png")!;
        Assert.NotNull(page.GetImage(pngElement));
        Assert.Equal(Pixel, page.GetImage(pngElement));
        var svgElement = page.Document.GetElementById("svg")!;
        Assert.True(page.GetImage(svgElement) is not null, browser.Status);
        var renderedSvg = Assert.IsType<HtmlRendererPixels>(page.GetImageSnapshot(svgElement));
        Assert.Equal(120, renderedSvg.Width);
        Assert.Equal(60, renderedSvg.Height);
        Assert.Equal(new byte[] { 36, 90, 136, 255 }, renderedSvg.Rgba[..4]);
        var center = (30 * renderedSvg.Width + 60) * 4;
        Assert.Equal(new byte[] { 255, 204, 68, 255 }, renderedSvg.Rgba[center..(center + 4)]);
        Assert.Equal(1, requests);
    }

    [Fact]
    public async Task FragmentHistoryAndReloadRestoreScrollAndTruncateForwardEntries()
    {
        var requests = 0;
        await using var server = new BrowserHttpFixture(request =>
        {
            Interlocked.Increment(ref requests);
            return Response.Text($"<title>{request.Target}</title><a href='#here'>Anchor</a><p id=here>Here</p>");
        });
        using var browser = new HtmlBrowser(StaticFixture);
        await browser.NavigateAsync(server.Address("one"));
        var first = browser.Page!;
        browser.UpdateScroll(46.5, 120);
        browser.UpdateScroll(123.5);
        await first.ActivateAsync(first.Document.QuerySelector("a")!);
        Assert.Same(first, browser.Page);
        Assert.Equal(1, requests);
        Assert.Equal("here", browser.ScrollFragment);
        Assert.Equal(0, browser.ScrollOffsetX);
        browser.UpdateScroll(149, 275);
        browser.UpdateScroll(double.NaN, 300);
        await browser.GoBackAsync();
        Assert.Equal(46.5, browser.ScrollOffsetX);
        Assert.Equal(123.5, browser.ScrollOffset);
        Assert.Equal("", browser.Address!.Fragment);
        await browser.GoForwardAsync();
        Assert.Equal(149, browser.ScrollOffsetX);
        Assert.Equal(275, browser.ScrollOffset);
        await browser.RefreshAsync();
        Assert.Equal(2, requests);
        Assert.NotSame(first, browser.Page);
        Assert.Equal(149, browser.ScrollOffsetX);
        Assert.Equal(275, browser.ScrollOffset);
        await browser.GoBackAsync();
        await browser.NavigateAsync(server.Address("other"));
        Assert.False(browser.CanGoForward);
        await browser.GoBackAsync();
        Assert.Equal(server.Address("one"), browser.Address);
        Assert.Equal(46.5, browser.ScrollOffsetX);
        Assert.Equal(123.5, browser.ScrollOffset);
    }

    [Fact]
    public async Task SubmitsSuccessfulControlsInTreeOrderAndEncodesGetAndPost()
    {
        await using var server = new BrowserHttpFixture(request => request.Target == "/form"
            ? Response.Text("""
                <form id=cart action='submit?discard=1'>
                  <input name=q value='a b*~'>
                  <label for=on>On</label><input id=on name=enabled type=checkbox>
                  <input name=bad disabled value=x><fieldset disabled><input name=bad value=y></fieldset>
                  <input id=r1 name=choice type=radio checked value=one><input id=r2 name=choice type=radio value=two>
                  <select name=item multiple><option selected value=1>One<option selected value=2>Two</select>
                  <textarea name=notes>a
                b</textarea>
                  <button id=get name=go value=search>Find</button>
                  <button id=post formmethod=post name=go value=save>Save</button>
                </form><input form=cart name=outside value='&#x4E8C;'>
                """)
            : Response.Text("<title>submitted</title><pre>" + System.Net.WebUtility.HtmlEncode(
                $"{request.Method} {request.Target}\n{request.Headers.GetValueOrDefault("Content-Type")}\n{request.Body}") + "</pre>"));
        using var browser = new HtmlBrowser(StaticFixture);
        await browser.NavigateAsync(server.Address("form"));
        var page = browser.Page!;
        await page.ActivateAsync(page.Document.QuerySelector("label")!);
        await page.ActivateAsync(page.Document.GetElementById("r2")!);
        Assert.False(Assert.IsAssignableFrom<IHtmlInputElement>(page.Document.GetElementById("r1")).IsChecked);
        await page.ActivateAsync(page.Document.GetElementById("get")!);
        Assert.StartsWith("GET /submit?q=a+b*%7E&enabled=on&choice=two&item=1&item=2&notes=a%0D%0Ab&go=search&outside=%E4%BA%8C\n",
            browser.Page!.Document.QuerySelector("pre")!.TextContent);

        await browser.GoBackAsync();
        page = browser.Page!;
        await page.ActivateAsync(page.Document.GetElementById("post")!);
        Assert.Equal("?discard=1", browser.Address!.Query);
        Assert.Equal("POST /submit?discard=1\napplication/x-www-form-urlencoded\n" +
            "q=a+b*%7E&choice=one&item=1&item=2&notes=a%0D%0Ab&go=save&outside=%E4%BA%8C",
            browser.Page!.Document.QuerySelector("pre")!.TextContent);
    }

    [Fact]
    public async Task ModuleApplicationLoadsAndUpdatesListThroughFormInteraction()
    {
        var errors = new System.Collections.Concurrent.ConcurrentQueue<HtmlScriptError>();
        await using var server = new BrowserHttpFixture(request => (request.Method, request.Target) switch
        {
            ("GET", "/") => Response.Text("""
                <title>Inventory</title><ul id=items></ul>
                <form method=post action=/unexpected><input name=item><button>Add</button></form>
                <script type=module src=/app.js></script>
                """),
            ("GET", "/app.js") => Response.Text("""
                import { items, add } from './items.js';
                const list = document.querySelector('#items');
                const input = document.querySelector('input');
                const render = () => {
                  list.textContent = '';
                  items.forEach(name => {
                    const row = document.createElement('li');
                    row.textContent = name;
                    list.appendChild(row);
                  });
                };
                render();
                document.querySelector('form').addEventListener('submit', event => {
                  event.preventDefault();
                  add(input.value);
                  input.value = '';
                  render();
                });
                """, "text/javascript"),
            ("GET", "/items.js") => Response.Text("""
                export let items = await (await fetch('/items')).json();
                export const add = name => { items = items.concat([name]); };
                """, "text/javascript"),
            ("GET", "/items") => Response.Text("[\"Alpha\",\"Beta\"]", "application/json"),
            _ => new("text/plain", [], "404 Not Found")
        });
        using var browser = new HtmlBrowser(new HtmlBrowserOptions
        {
            EnableTrustedScripts = true,
            ScriptOptions = new() { ScriptEngine = JsEngineEnum.ShoneJs, OnScriptError = errors.Enqueue }
        });
        await browser.NavigateAsync(server.Root).WaitAsync(TimeSpan.FromSeconds(8));
        await browser.RunAsync(async () =>
        {
            var page = Assert.IsType<HtmlPage>(browser.Page);
            string[] Rows() => page.Document.QuerySelectorAll("#items li").Select(e => e.TextContent).ToArray();
            Assert.Empty(errors);
            Assert.Equal(["Alpha", "Beta"], Rows());
            var field = Assert.IsAssignableFrom<IHtmlInputElement>(page.Document.QuerySelector("input"));
            field.Value = "Gamma";
            page.FormControlChanged(field);
            await page.ActivateAsync(page.Document.QuerySelector("button")!);
            Assert.Empty(errors);
            Assert.Same(page, browser.Page);
            Assert.Equal(["Alpha", "Beta", "Gamma"], Rows());
            Assert.Equal("", field.Value);
        });
    }

    [Fact]
    public async Task SupersededAndStoppedRequestsCannotPublish()
    {
        var began = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var release = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        await using var server = new BrowserHttpFixture(async (request, token) =>
        {
            if (request.Target == "/slow")
            {
                began.TrySetResult();
                await release.Task.WaitAsync(token);
            }
            return Response.Text($"<title>{request.Target}</title>");
        });
        using var browser = new HtmlBrowser(StaticFixture);
        var slow = browser.NavigateAsync(server.Address("slow"));
        await began.Task.WaitAsync(TimeSpan.FromSeconds(5));
        await browser.NavigateAsync(server.Address("fast"));
        await slow.WaitAsync(TimeSpan.FromSeconds(5));
        release.SetResult();
        Assert.Equal("/fast", browser.Page!.Title);
        Assert.False(browser.IsLoading);
        Assert.False(browser.CanGoBack);
        browser.Stop();
        Assert.True(browser.Page.Lifetime.IsCancellationRequested);
    }

    [Fact]
    public async Task RejectsOversizeAndUnsupportedRedirectAndShowsHttpStatus()
    {
        await using var server = new BrowserHttpFixture(request => request.Target switch
        {
            "/huge" => new("text/html", new byte[1024]),
            "/redirect" => Response.Redirect("file:///test.html"),
            _ => new("text/html", "<title>Not found</title>"u8.ToArray(), "404 Not Found")
        });
        using var browser = new HtmlBrowser(new HtmlBrowserOptions { MaximumResponseBytes = 128, ScriptMode = StaticFixture.ScriptMode, ScriptOptions = StaticFixture.ScriptOptions });
        await browser.NavigateAsync(server.Address("huge"));
        Assert.Null(browser.Page);
        Assert.Contains("limit", browser.Status);
        await browser.NavigateAsync(server.Address("redirect"));
        Assert.Null(browser.Page);
        Assert.Contains("unsupported", browser.Status);
        await browser.NavigateAsync(server.Address("missing"));
        Assert.Equal("Not found", browser.Page!.Title);
        Assert.Contains("404", browser.Status);
    }

    [Fact]
    public async Task RejectsDeepDocumentsWithoutCommittingAndDisposeCancelsPendingNavigation()
    {
        var began = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        await using var server = new BrowserHttpFixture(async (request, token) =>
        {
            if (request.Target == "/deep")
                return Response.Text(string.Concat(Enumerable.Repeat("<div>", 64)));
            began.TrySetResult();
            await Task.Delay(Timeout.InfiniteTimeSpan, token);
            return Response.Text("");
        });
        using var browser = new HtmlBrowser(new HtmlBrowserOptions { MaximumDocumentDepth = 12, ScriptMode = StaticFixture.ScriptMode, ScriptOptions = StaticFixture.ScriptOptions });
        await browser.NavigateAsync(server.Address("deep"));
        Assert.Null(browser.Page);
        Assert.Contains("depth", browser.Status);
        var pending = browser.NavigateAsync(server.Address("pending"));
        await began.Task.WaitAsync(TimeSpan.FromSeconds(5));
        browser.Dispose();
        await pending.WaitAsync(TimeSpan.FromSeconds(5));
        Assert.Null(browser.Page);
    }
}
