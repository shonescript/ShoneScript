namespace ShoneHtml.Tests;

public sealed class HtmlAttributeCreationTests
{
    [Theory]
    [InlineData(JsEngineEnum.ShoneJs)]
    [InlineData(JsEngineEnum.ClearScriptV8)]
    [InlineData(JsEngineEnum.Jaunt)]
    public void CreatedAttributeKeepsIdentityThroughReplacementAndReattachment(JsEngineEnum engine) => Run(engine, """
        const el = document.createElement('div');
        const map = el.attributes;
        const attr = document.createAttribute('DATA-Test');
        if (!(attr instanceof Attr) || !(attr instanceof Node) || attr.nodeType !== 2 ||
            attr.ownerElement !== null || attr.ownerDocument !== document || attr.value !== '' ||
            attr.name !== 'data-test' || attr.nodeName !== attr.name || attr.localName !== attr.name ||
            attr.prefix !== null || attr.namespaceURI !== null || !attr.specified) throw Error('fresh Attr');
        attr.value = 'a';
        if (el.setAttributeNode(attr) !== null || attr.ownerElement !== el || map.length !== 1 ||
            map[0] !== attr || el.getAttributeNode('DATA-test') !== attr || map.getNamedItem('data-test') !== attr ||
            el.dataset.test !== 'a' || map.setNamedItem(attr) !== attr) throw Error('attach');
        attr.nodeValue = 'b';
        if (el.getAttribute('data-test') !== 'b' || attr.textContent !== 'b') throw Error('nodeValue');
        el.setAttribute('data-test', 'c');
        const next = document.createAttribute('data-test');
        next.textContent = 'd';
        if (map.setNamedItem(next) !== attr || attr.ownerElement !== null || attr.ownerDocument !== document || attr.value !== 'c' ||
            next.ownerElement !== el || map.item(0) !== next || el.dataset.test !== 'd') throw Error('replace');
        attr.value = 'e';
        if (el.removeAttributeNode(next) !== next || next.ownerElement !== null || next.value !== 'd' ||
            map.length !== 0 || el.setAttributeNode(attr) !== null || el.dataset.test !== 'e' ||
            map.removeNamedItem('data-test') !== attr || attr.ownerElement !== null) throw Error('reattach');
        """);

    [Theory]
    [InlineData(JsEngineEnum.ShoneJs)]
    [InlineData(JsEngineEnum.ClearScriptV8)]
    [InlineData(JsEngineEnum.Jaunt)]
    public void NamespaceAndLocalNameDetermineWhichAttributeIsReplacedOrRemoved(JsEngineEnum engine) => Run(engine, """
        const el = document.createElementNS('http://www.w3.org/2000/svg', 'use');
        const map = el.attributes;
        const first = document.createAttributeNS('urn:a', 'x:Ref');
        const other = document.createAttributeNS('urn:b', 'x:Ref');
        const plain = document.createAttributeNS('', 'Ref');
        if (first.prefix !== 'x' || first.localName !== 'Ref' || first.name !== 'x:Ref' ||
            first.namespaceURI !== 'urn:a' || first.nodeName !== 'x:Ref' || first.ownerDocument !== document ||
            plain.namespaceURI !== null || plain.name !== 'Ref') throw Error('namespace metadata');
        if (el.setAttributeNodeNS(first) !== null || map.setNamedItemNS(other) !== null ||
            el.setAttributeNode(plain) !== null || map.length !== 3 || map.getNamedItemNS('', 'Ref') !== plain)
            throw Error('distinct namespaces');
        first.value = 'a';
        other.value = 'b';
        if (first.value !== 'a' || other.value !== 'b' || el.getAttributeNS('urn:b', 'Ref') !== 'b')
            throw Error('independent values');
        const next = document.createAttributeNS('urn:a', 'y:Ref');
        next.value = 'c';
        if (map.setNamedItem(next) !== first || first.ownerElement !== null || first.value !== 'a' ||
            el.getAttributeNodeNS('urn:a', 'Ref') !== next || map.length !== 3) throw Error('change prefix');
        el.setAttributeNS('urn:a', 'y:Ref', 'updated');
        if (map.removeNamedItemNS('urn:a', 'Ref') !== next || next.value !== 'updated' || next.ownerElement !== null ||
            el.removeAttributeNode(other) !== other || map.removeNamedItemNS('', 'Ref') !== plain || map.length !== 0)
            throw Error('remove by namespace');
        const xml = document.implementation.createDocument(null, 'root');
        const mixed = xml.createAttribute('Mixed');
        if (mixed.name !== 'Mixed' || mixed.ownerDocument !== xml) throw Error('XML document');
        el.setAttributeNode(mixed);
        el.removeAttributeNode(mixed);
        if (mixed.ownerDocument !== document || mixed.ownerElement !== null) throw Error('adopt on attach');
        """);

    [Theory]
    [InlineData(JsEngineEnum.ShoneJs)]
    [InlineData(JsEngineEnum.ClearScriptV8)]
    [InlineData(JsEngineEnum.Jaunt)]
    public void InvalidNamesAndOwnershipErrorsLeaveElementsUnchanged(JsEngineEnum engine) => Run(engine, """
        function expect(name, action) {
            try { action(); } catch (e) {
                if (e.name === name && (name === 'TypeError' || e instanceof DOMException)) return;
                throw Error('expected ' + name + ', got ' + e.name);
            }
            throw Error('missing ' + name);
        }
        expect('TypeError', () => document.createAttribute());
        expect('TypeError', () => document.createAttributeNS(null));
        expect('InvalidCharacterError', () => document.createAttribute('bad name'));
        expect('NamespaceError', () => document.createAttributeNS('', 'x:name'));
        expect('NamespaceError', () => document.createAttributeNS('urn:a', 'xml:lang'));
        expect('NamespaceError', () => document.createAttributeNS('urn:a', 'xmlns'));
        const a = document.createElement('div'), b = document.createElement('div');
        const attr = document.createAttribute('title');
        a.setAttributeNode(attr);
        expect('TypeError', () => a.attributes.setNamedItem(b));
        expect('InUseAttributeError', () => b.setAttributeNodeNS(attr));
        expect('InUseAttributeError', () => b.attributes.setNamedItem(attr));
        expect('NotFoundError', () => a.removeAttributeNode(document.createAttribute('title')));
        expect('NotFoundError', () => b.attributes.removeNamedItemNS(null, 'title'));
        if (b.attributes.length !== 0 || a.getAttributeNode('title') !== attr) throw Error('changed on error');
        """);

    [Fact]
    public void AttributeChangesResetCanvasStateOnlyForPlainDimensions() => Run(JsEngineEnum.ShoneJs, """
        const canvas = document.createElement('canvas');
        const ctx = canvas.getContext('2d');
        const width = document.createAttribute('width');
        width.value = '20';
        ctx.globalAlpha = 0.5;
        canvas.setAttributeNode(width);
        if (ctx.globalAlpha !== 1 || canvas.width !== 20) throw Error('attach width');
        ctx.globalAlpha = 0.5;
        canvas.attributes.setNamedItemNS(document.createAttributeNS('urn:a', 'p:width'));
        if (ctx.globalAlpha !== 0.5) throw Error('namespaced width');
        width.value = '30';
        if (ctx.globalAlpha !== 1 || canvas.width !== 30) throw Error('update width');
        ctx.globalAlpha = 0.5;
        canvas.attributes.removeNamedItem('width');
        if (ctx.globalAlpha !== 1 || canvas.width !== 300) throw Error('remove width');
        """);

    private static void Run(JsEngineEnum engine, string script)
    {
        var errors = new List<HtmlScriptError>();
        using var page = HtmlPage.Parse($"<script>{script}\ndocument.title = 'PASS';</script>",
            new() { ScriptEngine = engine, OnScriptError = errors.Add });
        Assert.Empty(errors);
        Assert.Equal("PASS", page.Title);
    }
}
