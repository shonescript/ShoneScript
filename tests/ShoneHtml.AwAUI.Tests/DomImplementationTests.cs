namespace ShoneHtml.AwAUI.Tests;

public sealed class DomImplementationTests
{
    [Theory]
    [InlineData(JsEngineEnum.ShoneJs)]
    [InlineData(JsEngineEnum.ClearScriptV8)]
    public void JQuerySupportProbeAndParseHtmlUseAnIndependentDocument(JsEngineEnum engine)
    {
        List<HtmlScriptError> errors = [];
        using var page = HtmlPage.Parse("""
            <!doctype html><base href="https://main.example/"><title>main</title><body><script>
              const impl = document.implementation;
              if (impl !== document.implementation || !(impl instanceof DOMImplementation) || !impl.hasFeature('unknown', '1'))
                throw new Error('implementation identity');
              const body = impl.createHTMLDocument('').body;
              body.innerHTML = '<form></form><form></form>';
              if (body.childNodes.length !== 2 || body.ownerDocument.forms.length !== 2 || document.forms.length)
                throw new Error('jQuery support.createHTMLDocument');
              const doc = impl.createHTMLDocument('');
              if (!(doc instanceof HTMLDocument) || doc === body.ownerDocument || doc.implementation === impl ||
                  doc.body.childNodes.length || doc.defaultView !== null || doc.currentScript !== null ||
                  doc.location !== null || doc.URL !== 'about:blank' || doc.documentURI !== doc.URL || doc.baseURI !== doc.URL ||
                  doc.readyState !== 'complete' || doc.contentType !== 'text/html' || doc.compatMode !== 'CSS1Compat')
                throw new Error('detached document');
              const base = doc.createElement('base');
              base.href = 'https://detached.example/sub/';
              doc.head.appendChild(base);
              doc.body.innerHTML = '<a href="relative">link</a>';
              const a = doc.links[0];
              if (a.href !== 'https://detached.example/sub/relative' || a.baseURI !== base.href ||
                  doc.baseURI !== base.href || doc.URL !== 'about:blank' || document.baseURI !== 'https://main.example/')
                throw new Error('independent base URL');
              const img = doc.createElement('img');
              img.src = 'image.png';
              a.classList.add('example');
              a.dataset.example = '1';
              a.style.width = '30px';
              if (img.src !== 'https://detached.example/sub/image.png' || a.offsetWidth || a.getBoundingClientRect().width)
                throw new Error('detached resources or layout');
              doc.title = 'changed';
              if (doc.title !== 'changed' || doc.hasFocus() || doc.activeElement !== doc.body || !doc.hidden ||
                  doc.visibilityState !== 'hidden' || document.defaultView !== window || document.hidden)
                throw new Error('document state');
            </script>
            """, new() { ScriptEngine = engine, OnScriptError = errors.Add });
        Assert.Empty(errors);
        Assert.Equal("main", page.Title);
        Assert.Equal(0, page.Version);
    }

    [Theory]
    [InlineData(JsEngineEnum.ShoneJs)]
    [InlineData(JsEngineEnum.ClearScriptV8)]
    public void HtmlSkeletonDistinguishesMissingEmptyAndTextTitles(JsEngineEnum engine)
    {
        List<HtmlScriptError> errors = [];
        using var page = HtmlPage.Parse("""
            <!doctype html><body><script>
              const impl = document.implementation, doc = impl.createHTMLDocument();
              if (!(doc instanceof Document) || doc.ownerDocument !== null || doc.childNodes.length !== 2 ||
                  doc.firstChild !== doc.doctype || !(doc.doctype instanceof DocumentType) || doc.doctype.name !== 'html' ||
                  doc.doctype.ownerDocument !== doc || doc.documentElement.firstChild !== doc.head || doc.documentElement.lastChild !== doc.body ||
                  doc.head.firstChild !== null || impl.createHTMLDocument(undefined).head.firstChild !== null)
                throw new Error('skeleton');
              const empty = impl.createHTMLDocument('').head.firstChild;
              if (empty.tagName !== 'TITLE' || empty.firstChild.nodeType !== 3 || empty.firstChild.nodeValue !== '')
                throw new Error('empty title');
              const literal = impl.createHTMLDocument('<em>X</em>');
              if (literal.title !== '<em>X</em>' || literal.querySelector('em') || impl.createHTMLDocument(null).title !== 'null')
                throw new Error('literal title');
              document.title = 'PASS';
            </script>
            """, new() { ScriptEngine = engine, OnScriptError = errors.Add });
        Assert.Empty(errors);
        Assert.Equal("PASS", page.Title);
    }

    [Theory]
    [InlineData(JsEngineEnum.ShoneJs)]
    [InlineData(JsEngineEnum.ClearScriptV8)]
    public void DetachedNodesBecomeConnectedToTheirOwnDocumentAndCanBeTransferred(JsEngineEnum engine)
    {
        List<HtmlScriptError> errors = [];
        using var page = HtmlPage.Parse("""
            <!doctype html><body><input><script>
              const doc = document.implementation.createHTMLDocument(), input = document.querySelector('input');
              input.focus();
              const el = doc.createElement('button'), text = doc.createTextNode('X');
              if (text.ownerDocument !== doc || el.isConnected || !doc.isConnected || !doc.body.isConnected)
                throw new Error('initial ownership');
              el.appendChild(text);
              doc.body.append(el, 'Y');
              el.focus();
              if (!el.isConnected || el.getRootNode() !== doc || el.ownerDocument !== doc || doc.body.lastChild.ownerDocument !== doc ||
                  document.activeElement !== input || doc.activeElement !== doc.body)
                throw new Error('connection and focus');
              const copy = document.importNode(el, true);
              if (copy === el || copy.firstChild === text || copy.ownerDocument !== document || copy.firstChild.ownerDocument !== document ||
                  copy.isConnected || el.ownerDocument !== doc || el.parentNode !== doc.body)
                throw new Error('import');
              if (document.adoptNode(el) !== el || el.parentNode !== null || el.isConnected || text.ownerDocument !== document)
                throw new Error('adopt');
              document.body.appendChild(el);
              if (!el.isConnected || text.getRootNode() !== document) throw new Error('reinsert');
              document.title = 'PASS';
            </script>
            """, new() { ScriptEngine = engine, OnScriptError = errors.Add });
        Assert.Empty(errors);
        Assert.Equal("PASS", page.Title);
    }

    [Theory]
    [InlineData(JsEngineEnum.ShoneJs)]
    [InlineData(JsEngineEnum.ClearScriptV8)]
    public void XmlDocumentsPreserveNamespacesAndAdoptTheSuppliedDocumentType(JsEngineEnum engine)
    {
        List<HtmlScriptError> errors = [];
        using var page = HtmlPage.Parse("""
            <!doctype html><body><script>
              const impl = document.implementation, type = impl.createDocumentType('p:Root', 'public', 'system');
              if (type.name !== 'p:Root' || type.publicId !== 'public' || type.systemId !== 'system' || type.ownerDocument !== document)
                throw new Error('doctype');
              const doc = impl.createDocument('urn:test', 'p:Root', type), root = doc.documentElement;
              if (!(doc instanceof XMLDocument) || !(doc instanceof Document) || doc.contentType !== 'application/xml' ||
                  doc.doctype !== type || type.ownerDocument !== doc || root.ownerDocument !== doc || root.tagName !== 'p:Root' ||
                  root.localName !== 'Root' || root.prefix !== 'p' || root.namespaceURI !== 'urn:test' || doc.defaultView !== null)
                throw new Error('xml document');
              const empty = impl.createDocument(null, '');
              if (empty.documentElement !== null || empty.doctype !== null || empty.createElement('Case').tagName !== 'Case' ||
                  empty.createElementNS(null, 'Item').namespaceURI !== null ||
                  impl.createDocument('http://www.w3.org/2000/svg', 'svg').contentType !== 'image/svg+xml')
                throw new Error('empty and SVG documents');
              let error = '';
              try { impl.createDocument(null, 'p:root', type); } catch (e) { error = e.name; }
              if (error !== 'NamespaceError' || doc.doctype !== type) throw new Error('namespace validation: ' + error);
              document.title = 'PASS';
            </script>
            """, new() { ScriptEngine = engine, OnScriptError = errors.Add });
        Assert.Empty(errors);
        Assert.Equal("PASS", page.Title);
    }
}
