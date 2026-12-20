using ShoneHtml.Layout;

namespace ShoneHtml.Tests;

public sealed class HtmlFlexCrossSizeTests
{
    [Theory]
    [InlineData("", 80, 60, 10)]
    [InlineData("max-height:60px; box-sizing:border-box", 60, 40, 10)]
    [InlineData("margin-block:auto", 20, 0, 40)]
    public void DefiniteFlexRowProvidesStretchedContentHeightToPercentDescendants(string css, double itemHeight,
        double childHeight, double top)
    {
        using var page = HtmlPage.Parse($$"""
            <style>
              body { margin:0 }
              #row { display:flex; height:100px }
              #item { width:100px; padding:10px; margin-top:10px; margin-bottom:10px; {{css}} }
              #child { height:100% }
            </style>
            <div id="row"><div id="item"><div id="child"></div></div></div>
            """);
        var layout = new HtmlLayout().Get(page.Document, page.Version, 200, static (_, _) => default);
        var item = Assert.Single(layout.Items, entry => entry.Element.Id == "item");
        Assert.Equal(itemHeight, item.Bounds.Height);
        Assert.Equal(top, item.Bounds.Top);
        if (childHeight == 0) Assert.DoesNotContain(layout.Items, entry => entry.Element.Id == "child");
        else Assert.Equal(childHeight, Assert.Single(layout.Items, entry => entry.Element.Id == "child").Bounds.Height);
    }
}
