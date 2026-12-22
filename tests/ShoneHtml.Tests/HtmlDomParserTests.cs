namespace ShoneHtml.Tests;

public sealed class HtmlDomParserTests
{
    [Fact]
    public void JauntCanAppendParsedSvgSpriteToHtml() => Run("""
        const ns = 'http://www.w3.org/2000/svg', xlink = 'http://www.w3.org/1999/xlink';
        const markup = `<svg xmlns="${ns}" xmlns:xlink="${xlink}" id="sprite" viewBox="0 0 24 24">
            <symbol id="login"><linearGradient id="paint"/><path d="M0 0H8"/></symbol>
            <use xlink:href="#login"/><script>document.title = 'ran'<\/script>
        </svg>`;
        const parsed = new DOMParser().parseFromString(markup, 'image/svg+xml');
        const root = parsed.documentElement, symbol = parsed.getElementById('login');
        if (!(parsed instanceof XMLDocument && parsed instanceof Document) || parsed.body !== null ||
            parsed.contentType !== 'image/svg+xml' || root.ownerDocument !== parsed ||
            !(root instanceof SVGSVGElement && root instanceof SVGElement) || root.namespaceURI !== ns ||
            root.tagName !== 'svg' || root.getAttribute('viewBox') !== '0 0 24 24' || root.hasAttribute('viewbox'))
            throw Error('SVG root: ' + root.outerHTML);
        const use = root.querySelector('use');
        if (!(symbol instanceof SVGElement) || symbol.firstElementChild.localName !== 'linearGradient' ||
            !(symbol.lastElementChild instanceof SVGGeometryElement) || use.getAttributeNS(xlink, 'href') !== '#login' ||
            use.getAttributeNode('xlink:href').prefix !== 'xlink') throw Error('sprite children');
        document.body.append(root);
        if (parsed.documentElement !== null || document.getElementById('sprite') !== root ||
            document.querySelector('#login') !== symbol || symbol.ownerDocument !== document ||
            root.ownerDocument !== document || root.getAttribute('viewBox') !== '0 0 24 24' ||
            document.title === 'ran') throw Error('adopt parsed sprite');
        const prefixed = new DOMParser().parseFromString(`<s:svg xmlns:s="${ns}"/>`, 'IMAGE/SVG+XML; charset=utf-8');
        const second = document.body.appendChild(prefixed.documentElement);
        if (!(second instanceof SVGSVGElement) || second.tagName !== 's:svg' || second.prefix !== 's')
            throw Error('prefixed SVG: ' + second.outerHTML);
        """);

    [Fact]
    public void JauntPreservesXmlQualifiedNamesCaseAndContent() => Run("""
        const parser = new DOMParser();
        for (const type of ['text/xml', 'application/xml']) {
            const doc = parser.parseFromString('<?xml version="1.0"?><!--before-->' +
                '<p:Root xmlns:p="urn:Example" p:Attr="yes" Mixed="A" mixed="B">' +
                '<Item> A &amp; <![CDATA[<B>]]></Item><item/></p:Root>', '  ' + type.toUpperCase() + ' ; charset=utf-8');
            const root = doc.documentElement;
            if (!(doc instanceof XMLDocument) || doc.contentType !== type || !(doc.firstChild instanceof Comment) ||
                root.nodeName !== 'p:Root' || root.tagName !== 'p:Root' || root.prefix !== 'p' ||
                root.namespaceURI !== 'urn:Example' || root.localName !== 'Root' || root instanceof HTMLElement ||
                root.getAttribute('Mixed') !== 'A' || root.getAttribute('mixed') !== 'B' ||
                root.getAttributeNS('urn:Example', 'Attr') !== 'yes') throw Error('qualified names: ' + root.outerHTML);
            const item = root.firstChild;
            if (item.tagName !== 'Item' || item.namespaceURI !== null || item.textContent !== ' A & <B>' ||
                root.getElementsByTagNameNS(null, 'Item').length !== 1 || doc.getElementsByTagName('Item').length !== 1)
                throw Error('XML contents: ' + item.outerHTML);
        }
        """);

    [Fact]
    public void JauntDistinguishesXhtmlAndHtmlAndRejectsUnknownTypes() => Run("""
        const parser = new DOMParser();
        const html = parser.parseFromString('<STRONG>ok</STRONG>', 'Text/HTML; Charset=UTF-8');
        if (html instanceof XMLDocument || html.contentType !== 'text/html' ||
            html.body.firstChild.localName !== 'strong') throw Error('HTML parsing');
        const xhtml = parser.parseFromString('<div xmlns="http://www.w3.org/1999/xhtml" MyAttr="ok"><Mixed/></div>',
            'application/xhtml+xml');
        const root = xhtml.documentElement;
        if (!(xhtml instanceof XMLDocument) || xhtml.contentType !== 'application/xhtml+xml' ||
            !(root instanceof HTMLElement) || root.tagName !== 'div' || root.firstChild.nodeName !== 'Mixed' ||
            root.getAttribute('MyAttr') !== 'ok' || !root.hasAttribute('MyAttr') || root.hasAttribute('myattr'))
            throw Error('XHTML parsing: ' + root.outerHTML);
        for (const type of [undefined, 'application/json', 'image/svg+xmlx', 'application/example+xml']) {
            try { parser.parseFromString('<foo/>', type); } catch (error) {
                if (error.name === 'TypeError') continue;
                throw error;
            }
            throw Error('accepted ' + type);
        }
        """);

    [Fact]
    public void JauntReturnsParserErrorWithoutResolvingEntitiesOrExposingPartialTrees() => Run("""
        const parser = new DOMParser();
        for (const source of ['', '<a/><b/>', '<a><b></a>', '<p:bad/>',
            '<!DOCTYPE a [<!ENTITY secret SYSTEM "file:///unavailable.xml">]><a>&secret;</a>',
            '<!DOCTYPE a [<!ENTITY expansion "expanded">]><a>&expansion;</a>']) {
            const parsed = parser.parseFromString(source, 'Image/SVG+XML; charset="utf-8"');
            if (!(parsed instanceof XMLDocument) || parsed.contentType !== 'image/svg+xml' ||
                parsed.documentElement.localName !== 'parsererror' || parsed.querySelector('a') !== null)
                throw Error('expected parsererror: ' + source);
        }
        """);

    [Fact]
    public async Task JauntEnforcesDocumentLimitsDuringXmlParsing()
    {
        using var browser = new HtmlBrowser(new HtmlBrowserOptions
        {
            EnableTrustedScripts = true, ScriptOptions = new() { ScriptEngine = JsEngineEnum.Jaunt },
            MaximumResponseBytes = 2048, MaximumDocumentNodes = 30, MaximumDocumentDepth = 10
        });
        await browser.LoadHtmlAsync("""
            <script>
            const parser = new DOMParser();
            for (const source of ['<a>' + '字'.repeat(1024) + '</a>', '<a>'.repeat(11) + '</a>'.repeat(11),
                '<a>' + '<b/>'.repeat(30) + '</a>']) {
                try { parser.parseFromString(source, 'application/xml'); }
                catch (error) { if (error.name === 'TypeError') document.title += 'X'; }
            }
            </script>
            """);
        Assert.Equal("XXX", browser.Page?.Title);
    }

    private static void Run(string script)
    {
        var errors = new List<HtmlScriptError>();
        using var page = HtmlPage.Parse($"<body><script>{script}\ndocument.title = 'PASS';</script>",
            new() { ScriptEngine = JsEngineEnum.Jaunt, OnScriptError = errors.Add });
        Assert.True(errors.Count == 0, string.Join(Environment.NewLine, errors.Select(error => error.Exception.Message)));
        Assert.Equal("PASS", page.Title);
    }
}
