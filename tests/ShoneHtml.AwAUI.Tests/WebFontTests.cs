using System.Net;
using System.Net.Sockets;
using System.Text;
using AwAUI;
using AwAUI.Text.Testing;
using AwAUI.UI;
using View = ShoneHtml.AwAUI.Tests.InlineSvgTests.View;

namespace ShoneHtml.AwAUI.Tests;

public sealed class WebFontTests
{
    // Synthetic two-glyph TrueType fixture: .notdef and a single U+E641 rectangle,
    // 500x750 in 1000 units/em, advance 750. Its internal name is NOT the CSS alias.
    private const string Rectangle = "AAEAAAAIAIAAAwAAY21hcAAM5nQAAACMAAAALGdseWYm7zIOAAAAuAAAABhoZWFkYQpD0wAAANAA" +
        "AAA2aGhlYQUWAikAAAEIAAAAJGhtdHgE4gAAAAABLAAAAAhsb2NhAAwAAAAAATQAAAAGbWF4cAAE" +
        "AAUAAAE8AAAAIG5hbWUBnwYfAAABXAAAACQAAAABAAMAAQAAAAwABAAgAAAABAAEAAEAAOZB//8A" +
        "AOZB//8ZwAABAAAAAAABAAAAAAH0Au4AAwAAMREhEQH0Au79EgABAAAAAQAAPgJ9qV8PPPUAAwPo" +
        "AAAAAAAAAAAAAAAAAAAAAAAAAAAB9ALuAAAACAACAAAAAAAAAAEAAAMg/zgAAALuAAAAAAH0AAEA" +
        "AAAAAAAAAAAAAAAAAAACAfQAAALuAAAAAAAAAAwAAAABAAAAAgAEAAEAAAAAAAEAAAAAAAAAAAAA" +
        "AAAAAAAAAAAAAQASAAMAAQQJAAEAEgAAAFMAaABvAG4AZQBSAGUAYwB0";
    private const string Icon = "i{font:normal 32px layui-icon;color:red}i::before{content:'\\e641'}";

    [Fact]
    public void AliasPaintsPseudoAndCanvasWithTheSameMetricsWithoutChangingHostFonts()
    {
        var host = new TestTextEngine();
        var before = host.Collection.Count;
        using var view = new View($$"""
            <style>
              @font-face { font-family: 'layui-icon'; src: url(data:font/ttf;base64,{{Rectangle}}) format('truetype'); unicode-range:U+E6?? }
              {{Icon}}
            </style><i></i><canvas width='40' height='40'></canvas>
            <script>
              const f = document.fonts, font = '32px layui-icon';
              const c = document.querySelector('canvas').getContext('2d');
              c.font = font;
              const before = f.check(font, '\ue641');
              c.fillText('\ue641', 0, 30);
              document.title = [before, f.check(font, '\ue641'), f.status, f.size, Math.round(c.measureText('\ue641').width), c.getImageData(5,15,1,1).data[3]].join(':');
            </script>
            """, host);
        Assert.Equal("false:true:loaded:1:24:255", view.Page.Title);
        var item = Assert.Single(view.Surface.LastLayout!.Items, i => i.Text == "\ue641");
        Assert.Equal(24, item.Bounds.Width, 3);
        Assert.Equal("FF0000FF", view.Pixel((int)item.Bounds.X + 5, (int)item.Bounds.Y + 10));
        Assert.Equal("FFFFFFFF", view.Pixel((int)item.Bounds.X + 18, (int)item.Bounds.Y + 10));
        Assert.Equal(before, host.Collection.Count);
        Assert.Empty(view.Page.ResourceFailures);
    }

    [Fact]
    public void FacesRespectMediaWeightStyleAndUnicodeRanges()
    {
        using var page = HtmlPage.Parse("""
            <style>
              @media (min-width: 9000px) { @font-face {font-family: Icons; src:url(huge.ttf)} }
              @font-face {font-family: Icons; src:local('A'),url(icons.woff2) format(woff2),url(regular.ttf);unicode-range:U+E600-E6FF}
              @font-face {font-family: Icons; font-weight:bold; font-style:italic; src:url(bold.ttf); unicode-range:U+E641,U+1F600}
            </style>
            """);
        var faces = page.ScriptFontFaces();
        Assert.Equal(2, faces.Length);
        Assert.Equal("regular.ttf", Assert.Single(HtmlFontRule.Match(faces, ["icons"], "\ue641", false, false)!.Sources));
        Assert.Equal("bold.ttf", Assert.Single(HtmlFontRule.Match(faces, ["Icons"], "\ue641", true, true)!.Sources));
        Assert.Equal("bold.ttf", Assert.Single(HtmlFontRule.Match(faces, ["Icons"], "\U0001F600", false, false)!.Sources));
        Assert.Null(HtmlFontRule.Match(faces, ["Icons"], "A", false, false));
    }

    [Fact]
    public void InvalidDataAndCspFallBackWithoutRepeatedDecoding()
    {
        using var view = new View("<style>@font-face{font-family:layui-icon;src:url(data:font/ttf;base64,AAAA)}" + Icon + "</style><i></i><i></i>");
        Assert.Equal(HtmlResourceFailureCategory.Decode, Assert.Single(view.Page.ResourceFailures).Category);
        using var blocked = new View("<meta http-equiv='Content-Security-Policy' content=\"font-src 'none'\"><style>" +
            "@font-face{font-family:layui-icon;src:url(data:font/ttf;base64," + Rectangle + ")}" + Icon + "</style><i></i>");
        Assert.Null(blocked.Page.RequestFont(Assert.Single(blocked.Page.ScriptFontFaces()), true));
        var icon = "\ue641";
        string[] names = ["layui-icon"];
        blocked.Page.SelectFont(blocked.Page.ScriptFontFaces(), ref icon, false, false, ref names, new TestTextEngine());
        Assert.Equal("\u25a1", icon);
        Assert.Contains(blocked.Surface.LastLayout!.Items, item => item.Text == "\ue641");
    }

    [Fact]
    public void ScriptDisabledInputCannotRegisterAnEmbeddedFont()
    {
        using var page = HtmlPage.Parse("<style>@font-face{font-family:Icons;src:url(data:font/ttf;base64," + Rectangle + ")}</style>",
            new HtmlPageOptions { EnableScripts = false });
        Assert.Null(page.RequestFont(Assert.Single(page.ScriptFontFaces()), true));
        Assert.Empty(page.ResourceFailures);
    }

    [Theory]
    [InlineData(2, 2048, true)]
    [InlineData(1, 2048, false)]
    [InlineData(2, 350, false)]
    public async Task RelativeFontIsLazySharedBudgetedAndTriggersRemeasure(int count, int bytes, bool success)
    {
        using var server = new TcpListener(IPAddress.Loopback, 0);
        server.Start();
        using var browser = new HtmlBrowser(new HtmlBrowserOptions
        {
            ScriptMode = HtmlBrowserScriptMode.TrustedInProcess, MaximumPageResources = count, MaximumPageResourceBytes = bytes
        });
        var address = new Uri($"http://{server.LocalEndpoint}/");
        var navigation = browser.NavigateAsync(address);
        await Reply("/", "text/html", Encoding.UTF8.GetBytes("""
            <link rel=stylesheet href='/css/icons.css'><i></i><i></i>
            <script>
              const f = document.fonts;
              f.addEventListener('loadingdone', () => document.body.setAttribute('done', f.status));
              f.load('32px layui-icon', '\ue641').then(list => document.title = list[0].family, () => document.title = 'error');
              f.ready.then(set => document.body.setAttribute('ready', set === f));
            </script>
            """));
        await Reply("/css/icons.css", "text/css", Encoding.UTF8.GetBytes("@font-face{font-family:layui-icon;src:url(a.eot);" +
            "src:local(A),url(a.woff2) format(woff2),url('fonts/a.ttf?v=282#icon') format('truetype')}" + Icon +
            "@font-face{font-family:Unused;src:url(never.ttf)}"));
        await navigation.WaitAsync(TimeSpan.FromSeconds(10));
        await browser.RunAsync(async () =>
        {
            var page = browser.Page!;
            var surface = new HtmlAwAUILayoutSurface(page);
            var pipeline = new RenderPipeline(new TestTextEngine());
            pipeline.SetViewport(new Size(200, 120), 1);
            var root = new UIRoot { Pipeline = pipeline };
            root.Mount(surface);
            try
            {
                root.RunFrame();
                var old = Width();
                if (count > 1)
                {
                    Assert.Equal(1, page.PendingFonts);
                    await Reply("/css/fonts/a.ttf?v=282", "application/x-font-ttf;charset=UTF-8", Convert.FromBase64String(Rectangle));
                }
                for (int i = 0; i < 100 && (page.Title == "" || page.Document.Body!.GetAttribute("ready") is null); i++) await Task.Delay(20);
                root.RunFrame();
                Assert.Equal(success ? "layui-icon" : "error", page.Title);
                Assert.Equal("true", page.Document.Body!.GetAttribute("ready"));
                if (count > 1) Assert.Equal("loaded", page.Document.Body.GetAttribute("done"));
                Assert.Equal(0, page.PendingFonts);
                Assert.False(server.Pending());
                if (success)
                {
                    Assert.NotEqual(old, Width());
                    Assert.Equal(24, Width(), 3);
                    Assert.Empty(page.ResourceFailures);
                }
                else Assert.Equal(HtmlResourceFailureCategory.Budget, Assert.Single(page.ResourceFailures).Category);
                double Width() => surface.LastLayout!.Items.First(i => i.Text == "\ue641").Bounds.Width;
            }
            finally { root.Unmount(); }
        });

        async Task Reply(string path, string mime, byte[] body)
        {
            using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(10));
            using var client = await server.AcceptTcpClientAsync(timeout.Token);
            await using var stream = client.GetStream();
            using var reader = new StreamReader(stream, Encoding.ASCII, leaveOpen: true);
            Assert.StartsWith("GET " + path + " ", await reader.ReadLineAsync(timeout.Token));
            while (await reader.ReadLineAsync(timeout.Token) is { Length: > 0 }) { }
            await stream.WriteAsync(Encoding.ASCII.GetBytes($"HTTP/1.1 200 OK\r\nContent-Type: {mime}\r\nContent-Length: {body.Length}\r\nConnection: close\r\n\r\n"));
            await stream.WriteAsync(body);
        }
    }
}
