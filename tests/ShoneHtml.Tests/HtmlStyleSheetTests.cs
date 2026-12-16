using AngleSharp.Dom;
using ShoneHtml.Layout;

namespace ShoneHtml.Tests;

public sealed class HtmlStyleSheetTests
{
    [Theory]
    [InlineData(JsEngineEnum.ShoneJs)]
    [InlineData(JsEngineEnum.ClearScriptV8)]
    public void InsertAndDeleteUpdateLiveStyleAndCachedLayout(JsEngineEnum engine)
    {
        var errors = new List<HtmlScriptError>();
        using var page = HtmlPage.Parse("""
            <style id="sheet">#tile { width: 44px; height: 12px; background: red; }</style>
            <div id="tile"></div><button id="change">change</button>
            <script>
              var sheet = document.getElementById('sheet').sheet;
              var list = sheet.cssRules, first = list.item(0);
              var style = getComputedStyle(document.getElementById('tile'));
              document.getElementById('change').onclick = function () {
                if (list.length === 1) sheet.insertRule('#tile { width: 85px; height: 22px; }', 1);
                else sheet.deleteRule(1);
                document.title = [list.length, list[0] === first, style.width, style.getPropertyValue('height')].join('|');
              };
            </script>
            """, new() { ScriptEngine = engine, OnScriptError = errors.Add });
        var layout = new HtmlLayout();
        var button = page.Document.QuerySelector("#change")!;
        HtmlDrawItem Tile() => Assert.Single(layout.Get(page.Document, page.Version, 300,
            static (text, style) => new Size(text.Length * 8, 16), viewportHeight: 200).Items,
            item => item.Element.Id == "tile" && item.Background is not null);
        var before = Tile();
        Assert.Equal(44, before.Bounds.Width);
        page.ClickElement(button);
        Assert.Empty(errors);
        var inserted = Tile();
        Assert.Equal(85, inserted.Bounds.Width);
        Assert.Equal(22, inserted.Bounds.Height);
        Assert.Equal("2|true|85px|22px", page.Title);
        page.ClickElement(button);
        Assert.Empty(errors);
        Assert.Equal(before.Bounds, Tile().Bounds);
        Assert.Equal("1|true|44px|12px", page.Title);
        Assert.DoesNotContain("85px", page.Document.QuerySelector("#sheet")!.TextContent);
    }

    [Theory]
    [InlineData(JsEngineEnum.ShoneJs)]
    [InlineData(JsEngineEnum.ClearScriptV8)]
    public void RuleListIsLiveAndRejectedEditsAreAtomic(JsEngineEnum engine)
    {
        var errors = new List<HtmlScriptError>();
        using var page = HtmlPage.Parse("""
            <body><script>
              var s = document.createElement('style');
              var result = [s.sheet === null];
              document.head.appendChild(s);
              var sheet = s.sheet, list = sheet.cssRules;
              result.push(sheet.ownerNode === s, sheet instanceof CSSStyleSheet);
              result.push(sheet.insertRule('div { color: red }'));
              var first = list[0];
              result.push(sheet.insertRule('@media screen { b { color: blue } }'));
              result.push(first === list.item(1), list.length, list[1].selectorText);
              try { sheet.deleteRule(2); } catch (e) { result.push(e.name); }
              try { sheet.insertRule('a{} b{}'); } catch (e) { result.push(e.name); }
              try { sheet.insertRule('p{}', -1); } catch (e) { result.push(e.name); }
              result.push(list.length, list.item(2) === null, list[2] === undefined);
              sheet.deleteRule(0);
              result.push(first === list[0], s.textContent === '');
              s.textContent = 'p { width: 12px }';
              result.push(s.sheet.cssRules[0].selectorText);
              document.title = result.join('|');
            </script>
            """, new() { ScriptEngine = engine, OnScriptError = errors.Add });
        Assert.Empty(errors);
        Assert.Equal("true|true|true|0|0|true|2|div|IndexSizeError|SyntaxError|IndexSizeError|2|true|true|true|true|p", page.Title);
    }
}
