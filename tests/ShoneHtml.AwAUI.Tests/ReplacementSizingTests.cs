using System.Text;
using ShoneHtml.Layout;

namespace ShoneHtml.AwAUI.Tests;

public sealed class ReplacementSizingTests
{
    private static HtmlLayoutResult Layout(HtmlPage page) => new HtmlLayout().Get(page.Document, 0, 800,
        static (text, _) => new(text.Length * 8, 15));

    private static Rect Control(HtmlLayoutResult layout, string id) =>
        Assert.Single(layout.Items, item => item.Element.Id == id && item.ControlBounds.HasValue).ControlBounds!.Value;

    [Fact]
    public void TextControlsUseCharacterAndRowCountsAndRespectCssOverrides()
    {
        using var page = HtmlPage.Parse("""
            <!doctype html><input id=a size=5 value='a long value'><input id=b size=12>
            <input id=c size=0><input id=d><input id=e size=2 style='width:71px'>
            <textarea id=f rows=5 cols=14 style='line-height:21px'></textarea>
            <textarea id=g rows=1 cols=10 style='line-height:21px'></textarea>
            """);
        var layout = Layout(page);
        Assert.Equal(7 * 8, Control(layout, "b").Width - Control(layout, "a").Width);
        Assert.Equal(Control(layout, "d").Width, Control(layout, "c").Width);
        Assert.Equal(71, Control(layout, "e").Width);
        Assert.Equal(105, Control(layout, "f").Height);
        Assert.Equal(21, Control(layout, "g").Height);
        Assert.Equal(32, Control(layout, "f").Width - Control(layout, "g").Width);
    }

    [Fact]
    public void SelectUsesLongestVisibleLabelAndListSize()
    {
        using var page = HtmlPage.Parse("""
            <!doctype html><select id=a><option>ab<option hidden>never show me</select>
            <select id=b><option selected>ab<optgroup label='group'><option label='abcde'>xyz</optgroup></select>
            <select id=c multiple><option>ab</select><select id=d size=2><option>ab</select>
            """);
        var layout = Layout(page);
        Assert.Equal(24, Control(layout, "b").Width - Control(layout, "a").Width);
        Assert.Equal(Control(layout, "d").Height * 2, Control(layout, "c").Height);
        Assert.DoesNotContain(layout.Items, item => item.Element.LocalName is "option" or "optgroup");
    }

    [Fact]
    public void NativeControlsProvidePaintBoundsAndButtonLabels()
    {
        using var page = HtmlPage.Parse("""
            <!doctype html><input id=a type=range><input id=b type=color><input id=c type=file>
            <input id=d type=checkbox><input id=e type=radio><input id=f type=submit value='Apply'>
            <progress id=g style='font-size:12px'>fallback</progress><meter id=h style='font-size:18px'></meter>
            <input type=hidden id=i>
            """);
        var layout = Layout(page);
        foreach (var id in new[] { "a", "b", "c", "d", "e", "f", "g", "h" }) Assert.False(Control(layout, id).IsEmpty);
        Assert.Equal(120, Control(layout, "g").Width);
        Assert.Equal(90, Control(layout, "h").Width);
        Assert.Contains(layout.Items, item => item.Element.Id == "f" && item.Text == "Apply");
        Assert.DoesNotContain(layout.Items, item => item.Text == "fallback" || item.Element.Id == "i");
    }

    [Fact]
    public void BrokenImageUsesIconAndAltTextInsteadOfScalingFallbackToAttributes()
    {
        using var page = HtmlPage.Parse("""
            <!doctype html><img id=a alt='hello' width=100 height=90 style='line-height:24px'><img id=b alt=''>
            """);
        var layout = Layout(page);
        var box = Assert.Single(layout.Items, item => item.Element.Id == "a" && item.Text is null && item.MarkerType is null);
        var icon = Assert.Single(layout.Items, item => item.Element.Id == "a" && item.MarkerType == "broken-image");
        Assert.Equal(16, icon.Bounds.Width);
        Assert.Equal(icon.Bounds.Right, layout.Items.Single(item => item.Text == "hello").Bounds.Left);
        Assert.Equal(16 + 5 * 8, box.Bounds.Width);
        Assert.Equal(24, box.Bounds.Height);
        Assert.Null(box.ImageBounds);
        Assert.Contains(layout.Items, item => item.Element.Id == "a" && item.Text == "hello");
        Assert.DoesNotContain(layout.Items, item => item.Element.Id == "b" && !item.Bounds.IsEmpty);
    }

    [Theory]
    [InlineData("viewBox='0 0 12 6'", 300, 150)]
    [InlineData("viewBox='2,3,10,20'", 75, 150)]
    [InlineData("viewBox='0 0 4 1' width='100%'", 300, 75)]
    [InlineData("viewBox='0 0 6 3' height='24'", 48, 24)]
    [InlineData("viewBox='0 0 12 6' width='12' height='6'", 12, 6)]
    public void SvgNaturalDimensionsAreIndependentFromRasterResolution(string attributes, int width, int height)
    {
        var bytes = Encoding.UTF8.GetBytes($"<svg xmlns='http://www.w3.org/2000/svg' {attributes}><rect width='10' height='10'/></svg>");
        var pixels = Assert.IsType<HtmlRendererPixels>(HtmlImageDecoder.Decode(bytes, contentType: "image/svg+xml"));
        var image = new HtmlImage();
        image.Load(bytes, pixels, "test:svg");
        Assert.Same(pixels, image.Pixels);
        Assert.Equal((width, height), (image.NaturalWidth, image.NaturalHeight));
        image.Reset();
        Assert.Equal((0, 0), (image.NaturalWidth, image.NaturalHeight));
    }
}
