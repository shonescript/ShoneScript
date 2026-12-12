using AwAUI;
using AwAUI.Css;
using AwAUI.Headless;
using AwAUI.UI;
using AwAUI.Text.Testing;
using ShoneHtml;
using ShoneHtml.AwAUI;

namespace ShoneHtml.AwAUI.Tests;

public sealed class HtmlAwAUILayoutTests
{
    [Fact]
    public void SurfaceMountsSharedLayoutAndExposesPaintFrameHitTesting()
    {
        using var page = HtmlPage.Parse("<style>body{margin:0} .card{width:120px;height:40px;background:#123456}</style><div id='card' class='card'>Hello</div>");
        var surface = new HtmlAwAUILayoutSurface(page);
        var pipeline = new RenderPipeline(new TestTextEngine());
        pipeline.SetViewport(new Size(240, 120), 1);
        var root = new UIRoot { Pipeline = pipeline };

        root.Mount(surface);
        root.RunFrame();

        Assert.NotNull(surface.LastLayout);
        Assert.Contains(surface.LastLayout!.Items, item => item.Text == "Hello");
        Assert.NotNull(surface.GetElementRect(page.Document.GetElementById("card")!));
        root.Unmount();
    }

    [Fact]
    public void PaintOnlyScrollInvalidatesSurfaceWithoutReplacingLayoutComponent()
    {
        using var page = HtmlPage.Parse("<div style='height:500px'>content</div>");
        var surface = new HtmlAwAUILayoutSurface(page);
        var root = new UIRoot();
        root.Mount(surface);
        var before = surface.PaintVersion;
        surface.SetScrollOffset(0, 40);
        Assert.True(surface.PaintVersion > before);
        root.Unmount();
    }
}
