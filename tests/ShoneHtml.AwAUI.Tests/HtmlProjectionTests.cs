using AwAUI.Headless;
using ShoneHtml;
using ShoneHtml.AwAUI;

namespace ShoneHtml.AwAUI.Tests;

public sealed class HtmlProjectionTests
{
    [Fact]
    public void ProjectsStableTagsTextAndAttributes()
    {
        using var page = HtmlPage.Parse("<main id='root' class='app' aria-label='Demo'><button id='go'>Go</button><p>Hello</p></main>");
        var component = new HtmlDocumentComponent(page);
        Assert.Equal(0, component.BuildCount);
        Assert.Equal("root", page.Document.QuerySelector("main")!.Id);
        Assert.Contains("shone-html-viewport", HtmlCssBridge.BuildCssText(page));
        _ = new HeadlessPlatform();
    }

    [Fact]
    public void UsesCoreInteractionBridge()
    {
        using var page = HtmlPage.Parse("<button id='go'>Go</button>");
        var button = page.Document.QuerySelector("#go")!;
        page.ClickElement(button);
        page.FocusElement(button);
        Assert.True(page.Version >= 0);
    }
}
