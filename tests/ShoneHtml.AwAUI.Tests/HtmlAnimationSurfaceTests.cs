using AwAUI;
using AwAUI.Render;
using AwAUI.Text.Testing;
using AwAUI.UI;

namespace ShoneHtml.AwAUI.Tests;

public sealed class HtmlAnimationSurfaceTests
{
    [Fact]
    public void InjectedDocumentTimeDrivesPixelsHitsAndRunningCounts()
    {
        var now = TimeSpan.Zero;
        using var view = new View("""
            <style>
              #box { width:20px; height:20px; background:red; animation:shift 1s linear forwards }
              @keyframes shift { to { transform:translateX(100px) } }
            </style><div id=box></div>
            """, new() { FrameClock = () => now });
        view.Render();
        Assert.Equal(1, view.Page.RunningCssAnimationCount);
        now = TimeSpan.FromMilliseconds(500);
        view.Render(16);
        Assert.Equal("box", view.Surface.HitTest(55, 5)?.Id);
        Assert.Equal("FF0000FF", view.Pixel(55, 5));
        now = TimeSpan.FromMilliseconds(1000);
        view.Render(16);
        Assert.Equal("FF0000FF", view.Pixel(105, 5));
        Assert.Equal(0, view.Page.RunningCssAnimationCount);
        Assert.Equal(0, view.Clock.PendingCount);
    }

    [Fact]
    public void LazyGridImagesInsertedByGeometryCallbackLoadOnlyNearTheScrollport()
    {
        const string pixel = "data:image/gif;base64,R0lGODlhAQABAIAAAAAAAP///yH5BAEAAAAALAAAAAABAAEAAAIBRAA7";
        var context = SynchronizationContext.Current;
        HtmlPage page;
        SynchronizationContext.SetSynchronizationContext(null);
        try
        {
            page = HtmlPage.Parse($$"""
                <!doctype html><style>
                html, body { margin:0 }
                #port { width:120px; height:60px; overflow:auto }
                #grid { display:grid; grid-template-columns:1fr }
                .stage { display:block; position:relative; height:24px; overflow:hidden }
                .stage img { position:absolute; inset:0; width:100%; height:100%; object-fit:cover }
                </style>
                <div id=port><div id=grid><a class=stage id=first></a>
                  <div style='height:430px'></div><a class=stage id=second></a>
                </div></div>
                <script>
                  const first = document.getElementById('first');
                  new IntersectionObserver((entries, observer) => {
                    if (!entries[0].isIntersecting) return;
                    observer.disconnect();
                    for (const stage of [first, document.getElementById('second')]) {
                      const img = new Image(160, 100);
                      img.alt = 'Preview';
                      img.loading = 'lazy';
                      img.src = '{{pixel}}';
                      stage.appendChild(img);
                    }
                  }).observe(first);
                </script>
                """, new() { ScriptEngine = JsEngineEnum.ShoneJs });
        }
        finally { SynchronizationContext.SetSynchronizationContext(context); }

        using (page)
        {
            var pipeline = new RenderPipeline(new TestTextEngine());
            pipeline.SetViewport(new Size(140, 80), 1);
            var root = new UIRoot { Pipeline = pipeline };
            root.Mount(new HtmlAwAUILayoutSurface(page));
            try
            {
                root.RunFrame();
                page.PumpTasks();
                var near = page.Document.QuerySelector("#first img")!;
                var far = page.Document.QuerySelector("#second img")!;
                // Decode runs off-thread. This page has no dispatcher, so pump the response explicitly.
                void WaitForImage(AngleSharp.Dom.IElement image) => Assert.True(SpinWait.SpinUntil(() =>
                {
                    if (page.HasPendingTasks) page.PumpTasks();
                    return page.GetImageSnapshot(image) is not null;
                }, TimeSpan.FromSeconds(3)));
                WaitForImage(near);
                Assert.InRange(page.GetBoundingClientRect(near).Top, 0, 59);
                Assert.False(page.IsImageDeferred(near));
                Assert.True(page.IsImageDeferred(far));
                Assert.Null(page.GetImageSnapshot(far));
                page.ScrollNested!(page.Document.GetElementById("port")!, 0, 440);
                page.PumpTasks();
                Assert.False(page.IsImageDeferred(far));
                WaitForImage(far);
            }
            finally { root.Unmount(); }
        }
    }

    [Fact]
    public void ClockRepaintsAnimatedBoxWithoutLayout()
    {
        using var view = new View("""
            <style>
              div { width:20px; height:20px; background:red; animation:shift 1s linear infinite }
              @keyframes shift { to { transform:translateX(100px) } }
            </style><div id='box'></div>
            """);
        view.Render();
        var initial = view.Surface.LastLayout;
        Assert.Equal("box", view.Surface.HitTest(5, 5)?.Id);
        view.Render(500);
        Assert.Same(initial, view.Surface.LastLayout);
        Assert.Equal("box", view.Surface.HitTest(55, 5)?.Id);
        Assert.NotEqual("box", view.Surface.HitTest(5, 5)?.Id);
        Assert.Equal("FF0000FF", view.Pixel(55, 5));
    }

    [Fact]
    public void LongInitialLayoutDoesNotConsumeTheRevealBeforeFirstPaint()
    {
        var clock = new ManualUIClock();
        var now = 0;
        using var view = new View("""
            <style>
                #box { width:20px; height:20px; background:red; animation:appear 500ms linear both }
                @keyframes appear { from { opacity:0 } to { opacity:1 } }
            </style><div id=box></div>
            """, options: new() { GetLayoutMetrics = () =>
            {
                // The first measure reads viewport metrics. During the next lookup
                // (paint/layout reuse) 2 seconds of host startup have elapsed.
                if (++now == 2) clock.Advance(TimeSpan.FromSeconds(2));
                return new(140, 80);
            } }, clock: clock);
        view.Render();
        Assert.Equal("FFFFFFFF", view.Pixel(10, 10));
        Assert.True(view.Clock.PendingCount > 0);
        view.Render(250);
        Assert.NotEqual("FFFFFFFF", view.Pixel(10, 10));
        Assert.NotEqual("FF0000FF", view.Pixel(10, 10));
        view.Render(250);
        Assert.Equal("FF0000FF", view.Pixel(10, 10));
        Assert.Equal(0, view.Clock.PendingCount);
    }

    [Fact]
    public void NativeBrowserScrollRevealsObservedContentAndKeepsFixedPaintInTheViewport()
    {
        using var page = ParseManuallyPumped("""
            <style>
                html,body { margin:0; background:white }
                #bar { position:fixed; z-index:1; top:0; width:100%; height:12px; background:red }
                #art { height:40px; background:lime; opacity:0 }
                #art.visible { opacity:1 }
            </style>
            <div id=bar></div><div style='height:200px'></div><div id=art></div><div style='height:150px'></div>
            <script>
               const art = document.getElementById('art');
               new IntersectionObserver(entries => {
                   if (entries[0].isIntersecting) art.classList.add('visible');
               }).observe(art);
               document.onscroll = () => document.title += 'document;';
               window.addEventListener('scroll', e => {
                   if (e.target === document && !e.cancelable) document.title += scrollY + ';';
               });
               document.getElementById('bar').onclick = () => window.scrollTo(0, 0);
            </script>
            """);
        var pipeline = new RenderPipeline(new TestTextEngine());
        pipeline.SetViewport(new Size(140, 80), 1);
        var root = new UIRoot { Pipeline = pipeline };
        var view = new HtmlBrowserView(page) { UseLayoutSurface = true };
        root.Mount(view);
        try
        {
            root.RunFrame();
            page.PumpTasks();
            var art = page.Document.GetElementById("art")!;
            Assert.False(art.ClassList.Contains("visible"));
            var scroll = Assert.IsType<ScrollController>(view.ViewportRef.Current?.ScrollController);
            Assert.True(scroll.MaxOffset.Y >= 200);
            scroll.JumpTo(0, 100);
            scroll.JumpTo(0, 200);
            root.RunFrame();
            page.PumpTasks();
            root.RunFrame();
            Assert.Equal(200, page.GetLayoutMetrics().ScrollY);
            Assert.Equal("document;200;", page.Title);
            Assert.True(art.ClassList.Contains("visible"));
            Assert.Equal("bar", page.ElementsFromPoint(10, 5).First().Id);
            Assert.Equal("art", page.ElementsFromPoint(10, 25).First().Id);
            using var backend = new SoftwareRenderBackend { RasterThreads = 1 };
            using var target = (BitmapRenderTarget)backend.CreateOffscreenTarget(new PixelSize(140, 80), 1);
            target.Render(pipeline.Frame, new(Color.Transparent));
            var bytes = target.Bitmap.ToRgbaUnpremultiplied();
            Assert.Equal("FF0000FF", Convert.ToHexString(bytes, (5 * 140 + 10) * 4, 4));
            Assert.Equal("00FF00FF", Convert.ToHexString(bytes, (25 * 140 + 10) * 4, 4));
            page.Click(page.Document.GetElementById("bar")!);
            Assert.Equal(0, scroll.OffsetY);
            Assert.Equal(0, page.GetLayoutMetrics().ScrollY);
        }
        finally { root.Unmount(); }

        static HtmlPage ParseManuallyPumped(string html)
        {
            var context = SynchronizationContext.Current;
            SynchronizationContext.SetSynchronizationContext(null);
            try { return HtmlPage.Parse(html, new() { ScriptEngine = JsEngineEnum.ShoneJs }); }
            finally { SynchronizationContext.SetSynchronizationContext(context); }
        }
    }

    [Fact]
    public void TextClippedBackgroundDoesNotCoverTheFullBoxWithItsGradient()
    {
        using var view = new View("""
            <style>
                #proof { width:120px; height:24px; color:black;
                    background:linear-gradient(to right,red,blue); background-clip:text }
            </style><div id=proof>Join now</div>
            """);
        view.Render();
        Assert.Equal("FFFFFFFF", view.Pixel(110, 10));
    }

    [Fact]
    public void DelayedOpacityCompositesOverlappingChildrenAndReplacedPixelsOnceAndSettles()
    {
        using var view = new View("""
            <style>
              #group { position:relative; width:80px; height:36px; background:red;
                --beat:100ms; animation:dim 400ms linear calc(var(--beat) * 2) forwards }
              #first, #second, #img { position:absolute; top:0; width:30px; height:30px }
              #first { left:0; background:blue }
              #second { left:10px; background:blue }
              #img { left:40px }
              @keyframes dim { to { opacity:0 } }
            </style>
            <div id='group'><div id='first'></div><div id='second'></div><img id='img' width='30' height='30'></div>
            """);
        var image = System.Text.Encoding.UTF8.GetBytes("""
            <svg xmlns='http://www.w3.org/2000/svg' viewBox='0 0 30 30'>
              <rect width='30' height='30' fill='lime'/>
            </svg>
            """);
        var pixels = Assert.IsType<HtmlRendererPixels>(HtmlImageDecoder.Decode(image, contentType: "image/svg+xml"));
        view.Page.ImageState(view.Page.Document.GetElementById("img")!).Load(image, pixels, "test:opacity-image");
        view.Render();
        var layout = view.Surface.LastLayout;
        Assert.True(view.Clock.PendingCount > 0);
        Assert.Equal("0000FFFF", view.Pixel(18, 12));
        Assert.Equal("00FF00FF", view.Pixel(48, 12));

        view.Render(400); // 200ms positive delay, then halfway through the reveal.
        Assert.Same(layout, view.Surface.LastLayout);
        var blue = view.Pixel(2, 12);
        Assert.InRange(Convert.ToInt32(blue[..2], 16), 126, 129);
        Assert.Equal(blue[..2], blue[2..4]);
        Assert.Equal("FFFF", blue[4..]);
        Assert.Equal(blue, view.Pixel(18, 12)); // No ghost of the parent's red or overlapping blue.
        var green = view.Pixel(48, 12);
        Assert.Equal(blue[..2] + "FF" + blue[..2] + "FF", green);

        view.Render(250);
        Assert.Same(layout, view.Surface.LastLayout);
        Assert.Equal("FFFFFFFF", view.Pixel(48, 12));
        Assert.Equal("img", view.Surface.HitTest(48, 12)?.Id); // Opacity does not affect hits.
        Assert.Equal(0, view.Clock.PendingCount);
        view.Render(1000);
        Assert.Equal(0, view.Clock.PendingCount);
        Assert.Equal("FFFFFFFF", view.Pixel(48, 12));
    }

    [Fact]
    public void TransformOpacityAndBlurRevealAWholeSubtreeWithAVisualHaloOnly()
    {
        using var view = new View("""
            <style>
              #group { margin-left:20px; margin-top:12px; width:24px; height:24px;
                animation:reveal 1s linear both }
              #child { width:100%; height:100%; background:red }
              @keyframes reveal {
                from { transform:translateX(0); opacity:.5; filter:blur(8px) }
                to { transform:translateX(60px); opacity:1; filter:none }
              }
            </style><div id='group'><div id='child'></div></div>
            """);
        view.Render();
        var layout = view.Surface.LastLayout;
        Assert.Equal("child", view.Surface.HitTest(30, 20)?.Id);
        view.Render(500);
        Assert.Same(layout, view.Surface.LastLayout);
        Assert.Equal("child", view.Surface.HitTest(60, 20)?.Id);
        Assert.NotEqual("child", view.Surface.HitTest(46, 22)?.Id);
        Assert.NotEqual("FFFFFFFF", view.Pixel(46, 22)); // Blur extends outside the input box.
        Assert.NotEqual("FF0000FF", view.Pixel(60, 22));
        view.Render(600);
        Assert.Same(layout, view.Surface.LastLayout);
        Assert.Equal("FFFFFFFF", view.Pixel(78, 22));
        Assert.Equal("FF0000FF", view.Pixel(85, 22));
        Assert.Equal(0, view.Clock.PendingCount);
    }

    [Fact]
    public void BlurReadsSourceOutsideViewportButCannotBleedOutsideNestedScrollPort()
    {
        using var view = new View("""
            <style>
              #above { position:absolute; left:10px; top:-7px; width:24px; height:5px; background:red; filter:blur(4px) }
              #port { position:absolute; top:15px; left:45px; width:30px; height:30px; overflow:hidden }
              #inside { margin-left:20px; width:20px; height:30px; background:red; filter:blur(4px) }
            </style><div id='above'></div><div id='port'><div id='inside'></div></div>
            """);
        view.Render();
        Assert.NotEqual("FFFFFFFF", view.Pixel(20, 0));
        Assert.NotEqual("above", view.Surface.HitTest(20, 0)?.Id);
        Assert.NotEqual("FFFFFFFF", view.Pixel(73, 28));
        Assert.Equal("FFFFFFFF", view.Pixel(76, 28));
        Assert.NotEqual("inside", view.Surface.HitTest(76, 28)?.Id);
    }

    [Fact]
    public void MovingRoundedInsetClipsChildrenAndMatchesHitTestingInsideScrollPort()
    {
        using var view = new View("""
            <style>
              #port { position:absolute; top:0; left:0; width:95px; height:45px; overflow:hidden }
              #group { position:absolute; left:5px; top:14px; width:50px; height:30px; animation:shift 1s linear both }
              #child { width:80px; height:45px; background:red }
              #spacer { height:130px }
              @keyframes shift {
                from { transform:translateX(0); clip-path:inset(0 round 0) }
                to { transform:translateX(40px); clip-path:inset(0 10% 0 10% round 20px / 18px) }
              }
            </style><div id='port'><div id='spacer'></div><div id='group'><div id='child'></div></div></div>
            """);
        view.Render();
        Assert.Equal("FF0000FF", view.Pixel(7, 16));
        var port = view.Page.Document.GetElementById("port")!;
        view.Page.ScrollNested!(port, 0, 10);
        Assert.Equal(10, view.Page.NestedMetrics!(port)?.ScrollY);
        view.Render(1000);
        Assert.Equal("child", view.Surface.HitTest(66, 14)?.Id);
        Assert.Equal("FF0000FF", view.Pixel(66, 14));
        Assert.NotEqual("child", view.Surface.HitTest(51, 5)?.Id); // Inside AABB but outside the ellipse.
        Assert.Equal("FFFFFFFF", view.Pixel(51, 5));
        Assert.NotEqual("child", view.Surface.HitTest(92, 23)?.Id); // Overflowing content past the inset.
        Assert.Equal("FFFFFFFF", view.Pixel(92, 23));
        Assert.Equal("FFFFFFFF", view.Pixel(66, 37)); // Bottom moved with the nested scroll offset.
    }

    [Fact]
    public void RotatedInsetUsesTheProjectedShapeForDrawingAndHits()
    {
        using var view = new View("""
            <style>
              #group { position:absolute; left:31px; top:21px; width:40px; height:40px;
                transform:rotate(45deg); clip-path:inset(5px round 5px) }
              #child { width:100%; height:100%; background:red }
            </style><div id='group'><div id='child'></div></div>
            """);
        view.Render();
        Assert.Equal("FF0000FF", view.Pixel(51, 41));
        Assert.Equal("child", view.Surface.HitTest(51, 41)?.Id);
        Assert.Equal("FFFFFFFF", view.Pixel(34, 24));
        Assert.NotEqual("child", view.Surface.HitTest(34, 24)?.Id);
    }

    [Fact]
    public void FilterIsCompositedBeforeTheHardClipAndGradientMask()
    {
        using var view = new View("""
            <style>
              #group { position:absolute; left:20px; top:15px; width:80px; height:36px;
                filter:blur(4px); clip-path:inset(0 0 0 5px);
                mask:linear-gradient(to right,#000 0 30px,transparent 30px 100%) }
              #child { width:70px; height:36px; background:red }
            </style><div id='group'><div id='child'></div></div>
            """);
        view.Render();
        Assert.Equal("FFFFFFFF", view.Pixel(23, 30));
        Assert.NotEqual("FFFFFFFF", view.Pixel(27, 30));
        Assert.Equal("FF0000FF", view.Pixel(47, 30));
        Assert.Equal("FFFFFFFF", view.Pixel(53, 30));
        Assert.Equal("child", view.Surface.HitTest(53, 30)?.Id); // A gradient mask does not affect hits.
    }

    [Fact]
    public void HostReducedMotionSelectsTheSameMediaAsScriptAndDoesNotDisableAuthorFade()
    {
        using var view = new View("""
            <style>
              #box { width:24px; height:24px; background:red; animation:shift 1s linear both }
              @keyframes shift { to { transform:translateX(80px) } }
              @keyframes fade { from { opacity:0 } }
              @media(prefers-reduced-motion: reduce) { #box { animation:fade 1s linear both } }
            </style><div id='box'></div>
            <script>document.title = String(matchMedia('(prefers-reduced-motion: reduce)').matches);</script>
            """, new HtmlPageOptions { PrefersReducedMotion = true });
        Assert.Equal("true", view.Page.Title);
        view.Render();
        Assert.Equal("FFFFFFFF", view.Pixel(10, 10));
        view.Render(500);
        Assert.NotEqual("FFFFFFFF", view.Pixel(10, 10));
        Assert.NotEqual("FF0000FF", view.Pixel(10, 10));
        Assert.Equal("box", view.Surface.HitTest(10, 10)?.Id);
        view.Render(600);
        Assert.Equal("FF0000FF", view.Pixel(10, 10));
        var layout = view.Surface.LastLayout;
        view.Page.PrefersReducedMotion = false;
        view.Render();
        Assert.NotSame(layout, view.Surface.LastLayout);
        view.Render(500);
        Assert.Equal("box", view.Surface.HitTest(45, 10)?.Id);
        Assert.NotEqual("box", view.Surface.HitTest(10, 10)?.Id);
    }

    private sealed class View : IDisposable
    {
        private const int Width = 140, Height = 80;
        private readonly RenderPipeline _pipeline = new(new TestTextEngine());
        private readonly UIRoot _root;
        private bool _mounted;
        private byte[] _bytes = [];

        public View(string html, HtmlPageOptions? options = null, ManualUIClock? clock = null)
        {
            Clock = clock ?? new();
            Page = HtmlPage.Parse("<!doctype html><style>html,body{margin:0;background:white}</style>" + html, options);
            Surface = new HtmlAwAUILayoutSurface(Page);
            _pipeline.SetViewport(new Size(Width, Height), 1);
            _root = new UIRoot { Pipeline = _pipeline, Clock = Clock };
        }

        public HtmlPage Page { get; }
        public HtmlAwAUILayoutSurface Surface { get; }
        public ManualUIClock Clock { get; }

        public void Render(int advanceMilliseconds = 0)
        {
            if (!_mounted)
            {
                _root.Mount(Surface);
                _mounted = true;
            }
            Clock.Advance(TimeSpan.FromMilliseconds(advanceMilliseconds));
            _root.RunFrame();
            using var backend = new SoftwareRenderBackend { RasterThreads = 1 };
            using var target = (BitmapRenderTarget)backend.CreateOffscreenTarget(new PixelSize(Width, Height), 1);
            target.Render(_pipeline.Frame, new(Color.Transparent));
            _bytes = target.Bitmap.ToRgbaUnpremultiplied();
        }

        public string Pixel(int x, int y) => Convert.ToHexString(_bytes, (y * Width + x) * 4, 4);

        public void Dispose()
        {
            if (_mounted) _root.Unmount();
            Page.Dispose();
        }
    }
}
