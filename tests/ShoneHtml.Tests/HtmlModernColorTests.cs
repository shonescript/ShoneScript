// Copyright (c) 2026 Shone
// SPDX-License-Identifier: MIT

using ShoneHtml.Layout;

namespace ShoneHtml.Tests;

public sealed class HtmlModernColorTests
{
    [Theory]
    [InlineData("oklab(50% 0 0 / 50%)", 128, 99, 99, 99)]
    [InlineData("OKLCH(62.7955% .25768 29.234deg / .25)", 64, 255, 0, 0)]
    [InlineData("color-mix(in oklab, red, blue)", 255, 140, 83, 162)]
    [InlineData("color-mix(in srgb, red, blue)", 255, 128, 0, 128)]
    [InlineData("color-mix(in srgb-linear, black, white)", 255, 188, 188, 188)]
    [InlineData("color-mix(in srgb, red 20%, blue 20%)", 102, 128, 0, 128)]
    [InlineData("color-mix(in srgb, red 75%, blue 75%)", 255, 128, 0, 128)]
    [InlineData("color-mix(in oklab, oklch(100% 0 0) 25%, transparent)", 64, 255, 255, 255)]
    [InlineData("color-mix(in srgb, color-mix(in srgb, #f00, rgb(0, 0, 255)), white)", 255, 191, 128, 191)]
    public void ModernColorsResolveToSrgbOnce(string value, byte a, byte r, byte g, byte b)
    {
        Assert.True(HtmlStyles.TryColor(value, out var color));
        Assert.Equal(HtmlColor.FromArgb(a, r, g, b), color);
        Assert.True(HtmlStyles.SupportsDeclaration("color", value));
    }

    [Theory]
    [InlineData("oklab(50%, 0, 0)")]
    [InlineData("oklch(.4 .2 90px)")]
    [InlineData("oklab(.5 0 0")]
    [InlineData("color-mix(in oklab, red, oklab(.2 0 0)")]
    [InlineData("color-mix(in unknown, red, blue)")]
    [InlineData("color-mix(in srgb, red 0%, blue 0%)")]
    [InlineData("color-mix(in oklab, red -5%, blue)")]
    [InlineData("color-mix(in srgb, red, bogus)")]
    public void MalformedColorsFailParsingAndFeatureQueries(string value)
    {
        Assert.False(HtmlStyles.TryColor(value, out _));
        Assert.False(HtmlStyles.SupportsDeclaration("background-color", value));
    }

    [Fact]
    public void EffectsAndBorderShorthandsUseTheFinalTextColor()
    {
        Assert.True(HtmlStyles.SupportsDeclaration("border-color", "oklab(.5 0 0) color-mix(in srgb, currentColor, blue)"));
        Assert.False(HtmlStyles.SupportsDeclaration("border-color", "red blue red blue red"));
        Assert.True(HtmlStyles.SupportsDeclaration("border", "1px solid color-mix(in srgb, currentColor, blue)"));
        using var page = HtmlPage.Parse("""
            <div id="tile" style="--mix:color-mix(in srgb, currentColor, blue);border:1px solid var(--mix);
                outline:1px solid var(--mix);text-decoration:underline var(--mix);box-shadow:1px 2px var(--mix);
                text-shadow:1px 2px var(--mix);color:red">test</div>
            <script>
              var style = getComputedStyle(document.getElementById('tile'));
              document.title = [style.borderTopColor, style.outlineColor, style.textDecorationColor,
                style.boxShadow, style.textShadow].join('|');
            </script>
            """, new() { ScriptEngine = JsEngineEnum.ShoneJs });
        const string purple = "rgb(128, 0, 128)";
        Assert.Equal($"{purple}|{purple}|{purple}|{purple} 1px 2px 0px 0px|{purple} 1px 2px 0px", page.Title);
    }

    [Theory]
    [InlineData(JsEngineEnum.ShoneJs)]
    [InlineData(JsEngineEnum.ClearScriptV8)]
    public void SupportsAndPaintingUseTheSameCascadedColors(JsEngineEnum engine)
    {
        var errors = new List<HtmlScriptError>();
        using var page = HtmlPage.Parse("""
            <style>
              body { color: red }
              #tile { background: black; border: 2px solid blue; color: green }
              @supports (color: color-mix(in oklab, currentColor, transparent)) {
                #tile {
                  background: color-mix(in oklab, currentColor 50%, transparent);
                  border-color: color-mix(in srgb, currentColor, white);
                  color: color-mix(in srgb, currentColor, var(--other)) !important;
                  --other: #00f;
                }
              }
              @supports (color: color-mix(in invalid, red, blue)) { #tile { background: red } }
            </style>
            <div id="tile" style="color: black">test</div>
            <script>
              var s = getComputedStyle(document.getElementById('tile'));
              document.title = [CSS.supports('color', 'oklab(.5 0 0)'),
                CSS.supports('(background-color: oklch(50% .15 120 / .2))'),
                CSS.supports('background', 'color-mix(in oklab, currentColor, transparent)'),
                CSS.supports('border-top-color', 'color-mix(in srgb, red, blue)'),
                CSS.supports('color', 'color-mix(in bogus, blue, red)'),
                s.color, s.backgroundColor, s.borderTopColor].join('|');
            </script>
            """, new() { ScriptEngine = engine, OnScriptError = errors.Add });
        Assert.Empty(errors);
        Assert.Equal("true|true|true|true|false|rgb(128, 0, 128)|rgba(128, 0, 128, 0.5)|rgb(192, 128, 192)", page.Title);
        var items = new HtmlLayout().Get(page.Document, page.Version, 300,
            static (text, style) => new Size(text.Length * 8, 16), viewportHeight: 200).Items;
        var tile = Assert.Single(items, item => item.Element.Id == "tile" && item.Background is not null);
        Assert.Equal(HtmlColor.FromArgb(128, 128, 0, 128), tile.Background);
        Assert.Equal(HtmlColor.FromRgb(192, 128, 192), tile.BorderColor);
        Assert.Equal(HtmlColor.FromRgb(128, 0, 128), Assert.Single(items, item => item.Text == "test").TextStyle.Color);
    }
}
