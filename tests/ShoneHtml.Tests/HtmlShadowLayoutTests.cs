using ShoneHtml.Layout;

namespace ShoneHtml.Tests;

public sealed class HtmlShadowLayoutTests
{
    [Fact]
    public void HostRulesSizeWrappingFlexCardsInsideTheShadowTree()
    {
        using var page = HtmlPage.Parse("""
            <style>body { margin: 0; }</style>
            <article-strip data-mode="rows">
              <template shadowrootmode="open">
                <style>
                  :host { display: flex; width: 1238px; --unit-width: 300px; --gutter: 12;
                          gap: calc(var(--gutter) * 1px); }
                  :host([data-mode="rows"]) { flex-wrap: wrap; }
                  :host > .card { width: var(--unit-width); height: 304px; }
                  :host([data-mode="rows"]) > .wide { width: calc(var(--unit-width) * 2 + 12px); }
                  :host([data-mode="rows"]) .copy { width: 50%; height: 20px; }
                  :host([data-mode="other"]) .copy { width: 1px; }
                </style>
                <div class="card wide" id="lead"></div><div class="card" id="second"><div class="copy" id="copy"></div></div>
                <div class="card" id="third"></div><div class="card" id="next"></div>
              </template>
            </article-strip>
            """);
        var layout = LayoutPage(page);

        Assert.Equal(new Rect(0, 0, 612, 304), Box(layout, "lead"));
        Assert.Equal(new Rect(624, 0, 300, 304), Box(layout, "second"));
        Assert.Equal(new Rect(624, 0, 150, 20), Box(layout, "copy"));
        Assert.Equal(new Rect(936, 0, 300, 304), Box(layout, "third"));
        Assert.Equal(new Rect(0, 316, 300, 304), Box(layout, "next"));
    }

    [Fact]
    public void SharedShadowStylesDoNotEscapeTheirHostAndHonorEncapsulationPriority()
    {
        const string contents = """
            <style>
              :host { display: block; width: 100px; }
              :host([data-on]) { height: 30px !important; }
              :host nav > .entry { width: 17px; height: 4px; }
              .outer nav > .entry { width: 87px; }
              :host(:not([data-on])) nav > .entry { width: 24px; }
            </style>
            <nav><div class="entry" id="copy"></div></nav>
            """;
        using var page = HtmlPage.Parse($$"""
            <style>body { margin: 0; } .outer { width: 200px; height: 20px !important; } :host { height: 99px !important; }</style>
            <example-box id="first" class="outer" data-on><template shadowrootmode="open">{{contents}}</template></example-box>
            <example-box id="second" class="outer"><template shadowrootmode="open">{{contents}}</template></example-box>
            """);
        var layout = LayoutPage(page);

        Assert.Equal(new Rect(0, 0, 200, 30), Box(layout, "first"));
        Assert.Equal(new Rect(0, 30, 200, 20), Box(layout, "second"));
        Assert.Equal([17, 24], layout.Items.Where(item => item.Element.Id == "copy" && item.Text is null).Select(item => item.Bounds.Width));
    }

    [Fact]
    public void DefaultShadowSlotParticipatesInFlexThroughItsAssignedChildren()
    {
        using var page = HtmlPage.Parse("""
            <style>body { margin: 0; } .item { width: 28px; height: 13px; }</style>
            <slot-layout>
              <template shadowrootmode="open"><style>:host { display: flex; gap: 7px; }</style><slot></slot></template>
              <div class="item" id="first"></div><div class="item" id="second"></div>
            </slot-layout>
            """);
        var layout = LayoutPage(page);
        Assert.Equal(new Rect(0, 0, 28, 13), Box(layout, "first"));
        Assert.Equal(new Rect(35, 0, 28, 13), Box(layout, "second"));
    }

    private static HtmlLayoutResult LayoutPage(HtmlPage page) => new HtmlLayout().Get(page.Document, page.Version,
        1280, static (text, style) => new Size(text.Length * style.FontSize / 2, style.FontSize), viewportHeight: 900);

    private static Rect Box(HtmlLayoutResult layout, string id) => Assert.Single(layout.Items,
        item => item.Element.Id == id && item.Text is null).Bounds;
}
