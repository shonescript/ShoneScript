using AwAUI;
using AwAUI.Render;
using AwAUI.Text.Testing;
using AwAUI.UI;

namespace ShoneHtml.AwAUI.Tests;

public sealed class HtmlAnimationSurfaceTests
{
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

        public View(string html, HtmlPageOptions? options = null)
        {
            Page = HtmlPage.Parse("<!doctype html><style>html,body{margin:0;background:white}</style>" + html, options);
            Surface = new HtmlAwAUILayoutSurface(Page);
            _pipeline.SetViewport(new Size(Width, Height), 1);
            _root = new UIRoot { Pipeline = _pipeline, Clock = Clock };
        }

        public HtmlPage Page { get; }
        public HtmlAwAUILayoutSurface Surface { get; }
        public ManualUIClock Clock { get; } = new();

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
