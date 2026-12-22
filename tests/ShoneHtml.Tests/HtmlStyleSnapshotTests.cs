// Copyright (c) 2026 Shone
// SPDX-License-Identifier: MIT

using AngleSharp.Dom;
using AngleSharp.Html.Parser;

namespace ShoneHtml.Tests;

public sealed class HtmlStyleSnapshotTests
{
    [Fact]
    public void InheritedSnapshotsRespectMediaFocusAndSiblingSelectorsAcrossPasses()
    {
        using var document = new HtmlParser().ParseDocument("""
            <style>
              html { font-size: 12px }
              @media (min-width: 600px) { html { font-size: 21px } }
              #row .first + .second > .label { font-size: 2rem }
              #row:focus-within .second { --step: 33px }
              .second .label { width: var(--step, 7px) }
            </style>
            <section id=row><div class=first></div><div class=second>
              <span class=label id=a></span><span class=label id=b></span>
            </div></section>
            """);
        var styles = new HtmlStyles();
        styles.Update(document, null);
        var a = document.GetElementById("a")!;
        var b = document.GetElementById("b")!;
        (double Font, double Width) Read(IElement target, int width, IElement? focus = null)
        {
            styles.BeginLayout(width, 480, focus, null, null);
            try
            {
                var style = styles.ComputeInherited(target, 16);
                return (style.Text.FontSize, style.Width!.Value.Value);
            }
            finally { styles.EndLayout(); }
        }
        Assert.Equal((24d, 7d), Read(a, 500));
        Assert.Equal((24d, 7d), Read(b, 500));
        Assert.Equal((42d, 7d), Read(a, 700));
        Assert.Equal((42d, 33d), Read(b, 700, a));
        document.QuerySelector(".first")!.ClassName = "changed";
        styles.Update(document, null);
        Assert.Equal((21d, 33d), Read(b, 700, a));
        Assert.Equal((21d, 7d), Read(a, 700));
    }

    [Fact]
    public void ReplacingOneSheetPreservesSourceOrderAndInvalidatesAncestorStyles()
    {
        using var page = HtmlPage.Parse("""
            <style id=first>main { --val:11px }</style>
            <style>main { --val:22px } main span { width:var(--val) }</style>
            <main><span id=x></span></main>
            """);
        var target = page.Document.GetElementById("x")!;
        var first = page.Document.GetElementById("first")!;
        string Read()
        {
            page.UsedLayout = new();
            return page.GetScriptStyle(target)["width"];
        }
        Assert.Equal("22px", Read());
        first.TextContent = "a{} b{color:red} div{color:red} main{--val:33px}";
        page.MarkDirty();
        Assert.Equal("22px", Read());
        first.TextContent = "main{--val:44px!important}";
        page.MarkDirty();
        Assert.Equal("44px", Read());
        first.Remove();
        page.MarkDirty();
        Assert.Equal("22px", Read());
        target.ParentElement!.SetAttribute("style", "--val:55px");
        Assert.Equal("55px", page.GetComputedStyle(target)["width"]);
    }

    [Fact]
    public void DetachedTreeConstructionDoesNotDiscardPublishedBoxes()
    {
        List<string> log = [];
        using var page = HtmlPage.Parse("""
            <main style="width:12px"></main>
            <script>
              const main = document.querySelector('main'), box = document.createElement('div');
              main.addEventListener('prepare', () => {
                box.innerHTML = '<span>one</span>';
                box.style.fontSize = '13px';
                const saved = getComputedStyle(box.firstChild);
                console.log(saved.fontSize);
                box.style.fontSize = '17px';
                console.log(saved.fontSize);
                main.style.width = '12px';
                main.style.removeProperty('height');
              });
              main.addEventListener('insert', () => main.appendChild(box));
            </script>
            """, new() { ScriptEngine = JsEngineEnum.Jaunt, OnConsoleOutput = (_, message) => log.Add(message) });
        var main = page.Document.QuerySelector("main")!;
        var boxes = new Dictionary<IElement, HtmlDomRect> { [main] = new(0, 0, 12, 10) };
        page.LayoutBoxes = boxes;
        page.UsedLayout = new();
        var revision = page.LayoutRevision;
        page.DispatchEvent(main, "prepare");
        Assert.Equal(new[] { "13px", "17px" }, log);
        Assert.Equal(revision, page.LayoutRevision);
        Assert.Same(boxes, page.LayoutBoxes);
        page.DispatchEvent(main, "insert");
        Assert.True(page.LayoutRevision > revision);
        Assert.Null(page.LayoutBoxes);
    }
}
