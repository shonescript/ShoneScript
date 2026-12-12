using AngleSharp.Dom;
using ShoneHtml;
using ShoneHtml.AwAUI;

namespace ShoneHtml.AwAUI.Tests;

public sealed class CanvasInvalidationTests
{
    [Fact]
    public void CanvasComponentHasPaintOnlyInvalidationState()
    {
        using var page = HtmlPage.Parse("<canvas id='surface' width='32' height='16'></canvas>");
        var canvas = page.Document.QuerySelector("canvas")!;
        var component = new HtmlCanvasComponent(page, canvas);
        Assert.Equal(0, component.PaintInvalidationCount);
        Assert.Null(component.SurfaceRef.Current);
    }
}
