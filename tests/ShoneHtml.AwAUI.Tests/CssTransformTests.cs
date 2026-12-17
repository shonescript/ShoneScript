// Copyright (c) 2026 Shone
// SPDX-License-Identifier: MIT

using AwAUI;
using AwAUI.Text.Testing;
using AwAUI.UI;
using LayoutRect = ShoneHtml.Layout.Rect;

namespace ShoneHtml.AwAUI.Tests;

public sealed class CssTransformTests
{
    [Theory]
    [InlineData("translate(25%, -50%) rotate(.25turn)", "matrix(0, 1, -1, 0, 20, -15)")]
    [InlineData("rotate(100grad) translate(2em, -1rem)", "matrix(0, 1, -1, 0, 16, 24)")]
    [InlineData("matrix(1,2,3,4,5,6) scaleX(-50%)", "matrix(-0.5, -1, 3, 4, 5, 6)")]
    [InlineData("skew(30deg, -45deg)", "matrix(1, -1, 0.57735, 1, 0, 0)")]
    [InlineData("rotate(0rad) SCALE(1)", "matrix(1, 0, 0, 1, 0, 0)")]
    [InlineData("translateX(calc(50% - 1em))", "matrix(1, 0, 0, 1, 28, 0)")]
    [InlineData("translate(2px) rotate(12)", "none")]
    [InlineData("scale(2,)", "none")]
    [InlineData("matrix(1, 2, 3, 4, 5)", "none")]
    [InlineData("translateX(10px) unexpected", "none")]
    [InlineData("none", "none")]
    public void SerializesWholeListInCssOrder(string css, string expected) =>
        Assert.Equal(expected, CssTransform.Computed(css, 80, 30, 12, 16));

    [Theory]
    [InlineData(null, "40px 15px")]
    [InlineData("bottom left", "0px 30px")]
    [InlineData("top", "40px 0px")]
    [InlineData("25% 1em 2rem", "20px 12px 32px")]
    [InlineData("calc(75% + 2px) bottom", "62px 30px")]
    [InlineData("right right", "40px 15px")]
    public void ResolvesTransformOrigin(string? css, string expected) =>
        Assert.Equal(expected, CssTransform.ComputedOrigin(css, 80, 30, 12, 16));

    [Fact]
    public void NestedTransformsKeepLayoutAndUseInverseForScrolledHitTest()
    {
        using var page = HtmlPage.Parse("""
            <style>body{margin:0} #parent{margin:40px 0 0 50px;width:80px;height:40px;transform:scale(2);transform-origin:left top}
            #child{margin-left:10px;width:20px;height:20px;transform:rotate(45deg);background:red} #next{height:5px}</style>
            <div id="parent"><div id="child"></div></div><div id="next"></div>
            """);
        var surface = new HtmlAwAUILayoutSurface(page);
        var pipeline = new RenderPipeline(new TestTextEngine());
        pipeline.SetViewport(new Size(300, 160), 1);
        var root = new UIRoot { Pipeline = pipeline };
        root.Mount(surface);
        try
        {
            root.RunFrame();
            var items = surface.LastLayout!.Items;
            var child = items.Single(item => item.Element.Id == "child");
            Assert.Equal(new LayoutRect(60, 40, 20, 20), child.LayoutBounds);
            Assert.Equal(40 * Math.Sqrt(2), child.Bounds.Width, 8);
            Assert.Equal(90, child.Bounds.X + child.Bounds.Width / 2, 8);
            Assert.Equal(60, child.Bounds.Y + child.Bounds.Height / 2, 8);
            Assert.Equal(80, items.Single(item => item.Element.Id == "next").Bounds.Y);
            surface.SetScrollOffset(0, 10);
            root.RunFrame();
            Assert.Same(child.Element, surface.HitTest(90, 50));
            Assert.NotSame(child.Element, surface.HitTest(65, 25));
            Assert.Same(child.Element, page.ElementsFromPoint(90, 50).First());
            Assert.DoesNotContain(child.Element, page.ElementsFromPoint(65, 25));
        }
        finally { root.Unmount(); }
    }
}
