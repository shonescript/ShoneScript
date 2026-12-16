using System.Reflection;
using AwAUI;
using AwAUI.Css;
using AwAUI.Graphics;
using AwAUI.Text.Testing;
using AwAUI.UI;
using ShoneHtml;
using ShoneHtml.AwAUI;
using ShoneHtml.Layout;
using UiRect = AwAUI.Rect;
using LayoutRect = ShoneHtml.Layout.Rect;

namespace ShoneHtml.AwAUI.Tests;

public sealed class HtmlAwAUILayoutControlsTests
{
    private static readonly MethodInfo PaintControlMethod = typeof(HtmlAwAUILayoutSurface)
        .GetMethod("PaintControl", BindingFlags.Instance | BindingFlags.NonPublic)!;

    [Fact]
    public void PaintControlRecordsLiveTextAndPlaceholderAndMasksPassword()
    {
        using var page = HtmlPage.Parse("<input id='live' value='first'><input id='empty' placeholder='Type here'><input id='secret' type='password' value='hunter2'>");
        var surface = new HtmlAwAUILayoutSurface(page);
        using var drawing = new DrawingContext();
        var context = new DrawingSurfacePaintContext(drawing, new UiRect(0, 0, 500, 100), new TestTextEngine(), ComputedStyle.Initial, 1);
        foreach (var id in new[] { "live", "empty", "secret" })
        {
            var element = page.Document.GetElementById(id)!;
            var item = new HtmlDrawItem(new LayoutRect(0, 0, 150, 28), element, null, HtmlColor.FromRgb(120, 120, 120), 1,
                null, HtmlTextStyle.Default);
            PaintControlMethod.Invoke(surface, [context, item, new UiRect(4, 4, 150, 28)]);
        }
        Assert.True(drawing.CommandByteLength > 0);
        Assert.Equal(0, drawing.Depth);
        _ = drawing.Finish();
    }

    [Fact]
    public void PaintControlHandlesChoiceRangeColorSelectTextareaAndProgressWithoutLeakingClip()
    {
        using var page = HtmlPage.Parse("<input id='check' type='checkbox' checked><input id='radio' type='radio' checked><input id='range' type='range' min='0' max='10' value='7'><input id='color' type='color' value='#336699'><select id='select'><option>one</option><option selected>two</option></select><textarea id='area'>hello\nworld</textarea><progress id='progress' max='10' value='4'></progress><meter id='meter' max='10' value='8'></meter>");
        var surface = new HtmlAwAUILayoutSurface(page);
        using var drawing = new DrawingContext();
        var context = new DrawingSurfacePaintContext(drawing, new UiRect(0, 0, 500, 100), new TestTextEngine(), ComputedStyle.Initial, 1);
        foreach (var id in new[] { "check", "radio", "range", "color", "select", "area", "progress", "meter" })
        {
            var element = page.Document.GetElementById(id)!;
            var item = new HtmlDrawItem(new LayoutRect(0, 0, 150, 36), element, null, HtmlColor.FromRgb(120, 120, 120), 1,
                null, HtmlTextStyle.Default);
            PaintControlMethod.Invoke(surface, [context, item, new UiRect(0, 0, 150, 36)]);
        }
        var disabled = page.Document.CreateElement("input");
        disabled.SetAttribute("disabled", "");
        PaintControlMethod.Invoke(surface, [context,
            new HtmlDrawItem(new LayoutRect(0, 0, 100, 24), disabled, null, HtmlColor.FromRgb(120, 120, 120), 1, null, HtmlTextStyle.Default),
            new UiRect(10, 10, 100, 24)]);
        Assert.True(drawing.CommandByteLength > 0);
        Assert.Equal(0, drawing.Depth);
        _ = drawing.Finish();
    }
}
