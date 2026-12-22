namespace ShoneHtml.Tests;

public sealed class HtmlCssRuleMutationTests
{
    [Fact]
    public void EquivalentWritesDoNotPublishOrRewriteTheOriginalRule()
    {
        List<HtmlScriptError> errors = [];
        using var page = HtmlPage.Parse("""
            <style>#x{WIDTH:12px;--Case:blue!important}</style><div id="x"></div>
            <script>
              const rule = document.styleSheets[0].cssRules[0], d = rule.style;
              document.getElementById('x').onclick = function() {
                d.width = ' 12px ';
                d.setProperty('--Case', 'blue', 'IMPORTANT');
                d.removeProperty('--case');
                d.setProperty('width', '13px', 'invalid');
                if (rule.cssText !== '#x{WIDTH:12px;--Case:blue!important}') throw Error('rewritten');
              };
            </script>
            """, new() { ScriptEngine = JsEngineEnum.ShoneJs, OnScriptError = errors.Add });
        var revision = (page.StyleRevision, page.LayoutRevision);
        page.DispatchEvent(page.Document.GetElementById("x")!, "click");
        Assert.Empty(errors);
        Assert.Equal(revision, (page.StyleRevision, page.LayoutRevision));
        Assert.Equal("#x{WIDTH:12px;--Case:blue!important}", Assert.Single(page.GetStylesheets()).CssText);
    }

    [Theory]
    [InlineData(JsEngineEnum.ShoneJs)]
    [InlineData(JsEngineEnum.Jaunt)]
    [InlineData(JsEngineEnum.ClearScriptV8)]
    public void BurstWritesAndPriorityChangesAreVisibleBeforeTheCallbackReturns(JsEngineEnum engine)
    {
        List<HtmlScriptError> errors = [];
        using var page = HtmlPage.Parse("""
            <style>#x{width:10px} #x{width:11px}</style><div id="x"></div>
            <script>
              const owner = document.querySelector('style'), rule = owner.sheet.cssRules[0], d = rule.style;
              const live = getComputedStyle(document.getElementById('x')), result = [live.width];
              for (let i = 1; i <= 80; i++) d.setProperty('--K' + i, i + 'px');
              d.setProperty('WIDTH', '20px', 'important');
              result.push(d.length, d.item(80), d.getPropertyValue('--K40'), live.width, d.getPropertyPriority('width'));
              d.width = '20px';
              result.push(live.width, d.getPropertyPriority('width') === '', d.removeProperty('--K1'));
              d.setProperty('--new', 'ok');
              result.push(d.item(80), d.item(1), rule.cssText === '#x { ' + d.cssText + ' }', owner.textContent);
              document.title = result.join('|');
            </script>
            """, new() { ScriptEngine = engine, OnScriptError = errors.Add });
        Assert.Empty(errors);
        Assert.Equal("11px|81|--K80|40px|20px|important|11px|true|1px|--new|--K2|true|#x{width:10px} #x{width:11px}", page.Title);
        Assert.EndsWith("--K80: 80px; --new: ok; }\n#x{width:11px}", Assert.Single(page.GetStylesheets()).CssText);
    }

    [Fact]
    public void ShiftedRulesKeepTheirIdentityButDetachedEditsCannotOverwriteNewText()
    {
        List<HtmlScriptError> errors = [];
        using var page = HtmlPage.Parse("""
            <style>#x{width:10px}</style><div id="x"></div>
            <script>
              const owner = document.querySelector('style'), sheet = owner.sheet, list = sheet.cssRules;
              const first = list[0], live = getComputedStyle(document.getElementById('x'));
              first.style.width = '20px';
              sheet.insertRule('b{}', 0);
              first.style.width = '21px';
              const result = [first === list[1], live.width];
              const removed = list[0];
              sheet.deleteRule(0);
              first.style.width = '22px';
              removed.cssText = '#x{width:99px}';
              result.push(first === list[0], live.width);
              first.style.width = '23px';
              owner.textContent = '#x{width:31px}';
              first.style.width = '99px';
              const replacement = list[0];
              result.push(first !== replacement, live.width, replacement.style.width);
              replacement.style.width = '32px';
              owner.firstChild.data = '#x{width:41px}';
              replacement.style.width = '98px';
              result.push(live.width, list[0].style.width);
              document.title = result.join('|');
            </script>
            """, new() { ScriptEngine = JsEngineEnum.ShoneJs, OnScriptError = errors.Add });
        Assert.Empty(errors);
        Assert.Equal("true|21px|true|22px|true|31px|31px|41px|41px", page.Title);
        Assert.Equal("#x{width:41px}", Assert.Single(page.GetStylesheets()).CssText);
    }

    [Fact]
    public void ConstructedSheetResetsDeclarationCachesOnTextAndRuleReplacement()
    {
        List<HtmlScriptError> errors = [];
        using var page = HtmlPage.Parse("""
            <div id="x"></div><script>
              const sheet = new CSSStyleSheet();
              sheet.replaceSync('#x{}');
              document.adoptedStyleSheets = [sheet];
              const rule = sheet.cssRules[0], d = rule.style, live = getComputedStyle(document.getElementById('x'));
              d.width = '20px';
              const result = [live.width, rule.cssText, d.cssText];
              d.cssText = 'height: 21px; --quoted: "a;b"';
              d.width = '22px';
              result.push(d.length, d.getPropertyValue('--quoted'), live.width);
              rule.cssText = 'b { width: 30px }';
              result.push(d.length, d.width);
              rule.selectorText = '#x';
              d.width = '31px';
              result.push(live.width, rule.selectorText);
              sheet.replaceSync('#x{width:40px}');
              d.width = '99px';
              result.push(live.width, rule !== sheet.cssRules[0]);
              sheet.cssRules[0].style.width = '41px';
              document.title = result.join('|');
            </script>
            """, new() { ScriptEngine = JsEngineEnum.ShoneJs, OnScriptError = errors.Add });
        Assert.Empty(errors);
        Assert.Equal("20px|#x { width: 20px; }|width: 20px;|3|\"a;b\"|22px|1|30px|31px|#x|40px|true", page.Title);
        Assert.Equal("#x { width: 41px; }", Assert.Single(page.GetStylesheets()).CssText);
    }

    [Fact]
    public async Task Utf8BudgetIsCheckedBeforePublishingOrMutatingCachedDeclarations()
    {
        List<HtmlScriptError> errors = [];
        using var browser = new HtmlBrowser(new HtmlBrowserOptions
        {
            ScriptMode = HtmlBrowserScriptMode.TrustedInProcess, MaximumResponseBytes = 2048,
            ScriptOptions = new() { ScriptEngine = JsEngineEnum.ShoneJs, OnScriptError = errors.Add }
        });
        await browser.LoadHtmlAsync("""
            <style>#x{}</style><script>
              const d = document.styleSheets[0].cssRules[0].style, result = [];
              // 2024 UTF-8 bytes plus 24 bytes of selector, name, punctuation and priority.
              const value = '字'.repeat(674) + 'ok';
              d.setProperty('--a', value, 'important');
              try { d.setProperty('--a', value + '!', 'important'); } catch (e) { result.push(e.name); }
              result.push(d.getPropertyValue('--a') === value, d.getPropertyPriority('--a'));
              d.setProperty('--a', value);
              d.setProperty('--b', '1234');
              try { d.setProperty('--b', '12345'); } catch (e) { result.push(e.name); }
              result.push(d.getPropertyValue('--b'));
              document.title = result.join('|');
            </script>
            """);
        Assert.Empty(errors);
        Assert.Equal("TypeError|true|important|TypeError|1234", browser.Page!.Title);
        Assert.Equal(2048, System.Text.Encoding.UTF8.GetByteCount(Assert.Single(browser.Page.GetStylesheets()).CssText));
    }
}
