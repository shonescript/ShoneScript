using AngleSharp.Dom;
using ShoneHtml.Layout;

namespace ShoneHtml.Tests;

public sealed class HtmlStyleSheetTests
{
    [Theory]
    [InlineData(JsEngineEnum.ShoneJs)]
    [InlineData(JsEngineEnum.ClearScriptV8)]
    public void ScopedSheetsAndComposedSlotsUpdateWithoutChangingTheLightTree(JsEngineEnum engine)
    {
        var errors = new List<HtmlScriptError>();
        using var page = HtmlPage.Parse("""
            <style>.box { height: 17px; width: 11px; background:red }</style>
            <div id="outside" class="box"></div>
            <div id="host"><template shadowrootmode="open"><style>.box {height: 21px; background:blue}</style><div class="box" id="inside"><slot name="title">fallback</slot><slot></slot></div></template><b slot="title">named</b>default<b slot="none">hidden</b></div>
            <button id="change">change</button><script>
            var host = document.getElementById('host'), root = host.shadowRoot;
            var sheet = new CSSStyleSheet(), inner = root.getElementById('inside');
            sheet.replaceSync('@import "ignore.css"; .box { width:41px }');
            root.adoptedStyleSheets = [sheet];
            var style = getComputedStyle(inner), list = sheet.cssRules;
            document.title = [style.width, style.height, list.length, getComputedStyle(document.getElementById('outside')).width].join('|');
            document.getElementById('change').onclick = function() {
                sheet.replace('.box { width:77px }').then(function(value) { document.title += '|' + (value === sheet) + '|' + style.width; });
            };
            </script>
            """, new() { ScriptEngine = engine, OnScriptError = errors.Add });
        Assert.Empty(errors);
        Assert.Equal("41px|21px|1|11px", page.Title);
        var layout = new HtmlLayout();
        void Verify(double width)
        {
            var items = layout.Get(page.Document, page.Version, 300, static (text, style) => new Size(text.Length * 8, 16), viewportHeight: 200).Items;
            Assert.Equal(width, Assert.Single(items, item => item.Element.Id == "inside" && item.Background is not null).Bounds.Width);
            var text = string.Concat(items.Select(item => item.Text));
            Assert.Contains("named", text);
            Assert.Contains("default", text);
            Assert.DoesNotContain("hidden", text);
            Assert.DoesNotContain("fallback", text);
        }
        Verify(41);
        page.ClickElement(page.Document.GetElementById("change")!);
        Assert.Empty(errors);
        Assert.Equal("41px|21px|1|11px|true|77px", page.Title);
        Verify(77);
    }

    [Theory]
    [InlineData(JsEngineEnum.ShoneJs)]
    [InlineData(JsEngineEnum.ClearScriptV8)]
    public void SheetReplacementAndAdoptionRejectInvalidOwnersAtomically(JsEngineEnum engine)
    {
        var errors = new List<HtmlScriptError>();
        using var page = HtmlPage.Parse("""
            <style>div{width:12px}</style><div></div><script>
            var owned = document.querySelector('style').sheet, constructed = new CSSStyleSheet(), result = [];
            constructed.replaceSync('div { width:22px }'); document.adoptedStyleSheets = [constructed];
            try { owned.replaceSync(''); } catch (e) { result.push(e.name); }
            try { document.adoptedStyleSheets = [owned]; } catch (e) { result.push(e.name); }
            try { document.implementation.createHTMLDocument().adoptedStyleSheets = [constructed]; } catch (e) { result.push(e.name); }
            result.push(document.adoptedStyleSheets[0] === constructed, getComputedStyle(document.querySelector('div')).width);
            document.title = result.join('|');
            owned.replace('').catch(function(e) { document.title += '|' + e.name; });
            </script>
            """, new() { ScriptEngine = engine, OnScriptError = errors.Add });
        Assert.Empty(errors);
        Assert.Equal("NotAllowedError|NotAllowedError|NotAllowedError|true|22px|NotAllowedError", page.Title);
        Assert.Equal(2, page.GetStylesheets().Count);
    }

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

    [Fact]
    public void AdoptedSheetArrayMutationsAreLiveAndRejectDuplicates()
    {
        var errors = new List<HtmlScriptError>();
        using var page = HtmlPage.Parse("""
            <div id="tile"></div><script>
              const sheet = new CSSStyleSheet();
              const sheets = document.adoptedStyleSheets;
              sheet.replaceSync('#tile { width: 19px }');
              sheets.push(sheet);
              const tile = document.getElementById('tile');
              const before = getComputedStyle(tile).width;
              let duplicate;
              try { sheets.push(sheet); } catch (error) { duplicate = error.name; }
              document.title = [before, sheets.length, duplicate, getComputedStyle(tile).width].join('|');
            </script>
            """, new() { ScriptEngine = JsEngineEnum.ShoneJs, OnScriptError = errors.Add });

        Assert.Empty(errors);
        Assert.Equal("19px|1|TypeError|19px", page.Title);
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
