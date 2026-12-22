using System.Collections.Concurrent;
using AngleSharp.Dom;
using static ShoneHtml.Tests.BrowserHttpFixture;

namespace ShoneHtml.Tests;

public sealed class HtmlWebApiTests
{
    [Fact]
    public async Task InputShowPickerRequiresTrustedActivationAndDelegatesOnlyInputType()
    {
        var errors = new ConcurrentQueue<HtmlScriptError>();
        var selectedTypes = new List<string>();
        await using var server = new BrowserHttpFixture(_ => BrowserHttpFixture.Response.Text("""
            <input id=color type=color><input id=text type=text><button id=pick>Pick</button>
            <script>
              const color = document.getElementById('color');
              const text = document.getElementById('text');
              const button = document.getElementById('pick');
              const capture = action => { try { action(); return ''; } catch (error) { return error.name; } };
              document.title = capture(() => color.showPicker());
              color.addEventListener('click', () => { color.dataset.synthetic = capture(() => color.showPicker()); });
              document.title += ':' + capture(() => button.dispatchEvent(new Event('click')));
              button.addEventListener('click', event => {
                button.dataset.trusted = String(event.isTrusted);
                document.title += ':' + capture(() => color.showPicker());
                document.title += ':' + capture(() => text.showPicker());
              });
              color.click();
            </script>
            """));
        using var browser = new HtmlBrowser(new HtmlBrowserOptions
        {
            EnableTrustedScripts = true,
            ShowInputPicker = selectedTypes.Add,
            ScriptOptions = new() { OnScriptError = errors.Enqueue }
        });
        await browser.NavigateAsync(server.Root).WaitAsync(TimeSpan.FromSeconds(8));
        var page = browser.Page!;
        Assert.Empty(errors);
        Assert.Equal("NotAllowedError:", page.Title);

        await page.ActivateAsync(page.Document.GetElementById("pick")!);

        Assert.Empty(errors);
        Assert.Equal("NotAllowedError:::NotSupportedError", page.Title);
        Assert.Equal("true", page.Document.GetElementById("pick")!.GetAttribute("data-trusted"));
        Assert.Equal("NotAllowedError", page.Document.GetElementById("color")!.GetAttribute("data-synthetic"));
        Assert.Equal(["color"], selectedTypes);
    }

    [Fact]
    public async Task JauntAnimationFrameCallbacksRunAndCanScheduleTimers()
    {
        var errors = new ConcurrentQueue<HtmlScriptError>();
        await using var server = new BrowserHttpFixture(_ => BrowserHttpFixture.Response.Text("""
            <title>pending</title><script>
              requestAnimationFrame(() => setTimeout(() => document.title = 'passed', 0));
            </script>
            """));
        using var browser = new HtmlBrowser(new HtmlBrowserOptions
        {
            ScriptMode = HtmlBrowserScriptMode.TrustedInProcess,
            ScriptOptions = new() { ScriptEngine = JsEngineEnum.Jaunt, OnScriptError = errors.Enqueue }
        });
        await browser.NavigateAsync(server.Root).WaitAsync(TimeSpan.FromSeconds(8));
        await browser.RunAsync(async () =>
        {
            using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(5));
            while (browser.Page!.Title == "pending" && !timeout.IsCancellationRequested)
            {
                browser.Page.PumpTasks();
                await Task.Delay(10);
            }
        });

        Assert.Empty(errors);
        Assert.Equal("passed", browser.Page!.Title);
    }

    [Fact]
    public void ConfiguredTimerLimitIsBoundedAndClearReturnsCapacity()
    {
        var errors = new List<HtmlScriptError>();
        using var page = HtmlPage.Parse("""
            <script>
              const first = setInterval(() => {}, 60000);
              const second = setTimeout(() => {}, 60000);
              let limited = false;
              try { setTimeout(() => {}, 60000); } catch (error) { limited = error instanceof TypeError; }
              clearInterval(first);
              const replacement = setTimeout(() => {}, 60000);
              clearTimeout(second);
              clearTimeout(replacement);
              document.title = String(limited);
            </script>
            """, new() { MaximumTimers = 2, OnScriptError = errors.Add });

        Assert.Empty(errors);
        Assert.Equal("true", page.Title);
    }

    [Fact]
    public async Task InputShowPickerReportsNotSupportedWhenHostPickerIsUnavailable()
    {
        await using var server = new BrowserHttpFixture(_ => BrowserHttpFixture.Response.Text("""
            <input id=color type=color><button id=pick>Pick</button>
            <script>
              const input = document.getElementById('color');
              document.getElementById('pick').onclick = () => {
                try { input.showPicker(); } catch (error) { document.title = error.name; }
              };
            </script>
            """));
        using var browser = new HtmlBrowser(new HtmlBrowserOptions { EnableTrustedScripts = true });
        await browser.NavigateAsync(server.Root).WaitAsync(TimeSpan.FromSeconds(8));

        await browser.Page!.ActivateAsync(browser.Page.Document.GetElementById("pick")!);

        Assert.Equal("NotSupportedError", browser.Page.Title);
    }

    [Fact]
    public void BrowserDomConstructorsSemanticsAndAbortCombinatorsAreAvailable()
    {
        var errors = new List<HtmlScriptError>();
        using var page = HtmlPage.Parse("""
            <form id=f><input id=i list=choices required pattern="[a-z]+"><datalist id=choices><option value=x></datalist></form>
            <template id=t><b>kept inert</b></template><dialog id=d></dialog><script>
              const input = document.getElementById('i');
              const form = document.getElementById('f');
              const choices = document.getElementById('choices');
              const template = document.getElementById('t');
              const dialog = document.getElementById('d');
              if (!(input instanceof HTMLInputElement) || !(dialog instanceof HTMLDialogElement) ||
                  !(document.createElement('div') instanceof HTMLElement)) throw new Error('HTML brands');
              if (input.validity.valueMissing !== true || input.checkValidity() !== false || form.reportValidity() !== false) throw new Error('validation');
              if (input.list !== choices) throw new Error('input.list');
              if (choices.options.length !== 1) throw new Error('datalist.options ' + choices.options.length);
              if (!(template.content instanceof DocumentFragment)) throw new Error('template fragment');
              if (template.content.querySelector('b').textContent !== 'kept inert') throw new Error('template content');
              if (URL.canParse('/x', 'https://example.test/') !== true || URL.parse('%%%') !== null) throw new Error('URL static methods');
              const source = AbortSignal.abort('stop');
              document.title = 'STATIC ABORT';
              const controller = new AbortController();
              document.title = 'CONTROLLER';
              const joined = AbortSignal.any([controller.signal, source]);
              if (!joined.aborted || joined.reason !== 'stop' || !('timeout' in AbortSignal)) throw new Error('abort signals');
              document.title = 'ABORT';
              const parser = new DOMParser();
              const parsed = parser.parseFromString('<strong>parsed</strong>', 'text/html');
              document.title = 'PARSED';
              const serializer = new XMLSerializer();
              const serialized = serializer.serializeToString(parsed.querySelector('strong'));
              if (parsed.querySelector('strong').textContent !== 'parsed' || serialized.indexOf('<strong>') < 0) throw new Error('serialization');
              document.title = 'PASS';
            </script>
            """, new() { OnScriptError = errors.Add });
        Assert.True(errors.Count == 0, $"{page.Title}: {string.Join(Environment.NewLine, errors.Select(error => error.Exception.Message))}");
        Assert.Equal("PASS", page.Title);
    }

    [Fact]
    public void CssStyleDeclarationPreservesOrderPriorityAndSynchronizesCssText()
    {
        var errors = new List<HtmlScriptError>();
        using var page = HtmlPage.Parse("""
            <div id=e style="color: red; margin: 0; color: blue !important"></div>
            <script>
              const style = document.getElementById('e').style;
              if (style.length !== 2 || style.item(0) !== 'color' || style.item(1) !== 'margin' ||
                  style.getPropertyValue('COLOR') !== 'blue' || style.getPropertyPriority('color') !== 'important')
                throw new Error('initial CSSOM state');
              style.setProperty('padding', ' 4px ', 'important');
              style.setProperty('margin', '2px');
              if (style.length !== 3 || style.item(2) !== 'padding' || style.getPropertyPriority('padding') !== 'important')
                throw new Error('updated CSSOM state');
              const previous = style.removeProperty('color');
              if (previous !== 'blue' || style.getPropertyPriority('color') !== '' || style.cssText !== 'margin: 2px; padding: 4px !important;')
                throw new Error('CSSOM serialization');
            </script>
            """, new() { OnScriptError = errors.Add });
        Assert.Empty(errors);
        Assert.Equal("margin: 2px; padding: 4px !important;", page.Document.GetElementById("e")!.GetAttribute("style"));
    }

    [Theory]
    [InlineData(JsEngineEnum.ShoneJs)]
    [InlineData(JsEngineEnum.ClearScriptV8)]
    [InlineData(JsEngineEnum.Jaunt)]
    public void AttributeNodesUseExactNamespacesAndDetachedValuesRemainMutable(JsEngineEnum engine)
    {
        var errors = new List<HtmlScriptError>();
        using var page = HtmlPage.Parse("""
            <svg xmlns="http://www.w3.org/2000/svg" xmlns:xlink="http://www.w3.org/1999/xlink" xlink:href="/asset"></svg>
            <script>
            const svg = document.querySelector('svg');
            const xlink = svg.getAttributeNodeNS('http://www.w3.org/1999/xlink', 'href');
            const noNamespace = svg.getAttributeNodeNS(null, 'href');
            const named = svg.attributes.getNamedItemNS(null, 'href');
            const div = document.createElement('div');
            div.setAttribute('data-value', 'old');
            const attr = div.getAttributeNode('data-value');
            div.removeAttributeNode(attr);
            attr.value = 'new';
            div.setAttributeNode(attr);
            document.title = [xlink !== null, noNamespace === null, named === null, div.getAttribute('data-value'), attr.value].join('|');
            </script>
            """, new() { ScriptEngine = engine, OnScriptError = errors.Add });
        Assert.Empty(errors);
        Assert.Equal("true|true|true|new|new", page.Title);
    }

    [Theory]
    [InlineData(JsEngineEnum.ShoneJs)]
    [InlineData(JsEngineEnum.ClearScriptV8)]
    [InlineData(JsEngineEnum.Jaunt)]
    public void SvgUseUpdatesXlinkHrefIndependentlyOfPlainHref(JsEngineEnum engine)
    {
        var errors = new List<HtmlScriptError>();
        using var page = HtmlPage.Parse("""
            <svg></svg>
            <script>
              const xlink = 'http://www.w3.org/1999/xlink';
              const use = document.createElementNS('http://www.w3.org/2000/svg', 'use');
              use.setAttributeNS(xlink, 'xlink:href', '#menu');
              document.querySelector('svg').appendChild(use);
              if (use.getAttribute('xlink:href') !== '#menu' || !use.hasAttributeNS(xlink, 'href') ||
                  use.hasAttributeNS(null, 'href') || use.getAttributeNS(xlink, 'xlink:href') !== null)
                throw new Error('qualified name and local name');
              use.setAttributeNS(null, 'href', '#plain');
              use.setAttributeNS(xlink, 'xlink:href', '#home');
              if (use.getAttributeNS(xlink, 'href') !== '#home' || use.getAttributeNS('', 'href') !== '#plain' ||
                  use.getAttributeNodeNS(xlink, 'href').prefix !== 'xlink' || use.attributes.length !== 2)
                throw new Error('update xlink:href');
              use.removeAttributeNS(xlink, 'href');
              if (use.hasAttributeNS(xlink, 'href') || use.getAttributeNS(xlink, 'href') !== null ||
                  use.getAttribute('href') !== '#plain') throw new Error('remove xlink:href');
              use.removeAttributeNS('', 'href');
              document.title = use.attributes.length === 0 ? 'PASS' : 'remove plain href';
            </script>
            """, new() { ScriptEngine = engine, OnScriptError = errors.Add });
        Assert.Empty(errors);
        Assert.Equal("PASS", page.Title);
    }

    [Theory]
    [InlineData(JsEngineEnum.ShoneJs)]
    [InlineData(JsEngineEnum.ClearScriptV8)]
    [InlineData(JsEngineEnum.Jaunt)]
    public void AdjacentInsertionPreservesNodesAndParsesInTheDestinationContext(JsEngineEnum engine)
    {
        var errors = new List<HtmlScriptError>();
        using var page = HtmlPage.Parse("""
            <main><div><b>old</b></div></main><table><tbody><tr></tr></tbody></table>
            <script>
              const host = document.querySelector('main');
              const target = host.firstChild;
              const kept = target.firstChild;
              target.insertAdjacentHTML('beforebegin', 'A<i>B</i>');
              target.insertAdjacentHTML('AFTERBEGIN', '<em>C</em>');
              target.insertAdjacentHTML('beforeend', 'D&amp;');
              target.insertAdjacentHTML('afterend', '<span>E</span>F');
              if (host.textContent !== 'ABColdD&EF' || kept !== target.firstChild.nextSibling)
                throw new Error('wrong order or replaced nodes');
              target.insertAdjacentText('afterbegin', '<u>&amp;');
              if (target.firstChild.data !== '<u>&amp;' || target.querySelector('u')) throw new Error('literal text');
              const moved = host.querySelector('i');
              if (target.insertAdjacentElement('afterend', moved) !== moved || target.nextSibling !== moved)
                throw new Error('move element');
              const row = document.querySelector('tr');
              row.insertAdjacentHTML('afterend', '<tr><td>cell</td></tr>');
              if (row.nextSibling.firstChild.localName !== 'td') throw new Error('table context');
              document.body.insertAdjacentHTML('afterbegin', '<svg><symbol id="icon"></symbol></svg>');
              const svg = document.body.firstChild;
              svg.insertAdjacentHTML('beforeend', '<use xlink:href="#icon"></use>');
              if (svg.lastChild.namespaceURI !== 'http://www.w3.org/2000/svg' ||
                  svg.lastChild.getAttributeNS('http://www.w3.org/1999/xlink', 'href') !== '#icon')
                throw new Error('SVG context');
              document.title = 'PASS';
              target.insertAdjacentHTML('beforeend', '<script>document.title="executed";<\/script>');
            </script>
            """, new() { ScriptEngine = engine, OnScriptError = errors.Add });
        Assert.Empty(errors);
        Assert.Equal("PASS", page.Title);
    }

    [Theory]
    [InlineData(JsEngineEnum.ShoneJs)]
    [InlineData(JsEngineEnum.ClearScriptV8)]
    [InlineData(JsEngineEnum.Jaunt)]
    public void AdjacentInsertionHandlesInvalidPositionsAndDetachedTargets(JsEngineEnum engine)
    {
        var errors = new List<HtmlScriptError>();
        using var page = HtmlPage.Parse("""
            <script>
              const target = document.createElement('div');
              function expect(name, action) {
                try { action(); } catch (error) {
                  if (error.name === name && (name === 'TypeError' || error instanceof DOMException)) return;
                  throw error;
                }
                throw new Error('expected ' + name);
              }
              expect('SyntaxError', () => target.insertAdjacentHTML('inside', 'x'));
              expect('SyntaxError', () => target.insertAdjacentText(' beforeend', 'x'));
              expect('TypeError', () => target.insertAdjacentHTML('beforeend'));
              expect('HierarchyRequestError', () => target.insertAdjacentElement('beforeend', target));
              expect('NoModificationAllowedError', () => target.insertAdjacentHTML('beforebegin', 'x'));
              expect('NoModificationAllowedError', () => document.documentElement.insertAdjacentHTML('afterend', 'x'));
              expect('HierarchyRequestError', () => document.documentElement.insertAdjacentText('afterend', 'x'));
              if (target.insertAdjacentElement('afterend', document.createElement('i')) !== null ||
                  target.insertAdjacentText('beforebegin', 'x') !== undefined) throw new Error('detached target');
              const fragment = document.createDocumentFragment();
              fragment.append(target);
              target.insertAdjacentHTML('afterend', '<strong>ok</strong>');
              document.title = fragment.lastChild.textContent;
            </script>
            """, new() { ScriptEngine = engine, OnScriptError = errors.Add });
        Assert.Empty(errors);
        Assert.Equal("ok", page.Title);
    }

    [Theory]
    [InlineData(JsEngineEnum.ShoneJs)]
    [InlineData(JsEngineEnum.ClearScriptV8)]
    [InlineData(JsEngineEnum.Jaunt)]
    public void SiblingAndParentMutationsMoveNodesAndPreserveTheInsertionPoint(JsEngineEnum engine)
    {
        var errors = new List<HtmlScriptError>();
        using var page = HtmlPage.Parse("""
            <!doctype html><main><i>A</i><b>B</b><em>C</em><u>D</u></main>
            <script>
              const host = document.querySelector('main');
              const a = host.firstChild, b = a.nextSibling, c = b.nextSibling, d = c.nextSibling;
              b.after(c, '1', a, c);
              if (host.textContent !== 'B1ACD') throw new Error('after with repeated arguments');
              c.before(b, c, '2');
              if (host.textContent !== '1ABC2D') throw new Error('before with self');
              const text = host.firstChild;
              text.after('<x>');
              text.replaceWith('3');
              if (host.textContent !== '3<x>ABC2D') throw new Error('text siblings');
              const fragment = document.createDocumentFragment();
              fragment.replaceChildren(a, '4', b);
              host.replaceChildren(d, fragment, '5');
              if (host.textContent !== 'DA4B5' || c.isConnected || fragment.hasChildNodes()) throw new Error('replace');
              host.lastChild.remove();
              host.replaceChildren();
              if (host.hasChildNodes()) throw new Error('clear');
              const comment = document.createComment('moved');
              document.prepend(comment);
              document.doctype.after(comment);
              if (comment.nextSibling !== document.documentElement) throw new Error('document order');
              document.append(comment);
              if (document.lastChild !== comment) throw new Error('document append');
              try { document.replaceChildren(a, b); } catch (error) {
                if (document.body && error.name === 'HierarchyRequestError') document.title = 'PASS';
              }
            </script>
            """, new() { ScriptEngine = engine, OnScriptError = errors.Add });
        Assert.Empty(errors);
        Assert.Equal("PASS", page.Title);
    }

    [Theory]
    [InlineData(JsEngineEnum.ShoneJs)]
    [InlineData(JsEngineEnum.ClearScriptV8)]
    [InlineData(JsEngineEnum.Jaunt)]
    public void AdjacentTextSupportsCharacterEditsSplitAndNormalization(JsEngineEnum engine)
    {
        var errors = new List<HtmlScriptError>();
        using var page = HtmlPage.Parse("""
            <main><i></i><b></b></main>
            <script>
              const host = document.querySelector('main');
              host.firstChild.insertAdjacentText('afterend', 'abcd');
              const text = host.firstChild.nextSibling;
              text.deleteData(1, 1);
              text.insertData(1, 'B');
              text.appendData('!');
              text.replaceData(2, 2, 'CD');
              if (text.substringData(1, 100) !== 'BCD!') throw new Error('data edits');
              const tail = text.splitText(2);
              if (tail.data !== 'CD!' || tail.wholeText !== 'aBCD!' || text.nextElementSibling !== host.lastChild ||
                  tail.previousElementSibling !== host.firstChild) throw new Error('adjacent text');
              host.normalize();
              if (tail.parentNode !== null || text.data !== 'aBCD!' || host.childNodes.length !== 3)
                throw new Error('normalize');
              try { text.deleteData(-1, 2); } catch (error) { document.title = error.name; }
            </script>
            """, new() { ScriptEngine = engine, OnScriptError = errors.Add });
        Assert.Empty(errors);
        Assert.Equal("IndexSizeError", page.Title);
    }

    [Fact]
    public void ReplaceWithMovesNodesAndInsertsLiteralTextInArgumentOrder()
    {
        var errors = new List<HtmlScriptError>();
        using var page = HtmlPage.Parse("""
            <main><i id=old></i><b id=next></b><u id=end></u></main><strong id=move>move</strong>
            <script>
              const old = document.getElementById('old');
              if (!(old instanceof Element) || typeof Element.prototype.replaceWith !== 'function') throw new Error('Element prototype');
              const next = document.getElementById('next');
              const moved = document.getElementById('move');
              const fragment = document.createDocumentFragment();
              fragment.appendChild(document.createTextNode('fragment'));
              old.replaceWith('<x>', next, fragment, moved, old, moved);
              if (old.parentElement.localName !== 'main' || fragment.firstChild !== null ||
                  moved !== document.getElementById('move')) throw new Error('node state');
              try { old.replaceWith(moved, old.parentElement); } catch (error) {
                if (error.name !== 'TypeError') throw error;
                document.title = 'ancestor rejected';
              }
              old.replaceWith();
              old.replaceWith('detached');
            </script>
            """, new() { OnScriptError = errors.Add });
        Assert.Empty(errors);
        Assert.Equal("ancestor rejected", page.Title);
        var main = page.Document.QuerySelector("main")!;
        Assert.Equal("<x>fragmentmove", main.TextContent);
        Assert.Equal(new[] { "next", "move", "end" }, main.Children.Select(element => element.Id));
        Assert.Null(page.Document.GetElementById("old"));
        Assert.Null(main.QuerySelector("x"));
    }

    [Fact]
    public void TraversalPropertiesAndEventPhasesShareLiveDomState()
    {
        using var page = HtmlPage.Parse("""
            <div id=parent><input id=child type=checkbox></div>
            <script>
              let parentElement = document.getElementById('parent');
              let child = parentElement.firstElementChild;
              let selected = document.querySelectorAll('input');
              let children = parentElement.children;
              child.dataset.itemId = '42';
              child.style.backgroundColor = 'red';
              child.classList.add('ready');
              child.value = 'new';
              parentElement.append(document.createElement('input'));
              if (selected.length === 1 && children.length === 2 && child === selected[0] &&
                  child.closest('div') === parentElement && child.value === 'new' && child.dataset.itemId === '42') document.title = '';
              else document.title = 'failed:';
              window.addEventListener('click', e => document.title += e.eventPhase, true);
              parentElement.addEventListener('click', e => document.title += e.eventPhase, true);
              child.addEventListener('click', e => { document.title += e.eventPhase; e.preventDefault(); }, {once:true});
              parentElement.addEventListener('click', e => document.title += e.eventPhase);
              window.addEventListener('click', e => document.title += e.eventPhase);
            </script>
            """, new() { ScriptEngine = JsEngineEnum.ShoneJs });
        var child = page.Document.GetElementById("child")!;
        Assert.Equal("ready", child.ClassName);
        Assert.Equal("42", child.GetAttribute("data-item-id"));
        Assert.Equal("background-color: red;", child.GetAttribute("style"));
        Assert.False(page.DispatchEvent(child, "click", cancelable: true));
        Assert.True(page.DispatchEvent(child, "click", cancelable: true));
        Assert.Equal("112331133", page.Title);
    }

    [Fact]
    public async Task ScriptLifecycleWaitsForOrderedDeferredModulesAndIndependentAsyncScripts()
    {
        var errors = new ConcurrentQueue<HtmlScriptError>();
        var releaseAsync = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        int dependencies = 0;
        await using var server = new BrowserHttpFixture(async (request, token) =>
        {
            switch (request.Target)
            {
                case "/": return Response.Text("""
                    <title></title>
                    <script>
                      const note = s => { document.title += s; };
                      note('A'); queueMicrotask(() => note('m'));
                      document.addEventListener('DOMContentLoaded', () => { note('D'); fetch('/release'); });
                      window.addEventListener('load', () => note('L'));
                    </script>
                    <script async src='/async.js'></script>
                    <script src='/classic.js'></script>
                    <script defer src='/defer.js'></script>
                    <script type='module' src='/main.js'></script>
                    <script>note('C');</script>
                    """);
                case "/classic.js": return Js("if (document.readyState === 'loading') note('B');");
                case "/defer.js": return Js("if (document.readyState === 'interactive') note('d');");
                case "/main.js": return Js("""
                    import { letter } from './dep.js';
                    import { letter as again } from './dep.js';
                    const data = await (await fetch('/data')).json();
                    const item = document.createElement('p');
                    item.textContent = data.label;
                    document.body.appendChild(item);
                    note(letter + again);
                    """);
                case "/dep.js": Interlocked.Increment(ref dependencies); return Js("export const letter = 'M';");
                case "/data": return Response.Text("{\"label\":\"Ready\"}", "application/json");
                case "/async.js": await releaseAsync.Task.WaitAsync(token); return Js("note('X');");
                case "/release": releaseAsync.TrySetResult(); return Response.Text("");
                default: return new("text/plain", [], "404 Not Found");
            }
        });
        using var browser = Trusted(errors, JsEngineEnum.ShoneJs);
        await browser.NavigateAsync(server.Root).WaitAsync(TimeSpan.FromSeconds(8));
        Assert.Empty(errors);
        Assert.Equal("AmBCdMMDXL", browser.Page!.Title);
        Assert.Equal("Ready", browser.Page.Document.QuerySelector("p")?.TextContent);
        Assert.Equal(1, dependencies);
    }

    [Fact]
    public async Task FetchEnforcesCorsAndSupportsRedirectsAbortAndBodyConsumption()
    {
        var errors = new ConcurrentQueue<HtmlScriptError>();
        var reached = new ConcurrentQueue<Request>();
        await using var other = new BrowserHttpFixture(request =>
        {
            reached.Enqueue(request);
            return request.Target == "/allowed"
                ? Response.Text("yes", "text/plain") with { Headers = "Access-Control-Allow-Origin: *\r\nX-Hidden: no\r\nX-Listed: listed\r\nAccess-Control-Expose-Headers: X-Listed\r\n" }
                : Response.Text("secret", "text/plain");
        });
        await using var server = new BrowserHttpFixture(request => request.Target switch
        {
            "/" => Response.Text($$$"""
                <title>waiting</title>
                <script type=module>
                  const foreign = '{{{other.Root.AbsoluteUri}}}';
                  const allowed = await fetch(foreign + 'allowed');
                  const listed = allowed.headers.get('x-listed');
                  const hidden = allowed.headers.get('x-hidden');
                  const text = await allowed.text();
                  let unreadable = false, blocked = false, preflight = false, aborted = false;
                  try { await allowed.text(); } catch(e) { unreadable = e.name === 'TypeError'; }
                  try { await fetch(foreign + 'blocked'); } catch(e) { blocked = e.name === 'TypeError'; }
                  try { await fetch(foreign + 'preflight', {headers:{'x-test':'yes'}}); } catch(e) { preflight = e.name === 'TypeError'; }
                  const controller = new AbortController();
                  controller.abort();
                  try { await fetch('/never', {signal:controller.signal}); } catch(e) { aborted = e.name === 'AbortError'; }
                  const redirected = await fetch('/redirect');
                  const path = new URL(redirected.url).pathname;
                  const url = new URL('/endpoint?x=a+b', location.href);
                  url.searchParams.append('x', '~*');
                  const post = await fetch(new Request(url, {method:'POST', body:url.searchParams}));
                  const reply = await post.text();
                  if (listed === 'listed' && hidden === null && text === 'yes' && unreadable && blocked && preflight && aborted &&
                      redirected.redirected && path === '/endpoint' && reply === 'POST x=a+b&x=%7E*') document.title = 'passed';
                </script>
                """),
            "/redirect" => Response.Redirect("/endpoint"),
            _ when request.Target.StartsWith("/endpoint", StringComparison.Ordinal) => Response.Text(request.Method + " " + request.Body, "text/plain"),
            _ => throw new InvalidOperationException("Unexpected network request: " + request.Target)
        });
        using var browser = Trusted(errors);
        await browser.NavigateAsync(server.Root).WaitAsync(TimeSpan.FromSeconds(8));
        Assert.Empty(errors);
        Assert.Equal("passed", browser.Page!.Title);
        Assert.Equal(["/allowed", "/blocked", "/preflight"], reached.Select(x => x.Target));
        Assert.All(reached, x => Assert.Equal(server.Root.GetLeftPart(UriPartial.Authority), x.Headers["Origin"]));
    }

    [Theory]
    [InlineData(JsEngineEnum.ShoneJs)]
    [InlineData(JsEngineEnum.ClearScriptV8)]
    [InlineData(JsEngineEnum.Jaunt)]
    public async Task UrlConstructorsUseTheLocationAndUrlStringifiers(JsEngineEnum engine)
    {
        var errors = new ConcurrentQueue<HtmlScriptError>();
        await using var server = new BrowserHttpFixture(_ => Response.Text("""
            <script>
              const copy = new URL('', window.location);
              const nested = new URL('feed', copy);
              let order = '';
              const viaObjects = URL.parse({toString() { order += 'input'; return '/cards'; }},
                {toString() { order += '-base'; return location.href; }});
              copy.href = nested;
              document.title = [URL.canParse('', document.location), copy.pathname, viaObjects.pathname, order].join('|');
            </script>
            """));
        using var browser = Trusted(errors, engine);
        await browser.NavigateAsync(server.Address("/news/index")).WaitAsync(TimeSpan.FromSeconds(10));
        Assert.Empty(errors);
        Assert.Equal("true|/news/feed|/cards|input-base", browser.Page!.Title);
    }

    [Theory]
    [InlineData(JsEngineEnum.ShoneJs)]
    [InlineData(JsEngineEnum.ClearScriptV8)]
    [InlineData(JsEngineEnum.Jaunt)]
    public async Task FetchPreflightAuthorizesCustomHeadersAndCredentials(JsEngineEnum engine)
    {
        var errors = new ConcurrentQueue<HtmlScriptError>();
        var preflight = new ConcurrentQueue<Request>();
        await using var other = new BrowserHttpFixture(request =>
        {
            if (request.Method == "OPTIONS")
            {
                preflight.Enqueue(request);
                return Response.Text("", "text/plain") with
                {
                    Headers = $"Access-Control-Allow-Origin: {request.Headers["Origin"]}\r\nAccess-Control-Allow-Credentials: true\r\n" +
                        "Access-Control-Allow-Methods: GET, POST\r\nAccess-Control-Allow-Headers: muid, ads-referer, taboola-sessionid\r\n"
                };
            }
            return Response.Text("feed", "text/plain") with
            {
                Headers = $"Access-Control-Allow-Origin: {request.Headers["Origin"]}\r\nAccess-Control-Allow-Credentials: true\r\n"
            };
        });
        await using var server = new BrowserHttpFixture(_ => Response.Text($$"""
            <title>pending</title><script type="module">
              try {
                const response = await fetch('{{other.Root}}feed', {
                  credentials: 'include',
                  headers: { muid: 'abc', 'ads-referer': 'https://cn.bing.com/', 'taboola-sessionid': 'init' }
                });
                document.title = response.type + '|' + await response.text();
              } catch (error) { document.title = error.name + ':' + error.message; }
            </script>
            """));
        using var browser = Trusted(errors, engine);
        await browser.NavigateAsync(server.Root).WaitAsync(TimeSpan.FromSeconds(8));

        var request = Assert.Single(preflight);
        Assert.Equal("GET", request.Headers["Access-Control-Request-Method"]);
        Assert.Equal("ads-referer, muid, taboola-sessionid", request.Headers["Access-Control-Request-Headers"]);
        Assert.Equal(server.Root.GetLeftPart(UriPartial.Authority), request.Headers["Origin"]);
        Assert.Empty(errors);
        Assert.Equal("cors|feed", browser.Page!.Title);
    }

    [Fact]
    public async Task FetchPreflightRejectsRedirectedAuthorization()
    {
        var errors = new ConcurrentQueue<HtmlScriptError>();
        var requests = new ConcurrentQueue<Request>();
        await using var other = new BrowserHttpFixture(request =>
        {
            requests.Enqueue(request);
            return request.Method == "OPTIONS"
                ? Response.Redirect("/preflight-ok")
                : request.Target == "/preflight-ok"
                    ? Response.Text("") with { Headers = "Access-Control-Allow-Origin: *\r\nAccess-Control-Allow-Methods: GET\r\nAccess-Control-Allow-Headers: x-test\r\n" }
                    : Response.Text("unexpected");
        });
        await using var server = new BrowserHttpFixture(_ => Response.Text($$$"""
            <title>pending</title><script type=module>
              try { await fetch('{{{other.Root}}}feed', {headers: {'x-test': 'yes'}}); document.title = 'unexpected'; }
              catch (error) { document.title = error.name; }
            </script>
            """));
        using var browser = Trusted(errors);
        await browser.NavigateAsync(server.Root).WaitAsync(TimeSpan.FromSeconds(8));
        Assert.Empty(errors);
        Assert.Equal("TypeError", browser.Page!.Title);
        Assert.Equal(["OPTIONS"], requests.Select(request => request.Method));
    }

    [Fact]
    public async Task MicrotasksRunBeforeTimersAndNavigationDropsOldPageCallbacks()
    {
        var errors = new ConcurrentQueue<HtmlScriptError>();
        var requestStarted = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var releaseRequest = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        await using var server = new BrowserHttpFixture(async (request, token) =>
        {
            if (request.Target == "/pending")
            {
                requestStarted.TrySetResult();
                await releaseRequest.Task.WaitAsync(token);
                return Response.Text("late");
            }
            return request.Target == "/next" ? Response.Text("<title>next</title>") : Response.Text("""
                <title>start</title>
                <script>
                  const timer = setTimeout(() => document.title = 'unexpected', 1);
                  clearTimeout(timer);
                  Promise.resolve().then(() => { document.title += 'P'; });
                  queueMicrotask(() => { document.title += 'Q'; });
                  setTimeout(letter => { document.title += letter; fetch('/pending').then(() => { document.title = 'late'; }); }, 1, 'T');
                </script>
                """);
        });
        using var browser = Trusted(errors);
        await browser.NavigateAsync(server.Root);
        var previous = browser.Page!;
        await requestStarted.Task.WaitAsync(TimeSpan.FromSeconds(5));
        await browser.NavigateAsync(server.Address("next"));
        releaseRequest.TrySetResult();
        Assert.True(previous.Lifetime.IsCancellationRequested);
        Assert.Equal("startPQT", previous.Title);
        Assert.Equal("next", browser.Page!.Title);
        Assert.Empty(errors);
    }

    [Fact]
    public async Task ScriptRequestEscapesOnlyNonAsciiCookieTextWithoutChangingDocumentCookie()
    {
        var errors = new ConcurrentQueue<HtmlScriptError>();
        var scripts = new ConcurrentQueue<Request>();
        await using var server = new BrowserHttpFixture(request =>
        {
            if (request.Target == "/page.js")
            {
                scripts.Enqueue(request);
                return Js("document.title = document.cookie;");
            }
            return Response.Text("""
                <script>document.cookie = 'city=cn-上海%2f🌐+==; Path=/';</script>
                <script src="/page.js"></script>
                """) with { Headers = "Set-Cookie: session=a+b%2F==; Path=/; HttpOnly\r\n" };
        });
        using var browser = Trusted(errors);
        await browser.NavigateAsync(server.Root).WaitAsync(TimeSpan.FromSeconds(8));

        Assert.Empty(errors);
        var cookies = Assert.Single(scripts).Headers["Cookie"].Split("; ");
        Assert.Contains("city=cn-%E4%B8%8A%E6%B5%B7%2f%F0%9F%8C%90+==", cookies);
        Assert.Contains("session=a+b%2F==", cookies);
        Assert.Equal("city=cn-上海%2f🌐+==", browser.Page!.Title);
    }

    [Fact]
    public async Task RedirectRecomputesEscapedCookiesForEachPathAndHonorsOmission()
    {
        var requests = new ConcurrentQueue<Request>();
        await using var server = new BrowserHttpFixture(request =>
        {
            requests.Enqueue(request);
            return request.Target == "/start" ? Response.Redirect("/next") : Response.Text("ok");
        });
        using var resources = new HtmlResources(new());
        resources.SetCookie(server.Address("/start"), "first=ascii%2f+==; Path=/start");
        resources.SetCookie(server.Address("/next"), "second=café; Path=/next");

        await resources.LoadAsync(server.Address("/start"), CancellationToken.None);
        await resources.LoadAsync(server.Address("/next"), CancellationToken.None, includeCookies: false);

        Assert.Collection(requests,
            first => Assert.Equal("first=ascii%2f+==", first.Headers["Cookie"]),
            second => Assert.Equal("second=caf%C3%A9", second.Headers["Cookie"]),
            omitted => Assert.False(omitted.Headers.ContainsKey("Cookie")));
    }

    [Fact]
    public async Task DefaultUserAgentIsConsistentAcrossNavigationSubresourcesAndScriptEnvironment()
    {
        var agents = new ConcurrentDictionary<string, string?>();
        await using var server = new BrowserHttpFixture(request =>
        {
            agents[request.Target] = request.Headers.GetValueOrDefault("User-Agent");
            return request.Target switch
            {
                "/" => Response.Text("<link rel=stylesheet href=/page.css><script src=/page.js></script>"),
                "/page.css" => Response.Text("body { color: black }", "text/css"),
                "/page.js" => Response.Text("document.body.dataset.scriptAgent = navigator.userAgent;", "application/javascript"),
                _ => new("text/plain", [], "404 Not Found")
            };
        });
        using var browser = new HtmlBrowser(new() { EnableTrustedScripts = true });
        await browser.NavigateAsync(server.Root).WaitAsync(TimeSpan.FromSeconds(8));

        var expected = new HtmlBrowserOptions().UserAgent;
        Assert.Equal(expected, browser.Page!.Document.Body!.GetAttribute("data-script-agent"));
        Assert.Equal(new[] { "/", "/page.css", "/page.js" }, agents.Keys.Order(StringComparer.Ordinal).ToArray());
        Assert.All(agents.Values, value => Assert.Equal(expected, value));
        Assert.DoesNotContain("ShoneHtml", expected);
    }

    [Theory]
    [InlineData(JsEngineEnum.ShoneJs)]
    [InlineData(JsEngineEnum.ClearScriptV8)]
    [InlineData(JsEngineEnum.Jaunt)]
    public void UserAgentDataProvidesFullChromeVersionForBrowserDetection(JsEngineEnum engine)
    {
        var errors = new List<HtmlScriptError>();
        using var page = HtmlPage.Parse("""
            <script>
              const data = navigator.userAgentData;
              data.getHighEntropyValues(['fullVersionList']).then(result => {
                const version = result.fullVersionList.find(t => t.brand === 'Google Chrome').version;
                const major = data.brands.find(t => t.brand === 'Google Chrome').version;
                if (!Array.isArray(result.fullVersionList) || !Object.keys(result).includes('fullVersionList') ||
                    version.split('.')[0] !== major || !navigator.userAgent.includes('Chrome/' + version + ' '))
                  throw new Error('inconsistent Chrome version');
                document.title = version;
              }).catch(error => { document.title = String(error); });
            </script>
            """, new() { ScriptEngine = engine, OnScriptError = errors.Add });
        Assert.Empty(errors);
        Assert.NotEmpty(page.Title);
        Assert.Contains($"Chrome/{page.Title} ", HtmlBrowser.DefaultUserAgent);
    }

    [Fact]
    public async Task HighEntropyVersionListUsesConfiguredVersionAndRequiresTheHint()
    {
        await using var server = new BrowserHttpFixture(_ => Response.Text("""
            <script>
              const data = navigator.userAgentData;
              data.getHighEntropyValues([]).then(low => {
                if ('fullVersionList' in low) throw new Error('unrequested full version');
                return data.getHighEntropyValues(['architecture', 'fullVersionList']);
              }).then(high => {
                document.title = high.fullVersionList.map(b => b.brand + '/' + b.version).join('|');
              }).catch(error => { document.title = String(error); });
            </script>
            """));
        using var browser = new HtmlBrowser(new HtmlBrowserOptions
        {
            EnableTrustedScripts = true,
            UserAgent = "Mozilla/5.0 Chrome/127.0.6533.100 Safari/537.36"
        });
        await browser.NavigateAsync(server.Root);
        Assert.Equal("Chromium/127.0.6533.100|Google Chrome/127.0.6533.100", browser.Page!.Title);
    }

    [Theory]
    [InlineData(null)]
    [InlineData("TestBrowser/2.0 (desktop)")]
    [InlineData("TestBrowser/2.0 ShoneHtml/1.0")]
    public async Task TrustedEnvironmentReportsHostMetricsAndOnlyRenderedCssCapabilities(string? agent)
    {
        string? requestUserAgent = null;
        await using var server = new BrowserHttpFixture(request =>
        {
            requestUserAgent = request.Headers.GetValueOrDefault("User-Agent");
            return Response.Text("""
                <title>pending</title><body><script>
                document.body.dataset.agent = navigator.userAgent;
                document.title = [navigator.platform, screen.width, screen.height, window.devicePixelRatio].join('|');
                document.body.dataset.css = [CSS.supports('display', 'flex'), CSS.supports('(display: grid)'),
                    CSS.supports('selector(div > [hidden]:first-child)'), CSS.supports('color', 'rgb(0 0 0 / 50%)'),
                    CSS.supports('display', 'flow-root'), CSS.supports('selector(:has(> a > img, + .next))'),
                    CSS.supports('selector(:has(a >))'), CSS.supports('selector(:focus-visible)'), CSS.supports('width', '1qu'), CSS.supports('position', 'sticky'), CSS.supports('selector(#123)')].join('|');
                </script>
                """);
        });
        var errors = new ConcurrentQueue<HtmlScriptError>();
        using var browser = new HtmlBrowser(new HtmlBrowserOptions
        {
            EnableTrustedScripts = true,
            UserAgent = agent ?? new HtmlBrowserOptions().UserAgent,
            GetDisplayMetrics = () => new(1440, 960, 1.5),
            ScriptOptions = new() { OnScriptError = errors.Enqueue }
        });
        await browser.NavigateAsync(server.Root).WaitAsync(TimeSpan.FromSeconds(8));
        Assert.Empty(errors);
        if (agent is null)
        {
            Assert.StartsWith("Mozilla/5.0", requestUserAgent);
            Assert.EndsWith("Safari/537.36", requestUserAgent);
            Assert.DoesNotContain("ShoneHtml", requestUserAgent);
        }
        else Assert.Equal(agent, requestUserAgent);
        Assert.Equal(requestUserAgent, browser.Page!.Document.Body!.GetAttribute("data-agent"));
        Assert.Equal($"{HtmlBrowser.Platform}|1440|960|1.5", browser.Page.Title);
        Assert.Equal("true|true|true|true|false|true|false|false|false|true|false",
            browser.Page.Document.Body.GetAttribute("data-css"));
    }

    [Fact]
    public async Task ImageSupportsDetachedLoadingThenDomInsertionAndOnlyPublishesTheLatestSource()
    {
        var errors = new ConcurrentQueue<HtmlScriptError>();
        var outcome = new TaskCompletionSource<string>(TaskCreationOptions.RunContinuationsAsynchronously);
        var requests = new ConcurrentQueue<string>();
        var bytes = Convert.FromBase64String(HtmlRasterTests.Webp);
        await using var server = new BrowserHttpFixture(request =>
        {
            requests.Enqueue(request.Target);
            return request.Target switch
            {
                "/" => Response.Text($$"""
                    <title>start</title><body><script>
                    const img = new Image(12, 34);
                    const valid = img instanceof HTMLImageElement && img instanceof Image && img.tagName === 'IMG' &&
                        img.complete && img.naturalWidth === 0 && img.width === 12 && img.height === 34;
                    const broken = document.createElement('img');
                    broken.addEventListener('error', event => fetch('/outcome?result=' + [valid, event.target === broken,
                        event.bubbles, broken.complete, broken.naturalWidth, img.naturalHeight, img.width,
                        img.isConnected, img.parentElement === document.body].join(',')));
                    img.onerror = () => fetch('/unexpected');
                    img.onload = event => {
                        if (event.bubbles || event.cancelable || event.target !== img || !img.complete ||
                            img.naturalWidth !== 1 || img.currentSrc !== img.src) return;
                        document.body.appendChild(img);
                        broken.setAttribute('src', 'data:image/webp;base64,@@@@');
                    };
                    img.src = '/superseded';
                    img.setAttribute('src', 'data:image/webp;base64,{{HtmlRasterTests.Webp}}');
                    if (img.complete) fetch('/unexpected');
                    </script>
                    """),
                _ when request.Target.StartsWith("/outcome?result=", StringComparison.Ordinal) => Complete(request.Target),
                _ => new("image/webp", bytes)
            };
        });
        using var browser = Trusted(errors);
        await browser.NavigateAsync(server.Root).WaitAsync(TimeSpan.FromSeconds(8));
        var target = await outcome.Task.WaitAsync(TimeSpan.FromSeconds(8));
        Assert.Equal("/outcome?result=true,true,false,true,0,1,12,true,true", target);
        Assert.DoesNotContain("/superseded", requests);
        Assert.DoesNotContain("/unexpected", requests);
        Assert.Empty(errors);
        var image = Assert.Single(browser.Page!.Document.QuerySelectorAll("img"));
        Assert.Equal(bytes, browser.Page.GetImage(image));

        Response Complete(string target)
        {
            outcome.TrySetResult(target);
            return Response.Text("");
        }
    }

    [Fact]
    public async Task NewImageSourceCanCompleteWhileTheSupersededHttpResponseIsPending()
    {
        var errors = new ConcurrentQueue<HtmlScriptError>();
        var olderRequested = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var loaded = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var releaseOlder = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var older = Convert.FromBase64String("UklGRhoAAABXRUJQVlA4TA0AAAAvAAAAAIGI6H8g+h8RAA==");
        var newer = Convert.FromBase64String(HtmlRasterTests.Webp);
        await using var server = new BrowserHttpFixture(async (request, token) =>
        {
            switch (request.Target)
            {
                case "/":
                    return Response.Text("""
                        <title>waiting</title><button>Replace</button><img id=image>
                        <script>
                        const image = document.getElementById('image');
                        image.onload = () => {
                            document.title += ':' + image.currentSrc.split('/').pop();
                            fetch('/loaded');
                        };
                        document.querySelector('button').onclick = () => { image.src = '/newer.webp'; };
                        image.src = '/older.webp';
                        </script>
                        """);
                case "/older.webp":
                    olderRequested.TrySetResult();
                    await releaseOlder.Task.WaitAsync(token);
                    return new("image/webp", older);
                case "/newer.webp": return new("image/webp", newer);
                case "/loaded":
                    loaded.TrySetResult();
                    return Response.Text("");
                default: return new("text/plain", [], "404 Not Found");
            }
        });
        using var browser = Trusted(errors);
        await browser.NavigateAsync(server.Root).WaitAsync(TimeSpan.FromSeconds(8));
        await olderRequested.Task.WaitAsync(TimeSpan.FromSeconds(8));
        var page = browser.Page!;
        await page.ActivateAsync(page.Document.QuerySelector("button")!);
        await loaded.Task.WaitAsync(TimeSpan.FromSeconds(8));
        releaseOlder.TrySetResult();
        await browser.RunAsync(() =>
        {
            Assert.Equal("waiting:newer.webp", page.Title);
            Assert.Equal(newer, page.GetImage(page.Document.GetElementById("image")!));
            return Task.CompletedTask;
        });
        Assert.Empty(errors);
    }

    private static HtmlBrowser Trusted(ConcurrentQueue<HtmlScriptError> errors, JsEngineEnum engine = JsEngineEnum.Jaunt) => new(new HtmlBrowserOptions
    {
        EnableTrustedScripts = true,
        ScriptOptions = new HtmlPageOptions { ScriptEngine = engine, OnScriptError = errors.Enqueue }
    });

    private static Response Js(string source) => Response.Text(source, "text/javascript");
}
