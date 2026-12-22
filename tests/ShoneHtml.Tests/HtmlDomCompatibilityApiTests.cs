using Response = ShoneHtml.Tests.BrowserHttpFixture.Response;

namespace ShoneHtml.Tests;

public sealed class HtmlDomCompatibilityApiTests
{
    [Theory]
    [InlineData(JsEngineEnum.Jaunt)]
    [InlineData(JsEngineEnum.ShoneJs)]
    [InlineData(JsEngineEnum.ClearScriptV8)]
    public void MouseConstructorPreservesInitAndDispatchesTheSameEvent(JsEngineEnum engine) => Run(engine, """
        const target = document.querySelector('div');
        const ev = new MouseEvent('click', {bubbles:true, cancelable:true, composed:true, view:window,
            detail:2, screenX:30, screenY:40, clientX:10, clientY:20, button:2, buttons:4,
            ctrlKey:true, shiftKey:true, relatedTarget:document.body});
        const result = [ev instanceof MouseEvent, ev instanceof Event, ev.isTrusted, ev.view === window,
            ev.relatedTarget === document.body, ev.composed, ev.detail, ev.screenX, ev.screenY,
            ev.clientX, ev.clientY, ev.x, ev.y, ev.button, ev.buttons, ev.ctrlKey, ev.shiftKey,
            ev.altKey, ev.metaKey, ev.getModifierState('Control')];
        document.body.addEventListener('click', function(e) {
            result.push(e === ev, e.target === target, e.type, e.bubbles, e.cancelable);
            e.preventDefault();
        });
        result.push(target.dispatchEvent(ev), ev.defaultPrevented);
        const empty = new MouseEvent('move');
        result.push(empty.clientX, empty.buttons, empty.view === null, empty.relatedTarget === null, empty.bubbles);
        document.title = result.join('|');
        """, "true|true|false|true|true|true|2|30|40|10|20|10|20|2|4|true|true|false|false|true|true|true|click|true|true|false|true|0|0|true|true|false");

    [Theory]
    [InlineData(JsEngineEnum.Jaunt)]
    [InlineData(JsEngineEnum.ShoneJs)]
    [InlineData(JsEngineEnum.ClearScriptV8)]
    public void LegacyMouseEventCanBeInitializedAndReused(JsEngineEnum engine) => Run(engine, """
        const ev = document.createEvent('MouseEvents');
        const result = [ev instanceof MouseEvent, ev instanceof Event, ev.type, ev.clientX,
            document.createEvent('mouseevent') instanceof MouseEvent, document.createEvent('Events') instanceof Event];
        ev.initMouseEvent('mousedown', true, true, window, 3, 4, 5, 6, 7, true, false, true, false, 1, document.body);
        document.body.addEventListener('mousedown', function(e) {
            e.initMouseEvent('ignored');
            result.push(e.type, e.view === window, e.detail, e.screenX, e.screenY, e.clientX, e.clientY,
                e.ctrlKey, e.altKey, e.shiftKey, e.metaKey, e.button, e.relatedTarget === document.body);
            e.preventDefault();
        });
        result.push(document.querySelector('div').dispatchEvent(ev));
        ev.initMouseEvent('mouseup');
        result.push(ev.type, ev.defaultPrevented, ev.target === null, ev.clientX, ev.view === null);
        document.title = result.join('|');
        """, "true|true||0|true|true|mousedown|true|3|4|5|6|7|true|false|true|false|1|true|false|mouseup|false|true|0|true");

    [Theory]
    [InlineData(JsEngineEnum.Jaunt)]
    [InlineData(JsEngineEnum.ShoneJs)]
    [InlineData(JsEngineEnum.ClearScriptV8)]
    public void DocumentStyleSheetsAreLiveAndShareTheElementsCssom(JsEngineEnum engine) => Run(engine, """
        const list = document.styleSheets, first = document.querySelector('style');
        const result = [list === document.styleSheets, list instanceof StyleSheetList, list.length,
            list.item(0) === first.sheet, list[0] === first.sheet, list[0].ownerNode === first,
            list.item(1) === null, list[1] === undefined, list[0].cssRules[0].selectorText];
        const second = document.createElement('style');
        document.head.appendChild(second);
        const div = document.querySelector('div');
        list[1].insertRule('div { width: 55px }');
        result.push(list.length, [...list][1] === second.sheet, getComputedStyle(div).width);
        result.push(list[1] instanceof CSSStyleSheet, list[1].cssRules instanceof CSSRuleList,
            [...list[1].cssRules][0] === second.sheet.cssRules.item(0));
        list[1].cssRules[0].style.width = '66px';
        result.push(getComputedStyle(div).width);
        second.sheet.deleteRule(0);
        result.push(list[1].cssRules.length, getComputedStyle(div).width);
        first.remove();
        result.push(list.length, list[0] === second.sheet, list[1] === undefined);
        document.title = result.join('|');
        """, "true|true|1|true|true|true|true|true|div|2|true|55px|true|true|true|66px|0|11px|1|true|true");

    [Theory]
    [InlineData(JsEngineEnum.Jaunt)]
    [InlineData(JsEngineEnum.ShoneJs)]
    [InlineData(JsEngineEnum.ClearScriptV8)]
    public void InnerHtmlSetterCanBeWrappedAndRestored(JsEngineEnum engine) => Run(engine, """
        const target = document.querySelector('div');
        const proto = Element.prototype;
        const original = Object.getOwnPropertyDescriptor(proto, 'innerHTML');
        let calls = 0;
        Object.defineProperty(proto, 'innerHTML', {
            configurable:true, get:original.get,
            set:function(value) { calls++; original.set.call(this, '<b>' + value + '</b>'); }
        });
        target.innerHTML = 'one';
        const next = document.createElement('div');
        next.innerHTML = 'two';
        const before = target.innerHTML;
        Object.defineProperty(proto, 'innerHTML', original);
        target.innerHTML = 'three';
        document.title = [original.configurable, calls, before, next.firstChild.textContent, target.innerHTML].join('|');
        """, "true|2|<b>one</b>|two|three");

    [Fact]
    public async Task LinkedSheetsKeepDomOrderAndDoNotExposeCrossOriginRules()
    {
        await using var foreign = new BrowserHttpFixture(_ => Response.Text("div { height: 2px }", "text/css"));
        await using var server = new BrowserHttpFixture(request => request.Target == "/" ? Response.Text($$"""
            <style>div { width: 11px }</style><link rel="stylesheet" href="/local.css">
            <link rel="stylesheet" href="{{foreign.Root}}"><div></div><script>
              const list = document.styleSheets, link = document.querySelector('link');
              const result = [list.length, link.sheet === list[1], list[1].href === link.href, list[1].cssRules.length];
              list[1].insertRule('div { width: 54px }', 1);
              result.push(getComputedStyle(document.querySelector('div')).width);
              try { list[2].cssRules; } catch (e) { result.push(e.name); }
              try { list[2].insertRule('div {}'); } catch (e) { result.push(e.name); }
              document.title = result.join('|');
            </script>
            """) : Response.Text("div { width: 22px }", "text/css"));
        List<HtmlScriptError> errors = [];
        using var browser = new HtmlBrowser(new()
        {
            ScriptMode = HtmlBrowserScriptMode.TrustedInProcess,
            ScriptOptions = new() { ScriptEngine = JsEngineEnum.Jaunt, OnScriptError = errors.Add }
        });
        await browser.NavigateAsync(server.Root);
        Assert.Empty(errors);
        Assert.Equal("3|true|true|1|54px|SecurityError|SecurityError", browser.Page!.Title);
    }

    [Fact]
    public async Task JauntReportsLoadSelfInsertionWithoutTreatingItAsANavigationFailure()
    {
        List<HtmlScriptError> errors = [];
        using var browser = new HtmlBrowser(new()
        {
            ScriptMode = HtmlBrowserScriptMode.TrustedInProcess,
            ScriptOptions = new() { ScriptEngine = JsEngineEnum.Jaunt, OnScriptError = errors.Add }
        });
        await browser.LoadHtmlAsync("""
            <div><canvas></canvas></div><img><script>
              const box = document.querySelector('div'), img = document.querySelector('img');
              img.onload = () => { box.appendChild(box); document.title = 'not reached'; };
              img.dispatchEvent(new Event('load'));
            </script>
            """);
        var error = Assert.Single(errors);
        Assert.Equal(HtmlScriptErrorKind.SiteScriptSelfInsertion, error.Kind);
        Assert.Equal("load", error.Source);
        Assert.Contains("HierarchyRequestError", error.Exception.Message);
        Assert.DoesNotContain("HierarchyRequestError", browser.Status ?? "");
        Assert.Empty(browser.Page!.ResourceFailures);
        Assert.NotNull(browser.Page.Document.QuerySelector("div > canvas"));
        Assert.NotEqual("not reached", browser.Page.Title);
    }

    [Fact]
    public void JauntDoesNotClassifyAncestorCyclesOrLookalikeErrorsAsSelfInsertion()
    {
        List<HtmlScriptError> errors = [];
        using var page = HtmlPage.Parse("""
            <div><img></div><script>
              const img = document.querySelector('img');
              img.addEventListener('load', () => img.appendChild(img.parentNode));
              img.addEventListener('load', () => { throw new DOMException('A child cannot contain its parent', 'HierarchyRequestError'); });
              img.dispatchEvent(new Event('load'));
              img.onclick = () => img.appendChild(img);
              img.dispatchEvent(new Event('click'));
            </script>
            """, new() { ScriptEngine = JsEngineEnum.Jaunt, OnScriptError = errors.Add });
        Assert.Equal(3, errors.Count);
        Assert.All(errors, error => Assert.Equal(HtmlScriptErrorKind.Other, error.Kind));
    }

    private static void Run(JsEngineEnum engine, string script, string expected)
    {
        List<HtmlScriptError> errors = [];
        using var page = HtmlPage.Parse($"<style>div {{ width: 11px }}</style><div></div><script>{script}</script>",
            new() { ScriptEngine = engine, OnScriptError = errors.Add });
        Assert.Empty(errors);
        Assert.Equal(expected, page.Title);
    }
}
