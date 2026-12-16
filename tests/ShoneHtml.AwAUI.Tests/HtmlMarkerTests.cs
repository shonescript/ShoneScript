using AwAUI;
using AwAUI.Text.Testing;
using AwAUI.UI;
using ShoneHtml.Layout;
using Size = AwAUI.Size;

namespace ShoneHtml.AwAUI.Tests;

public sealed class HtmlMarkerTests
{
    private static HtmlLayoutResult Layout(HtmlPage page) => new HtmlLayout().Get(page.Document, page.Version, 400,
        (text, style) => new(text.Length * style.FontSize / 2, style.FontSize));

    [Fact]
    public void ListMarkersRespectNestingDisplayAndListStyle()
    {
        using var page = HtmlPage.Parse("""
            <ul><li>A<ul><li>B<ul><li>C</li></ul></li></ul></li>
            <li style='list-style:none'>hidden</li><li style='display:block'>block</li></ul>
            <div style='display:list-item;list-style:inside square'>D</div>
            """);
        var result = Layout(page);
        var markers = result.Items.Where(i => i.MarkerType is not null).ToArray();
        Assert.Equal(["disc", "circle", "square", "square"], markers.Select(i => i.MarkerType));
        var text = result.Items.Where(i => i.Text is "A" or "B" or "C" or "D").ToArray();
        for (var i = 0; i < markers.Length; i++)
        {
            Assert.True(markers[i].Bounds.Right <= text[i].Bounds.Left);
            Assert.InRange(markers[i].Bounds.Top, text[i].Bounds.Top, text[i].Bounds.Bottom);
        }
        Assert.True(markers[1].Bounds.Left > markers[0].Bounds.Left);
        Assert.Equal("inside", page.GetComputedStyle(markers[^1].Element)["list-style-position"]);
    }

    [Fact]
    public void CounterFormattingRespectsResetsAndListDirection()
    {
        using var page = HtmlPage.Parse("""
            <ol reversed type='I'><li>A</li><li value='10'>B</li><li>C</li></ol>
            <ol type='a' start='26'><li>D</li><li>E</li><li style='list-style-type:none'>F</li><li>G</li></ol>
            """);
        Assert.Equal(["III.", "X.", "IX.", "z.", "aa.", "ac."], Layout(page).Items.Where(i => i.MarkerType != null).Select(i => i.Text));
    }

    [Fact]
    public async Task ClickingDisclosureMarkerTogglesDirectionAndContent()
    {
        using var page = HtmlPage.Parse("<details><summary>Title</summary><summary>Other</summary><p>Body</p></details>");
        var surface = new HtmlAwAUILayoutSurface(page);
        var pipeline = new RenderPipeline(new TestTextEngine());
        pipeline.SetViewport(new Size(300, 180), 1);
        var root = new UIRoot { Pipeline = pipeline };
        root.Mount(surface);
        try
        {
            foreach (var open in new[] { false, true, false })
            {
                root.RunFrame();
                var items = surface.LastLayout!.Items;
                var marker = Assert.Single(items, i => i.MarkerType != null);
                Assert.Equal(open ? "disclosure-open" : "disclosure-closed", marker.MarkerType);
                Assert.Equal(open, items.Any(i => i.Text == "Body"));
                Assert.True(marker.Bounds.Right < items.Single(i => i.Text == "Title").Bounds.Left);
                Assert.Equal("list-item", page.GetComputedStyle(marker.Element)["display"]);
                await surface.ClickAt((float)(marker.Bounds.X + marker.Bounds.Width / 2), (float)(marker.Bounds.Y + marker.Bounds.Height / 2));
            }
        }
        finally { root.Unmount(); }
    }
}
