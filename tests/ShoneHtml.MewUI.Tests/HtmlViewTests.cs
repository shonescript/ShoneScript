using Aprillz.MewUI;
using ShoneHtml;

namespace ShoneHtml.MewUI.Tests;

public sealed class HtmlViewTests
{
    [Fact]
    public void CreatesMewUiViewForCorePage()
    {
        using var page = HtmlPage.Parse("<p>Hello</p>");
        using var view = new HtmlView(page);
        view.Measure(new Size(640, 480));
        Assert.Same(page, view.Page);
    }
}
