namespace ShoneHtml.Tests;

public sealed class HtmlWebComponentsTests
{
    private static void Check(JsEngineEnum engine, string script, string expected)
    {
        var errors = new List<HtmlScriptError>();
        using var page = HtmlPage.Parse("<div id='host'></div><script>" + script + "</script>",
            new() { ScriptEngine = engine, OnScriptError = errors.Add });
        Assert.Empty(errors);
        Assert.Equal(expected, page.Title);
    }

    [Theory]
    [InlineData(JsEngineEnum.ShoneJs)]
    [InlineData(JsEngineEnum.ClearScriptV8)]
    public void InterfacesDescribeRealNodesAndLiveTokenLists(JsEngineEnum engine) => Check(engine, """
        var el = document.getElementById('host'), list = el.classList;
        el.className = 'initial';
        if (list.add === DOMTokenList.prototype.add) list.add('another');
        list.replace('initial', 'first');
        var blocked = false;
        try { new IDBIndex(); } catch (e) { blocked = e.name === 'TypeError'; }
        document.title = [el instanceof HTMLDivElement, el instanceof HTMLElement, el instanceof Element,
            el instanceof Node, el instanceof EventTarget, el.constructor === HTMLDivElement,
            Object.getPrototypeOf(HTMLDivElement.prototype) === HTMLElement.prototype && Object.getPrototypeOf(HTMLDivElement) === HTMLElement,
            document.createElement('span') instanceof HTMLSpanElement,
            document.createElement('video') instanceof HTMLMediaElement,
            document.createElement('canvas') instanceof HTMLCanvasElement,
            document.createElement('h6') instanceof HTMLHeadingElement,
            document.createTextNode('a') instanceof CharacterData, new Comment('ab').length,
            list instanceof DOMTokenList, list[0], el.className, document.createElement('a').relList instanceof DOMTokenList,
            blocked, typeof indexedDB].join(':');
        """, "true:true:true:true:true:true:true:true:true:true:true:true:2:true:first:first another:true:true:undefined");

    [Theory]
    [InlineData(JsEngineEnum.ShoneJs)]
    [InlineData(JsEngineEnum.ClearScriptV8)]
    public void RegistryUpgradesExistingAndNewElementsAndReactsToSubtreeChanges(JsEngineEnum engine) => Check(engine, """
        var host = document.getElementById('host'), log = '';
        host.innerHTML = '<x-test title="a"></x-test>';
        var original = host.firstChild;
        class Example extends HTMLElement {
            static get observedAttributes() { return ['title']; }
            connectedCallback() { log += '+'; }
            disconnectedCallback() { log += '-'; }
            attributeChangedCallback(name, oldValue, value) { log += oldValue + '>' + value; }
            hello() { return this.localName; }
        }
        customElements.whenDefined('x-test').then(function(ctor) { document.title += ':' + (ctor === Example); });
        customElements.define('x-test', Example);
        original.title = 'b'; original.removeAttribute('title');
        var fresh = document.createElement('x-test');
        host.appendChild(fresh); host.remove(); document.body.append(host); host.innerHTML = '';
        document.title = [customElements instanceof CustomElementRegistry, customElements.get('x-test') === Example,
            original instanceof Example, fresh instanceof Example, fresh instanceof HTMLElement, fresh.hello(), log].join(':');
        """, "true:true:true:true:true:x-test:null>a+a>bb>null+--++--:true");

    [Theory]
    [InlineData(JsEngineEnum.ShoneJs)]
    [InlineData(JsEngineEnum.ClearScriptV8)]
    [InlineData(JsEngineEnum.Jaunt)]
    public void AdjacentMarkupAndReplacementNotifyOnlyAffectedCustomElements(JsEngineEnum engine) => Check(engine, """
        const host = document.getElementById('host');
        let log = '';
        class Item extends HTMLElement {
            connectedCallback() { log += '+' + this.id; }
            disconnectedCallback() { log += '-' + this.id; }
        }
        customElements.define('x-item', Item);
        host.insertAdjacentHTML('beforeend', '<x-item id="a"></x-item>');
        const kept = host.firstChild;
        kept.insertAdjacentHTML('afterend', '<div><x-item id="b"></x-item></div>');
        kept.nextSibling.replaceChildren();
        document.title = log;
        """, "+a+b-b");

    [Theory]
    [InlineData(JsEngineEnum.ShoneJs)]
    [InlineData(JsEngineEnum.ClearScriptV8)]
    public void ConstructorsInitializeExistingElementsAndTheirShadowContent(JsEngineEnum engine) => Check(engine, """
        const host = document.getElementById('host');
        host.innerHTML = '<feed-card></feed-card>';
        const original = host.firstChild;
        let constructed = 0;
        class FeedBase extends HTMLElement {
          constructor() { super(); constructed++; this.view = this.attachShadow({mode:'open'}); }
          titleForCard() { return this.localName; }
          connectedCallback() { this.view.textContent = this.headline(); }
        }
        class FeedCard extends FeedBase {
          #headline = 'Loaded';
          constructor() { super(); this.headline = () => this.#headline + ':' + super.titleForCard(); }
          connectedCallback() { super.connectedCallback(); }
        }
        customElements.define('feed-card', FeedCard);
        const created = new FeedCard();
        host.appendChild(created);
        document.title = [original === host.firstChild, original instanceof FeedCard, original.shadowRoot.textContent,
            created.localName, created.shadowRoot.textContent, constructed].join('|');
        """, "true|true|Loaded:feed-card|feed-card|Loaded:feed-card|2");

    [Theory]
    [InlineData(JsEngineEnum.ShoneJs)]
    [InlineData(JsEngineEnum.ClearScriptV8)]
    public void ShadowRootsAreRealIsolatedSubtrees(JsEngineEnum engine) => Check(engine, """
        var host = document.getElementById('host');
        var root = host.attachShadow({mode:'open'});
        root.innerHTML = '<span id="inside">hello</span>';
        var inner = root.querySelector('#inside'), sealedRoot = inner.attachShadow({mode:'closed'});
        sealedRoot.appendChild(document.createElement('p'));
        var connected = sealedRoot.firstChild.isConnected, rejected = 0;
        try { host.attachShadow({mode:'open'}); } catch (e) { rejected++; }
        try { sealedRoot.appendChild(host); } catch (e) { rejected++; }
        var composed = inner.getRootNode({composed:true}) === document;
        var hidden = document.querySelector('#inside') === null && !host.contains(inner);
        host.remove();
        document.title = [root === host.shadowRoot, root instanceof ShadowRoot, root instanceof DocumentFragment,
            root.host === host, root.mode, root.parentNode === null, inner.parentNode === root, inner.getRootNode() === root,
            root.getElementById('inside') === inner, root.children.length, root.textContent, host.innerHTML, hidden,
            inner.shadowRoot === null, sealedRoot.mode, connected, composed, inner.isConnected, rejected].join(':');
        """, "true:true:true:true:open:true:true:true:true:1:hello::true:true:closed:true:true:false:2");

    [Theory]
    [InlineData(JsEngineEnum.ShoneJs)]
    [InlineData(JsEngineEnum.ClearScriptV8)]
    public void ExplicitUpgradeAndShadowDescendantsFollowHostConnection(JsEngineEnum engine) => Check(engine, """
        var host = document.getElementById('host'), log = '';
        var root = host.attachShadow({mode:'closed'});
        var fragment = document.createDocumentFragment(), child = document.createElement('x-child');
        fragment.appendChild(child);
        class Child extends HTMLElement {
            connectedCallback() { log += 'c'; }
            disconnectedCallback() { log += 'd'; }
        }
        try { customElements.define('invalid', Child); } catch (e) { log += e.name; }
        customElements.define('x-child', Child);
        try { customElements.define('x-other', Child); } catch (e) { log += e.name; }
        customElements.upgrade(fragment);
        var upgraded = child instanceof Child;
        root.appendChild(fragment); host.remove(); document.body.appendChild(host); root.textContent = '';
        document.title = [upgraded, log, child.isConnected, root.children.length].join(':');
        """, "true:SyntaxErrorNotSupportedErrorcdcd:false:0");

    [Theory]
    [InlineData(JsEngineEnum.ShoneJs)]
    [InlineData(JsEngineEnum.ClearScriptV8)]
    public void DeclarativeShadowDomExistsBeforeFirstScript(JsEngineEnum engine)
    {
        var errors = new List<HtmlScriptError>();
        using var page = HtmlPage.Parse("<div id='host'><template shadowrootmode='open'><span>ready</span></template></div><script>var host=document.getElementById('host'); document.title=[host.shadowRoot.mode,host.shadowRoot.textContent,host.querySelector('template')===null].join(':');</script>",
            new() { ScriptEngine = engine, OnScriptError = errors.Add });
        Assert.Empty(errors);
        Assert.NotNull(HtmlShadowDom.GetRoot(page.Document.GetElementById("host")!));
        Assert.Equal("open:ready:true", page.Title);
    }

    [Theory]
    [InlineData(JsEngineEnum.ShoneJs)]
    [InlineData(JsEngineEnum.ClearScriptV8)]
    public void ConstructedSheetsCanBeAdoptedAndReplaced(JsEngineEnum engine) => Check(engine, """
        var sheet = new CSSStyleSheet();
        sheet.replaceSync('#host { width: 31px }');
        document.adoptedStyleSheets = [sheet];
        var list = document.adoptedStyleSheets;
        sheet.replaceSync('#host { width: 47px }');
        document.title = [list.length, getComputedStyle(document.getElementById('host')).width,
            document.adoptedStyleSheets[0] === sheet].join(':');
        """, "1:47px:true");

    [Theory]
    [InlineData(JsEngineEnum.ShoneJs)]
    [InlineData(JsEngineEnum.ClearScriptV8)]
    public void ElementInternalsContributesCustomFormValue(JsEngineEnum engine) => Check(engine, """
        class Control extends HTMLElement { static get formAssociated() { return true; } }
        customElements.define('x-control', Control);
        var form = document.createElement('form'), control = document.createElement('x-control');
        control.setAttribute('name', 'answer'); form.appendChild(control); document.body.appendChild(form);
        var internals = control.attachInternals(); internals.setFormValue('custom');
        document.title = [internals.form === form, internals.checkValidity(), internals.willValidate].join(':');
        """, "true:true:true");

    [Theory]
    [InlineData(JsEngineEnum.ShoneJs)]
    [InlineData(JsEngineEnum.ClearScriptV8)]
    public void ClosedRootAndFormInternalsParticipateInLifecycle(JsEngineEnum engine)
    {
        var errors = new List<HtmlScriptError>();
        using var page = HtmlPage.Parse("""
            <form action="https://example.org/submit"><label for="c">Answer</label><input name="first" value="1">
            <x-control id="c" name="answer"><template shadowrootmode="closed"><span>ready</span></template></x-control>
            <input name="last" value="2"></form>
            <script>
            var log = '', result = [];
            class Control extends HTMLElement {
                static get formAssociated() { return true; }
                formAssociatedCallback(form) { if (form) log += 'a'; }
                formDisabledCallback(value) { log += value ? 'd' : 'e'; }
                formResetCallback() { log += 'r'; }
            }
            customElements.define('x-control', Control);
            var control = document.getElementById('c'), i = control.attachInternals(), form = i.form, v = i.validity;
            result.push(control.shadowRoot === null, i.shadowRoot && i.shadowRoot.textContent, i.labels.length);
            i.setFormValue('value here', 'restore');
            i.setValidity({valueMissing:true}, 'required');
            result.push(v.valueMissing, i.validationMessage, form.checkValidity());
            control.disabled = true; result.push(i.willValidate, form.checkValidity());
            control.disabled = false; i.setValidity({}); form.reset(); result.push(v.valid, log);
            document.title = result.join('|');
            </script>
            """, new() { ScriptEngine = engine, OnScriptError = errors.Add });
        Assert.Empty(errors);
        Assert.Equal("true|ready|1|true|required|false|false|true|true|ader", page.Title);
        Assert.Equal("first=1&answer=value+here&last=2", HtmlForms.CreateRequest(page, page.Document.QuerySelector("form")!, null)?.EncodedQuery);
    }

    [Theory]
    [InlineData(JsEngineEnum.ShoneJs)]
    [InlineData(JsEngineEnum.ClearScriptV8)]
    public void CustomStatesInvalidateStylesAndGuardFormApis(JsEngineEnum engine) => Check(engine, """
        class Status extends HTMLElement {}
        customElements.define('x-status', Status);
        var statusNode = document.createElement('x-status'); document.body.appendChild(statusNode);
        var sheet = new CSSStyleSheet(); sheet.replaceSync('x-status { width:11px } x-status:state(ready) { width:22px }');
        document.adoptedStyleSheets = [sheet];
        var i = statusNode.attachInternals(), s = i.states, style = getComputedStyle(statusNode);
        var values = [i instanceof ElementInternals, s === i.states, style.width];
        s.add('ready'); values.push(s.size, s.has('ready'), style.width, s.delete('ready'), style.width);
        try { i.setFormValue('no'); } catch (e) { values.push(e.name); }
        try { statusNode.attachInternals(); } catch (e) { values.push(e.name); }
        document.title = values.join('|');
        """, "true|true|11px|1|true|22px|true|11px|NotSupportedError|NotSupportedError");

    [Theory]
    [InlineData(8, 96)]
    [InlineData(200, 5)]
    public async Task InitialShadowTreesCountTowardsDocumentLimits(int nodes, int depth)
    {
        using var browser = new HtmlBrowser(new HtmlBrowserOptions
        {
            ScriptMode = HtmlBrowserScriptMode.Disabled, MaximumDocumentNodes = nodes, MaximumDocumentDepth = depth
        });
        await browser.LoadHtmlAsync("<div><template shadowrootmode='closed'><div><span>too deep</span></div><i></i></template></div>");
        Assert.Null(browser.Page);
        Assert.Contains("DOM size or depth limit", browser.Status);
    }

    [Theory]
    [InlineData(JsEngineEnum.ShoneJs)]
    [InlineData(JsEngineEnum.ClearScriptV8)]
    public void NestedDeclarativeRootsUpgradeAndCanOnlyBeClaimedOnce(JsEngineEnum engine)
    {
        var errors = new List<HtmlScriptError>();
        using var page = HtmlPage.Parse("""
            <div id='host'><template shadowrootmode='open'><x-child><template shadowrootmode='open'><b>ready</b></template></x-child></template></div>
            <script>
            var host = document.getElementById('host'), root = host.shadowRoot, log = [];
            class Child extends HTMLElement {
                connectedCallback() { log.push(this.shadowRoot.textContent); }
                disconnectedCallback() { log.push('gone'); }
            }
            customElements.define('x-child', Child);
            try { host.attachShadow({mode:'closed'}); } catch(e) { log.push(e.name); }
            log.push(host.attachShadow({mode:'open'}) === root, root.children.length);
            try { host.attachShadow({mode:'open'}); } catch(e) { log.push(e.name); }
            document.title = log.join('|');
            </script>
            """, new() { ScriptEngine = engine, OnScriptError = errors.Add });
        Assert.Empty(errors);
        Assert.Equal("ready|NotSupportedError|gone|true|0|NotSupportedError", page.Title);
    }

    [Theory]
    [InlineData(JsEngineEnum.ShoneJs)]
    [InlineData(JsEngineEnum.ClearScriptV8)]
    [InlineData(JsEngineEnum.Jaunt)]
    public async Task TemplateInnerHtmlPopulatesContentUnderBrowserLimits(JsEngineEnum engine)
    {
        using var browser = new HtmlBrowser(new HtmlBrowserOptions
        {
            ScriptMode = HtmlBrowserScriptMode.TrustedInProcess,
            ScriptOptions = new HtmlPageOptions { ScriptEngine = engine }
        });
        await browser.LoadHtmlAsync("""
            <template id='t'></template>
            <script>
            var t = document.getElementById('t');
            t.innerHTML = '<div class="a"><span>hi</span></div>';
            document.title = [t.content.childNodes.length, t.content.querySelector('span').textContent,
                t.innerHTML.indexOf('span') > 0, t.childNodes.length].join(':');
            </script>
            """);
        Assert.Equal("1:hi:true:0", browser.Page?.Title);
    }

    [Theory]
    [InlineData(JsEngineEnum.ShoneJs)]
    [InlineData(JsEngineEnum.ClearScriptV8)]
    [InlineData(JsEngineEnum.Jaunt)]
    public async Task SlotAssignedNodesAndElementsExposeDistributedChildren(JsEngineEnum engine)
    {
        using var browser = new HtmlBrowser(new HtmlBrowserOptions
        {
            ScriptMode = HtmlBrowserScriptMode.TrustedInProcess,
            ScriptOptions = new HtmlPageOptions { ScriptEngine = engine }
        });
        await browser.LoadHtmlAsync("""
            <div id="host"><span id="named" slot="x">named</span><i id="fallback">light</i></div>
            <script>
            const host = document.getElementById('host');
            const root = host.attachShadow({mode: 'open'});
            root.innerHTML = '<slot name="x"></slot><slot></slot>';
            const slots = root.querySelectorAll('slot');
            const named = slots[0], fallback = slots[1];
            document.title = [named.assignedNodes().length, named.assignedNodes({flatten: true}).length,
                named.assignedElements()[0].id, fallback.assignedNodes().length,
                fallback.assignedElements()[0].id].join(':');
            </script>
            """);
        Assert.Equal("1:1:named:1:fallback", browser.Page?.Title);
    }

    [Fact]
    public void NativeSubclassConstructorReceivesTheUpgradedNodeInV8() => Check(JsEngineEnum.ClearScriptV8, """
        class Counter extends HTMLElement {
            constructor() { super(); this.attachShadow({mode:'open'}).innerHTML = '<b>ok</b>'; }
        }
        customElements.define('my-counter', Counter);
        var counter = document.createElement('my-counter');
        var other = new Counter();
        document.title = counter.shadowRoot.firstChild.textContent + ':' + other.localName + ':' + other.shadowRoot.textContent;
        """, "ok:my-counter:ok");
}
