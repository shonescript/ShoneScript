// Copyright (c) 2026 Shone
// SPDX-License-Identifier: MIT

using AngleSharp.Dom;
using ShoneHtml.Layout;

namespace ShoneHtml.Tests;

public sealed class ComputedStyleTests
{
    [Fact]
    public void NoscriptFallbackIsHiddenOnlyWhenScriptsAreEnabledAndCanBeOverridden()
    {
        const string markup = "<style>noscript.force-visible { display: block }</style><noscript id='fallback'>JavaScript required</noscript><script>document.title='ready'</script>";
        using var scripted = HtmlPage.Parse(markup, new HtmlPageOptions { EnableScripts = true });
        using var staticPage = HtmlPage.Parse(markup, new HtmlPageOptions { EnableScripts = false });

        var fallback = scripted.Document.GetElementById("fallback")!;
        Assert.Equal("none", scripted.GetComputedStyle(fallback)["display"]);
        Assert.Equal("inline", staticPage.GetComputedStyle(staticPage.Document.GetElementById("fallback")!)["display"]);

        fallback.ClassName = "force-visible";
        Assert.Equal("block", scripted.GetComputedStyle(fallback)["display"]);

        const string layoutMarkup = "<noscript>JavaScript required</noscript><script>document.title='ready'</script>";
        using var page = HtmlPage.Parse(layoutMarkup, new HtmlPageOptions { EnableScripts = true });
        var layout = new HtmlLayout().Get(page.Document, page.Version, 320, static (_, _) => default,
            scriptingEnabled: page.ScriptHost is not null);
        Assert.DoesNotContain(layout.Items, item => item.Text == "JavaScript required");
    }

    [Fact]
    public void UsesUntransformedBorderBoxAndContainingBlockForBothPaddingAxes()
    {
        using var page = HtmlPage.Parse("""
            <div id="item" style="border-left:3px solid; border-bottom:1px dashed; padding:5% 10%;
                width:80%; transform:scale(2); margin:auto"></div>
            """);
        var item = page.Document.GetElementById("item")!;
        page.LayoutBoxesProvider = () =>
        {
            page.LayoutBoxes = new Dictionary<IElement, HtmlDomRect> { [item] = new(0, 0, 306, 102) };
            page.UsedLayout = new();
            page.UsedLayout.SetBox(item, 153, 51, 200, marginLeft: 23.5, marginRight: 23.5);
            return page.LayoutBoxes;
        };
        var style = page.GetComputedStyle(item);
        Assert.Equal("110px", style["width"]);
        Assert.Equal("30px", style["height"]);
        Assert.Equal("10px", style["padding-top"]);
        Assert.Equal("23.5px", style["margin-right"]);
        Assert.Equal("dashed", style["border-bottom-style"]);
        Assert.Equal("none", style["border-top-style"]);
        Assert.Equal("76.5px 25.5px", style["transform-origin"]);
        Assert.Equal(306, page.GetBoundingClientRect(item).Width);
    }

    [Fact]
    public void GridUsesFinalTracksIncludingImplicitRowsAndInvalidatesWithBoxes()
    {
        using var page = HtmlPage.Parse("""
            <div id="grid" style="display:grid; box-sizing:border-box; padding:2px; gap:6px;
                grid-template-columns:1fr 2fr"><div id="child" style="grid-column:span 2; grid-row:3 / span 2"></div></div>
            """);
        var grid = page.Document.GetElementById("grid")!;
        var child = page.Document.GetElementById("child")!;
        page.UsedLayout = new();
        page.UsedLayout.SetBox(grid, 100, 49, 240);
        page.UsedLayout.SetGrid(grid, [30, 60], [0, 0, 13, 14]);
        var style = page.GetComputedStyle(grid);
        Assert.Equal("100px", style["width"]);
        Assert.Equal("49px", style["height"]);
        Assert.Equal("30px 60px", style["grid-template-columns"]);
        Assert.Equal("0px 0px 13px 14px", style["grid-template-rows"]);
        Assert.Equal("6px", style["gap"]);
        Assert.Equal("span 2", page.GetComputedStyle(child)["grid-column-start"]);
        Assert.Equal("span 2", page.GetComputedStyle(child)["grid-row-end"]);
        page.MarkDirty();
        var updated = page.GetComputedStyle(grid);
        Assert.Equal("auto", updated["width"]);
        Assert.Equal("1fr 2fr", updated["grid-template-columns"]);
    }

    [Fact]
    public void ResolvesInheritedUnitsVariablesAndDecorationsWithoutALayoutHost()
    {
        using var page = HtmlPage.Parse("""
            <style>
            html { font-size:20px }
            body { --step:1.5rem; font-family:'A B',Arial,sans-serif; font-size:12px; font-weight:300; }
            p { text-indent:var(--step); letter-spacing:.25em; border-radius:25%;
                outline:.2rem dotted red; background-position:top; box-shadow:1px 2px rgba(0, 1, 2, .35), inset -1em 2px #fff }
            </style>
            <p id="sample"></p><textarea></textarea>
            """);
        var style = page.GetComputedStyle(page.Document.GetElementById("sample")!);
        Assert.Equal("\"A B\", Arial, sans-serif", style["font-family"]);
        Assert.Equal("300", style["font-weight"]);
        Assert.Equal("30px", style["text-indent"]);
        Assert.Equal("3px", style["letter-spacing"]);
        Assert.Equal("none", style["text-decoration-line"]);
        Assert.Equal("25%", style["border-top-right-radius"]);
        Assert.Equal("dotted", style["outline-style"]);
        Assert.Equal("4px", style["outline-width"]);
        Assert.Equal("50% 0%", style["background-position"]);
        Assert.Equal("rgba(0, 1, 2, 0.35) 1px 2px 0px 0px, rgb(255, 255, 255) -12px 2px 0px 0px inset", style["box-shadow"]);
        Assert.Equal("none", style["resize"]);
        Assert.Equal("both", page.GetComputedStyle(page.Document.QuerySelector("textarea")!)["resize"]);
    }

    [Fact]
    public void LiveStyleRefreshesAfterLayoutPublicationAndSynchronousScriptMutation()
    {
        using var page = HtmlPage.Parse("""
            <div id="item"></div><button id="test"></button>
            <script>
              var item = document.getElementById('item'), saved = getComputedStyle(item);
              document.getElementById('test').onclick = function() {
                var before = saved.width;
                item.style.width = '35px';
                document.title = before + '|' + saved.width;
              };
            </script>
            """);
        var revision = page.LayoutRevision;
        page.UsedLayout = new();
        page.UsedLayout.SetBox(page.Document.GetElementById("item")!, 92, 30, 200);
        Assert.Equal(revision, page.LayoutRevision);
        page.ClickElement(page.Document.GetElementById("test")!);
        Assert.Equal("92px|35px", page.Title);
        Assert.True(page.LayoutRevision > revision);
    }
}
