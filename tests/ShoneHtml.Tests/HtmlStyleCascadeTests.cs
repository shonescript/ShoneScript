// Copyright (c) 2026 Shone
// SPDX-License-Identifier: MIT

using AngleSharp.Html.Parser;

namespace ShoneHtml.Tests;

public sealed class HtmlStyleCascadeTests
{
    private static HtmlStyle Compute(string source)
    {
        using var document = new HtmlParser().ParseDocument(source);
        var styles = new HtmlStyles();
        styles.Update(document, null);
        styles.BeginLayout(840, 640, null, null, null, false);
        try { return styles.ComputeInherited(document.GetElementById("target")!, 16); }
        finally { styles.EndLayout(); }
    }

    [Fact]
    public void CustomPropertiesCascadeBeforeUseAndInheritComputedValues()
    {
        var style = Compute("""
            <style>
              :root { --Alias: var(--base); --base: 23px; --alias: 7px }
              div { font-size: var(--Alias); padding: var(--pad); --pad: var(--alias) !important }
            </style>
            <div id=target style="--base: 41px; --pad: 9px; width:var(--missing, calc(50% - var(--alias) * 2))"></div>
            """);
        Assert.Equal(23, style.Text.FontSize);
        Assert.Equal(7, style.Padding.Left.Value);
        Assert.Equal(186, style.Width!.Value.Resolve(400, 23, 16));
    }

    [Fact]
    public void CyclesAllowOuterFallbackAndDoNotCorruptOtherProperties()
    {
        var style = Compute("""
            <div style="--a:var(--b);--b:var(--a);--d:11px">
              <span id=target style="width:var(--a,var(--d));height:calc((2em + 1rem) / 2)"></span>
            </div>
            """);
        Assert.Equal(11, style.Width!.Value.Value);
        Assert.Equal(28, style.Height!.Value.Resolve(200, 20, 16));
    }

    [Theory]
    [InlineData("150%", 30)]
    [InlineData("1.5em", 30)]
    [InlineData("1.5", 18)]
    public void OnlyUnitlessLineHeightScalesWithChildFontSize(string height, double expected)
    {
        var style = Compute($"""
            <div style='line-height:{height}; font-size:20px; font-family:"Open Sans", serif; font-weight:350'>
              <span id=target style="font-size:12px"></span>
            </div>
            """);
        Assert.Equal(expected, style.LineHeight!.Value.Resolve(500, style.Text.FontSize, 16));
        Assert.Equal(350, style.FontWeight);
        Assert.Equal("Open Sans", style.Text.FontFamily);
        Assert.Equal("\"Open Sans\", serif", style.FontFamilyList);
    }

    [Fact]
    public void FontShorthandExpandsVariablesAndParticipatesInTheLonghandCascade()
    {
        var style = Compute("""
            <style>
              :root { --display: "Display Face", sans-serif }
              h1 { font-size: 36px; font: italic 650 clamp(64px, 12vw, 128px) / 1.25 var(--display); font-weight: 700 }
              h1 { font: 32px / invalid serif }
            </style>
            <h1 id=target>Heading</h1>
            """);
        Assert.Equal(100.8, style.Text.FontSize, 6);
        Assert.Equal(700, style.FontWeight);
        Assert.True(style.Text.Italic);
        Assert.True(style.UnitlessLineHeight);
        Assert.Equal(1.25, style.LineHeight!.Value.Value);
        Assert.Equal("Display Face", style.Text.FontFamily);
        Assert.Equal("\"Display Face\", sans-serif", style.FontFamilyList);
    }

    [Fact]
    public void FontShorthandResetsInheritedWeightStyleAndLineHeight()
    {
        var style = Compute("""
            <div style="font: italic bold 20px/2 serif">
              <span id=target style="font: 13px 'A/B', monospace">Code</span>
            </div>
            """);
        Assert.Equal(13, style.Text.FontSize);
        Assert.Equal(400, style.FontWeight);
        Assert.False(style.Text.Italic);
        Assert.Null(style.LineHeight);
        Assert.Equal("A/B", style.Text.FontFamily);
    }

    [Fact]
    public void SideDeclarationsOverrideOnlyTheirOwnTableCellDefaults()
    {
        var style = Compute("""
            <table border=1 cellpadding=6 cellspacing=7 style="border-collapse:collapse">
              <tr><th id=target style="border-width:2px 4px 5px; border-right:none; padding-top:9px">A</th></tr>
            </table>
            """);
        Assert.True(style.BorderCollapse);
        Assert.Equal(7, style.BorderSpacingX.Value);
        Assert.Equal(new CssEdges(new(2), default, new(5), new(4)), style.BorderWidths);
        Assert.Equal(new CssEdges(new(9), new(6), new(6), new(6)), style.Padding);
        Assert.Equal(HtmlVerticalAlign.Middle, style.VerticalAlign);
    }
}
