namespace ShoneHtml.Tests;

public sealed class HtmlDomCallbackProjectionTests
{
    [Theory]
    [InlineData(JsEngineEnum.Jaunt)]
    [InlineData(JsEngineEnum.ShoneJs)]
    [InlineData(JsEngineEnum.ClearScriptV8)]
    public void MetadataPropertiesReflectAttributesAndDefaultToEmptyStrings(JsEngineEnum engine) => Run(engine, """
        const meta = document.createElement('meta');
        meta.name = 'description';
        meta.httpEquiv = 'content-language';
        document.head.appendChild(meta);
        const initial = meta.content.trim();
        meta.setAttribute('content', '  summary  ');
        const text = document.querySelector('meta[name=description]').content.trim();
        meta.content = 'updated';
        document.title = [initial, text, meta.getAttribute('content'), meta.getAttribute('http-equiv'),
            document.createElement('template').content instanceof DocumentFragment].join('|');
        """, "|summary|updated|content-language|true");

    [Theory]
    [InlineData(JsEngineEnum.Jaunt)]
    [InlineData(JsEngineEnum.ShoneJs)]
    [InlineData(JsEngineEnum.ClearScriptV8)]
    public void LegacyNavigatorFieldsExposeStringsForVersionChecks(JsEngineEnum engine) => Run(engine, """
        const nav = window.navigator;
        document.title = [nav.appVersion.indexOf('5.0') === 0, nav.userAgent === 'Mozilla/' + nav.appVersion,
            nav.appCodeName, nav.appName, nav.product, nav.productSub, nav.vendor.trim(), nav.vendorSub].join('|');
        """, "true|true|Mozilla|Netscape|Gecko|20030107|Google Inc.|");

    [Theory]
    [InlineData(JsEngineEnum.Jaunt)]
    [InlineData(JsEngineEnum.ShoneJs)]
    [InlineData(JsEngineEnum.ClearScriptV8)]
    public void WindowNameIsInitiallyEmptyAndReflectsStringWrites(JsEngineEnum engine) => Run(engine, """
        const descriptor = Object.getOwnPropertyDescriptor(window, 'name');
        const initial = window.name === '' && descriptor.enumerable && descriptor.configurable;
        window.name = 42;
        const written = name === '42' && self.name === '42';
        name = null;
        document.title = [initial, written, window.name === 'null'].join('|');
        """, "true|true|true");

    [Theory]
    [InlineData(JsEngineEnum.Jaunt)]
    [InlineData(JsEngineEnum.ShoneJs)]
    [InlineData(JsEngineEnum.ClearScriptV8)]
    public void WindowOnErrorReceivesLegacyArgumentsWhileListenersReceiveErrorEvent(JsEngineEnum engine) => Run(engine, """
        const failure = new TypeError('problem');
        const event = new ErrorEvent('error', {
            message: 'problem', filename: 'source.js', lineno: 5, colno: 9, error: failure, cancelable: true,
        });
        let listener = false, legacy = false, ordinary = false;
        window.addEventListener('error', function (eventArg) {
            listener = this === window && arguments.length === 1 && eventArg === event && eventArg.error === failure;
        }, {once: true});
        window.onerror = function (message, filename, line, column, error) {
            if (message instanceof Event) {
                ordinary = arguments.length === 1 && message.type === 'error';
                return false;
            }
            legacy = this === window && arguments.length === 5 && message === 'problem' && filename === 'source.js'
                && line === 5 && column === 9 && error === failure && error.name === 'TypeError';
            return true;
        };
        const canceled = window.dispatchEvent(event) === false && event.defaultPrevented;
        const ordinaryCanceled = window.dispatchEvent(new Event('error', {cancelable: true})) === false;
        document.title = [listener, legacy, canceled, ordinary, ordinaryCanceled].join('|');
        """, "true|true|true|true|true");

    [Theory]
    [InlineData(JsEngineEnum.Jaunt)]
    [InlineData(JsEngineEnum.ShoneJs)]
    [InlineData(JsEngineEnum.ClearScriptV8)]
    public void ActiveDocumentAndWindowAliasesKeepIdentityInClassicCallbacks(JsEngineEnum engine) => Run(engine, """
        const doc = document;
        const view = doc.defaultView;
        window.addEventListener('probe', function () {
            document.title = [view === window, window === self, self === globalThis,
                top === parent, parent === window, view.document === doc,
                document.body.ownerDocument === doc, this === window].join('|');
        });
        window.dispatchEvent(new Event('probe'));
        """, "true|true|true|true|true|true|true|true");

    [Theory]
    [InlineData(JsEngineEnum.Jaunt)]
    [InlineData(JsEngineEnum.ShoneJs)]
    [InlineData(JsEngineEnum.ClearScriptV8)]
    public Task IntersectionEntriesPreserveNativeMediaTargetIdentityAndPrototype(JsEngineEnum engine) => Task.Run(() =>
    {
        List<HtmlScriptError> errors = [];
        using var page = HtmlPage.Parse("""
            <video id="video"></video><script>
              const video = document.querySelector('video');
              const audio = document.createElement('audio');
              document.body.appendChild(audio);
              const observer = new IntersectionObserver(function (entries, owner) {
                for (const [index, entry] of entries.entries()) {
                  const media = entry.target;
                  if (media !== [video, audio][index] || !(media instanceof HTMLMediaElement) || media.pause() !== undefined) {
                    document.title = 'incorrect target'; return;
                  }
                }
                document.title = [entries.length, this === observer, owner === observer].join('|');
              });
              observer.observe(video); observer.observe(audio);
            </script>
            """, new() { ScriptEngine = engine, OnScriptError = errors.Add,
                GetLayoutMetrics = () => new(100, 100), GetBoundingClientRect = _ => new(0, 0, 10, 10) });

        page.PumpFrame();
        Assert.Empty(errors);
        Assert.Equal("2|true|true", page.Title);
    });

    [Theory]
    [InlineData(JsEngineEnum.Jaunt)]
    [InlineData(JsEngineEnum.ShoneJs)]
    [InlineData(JsEngineEnum.ClearScriptV8)]
    public void MediaPauseRejectsNonMediaReceivers(JsEngineEnum engine) => Run(engine, """
        const pause = HTMLMediaElement.prototype.pause;
        const wrong = [document.createElement('div'), Object.create(HTMLMediaElement.prototype),
            document.createElementNS('http://www.w3.org/2000/svg', 'video')];
        let rejected = 0;
        for (const target of wrong) {
            try { pause.call(target); } catch (error) { if (error instanceof TypeError) rejected++; }
        }
        document.title = String(rejected);
        """, "3");

    [Theory]
    [InlineData(JsEngineEnum.Jaunt)]
    [InlineData(JsEngineEnum.ShoneJs)]
    [InlineData(JsEngineEnum.ClearScriptV8)]
    public void PerformanceMarkUsesNumericStartTimeAndRejectsInvalidArguments(JsEngineEnum engine) => Run(engine, """
        const first = performance.mark('phase', {startTime: '12.5'});
        const second = window.performance.mark('phase', {startTime: null});
        const valid = performance.getEntriesByName('phase', 'mark')[1] === first
            && second.startTime === 0 && first.startTime === 12.5 && first.duration === 0;
        let missing = false, nonfinite = false, negative = false, reserved = false, invalidOptions = false;
        try { performance.mark(); } catch (error) { missing = error instanceof TypeError; }
        try { performance.mark('nonfinite', {startTime: Infinity}); } catch (error) { nonfinite = error instanceof TypeError; }
        try { performance.mark('negative', {startTime: -1}); } catch (error) { negative = error instanceof TypeError; }
        try { performance.mark('navigationStart'); } catch (error) { reserved = error instanceof DOMException && error.name === 'SyntaxError' && error.code === 12; }
        try { performance.mark('bad-options', false); } catch (error) { invalidOptions = error instanceof TypeError; }
        const latestMeasure = performance.measure('elapsed', {start: 'phase', end: 20});
        let unknownMark = false;
        try { performance.measure('unknown', 'missing'); }
        catch (error) { unknownMark = error instanceof DOMException && error.name === 'SyntaxError'; }
        const measureOk = latestMeasure.startTime === 0 && latestMeasure.duration === 20 && unknownMark
            && performance.getEntriesByName('unknown', 'measure').length === 0;
        document.title = [valid, missing, nonfinite, negative, reserved, invalidOptions, measureOk].join('|');
        """, "true|true|true|true|true|true|true");

    [Theory]
    [InlineData(JsEngineEnum.Jaunt)]
    [InlineData(JsEngineEnum.ShoneJs)]
    [InlineData(JsEngineEnum.ClearScriptV8)]
    public void MeasureResolvesNavigationStartWithoutACorrespondingUserMark(JsEngineEnum engine) => Run(engine, """
        performance.clearMarks();
        performance.mark('beforeRender', {startTime: 12.5});
        const measure = performance.measure('hydration', 'navigationStart', 'beforeRender');
        document.title = [measure.startTime, measure.duration, performance.getEntriesByName('navigationStart').length].join('|');
        """, "0|12.5|0");

    [Theory]
    [InlineData(JsEngineEnum.Jaunt)]
    [InlineData(JsEngineEnum.ShoneJs)]
    [InlineData(JsEngineEnum.ClearScriptV8)]
    public void PerformanceMarkCanBeWrappedOnItsInterfacePrototype(JsEngineEnum engine) => Run(engine, """
        const mark = Performance.prototype.mark;
        const perf = window.performance;
        const native = perf instanceof Performance && typeof mark === 'function' && !Object.hasOwn(perf, 'mark');
        Performance.prototype.mark = function (name) { return mark.call(this, 'wrapped:' + name); };
        const entry = perf.mark('phase');
        let invalidReceiver = false;
        try { mark.call({}, 'bad'); } catch (error) { invalidReceiver = error instanceof TypeError; }
        document.title = [native, entry.name, perf.getEntriesByName('wrapped:phase')[0] === entry,
            invalidReceiver, perf.getEntriesByName('bad').length].join('|');
        """, "true|wrapped:phase|true|true|0");

    [Fact]
    public void JauntReportsTheMissingMarkNameFromAnEventCallback()
    {
        List<HtmlScriptError> errors = [];
        using var page = HtmlPage.Parse("""
            <script>addEventListener('load', () => performance.measure('elapsed', 'not-created'))</script>
            """, new() { ScriptEngine = JsEngineEnum.Jaunt, OnScriptError = errors.Add });
        var error = Assert.Single(errors);
        Assert.Contains("SyntaxError: Unknown performance mark: not-created", error.Exception.Message);
    }

    private static void Run(JsEngineEnum engine, string script, string expected)
    {
        List<HtmlScriptError> errors = [];
        using var page = HtmlPage.Parse($"<title>pending</title><script>{script}</script>",
            new() { ScriptEngine = engine, OnScriptError = errors.Add });
        page.PumpTasks();
        Assert.Empty(errors);
        Assert.Equal(expected, page.Title);
    }
}
