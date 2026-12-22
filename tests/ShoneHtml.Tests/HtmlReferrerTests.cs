using System.Collections.Concurrent;
using static ShoneHtml.Tests.BrowserHttpFixture;

namespace ShoneHtml.Tests;

public sealed class HtmlReferrerTests
{
    [Theory]
    [InlineData("https://example.org:8443/a?q=1#fragment", "https://example.org:8443/x", "https://example.org:8443/a?q=1")]
    [InlineData("https://example.org:8443/a?q=1", "https://example.org/x", "https://example.org:8443/")]
    [InlineData("https://example.org/a", "http://example.org/x", null)]
    [InlineData("https://例子.test/中文", "https://other.test/", "https://xn--fsqu00a.test/")]
    [InlineData("https://user:pass@example.org/", "https://example.org/x", null)]
    [InlineData("about:blank", "https://example.org/x", null)]
    public void DefaultPolicyOnlySendsFullUrlToSameOrigin(string source, string destination, string? expected)
    {
        Assert.Equal(expected, new HtmlReferrer(new(source)).ForTarget(new(destination))?.AbsoluteUri);
    }

    [Fact]
    public void LongReferrerFallsBackToOrigin()
    {
        var referrer = new HtmlReferrer(new Uri("https://example.org/page?" + new string('a', 4096)));
        Assert.Equal("https://example.org/", referrer.ForTarget(new("https://example.org/script.js"))?.AbsoluteUri);
    }

    [Fact]
    public async Task ScriptsImagesAndStylesUseDocumentRatherThanBaseAndHonorElementOverrides()
    {
        var seen = new ConcurrentDictionary<string, Request>();
        await using var assets = new BrowserHttpFixture(r =>
        {
            seen[r.Target] = r;
            return Response.Text("", "text/javascript");
        });
        await using var server = new BrowserHttpFixture(r =>
        {
            seen[r.Target] = r;
            return r.Target switch
            {
                "/style.css" => Response.Text("", "text/css"),
                "/image.webp" => new Response("image/webp", Convert.FromBase64String(HtmlRasterTests.Webp)),
                "/same.js" => Response.Text("", "text/javascript"),
                _ => Response.Text($"""
                    <base href="/not-the-document/">
                    <link rel="stylesheet" href="/style.css">
                    <script src="/same.js"></script>
                    <img src="/image.webp">
                    <script src="{assets.Address("/cross.js")}"></script>
                    <script referrerpolicy="no-referrer" src="{assets.Address("/private.js")}"></script>
                    <script>
                      const s = document.createElement('script');
                      s.referrerPolicy = 'same-origin'; s.src = '{assets.Address("/dynamic.js")}';
                      document.head.appendChild(s);
                    </script>
                    """)
            };
        });
        using var browser = new HtmlBrowser(new() { ScriptMode = HtmlBrowserScriptMode.TrustedInProcess });
        await browser.NavigateAsync(server.Address("/page?q=3#test")).WaitAsync(TimeSpan.FromSeconds(8));
        Assert.False(seen["/page?q=3"].Headers.ContainsKey("Referer"));
        foreach (var target in new[] { "/same.js", "/style.css", "/image.webp" })
            Assert.Equal(server.Address("/page?q=3").AbsoluteUri, seen[target].Headers["Referer"]);
        Assert.Equal(server.Root.AbsoluteUri, seen["/cross.js"].Headers["Referer"]);
        Assert.False(seen["/private.js"].Headers.ContainsKey("Referer"));
        Assert.False(seen["/dynamic.js"].Headers.ContainsKey("Referer"));
    }

    [Fact]
    public async Task UnicodePathAndQueryStayEscapedOnTheWire()
    {
        var seen = new ConcurrentQueue<Request>();
        await using var server = new BrowserHttpFixture(r => { seen.Enqueue(r); return Response.Text("ok"); });
        var source = server.Address("/中文?q=上海");
        using var resources = new HtmlResources(new());
        await resources.LoadAsync(server.Root, default, referrer: new(source));
        Assert.Equal(source.AbsoluteUri, Assert.Single(seen).Headers["Referer"]);
    }

    [Fact]
    public async Task RedirectsReduceReferrerAndRespectPolicyOnRedirectResponse()
    {
        var seen = new ConcurrentDictionary<string, Request>();
        await using var other = new BrowserHttpFixture(r =>
        {
            seen[r.Target] = r;
            if (r.Target == "/end") return Response.Text("ok");
            return Response.Redirect("/end") with { Headers = "Location: /end\r\nReferrer-Policy: origin, no-referrer, unknown\r\n" };
        });
        await using var server = new BrowserHttpFixture(r =>
        {
            seen[r.Target] = r;
            return Response.Redirect(other.Address("/cross").AbsoluteUri);
        });
        using var resources = new HtmlResources(new());
        await resources.LoadAsync(server.Root, default, referrer: new(server.Address("/page?a=1#fragment")));
        Assert.Equal(server.Address("/page?a=1").AbsoluteUri, seen["/"].Headers["Referer"]);
        Assert.Equal(server.Root.AbsoluteUri, seen["/cross"].Headers["Referer"]);
        Assert.False(seen["/end"].Headers.ContainsKey("Referer"));
    }

    [Theory]
    [InlineData("", "origin, no-referrer", false)]
    [InlineData("<meta name='referrer' content='origin'>", "same-origin", true)]
    public async Task DocumentPolicyAppliesToFetchAndCannotBeSpoofedWithHeaders(string meta, string header, bool sendsOrigin)
    {
        var seen = new ConcurrentDictionary<string, Request>();
        var done = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        await using var server = new BrowserHttpFixture(r =>
        {
            if (r.Target == "/page") return Response.Text(meta + """
                <script>
                  fetch('/default', {headers:{Referer:'https://other.test/spoof'}});
                  fetch('/none', {referrer:''});
                  fetch(new Request('/policy', {referrerPolicy:'no-referrer'}).clone());
                </script>
                """) with { Headers = $"Referrer-Policy: {header}\r\n" };
            seen[r.Target] = r;
            if (seen.Count == 3) done.TrySetResult();
            return Response.Text("ok");
        });
        using var browser = new HtmlBrowser(new() { ScriptMode = HtmlBrowserScriptMode.TrustedInProcess });
        await browser.NavigateAsync(server.Address("/page")).WaitAsync(TimeSpan.FromSeconds(8));
        await done.Task.WaitAsync(TimeSpan.FromSeconds(5));
        Assert.Equal(sendsOrigin ? server.Root.AbsoluteUri : null, seen["/default"].Headers.GetValueOrDefault("Referer"));
        Assert.False(seen["/none"].Headers.ContainsKey("Referer"));
        Assert.False(seen["/policy"].Headers.ContainsKey("Referer"));
    }
}
