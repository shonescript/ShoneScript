using AwAUI;
using AwAUI.Graphics;
using AwAUI.Render;
using AwAUI.Text.Testing;
using AwAUI.UI;

namespace ShoneHtml.AwAUI.Tests;

public sealed class FormControlRenderingTests
{
    [Theory]
    [InlineData("")]
    [InlineData("2026-12-16")]
    public void DateHasSeparateCalendarEvenWhenEmpty(string value)
    {
        var image = Render($"<input type=date value='{value}'>");
        Assert.True(image.Dark(0, 0, 55, image.Height));
        Assert.False(image.Dark(image.Width - 16, 0, 2, image.Height));
        Assert.True(image.Dark(image.Width - 11, 0, 10, image.Height));
    }

    [Fact]
    public void FileShowsChineseButtonAndEmptyStatusWithoutOuterTextField()
    {
        var image = Render("<input type=file style='width:200px'>");
        // TestTextEngine uses one em per character: four glyphs, a gap, then five.
        Assert.True(image.Dark(9, 6, 50, 5));
        Assert.False(image.Dark(71, 0, 2, image.Height));
        Assert.True(image.Dark(130, 6, 7, 5));
        Assert.False(image.Dark(145, 0, 55, image.Height));
    }

    [Theory]
    [InlineData("A\r\n\r\nB", false, true)]
    [InlineData("ABCDEFGHI", true, false)]
    public void TextAreaPreservesBlankLinesAndWrapsLongWords(string text, bool second, bool third)
    {
        var image = Render($"<textarea rows=3 style='width:70px;line-height:20px'>{text}</textarea>");
        Assert.True(image.Dark(1, 5, 10, 10));
        Assert.Equal(second, image.Dark(1, 25, 10, 10));
        Assert.Equal(third, image.Dark(1, 45, 10, 10));
    }

    [Fact]
    public void TextAreaWrapOffDoesNotSoftWrap()
    {
        var image = Render("<textarea rows=3 wrap=off style='width:60px'>ABCDEFGHI</textarea>");
        Assert.True(image.Dark(1, 2, 10, 10));
        Assert.False(image.Dark(1, 18, 10, 10));
    }

    [Theory]
    [InlineData("multiple size=4", false)]
    [InlineData("size=3", true)]
    public void ListBoxReservesArrowsAndOnlyShowsThumbForOverflow(string attributes, bool thumb)
    {
        var image = Render($"<select {attributes}><option selected>AAAA<option>B<option>C<option>D</select>");
        var x = image.Width - 11;
        Assert.True(image.Dark(x, 2, 7, 10));
        Assert.True(image.Dark(x, image.Height - 12, 7, 10));
        Assert.Equal(thumb, image.Dark(x, 18, 7, 8));
        Assert.False(image.Dark(image.Width - 15, 0, 2, image.Height));
    }

    private const int Width = 260, Height = 120;

    private static Image Render(string html)
    {
        using var page = HtmlPage.Parse("<!doctype html><html lang='zh-CN'><style>html,body{margin:0;background:white}</style>" + html);
        var surface = new HtmlAwAUILayoutSurface(page);
        var pipeline = new RenderPipeline(new TestTextEngine());
        pipeline.SetViewport(new Size(Width, Height), 1);
        var root = new UIRoot { Pipeline = pipeline };
        root.Mount(surface);
        try
        {
            root.RunFrame();
            using var backend = new SoftwareRenderBackend { RasterThreads = 1 };
            using var target = (BitmapRenderTarget)backend.CreateOffscreenTarget(new PixelSize(Width, Height), scale: 1);
            target.Render(pipeline.Frame, new RenderOptions(global::AwAUI.Color.Transparent));
            var box = Assert.Single(surface.LastLayout!.Items, item => item.ControlBounds.HasValue).ControlBounds!.Value;
            return new Image((int)Math.Round(box.X), (int)Math.Round(box.Y), (int)box.Width, (int)box.Height,
                target.Bitmap.ToRgbaUnpremultiplied());
        }
        finally { root.Unmount(); }
    }

    private sealed record Image(int X, int Y, int Width, int Height, byte[] Pixels)
    {
        public bool Dark(int x, int y, int width, int height)
        {
            for (var row = Y + y; row < Y + y + height; row++)
                for (var col = X + x; col < X + x + width; col++)
                    if (Pixels[(row * FormControlRenderingTests.Width + col) * 4] < 180) return true;
            return false;
        }
    }
}
