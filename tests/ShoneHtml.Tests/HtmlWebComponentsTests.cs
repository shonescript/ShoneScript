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
