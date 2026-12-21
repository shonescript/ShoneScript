using View = ShoneHtml.AwAUI.Tests.InlineSvgTests.View;

namespace ShoneHtml.AwAUI.Tests;

public sealed class InlineSvgIconTests
{
    [Theory]
    [InlineData("href", "")]
    [InlineData("xlink:href", "width='100%' height='100%'")]
    public void LargeSymbolUsesInstanceViewport(string href, string size)
    {
        using var view = new View($"""
            <svg style='display:none'><symbol id='icon' viewBox='0 0 1024 1024'>
              <path d='M256 256H768V768H256Z' fill='currentColor'/>
            </symbol></svg>
            <svg width='24' height='24' style='color:#008080'><use {href}='#icon' {size}/></svg>
            """);
        Assert.Equal("008080FF", view.Pixel(12, 12));
        Assert.Equal("FFFFFFFF", view.Pixel(3, 3));
    }

    [Fact]
    public void StylesheetPaintReachesSymbolInAnotherRoot()
    {
        using var view = new View("""
            <style>.icon { width:1em; height:1em; fill:currentColor }</style>
            <div style='display:flex;color:#bb3355;font-size:24px'>
              <svg class='icon' fill='none'><use href='#logo'/></svg>
            </div>
            <svg width='0' height='0'><symbol id='logo' viewBox='0 0 24 24'>
              <use xlink:href='#shape'/></symbol><path id='shape' d='M0 0H24V24H0Z'/></svg>
            """);
        var icon = Assert.Single(view.Surface.LastLayout!.Items, item => item.Element.ClassList.Contains("icon"));
        Assert.Equal(24, icon.ImageBounds!.Value.Width);
        Assert.Equal(24, icon.ImageBounds.Value.Height);
        Assert.Null(view.Page.GetImageSnapshot(icon.Element));
        Assert.Equal("BB3355FF", view.Pixel(12, 12));
        Assert.Equal(1, view.Surface.LastInlineSvgPainted);
    }

    [Fact]
    public void CssPaintResolvesVariablesAndUpdatesWithoutSizeOrColorChange()
    {
        using var view = new View("""
            <style>.mark path { stroke:var(--ink); stroke-width:6 }</style>
            <div id='parent' style='--ink:#ff0000'><svg class='mark' width='24' height='24'>
              <path d='M0 12H24'/></svg></div>
            """);
        Assert.Equal("FF0000FF", view.Pixel(12, 12));
        view.Page.Document.GetElementById("parent")!.SetAttribute("style", "--ink:#0000ff");
        view.Surface.InvalidateLayout();
        view.Render();
        Assert.Equal("0000FFFF", view.Pixel(12, 12));
        Assert.Equal(1, view.Surface.LastInlineSvgPainted);
    }

    [Fact]
    public void CountsOnlySubmittedArtworkPerPaintIncludingCacheHits()
    {
        using var view = new View("""
            <svg width='20' height='20'><use href='#missing'/></svg><svg width='20' height='20'>
              <symbol id='badge' viewBox='0 0 20 20'><path fill='red' d='M0 0H20V20H0Z'/></symbol>
            </svg><svg width='20' height='20'><use href='outside.svg#badge'/></svg><svg width='20' height='20'>
              <use href=' #badge '/></svg><svg width='20' height='20'><circle cx='10' cy='10' r='8' fill='blue'/></svg>
            <div style='height:400px'></div>
            """);
        Assert.Equal("FFFFFFFF", view.Pixel(50, 10));
        Assert.Equal("FF0000FF", view.Pixel(70, 10));
        Assert.Equal("0000FFFF", view.Pixel(90, 10));
        Assert.Equal(5, view.Surface.LastInlineSvgVisible);
        Assert.Equal(2, view.Surface.LastInlineSvgUnresolvedUses);
        Assert.Equal(2, view.Surface.LastInlineSvgPainted);
        view.Surface.SetScrollOffset(0, 5);
        view.Render();
        Assert.Equal(5, view.Surface.LastInlineSvgVisible);
        Assert.Equal(2, view.Surface.LastInlineSvgUnresolvedUses);
        Assert.Equal(2, view.Surface.LastInlineSvgPainted);
        view.Surface.SetScrollOffset(0, 100);
        view.Render();
        Assert.Equal(0, view.Surface.LastInlineSvgVisible);
        Assert.Equal(0, view.Surface.LastInlineSvgUnresolvedUses);
        Assert.Equal(0, view.Surface.LastInlineSvgPainted);
        Assert.Empty(view.Page.ResourceFailures);
    }

    [Fact]
    public void MissingUseIsCountedPerReferenceEvenWhenOtherArtworkPaints()
    {
        using var view = new View("""
            <div id='html'></div>
            <svg style='display:none'><symbol id='symbol'><use href='#missing'/></symbol></svg>
            <svg width='20' height='20'><use href='#symbol'/><use href='#missing'/><use href='#html'/>
              <use href='#shape'/><path id='shape' d='M0 0H20V20H0Z' fill='blue'/></svg>
            <div style='height:400px'></div>
            <svg width='20' height='20'><use href='#offscreen'/></svg>
            """);
        Assert.Equal("0000FFFF", view.Pixel(10, 10));
        Assert.Equal(1, view.Surface.LastInlineSvgVisible);
        Assert.Equal(3, view.Surface.LastInlineSvgUnresolvedUses);
        Assert.Equal(1, view.Surface.LastInlineSvgPainted);
    }

    [Fact]
    public void SymbolPaintServerOutsideSymbolIsIncluded()
    {
        using var view = new View("""
            <svg style='display:none'><defs>
              <linearGradient id='ink'><stop offset='0' stop-color='red'/><stop offset='1' stop-color='red'/></linearGradient>
              <symbol id='logo' viewBox='0 0 24 24'><path fill='url(#ink)' d='M0 0H24V24H0Z'/></symbol>
            </defs></svg>
            <svg width='24' height='24'><use href='#logo'/></svg>
            """);
        Assert.Equal("FF0000FF", view.Pixel(12, 12));
    }
}
