using AwAUI.Text;
using AwAUI.Graphics.Text;
using View = ShoneHtml.AwAUI.Tests.InlineSvgTests.View;

namespace ShoneHtml.AwAUI.Tests;

public sealed class TextEffectsTests
{
    [Theory]
    [InlineData("text-decoration:underline wavy red")]
    [InlineData("text-decoration-line:underline;text-decoration-style:wavy;text-decoration-color:#ff0000")]
    public void ColoredWaveChangesHeightAcrossTheUnderline(string declaration)
    {
        using var view = new View($"<div style='height:48px;line-height:28px'><span style='font-size:16px;color:black;{declaration}'>ABCDEFGH</span></div>",
            new DefaultTextEngine(SystemFonts.CreateCollection()));
        var tops = new HashSet<int>();
        for (var x = 1; x < 62; x++)
            for (var y = 0; y < 32; y++)
            {
                var pixel = view.Pixel(x, y);
                if (Convert.ToInt32(pixel[..2], 16) - Convert.ToInt32(pixel[2..4], 16) < 60) continue;
                tops.Add(y);
                break;
            }
        Assert.True(tops.Count >= 3, $"Wave top rows: {string.Join(',', tops)}");
    }

    [Fact]
    public void LetterSpacingDoesNotDiscardTheSpaceBetweenPaintedWords()
    {
        var engine = new DefaultTextEngine(SystemFonts.CreateCollection());
        using var spaced = new View("<div style='color:black;font-family:monospace;font-size:20px;letter-spacing:1px;word-spacing:8px'>I I</div>", engine);
        using var compact = new View("<div style='color:black;font-family:monospace;font-size:20px;letter-spacing:1px'>II</div>", engine);

        Assert.True(LastInkColumn(spaced) - LastInkColumn(compact) >= 12);

        static int LastInkColumn(View view)
        {
            for (var x = 60; x >= 0; x--)
                for (var y = 0; y < 30; y++)
                    if (view.Pixel(x, y) == "000000FF") return x;
            throw new InvalidOperationException("Expected painted text.");
        }
    }

    [Fact]
    public void InheritedShadowPaintsOutsideTheGlyphWithoutMovingIt()
    {
        using var view = new View("<div style='font-size:16px;color:black;text-shadow:24px 2px 3px blue'><span>A</span></div>",
            new DefaultTextEngine(SystemFonts.CreateCollection()));
        var glyph = Assert.Single(view.Surface.LastLayout!.Items, item => item.Text == "A");
        Assert.Equal(0, glyph.Bounds.X);
        Assert.InRange(glyph.Bounds.Width, 1, 23);
        var pixels = from x in Enumerable.Range(0, 20) from y in Enumerable.Range(0, 24) select (x, y);
        Assert.Contains(pixels, p => view.Pixel(p.x, p.y) == "000000FF");
        Assert.Contains(pixels, p => view.Pixel(24 + p.x, p.y) is var pixel && pixel[4..] == "FFFF" && pixel != "FFFFFFFF");
        Assert.Equal("FFFFFFFF", view.Pixel(50, 10));
    }
}
