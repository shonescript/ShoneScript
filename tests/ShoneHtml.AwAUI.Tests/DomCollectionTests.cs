namespace ShoneHtml.AwAUI.Tests;

public sealed class DomCollectionTests
{
    [Theory]
    [InlineData(JsEngineEnum.ShoneJs)]
    [InlineData(JsEngineEnum.ClearScriptV8)]
    public void ClassQueriesAreLiveAndScopedToDescendants(JsEngineEnum engine)
    {
        var errors = new List<HtmlScriptError>();
        using var page = HtmlPage.Parse("""
            <!doctype html><main class="hit a:b"><div class="a:b hit" id="one"></div><div class="hits"></div></main>
            <div class="hit a:b" id="two"></div><script>
              const results = document.getElementsByClassName(' hit\ta:b hit\n');
              const root = document.querySelector('main'), first = root.firstElementChild;
              const scoped = root.getElementsByClassName('hit');
              const snapshot = root.querySelectorAll('.hit');
              if (results.length !== 3 || results[0] !== root || results.item(1) !== first ||
                  scoped.length !== 1 || scoped[0] !== first || scoped[1] !== undefined || scoped.item(1) !== null ||
                  document.getElementsByClassName('  ').length || document.getElementsByClassName('Hit').length)
                throw new Error('class token matching');
              first.classList.remove('hit');
              const next = document.createElement('div'); next.className = 'hit a:b'; root.appendChild(next);
              if (scoped[0] !== next || results[1] !== next || snapshot[0] !== first) throw new Error('live results');
              root.remove();
              if (scoped.length !== 1 || results.length !== 1 || results[0].id !== 'two') throw new Error('detached tree');
              document.title = 'PASS';
            </script>
            """, new() { ScriptEngine = engine, OnScriptError = errors.Add });
        Assert.Empty(errors);
        Assert.Equal("PASS", page.Title);
    }

    [Theory]
    [InlineData(JsEngineEnum.ShoneJs)]
    [InlineData(JsEngineEnum.ClearScriptV8)]
    public void TagNamespaceAndNameQueriesUseBrowserCollections(JsEngineEnum engine)
    {
        var errors = new List<HtmlScriptError>();
        using var page = HtmlPage.Parse("""
            <!doctype html><form name=search><input name=q id=query><input name=q id=item></form>
            <svg><linearGradient id=g></linearGradient></svg><a href='/'>link</a><a name=anchor></a><img id=logo>
            <script id=boot>
              const form = document.forms.search, fields = form.getElementsByTagName('INPUT');
              const named = document.getElementsByName('q'), svg = document.querySelector('svg');
              if (!(fields instanceof HTMLCollection) || !(named instanceof NodeList) || fields.length !== 2 ||
                  fields.q !== named[0] || fields.query !== fields[0] || fields.namedItem('item') !== fields.item(1) ||
                  fields.namedItem('') !== null || fields.namedItem('missing') !== null || !(0 in fields) || (2 in fields))
                throw new Error('indexed and named properties');
              if (document.getElementsByTagName('*')[0] !== document.documentElement || form.getElementsByTagName('*').length !== 2 ||
                  document.getElementsByTagNameNS(svg.namespaceURI, '*').length !== 2 ||
                  svg.getElementsByTagNameNS('*', 'linearGradient')[0].id !== 'g' ||
                  document.getElementsByTagNameNS(null, '*').length) throw new Error('namespaces');
              if (document.scripts.boot !== document.currentScript || document.links.length !== 1 || document.anchors.length !== 1 ||
                  document.images.logo !== document.querySelector('img') || document.children[0] !== document.documentElement ||
                  document.forms !== document.forms || form.children !== form.children) throw new Error('document collections');
              named[0].name = 'changed';
              if (named.length !== 1 || named[0] !== fields[1] || fields.q !== named[0]) throw new Error('name mutation');
              document.addEventListener('DOMContentLoaded', () => { if (document.currentScript === null) document.title = 'PASS'; });
            </script>
            """, new() { ScriptEngine = engine, OnScriptError = errors.Add });
        Assert.Empty(errors);
        Assert.Equal("PASS", page.Title);
    }

    [Theory]
    [InlineData(JsEngineEnum.ShoneJs)]
    [InlineData(JsEngineEnum.ClearScriptV8)]
    public void SearchPageBootstrapCanQueryActivateAndMeasure(JsEngineEnum engine)
    {
        var errors = new List<HtmlScriptError>();
        using var page = HtmlPage.Parse("""
            <!doctype html><input type=checkbox class=toggle><a href="https://example.test/q?q=1">Search</a>
            <script>
              const control = document.getElementsByClassName('toggle')[0];
              const script = document.getElementsByTagName('script')[0];
              if (window.self !== window || parent !== top || !navigator.languages.length ||
                  document.visibilityState !== 'visible' || typeof document.cookie !== 'string' ||
                  script !== document.currentScript || script.src !== '' || document.links[0].pathname !== '/q')
                throw new Error('page environment');
              const comment = document.createComment('marker');
              document.body.insertBefore(comment, script);
              if (!comment.getRootNode().isSameNode(document) || !document.body.hasChildNodes() ||
                  control.getAttributeNames().indexOf('class') < 0) throw new Error('tree helpers');
              let clicks = 0;
              control.addEventListener('click', () => { clicks++; control.click(); });
              control.click();
              if (!control.checked || clicks !== 1) throw new Error('activation');
              performance.mark('start', {startTime: 2});
              performance.mark('end', {startTime: 6});
              const duration = performance.measure('boot', 'start', 'end');
              if (duration.duration !== 4 || performance.getEntries().length !== 3 ||
                  performance.getEntriesByName('boot')[0] !== duration) throw new Error('timing');
              performance.clearMarks(); performance.clearMeasures('boot');
              if (performance.getEntriesByType('mark').length || performance.getEntries().length) throw new Error('clear');
              document.title = 'PASS';
            </script>
            """, new() { ScriptEngine = engine, OnScriptError = errors.Add });
        Assert.Empty(errors);
        Assert.Equal("PASS", page.Title);
    }

    [Theory]
    [InlineData(JsEngineEnum.ShoneJs)]
    [InlineData(JsEngineEnum.ClearScriptV8)]
    public void SearchPageScriptsCanReadLegacyTimingPluginsAndStorage(JsEngineEnum engine)
    {
        var errors = new List<HtmlScriptError>();
        using var page = HtmlPage.Parse("""
            <script>
              if (!(performance.timing.navigationStart > 0) || performance.timing.navigationStart !== performance.timeOrigin ||
                  performance.navigation.type !== 0) throw new Error('navigation timing');
              if (navigator.mimeTypes.length !== 0 || navigator.plugins.length !== 0 ||
                  navigator.mimeTypes.item(0) !== null || navigator.plugins.namedItem('pdf') !== null) throw new Error('plugins');
              if (!(localStorage instanceof Storage) || !(sessionStorage instanceof Storage)) throw new Error('Storage');
              if (localStorage.setItem !== Storage.prototype.setItem) throw new Error('storage prototype');
              localStorage.setItem('test', 42);
              if (localStorage.test !== '42' || localStorage.key(0) !== 'test' || sessionStorage.getItem('test') !== null)
                throw new Error('storage keys');
              localStorage.test = 'ok';
              if (localStorage.getItem('test') !== 'ok' || localStorage.length !== 1) throw new Error('storage update');
              localStorage.clear();
              if (localStorage.length !== 0 || localStorage.test !== undefined) throw new Error('storage clear');
              if (btoa('\x00\xff') !== 'AP8=' || atob(' AP8\n') !== '\x00\xff') throw new Error('binary');
              let invalid = 0;
              try { btoa('中'); } catch (e) { if (e.name === 'InvalidCharacterError') invalid++; }
              try { atob('a='); } catch (e) { if (e.name === 'InvalidCharacterError') invalid++; }
              if (invalid === 2) document.title = 'PASS';
            </script>
            """, new() { ScriptEngine = engine, OnScriptError = errors.Add });
        Assert.Empty(errors);
        Assert.Equal("PASS", page.Title);
    }

    [Fact]
    public void V8SupportsCollectionIterationAndPropertyEnumeration()
    {
        var errors = new List<HtmlScriptError>();
        using var page = HtmlPage.Parse("""
            <i id=x></i><i id=y></i><script>
              const list = document.querySelectorAll('i'), items = document.getElementsByTagName('i');
              const names = [];
              for (const node of items) names.push(node.id);
              if ([...list][0] !== items.x || [...list.keys()].join() !== '0,1' || list.entries().next().value[1] !== items[0] ||
                  list.values().next().value !== items.x || Object.keys(items).join() !== '0,1' || Object.hasOwn(items, 'length') ||
                  !Object.hasOwn(items, 'x') || Array.prototype.slice.call(items)[1] !== items.y) throw new Error('collection proxy');
              document.title = names.join();
            </script>
            """, new() { ScriptEngine = JsEngineEnum.ClearScriptV8, OnScriptError = errors.Add });
        Assert.Empty(errors);
        Assert.Equal("x,y", page.Title);
    }
}
