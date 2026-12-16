using View = ShoneHtml.AwAUI.Tests.InlineSvgTests.View;

namespace ShoneHtml.AwAUI.Tests;

public sealed class InlineSvgTextTests
{
    [Fact]
    public void TextAnchorsAndMixedTspanContentPaintInDocumentOrder()
    {
        using var view = new View("""
            <svg width="120" height="50" viewBox="0 0 120 50" font-size="10">
              <text x="5" y="12" fill="#ff0000">AB</text>
              <text x="60" y="12" text-anchor="middle" fill="#0000ff">中文</text>
              <text x="115" y="12" text-anchor="end" fill="#008000">CD</text>
              <text x="5" y="35" fill="#111111"><tspan fill="#ff0000">&amp;</tspan> + 黑</text>
            </svg>
            """);
        // TestTextEngine draws each visible character as a one-em box.
        Assert.Equal("FF0000FF", view.Pixel(20, 8));
        Assert.Equal("0000FFFF", view.Pixel(55, 8));
        Assert.Equal("0000FFFF", view.Pixel(65, 8));
        Assert.Equal("008000FF", view.Pixel(100, 8));
        Assert.Equal("FF0000FF", view.Pixel(10, 31));
        Assert.Equal("FFFFFFFF", view.Pixel(20, 31));
        Assert.Equal("111111FF", view.Pixel(30, 31));
        Assert.Equal("111111FF", view.Pixel(50, 31));
    }
}
