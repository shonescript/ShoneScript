using ShoneHtml;
using ShoneHtml.AwAUI;

namespace ShoneHtml.AwAUI.Tests;

public sealed class BrowserAnimationTests
{
    [Fact]
    public void PaintOnlyViewportChangesDoNotChangeProjectionBuildCount()
    {
        using var page = HtmlPage.Parse("<div>content</div>");
        var view = new HtmlBrowserView(page);
        view.SetScrollOffset(0, 16);
        view.SetFlipTransform(0, 4, .95f);
        Assert.Null(view.DocumentComponent);
    }
}
