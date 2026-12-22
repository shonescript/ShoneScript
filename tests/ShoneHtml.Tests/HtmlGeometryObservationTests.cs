using AngleSharp.Dom;

namespace ShoneHtml.Tests;

public sealed class HtmlGeometryObservationTests
{
    [Fact]
    public void MountedSurfaceCoalescesWritesUntilPublicationButAllowsSynchronousReads()
    {
        var previous = SynchronizationContext.Current;
        SynchronizationContext.SetSynchronizationContext(new QueuedContext());
        try
        {
            List<string> log = [];
            using var page = HtmlPage.Parse("""
                <div id=target></div><script>
                var t = document.getElementById('target');
                var ro = new ResizeObserver(entries => console.log('width:' + entries[0].contentRect.width));
                t.addEventListener('edit', () => { t.style.width = '32px'; ro.observe(t); t.style.width = '48px'; });
                t.addEventListener('read', () => { t.style.width = '60px'; console.log('sync:' + t.getBoundingClientRect().width); });
                </script>
                """, new() { ScriptEngine = JsEngineEnum.ShoneJs, OnConsoleOutput = (_, message) => log.Add(message) });
            var target = page.Document.GetElementById("target")!;
            page.ReportSurfaceMetrics(new(100, 100));
            var layouts = 0;
            page.LayoutBoxesProvider = () =>
            {
                if (page.LayoutBoxes is null)
                {
                    layouts++;
                    page.LayoutBoxes = new Dictionary<IElement, HtmlDomRect> { [target] = new(0, 0, 60, 20) };
                }
                return page.LayoutBoxes;
            };
            page.DispatchEvent(target, "edit");
            Assert.False(page.HasPendingTasks);
            page.LayoutBoxes = new Dictionary<IElement, HtmlDomRect> { [target] = new(0, 0, 48, 20) };
            page.PumpFrame();
            Assert.Equal(0, layouts);
            page.DispatchEvent(target, "read");
            page.PumpFrame();
            Assert.Equal(1, layouts);
            Assert.Equal(new[] { "width:48", "sync:60", "width:60" }, log);
        }
        finally { SynchronizationContext.SetSynchronizationContext(previous); }
    }

    private sealed class QueuedContext : SynchronizationContext
    {
        public override void Post(SendOrPostCallback d, object? state) { } // Pump explicitly on the owner thread.
    }

    [Fact]
    public Task OneLayoutPerBatchAndOnlyNewTargetsWhenOtherwiseIdle() => Task.Run(() =>
    {
        List<string> log = [];
        List<HtmlScriptError> errors = [];
        var tasks = 0;
        using var page = HtmlPage.Parse("""
            <div id=a></div><div id=b></div><div id=c></div><script>
            var first = document.getElementById('a');
            var resize = new ResizeObserver(function(entries) {
                console.log(entries.length + ':' + entries[0].target.id);
                resize.observe(first);
            });
            resize.observe(first);
            resize.observe(document.getElementById('b'));
            new IntersectionObserver(function(entries) {
                console.log(entries[0].isIntersecting ? 'visible' : 'hidden');
            }).observe(first);
            first.addEventListener('more', function() { resize.observe(document.getElementById('c')); });
            </script>
            """, new()
        {
            ScriptEngine = JsEngineEnum.ShoneJs, GetLayoutMetrics = () => new(100, 100),
            OnOwnerTaskCompleted = timing => { if (timing.Source == "layout observers") tasks++; },
            OnConsoleOutput = (_, message) => log.Add(message), OnScriptError = errors.Add
        });
        var first = page.Document.GetElementById("a")!;
        var boxes = page.Document.QuerySelectorAll("div").ToDictionary(e => e, _ => new HtmlDomRect(0, 0, 10, 10));
        var layouts = 0;
        List<string> placements = [];
        page.LayoutBoxesProvider = () => { layouts++; return boxes; };
        page.PlaceBox = (element, box) => { placements.Add(element.Id!); return box; };

        for (var i = 0; i < 20; i++) page.PumpFrame();
        Assert.Empty(errors);
        Assert.Contains("2:a", log);
        Assert.Contains("visible", log);
        Assert.Equal(1, tasks);
        Assert.Equal(1, layouts);
        Assert.Equal(new[] { "a", "b" }, placements);

        page.DispatchEvent(first, "more");
        page.PumpFrame();
        Assert.Empty(errors);
        Assert.Equal("1:c", log.Last());
        Assert.Equal(2, tasks);
        Assert.Equal(2, layouts);
        Assert.Equal(new[] { "a", "b", "c" }, placements);
    });

    [Fact]
    public Task ViewportScrollResizeAndNestedClippingResampleWithoutDomWrites() => Task.Run(() =>
    {
        var metrics = new HtmlLayoutMetrics(100, 100);
        List<string> log = [];
        using var page = HtmlPage.Parse("""
            <div id=port><div id=target></div></div><script>
            new IntersectionObserver(function(entries) {
                console.log(entries[0].isIntersecting ? 'in' : 'out');
            }).observe(document.getElementById('target'));
            </script>
            """, new() { ScriptEngine = JsEngineEnum.ShoneJs, GetLayoutMetrics = () => metrics, OnConsoleOutput = (_, message) => log.Add(message) });
        var target = page.Document.GetElementById("target")!;
        page.LayoutBoxes = new Dictionary<IElement, HtmlDomRect> { [target] = new(0, 120, 20, 20) };
        page.PumpFrame();
        metrics = metrics with { ScrollY = 40 };
        page.PumpFrame();
        metrics = metrics with { Height = 80 };
        page.PumpFrame();
        page.ReportSurfaceMetrics(new(100, 80, ScrollY: 60));
        page.PumpFrame();
        page.ScrollPort = element => element.Id == "port" ? new HtmlDomRect(0, 0, 100, 50) : null;
        page.ScriptHost!.QueueGeometryObservation();
        page.PumpFrame();
        Assert.Equal(new[] { "out", "in", "out", "in", "out" }, log);
    });

    [Fact]
    public Task UnversionedHostRectsRemainLiveAndOnlyFallbacksFlushLayout() => Task.Run(() =>
    {
        var reads = 0;
        var layouts = 0;
        HtmlDomRect? host = new(0, 120, 10, 10);
        List<string> log = [];
        using var page = HtmlPage.Parse("""
            <div id=target></div><script>
            var t = document.getElementById('target');
            new IntersectionObserver(function(entries) { console.log(entries[0].isIntersecting ? 'in' : 'out'); }).observe(t);
            new ResizeObserver(function(entries) { console.log('w:' + entries[0].contentRect.width); }).observe(t);
            </script>
            """, new()
        {
            ScriptEngine = JsEngineEnum.ShoneJs, GetLayoutMetrics = () => new(100, 100),
            GetBoundingClientRect = _ => { reads++; return host; }, OnConsoleOutput = (_, message) => log.Add(message)
        });
        var target = page.Document.GetElementById("target")!;
        var boxes = new Dictionary<IElement, HtmlDomRect> { [target] = new(0, 0, 30, 10) };
        page.LayoutBoxesProvider = () => { layouts++; return boxes; };
        page.PumpFrame();
        page.PumpFrame();
        host = new(0, 0, 20, 10);
        page.PumpFrame();
        Assert.Equal(0, layouts);
        Assert.Equal(3, reads);
        host = null;
        page.PumpFrame();
        host = new(double.NaN, 0, 40, 10);
        page.PumpFrame();
        Assert.Equal(5, reads);
        Assert.Equal(2, layouts);
        Assert.Equal(new[] { "out", "in" }, log.Where(s => !s.StartsWith("w:")));
        Assert.Equal(new[] { "w:10", "w:20", "w:30" }, log.Where(s => s.StartsWith("w:")));
    });

    [Fact]
    public Task SynchronousProviderReadsAndCallbackMutationsDoNotLeakTheSnapshot() => Task.Run(() =>
    {
        List<string> log = [];
        List<HtmlScriptError> errors = [];
        using var page = HtmlPage.Parse("""
            <div id=target></div><script>
            var t = document.getElementById('target');
            new ResizeObserver(function(entries) {
                console.log('observed:' + entries[0].contentRect.width);
                if (!t.hasAttribute('wide')) {
                    t.setAttribute('wide', 'yes');
                    console.log('sync:' + t.getBoundingClientRect().width);
                }
            }).observe(t);
            </script>
            """, new() { ScriptEngine = JsEngineEnum.ShoneJs, OnConsoleOutput = (_, message) => log.Add(message), OnScriptError = errors.Add });
        var target = page.Document.GetElementById("target")!;
        var layouts = 0;
        double nestedWidth = 0;
        page.LayoutBoxesProvider = () =>
        {
            layouts++;
            var width = target.HasAttribute("wide") ? 40 : 10;
            page.LayoutBoxes ??= new Dictionary<IElement, HtmlDomRect> { [target] = new(0, 0, width, 10) };
            if (layouts == 1) nestedWidth = page.GetBoundingClientRect(target).Width;
            return page.LayoutBoxes;
        };
        page.PumpFrame();
        page.PumpFrame();
        Assert.Empty(errors);
        Assert.Equal(10, nestedWidth);
        Assert.Equal(new[] { "observed:10", "sync:40", "observed:40" }, log);
        Assert.Equal(3, layouts);
    });
}
