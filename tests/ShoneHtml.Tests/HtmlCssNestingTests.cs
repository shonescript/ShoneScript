// Copyright (c) 2026 Shone
// SPDX-License-Identifier: MIT

using ShoneHtml.Layout;

namespace ShoneHtml.Tests;

public sealed class HtmlCssNestingTests
{
    [Fact]
    public void WorkspaceNestingConstrainsTheSvgWithoutLeakingToOtherGrids()
    {
        using var page = HtmlPage.Parse("""
            <style>
              [data-arc-version="2"] .workspace_grid {
                display:grid; gap:12px; grid-template-columns:repeat(2,minmax(0,1fr));
                h2, h3 { font-size:27px }
                .workspace_stage { container-type:inline-size; width:600px }
                .workspace_stage.workspace_wall { display:grid }
                .workspace_lane { display:flex }
                .workspace_track {
                  display:flex; gap:var(--wall-gap,10px); width:max-content;
                  > span { display:grid; place-items:center; width:var(--wall-mark,max(50px,9cqw)); aspect-ratio:1 }
                }
                .workspace_track svg { width:24px; height:24px }
                @supports (display:grid) { @layer utilities { @media (min-width:700px) {
                  @container (max-width:620px) { .workspace_track { --wall-gap:7px } }
                } } }
              }
            </style>
            <section data-arc-version="2"><div class="workspace_grid">
              <h2 id=title>Title</h2><h3 id=sub>Sub</h3>
              <div id=wall class="workspace_stage workspace_wall"><div id=lane class=workspace_lane>
                <div id=track class=workspace_track><span id=mark><svg id=icon></svg></span></div>
              </div></div>
            </div></section>
            <div class=workspace_grid><div id=outside class=workspace_track></div></div>
            """);
        var styles = new HtmlStyles();
        styles.Update(page.Document, null);
        HtmlStyle Get(string id) => styles.ComputeInherited(page.Document.GetElementById(id)!, 16);
        styles.BeginLayout(1280, 900, null, null, null);
        Assert.Equal(27, Get("title").Text.FontSize);
        Assert.Equal(27, Get("sub").Text.FontSize);
        Assert.Equal(HtmlDisplay.Grid, Get("wall").Display);
        Assert.Equal(HtmlDisplay.Flex, Get("lane").Display);
        Assert.Equal(HtmlDisplay.Flex, Get("track").Display);
        Assert.Equal(7, Get("track").ColumnGap.Value);
        Assert.Equal(HtmlDisplay.Grid, Get("mark").Display);
        Assert.Equal(new CssLength(54), Get("mark").Width);
        Assert.Equal(new CssLength(24), Get("icon").Width);
        Assert.Equal(new CssLength(24), Get("icon").Height);
        Assert.Equal(HtmlDisplay.Block, Get("outside").Display);
        styles.EndLayout();
        styles.BeginLayout(680, 900, null, null, null);
        Assert.Equal(10, Get("track").ColumnGap.Value);
        styles.EndLayout();

        var layout = new HtmlLayout().Get(page.Document, 0, 1280, (_, _) => new Size(20, 10), 900);
        var icon = layout.UsedLayout.GetBox(page.Document.GetElementById("icon")!)!.Value;
        Assert.Equal(24, icon.Width);
        Assert.Equal(24, icon.Height);
    }

    [Fact]
    public void ParentListsAreIndependentAtEveryAmpersandAndUseMaximumSpecificity()
    {
        using var page = HtmlPage.Parse("""
            <style>
              .a, .b, #never {
                & + & { height:12px }
                > .inner, > .other { width:22px }
                + .b { padding:4px }
                ~ .tail { height:17px }
                .outer &.b { margin:9px }
                &:is(.a,.b) { display:flex }
              }
              .a { :is(&) > .inner { padding:2px } }
              .b { :is(&) > .other { padding:6px } }
              .outer .a + .b { height:99px }
              .outer .a .inner { width:88px }
            </style>
            <div class=outer>
              <div class=a><i id=x class=inner></i></div>
              <div class=b id=b><i id=y class=other></i><div><i id=z class=inner></i></div></div>
              <div id=tail class=tail></div>
            </div>
            """);
        HtmlStyle Get(string id) => page.ComputeElementStyle(page.Document.GetElementById(id)!, new(900, 600));
        Assert.Equal(new CssLength(12), Get("b").Height);
        Assert.Equal(HtmlDisplay.Flex, Get("b").Display);
        Assert.Equal(4, Get("b").Padding.Left.Value);
        Assert.Equal(9, Get("b").Margin.Left.Value);
        Assert.Equal(new CssLength(22), Get("x").Width);
        Assert.Equal(new CssLength(22), Get("y").Width);
        Assert.Equal(2, Get("x").Padding.Top.Value);
        Assert.Equal(6, Get("y").Padding.Top.Value);
        Assert.Null(Get("z").Width);
        Assert.Equal(new CssLength(17), Get("tail").Height);
    }

    [Fact]
    public void NestedConditionsAndDeclarationRunsStayInSourceOrder()
    {
        using var page = HtmlPage.Parse("""
            <style>
              @media (min-width:500px) {
                .a {
                  width:5px; height:1px;
                  & { width:10px; height:2px }
                  width:15px;
                  @supports selector(&) { @layer x { @media (max-width:800px) { height:3px } } }
                  @supports (display:unsupported) { width:66px }
                  @unknown { height:100px }
                  @starting-style { width:99px }
                  [title="A&B,C"] { display:flex }
                  .x\&y { height:37px }
                  &::before { content:'{a;b}' }
                }
              }
            </style>
            <div id=a class=a><span id=b title="A&B,C" class="x&y"></span></div>
            <span id=c title="A&B,C" class="x&y"></span>
            """);
        HtmlStyle Get(string id, double width = 600) => page.ComputeElementStyle(page.Document.GetElementById(id)!, new(width, 400));
        Assert.Equal(new CssLength(15), Get("a").Width);
        Assert.Equal(new CssLength(3), Get("a").Height);
        Assert.True(Get("a").HasBefore);
        Assert.Equal(new CssLength(2), Get("a", 900).Height);
        Assert.Null(Get("a", 400).Width);
        Assert.Equal(HtmlDisplay.Flex, Get("b").Display);
        Assert.Equal(new CssLength(37), Get("b").Height);
        Assert.Equal(HtmlDisplay.Inline, Get("c").Display);
        Assert.Null(Get("c").Height);
    }

    [Fact]
    public void NamedAndAnonymousQueriesUseNearestEligibleContentWidth()
    {
        using var page = HtmlPage.Parse("""
            <style>
              .outer { container:Board / inline-size; width:540px; box-sizing:border-box; padding:20px }
              .inner { container-name:card; container-type:inline-size; width:240px }
              @container Board (min-width:500px) and (max-inline-size:500px) {
                .inner { @container (240px >= width) { span { width:25cqi; height:17px } } }
              }
              @container (min-width:241px) { span { height:90px!important } }
              @container board (min-width:1px) { span { height:91px!important } }
              @container Board (max-width:499px) { span { height:92px!important } }
              @container card (inline-size > 200px) { .inner { width:120px } }
            </style>
            <div class=outer><div class=inner><span id=in></span></div></div><span id=out></span>
            """);
        var target = page.ComputeElementStyle(page.Document.GetElementById("in")!, new(1000, 400));
        Assert.Equal(new CssLength(60), target.Width);
        Assert.Equal(new CssLength(17), target.Height);
        Assert.Null(page.ComputeElementStyle(page.Document.GetElementById("out")!, new(1000, 400)).Height);
    }

    [Fact]
    public void LayoutAndComputedStyleReevaluateAutoWidthContainerAfterResize()
    {
        using var page = HtmlPage.Parse("""
            <style>
              body { margin:0 }
              .parent { width:50% }
              .box { container-type:inline-size; padding:10px }
              .child { height:10px; width:50cqw }
              @container (max-width:300px) { .child { height:20px; display:grid } }
            </style>
            <div class=parent><div class=box><div id=x class=child></div></div></div>
            """);
        var target = page.Document.GetElementById("x")!;
        var layout = new HtmlLayout();
        foreach (var (viewport, width, height, display) in new[] { (600, 140, 20, "grid"), (1000, 240, 10, "block") })
        {
            var result = layout.Get(page.Document, 0, viewport, (_, _) => new Size(10, 10));
            var box = result.UsedLayout.GetBox(target)!.Value;
            Assert.Equal(width, box.Width);
            Assert.Equal(height, box.Height);
            page.UsedLayout = result.UsedLayout;
            Assert.Equal(display, page.GetComputedStyle(target)["display"]);
        }
    }

    [Fact]
    public void RepeatedParentsDoNotExplodeAndExcessDepthDoesNotLoseFollowingRules()
    {
        var nested = string.Concat(Enumerable.Repeat("&&, &&, && {", 28)) + "width:26px" + new string('}', 28);
        var overLimit = string.Concat(Enumerable.Repeat("& {", 100)) + "width:99px" + new string('}', 100);
        using var page = HtmlPage.Parse($"<style>.a,.b{{{nested}{overLimit} height:42px}} .a{{padding:3px}}</style><div id=x class=a></div>");
        var style = page.ComputeElementStyle(page.Document.GetElementById("x")!, new(900, 600));
        Assert.Equal(new CssLength(26), style.Width);
        Assert.Equal(new CssLength(42), style.Height);
        Assert.Equal(3, style.Padding.Top.Value);
    }
}
