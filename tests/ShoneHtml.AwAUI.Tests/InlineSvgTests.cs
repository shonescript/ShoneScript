using AwAUI;
using AwAUI.Graphics;
using AwAUI.Render;
using AwAUI.Text.Testing;
using AwAUI.UI;

namespace ShoneHtml.AwAUI.Tests;

public sealed class InlineSvgTests
{
    [Theory]
    [InlineData("width='24' height='12'", 24, 12)]
    [InlineData("width='1.5em' viewBox='0,0,20,10'", 24, 12)]
    [InlineData("viewBox='0 0 16 16' style='height:32px'", 32, 32)]
    [InlineData("width='18' height='20' style='width:40px'", 40, 20)]
    [InlineData("width='50%' viewBox='0 0 4 1'", 120, 30)]
    [InlineData("width='60px'", 60, 150)]
    [InlineData("", 300, 150)]
    public void ReplacedBoxOwnsLayoutAndHitTesting(string attributes, int width, int height)
    {
        using var view = new View($"<svg id='icon' {attributes}><title>hidden title</title><rect width='5' height='5'/></svg>");
        var icon = view.Page.Document.GetElementById("icon")!;
        var items = view.Surface.LastLayout!.Items;
        var item = Assert.Single(items, item => item.Element == icon);
        Assert.Equal(width, item.ImageBounds!.Value.Width);
        Assert.Equal(height, item.ImageBounds.Value.Height);
        Assert.DoesNotContain(items, item => item.Text is not null || item.Element.LocalName is "rect" or "title");
        Assert.Same(icon, view.Surface.HitTest((float)item.Bounds.X + 2, (float)item.Bounds.Y + 2));
    }

    [Fact]
    public void MaskedFlexTrackRetainsAutoWidthSvgLogosAndGaps()
    {
        using var view = new View("""
            <style>
              #port { display:flex; width:90px; overflow:hidden;
                mask-image:linear-gradient(90deg,transparent,#000 12%,#000 88%,transparent) }
              #track, ul { display:flex; flex:none; gap:12px; margin:0; padding:0 }
              #track { padding-right:12px; transform:translateX(-50%) }
              li { display:inline-flex; flex:none; align-items:center; --size:20px }
              svg { display:block; width:auto; height:calc(var(--size) * 1.2) }
            </style>
            <div id='port'><div id='track'><ul>
              <li><svg viewBox='0 0 2 1'><path fill='red' d='M0 0H2V1H0Z'/></svg></li>
              <li><svg id='logo' viewBox='0 0 2 1'><path fill='blue' d='M0 0H2V1H0Z'/></svg></li>
            </ul></div></div>
            """);
        var items = view.Surface.LastLayout!.Items;
        // Two 48px logos plus the gap and trailing padding. Translating by half
        // the track brings the second logo into the first one's original slot.
        Assert.Equal(120, Assert.Single(items, item => item.Element.Id == "track").Bounds.Width, 5);
        Assert.Equal(48, Assert.Single(items, item => item.Element.Id == "logo").ImageBounds!.Value.Width, 5);
        Assert.Equal("0000FFFF", view.Pixel(24, 12));
        Assert.Equal("FFFFFFFF", view.Pixel(54, 12));
    }

    [Fact]
    public void CurrentColorPathPaintsAtContentOriginAndReusesListWhileScrolling()
    {
        using var view = new View("""
            <div style='height:12px;color:#e03020'><svg id='icon' style='margin-left:10px;padding:4px;width:40px;height:20px' viewBox='0 0 10 10'>
              <path d='M0 0H10V10H0Z' fill='currentColor'/>
            </svg></div><div style='height:400px'></div>
            """);
        Assert.Equal("E03020FF", view.Pixel(30, 20));
        Assert.Equal("FFFFFFFF", view.Pixel(18, 12)); // default preserveAspectRatio centers the square
        var list = view.PathList();
        view.Surface.SetScrollOffset(0, 10);
        view.Render();
        Assert.Equal("E03020FF", view.Pixel(30, 4));
        Assert.Equal("FFFFFFFF", view.Pixel(30, 20));
        Assert.Same(list, view.PathList());
    }

    [Fact]
    public void MutationOfSpriteAndResizeInvalidateActualPaint()
    {
        using var view = new View("""
            <svg style='display:none'><symbol id='square' viewBox='0 0 10 10'><path id='path' fill='#ff0000' d='M0 0H10V10H0Z'/></symbol></svg>
            <svg id='icon' width='20' height='20'><use xlink:href='#square'/></svg>
            <script>
              document.getElementById('icon').onclick = function() {
                document.getElementById('path').setAttribute('fill', '#00ff00');
              };
            </script>
            """);
        Assert.Equal("FF0000FF", view.Pixel(10, 10));
        var icon = view.Page.Document.GetElementById("icon")!;
        // Only the DOM retains the SVG node. Its onclick expando must survive a GC
        // between the initial frame and a later user interaction.
        GC.Collect();
        GC.WaitForPendingFinalizers();
        GC.Collect();
        view.Page.Click(icon);
        view.Render();
        Assert.Equal("00FF00FF", view.Pixel(10, 10));
        var list = view.PathList();
        icon.SetAttribute("style", "width:40px;height:40px");
        view.Surface.InvalidateLayout();
        view.Render();
        Assert.NotSame(list, view.PathList());
        Assert.Equal("00FF00FF", view.Pixel(30, 30));
    }

    [Fact]
    public void StrokeUsesInheritedColorAndDoesNotBleedPastViewport()
    {
        using var view = new View("""
            <div id='parent' style='color:#008080'><svg width='20' height='20' fill='none' stroke='currentColor' stroke-width='4'>
              <g transform='translate(0 10)'><path d='M0 0H50'/></g></svg></div>
            """);
        Assert.Equal("008080FF", view.Pixel(10, 10));
        Assert.Equal("FFFFFFFF", view.Pixel(30, 10));
        view.Page.Document.GetElementById("parent")!.SetAttribute("style", "color:#cc4400");
        view.Surface.InvalidateLayout();
        view.Render();
        Assert.Equal("CC4400FF", view.Pixel(10, 10));
    }

    [Fact]
    public void UnsupportedResourcesAndOverBudgetContentDoNotPaintOrBreakLaterIcons()
    {
        using var view = new View($"""
            <svg width='20' height='20'><use href='outside.svg#badge'/><image href='file:///missing.png' width='20' height='20'/>
              <foreignObject><div style='background:red'>hidden</div></foreignObject></svg><svg width='20' height='20'>
              <rect width='20' height='20' fill='red' data-large='{new string('a', 524288)}'/></svg><svg width='20' height='20'>
              <circle cx='10' cy='10' r='8' fill='#0099ff'/></svg>
            """);
        Assert.Equal("FFFFFFFF", view.Pixel(10, 10));
        Assert.Equal("FFFFFFFF", view.Pixel(30, 10));
        Assert.Equal("0099FFFF", view.Pixel(50, 10));
        Assert.Empty(view.Page.ResourceFailures);
    }

    [Fact]
    public void FilterLayersDoNotBlurTheirSiblingsAndPreservePaintOrder()
    {
        using var view = new View("""
            <svg width='200' height='80' viewBox='0 0 200 80' style='display:block'>
              <defs>
                <filter id='soft'><feGaussianBlur stdDeviation='4'/></filter>
                <filter id='shade'><feDropShadow dx='6' dy='3' stdDeviation='2' flood-color='#000' flood-opacity='.5'/></filter>
              </defs>
              <rect x='10' y='10' width='40' height='40' fill='blue'/>
              <rect x='70' y='10' width='40' height='40' fill='blue' filter='url(#soft)'/>
              <g filter='url(#shade)'><rect x='130' y='10' width='40' height='40' fill='blue'/></g>
              <rect x='90' y='10' width='10' height='40' fill='red'/>
            </svg>
            """);
        Assert.Equal("FFFFFFFF", view.Pixel(51, 30));
        Assert.Equal("0000FFFF", view.Pixel(49, 30));
        Assert.NotEqual("FFFFFFFF", view.Pixel(68, 30));
        Assert.NotEqual("0000FFFF", view.Pixel(71, 30));
        Assert.Equal("FF0000FF", view.Pixel(95, 30));
        Assert.Equal("0000FFFF", view.Pixel(150, 30));
        var shadow = view.Pixel(173, 30);
        Assert.Equal(shadow[..2], shadow[2..4]);
        Assert.InRange(Convert.ToInt32(shadow[..2], 16), 110, 200);
    }

    [Fact]
    public void SmilOpacityAndPositionSampleWithoutRelayoutOrReplacingStaticArtwork()
    {
        using var view = new View("""
            <svg width='80' height='20' style='display:block'>
              <rect id='moving' width='16' height='16' x='60' fill='red' opacity='.8'>
                <animate attributeName='x' from='0' to='40' dur='1s' fill='freeze'/>
                <animate attributeName='opacity' from='0' to='1' dur='1000ms' fill='freeze'/>
              </rect>
            </svg>
            <svg width='20' height='20'><path d='M0 0H20V20H0Z' fill='blue'/></svg>
            """);
        var layout = view.Surface.LastLayout;
        var artwork = view.PathList(20);
        Assert.Equal(1, view.Surface.LastInlineSvgAnimated);
        Assert.Equal("FFFFFFFF", view.Pixel(8, 8));
        Assert.Equal("FFFFFFFF", view.Pixel(68, 8));
        Assert.True(view.Clock.PendingCount > 0);
        view.Render(500);
        Assert.Equal("FFFFFFFF", view.Pixel(8, 8));
        var middle = view.Pixel(28, 8);
        Assert.StartsWith("FF", middle);
        Assert.InRange(Convert.ToInt32(middle[2..4], 16), 126, 129);
        Assert.Equal(middle[2..4], middle[4..6]);
        Assert.Same(artwork, view.PathList(20));
        view.Render(500);
        Assert.Equal("FFFFFFFF", view.Pixel(28, 8));
        Assert.Equal("FF0000FF", view.Pixel(48, 8));
        Assert.Equal(0, view.Clock.PendingCount);
        Assert.Same(layout, view.Surface.LastLayout);
        Assert.Same(artwork, view.PathList(20));
        Assert.Equal("60", view.Page.Document.GetElementById("moving")!.GetAttribute("x"));
    }

    [Fact]
    public void SmilInLocalSpriteSamplesTransformsAndRestoresBaseAfterRepeats()
    {
        using var view = new View("""
            <svg style='display:none'><symbol id='badge' viewBox='0 0 80 20'>
              <g transform='translate(60 0)'><rect width='12' height='12' fill='blue'/>
                <animateTransform attributeName='transform' type='translate' values='0 0;20 0;40 0'
                  begin='100ms' dur='1s' repeatCount='2'/>
              </g>
            </symbol></svg>
            <svg width='80' height='20'><use xlink:href='#badge'/></svg>
            """);
        Assert.Equal("0000FFFF", view.Pixel(66, 6));
        view.Render(100);
        Assert.Equal("0000FFFF", view.Pixel(6, 6));
        view.Render(500);
        Assert.Equal("0000FFFF", view.Pixel(26, 6));
        Assert.Equal("FFFFFFFF", view.Pixel(66, 6));
        view.Render(500);
        Assert.Equal("0000FFFF", view.Pixel(6, 6));
        view.Render(1000);
        Assert.Equal("0000FFFF", view.Pixel(66, 6));
        Assert.Equal(0, view.Clock.PendingCount);
    }

    [Fact]
    public void SmilRotationAroundPointFreezesAndReusesTheFinalRecording()
    {
        using var view = new View("""
            <svg width='40' height='40'><rect x='28' y='16' width='8' height='8' fill='red'>
              <animateTransform attributeName='transform' type='rotate' from='0 20 20' to='180 20 20' dur='1s' fill='freeze'/>
            </rect></svg>
            """);
        Assert.Equal("FF0000FF", view.Pixel(32, 20));
        view.Render(500);
        Assert.Equal("FF0000FF", view.Pixel(20, 32));
        view.Render(500);
        Assert.Equal("FF0000FF", view.Pixel(8, 20));
        Assert.Equal(0, view.Clock.PendingCount);
        var frozen = view.PathList();
        view.Surface.SetScrollOffset(0, 1);
        view.Render(500);
        Assert.Same(frozen, view.PathList());
    }

    [Fact]
    public void UnsupportedAnimationAndOffscreenSpriteDoNotKeepClockRunning()
    {
        using var view = new View("""
            <svg width='20' height='20'><rect width='20' height='20' fill='red'>
              <animate attributeName='href' from='0' to='1' dur='1s'/>
              <animate attributeName='opacity' from='NaN' to='1' dur='1s'/>
              <animate attributeName='x' from='0' to='20' begin='click' dur='1s'/>
              <animate attributeName='y' from='0' to='20' begin='-1e307ms' dur='.001ms' repeatCount='indefinite' fill='freeze'/>
              <animateTransform type='translate' from='0 0' to='5 5' dur='0s'/>
            </rect><defs><circle r='5'><animate attributeName='r' from='0' to='10' dur='1s'/></circle></defs></svg>
            <div style='height:400px'></div>
            <svg width='60' height='20' style='display:block'><rect width='16' height='16' fill='red'>
              <animate attributeName='x' from='0' to='40' dur='1s' repeatCount='indefinite'/>
            </rect></svg>
            <div style='height:250px'></div>
            """);
        Assert.Equal("FF0000FF", view.Pixel(10, 10));
        Assert.Equal(0, view.Clock.PendingCount);
        Assert.Equal(0, view.Surface.LastInlineSvgAnimated);
        view.Surface.SetScrollOffset(0, 400);
        view.Render(500);
        Assert.Equal("FF0000FF", view.Pixel(28, 30));
        Assert.Equal(1, view.Surface.LastInlineSvgAnimated);
        Assert.True(view.Clock.PendingCount > 0);
        view.Surface.SetScrollOffset(0, 0);
        view.Render();
        Assert.Equal(0, view.Clock.PendingCount);
    }

    internal sealed class View : IDisposable
    {
        private const int Width = 240, Height = 180;
        private readonly RenderPipeline _pipeline;
        private readonly UIRoot _root;
        private byte[] _pixels = [];
        internal ManualUIClock Clock { get; } = new();
        internal HtmlPage Page { get; }
        internal HtmlAwAUILayoutSurface Surface { get; }

        internal View(string html, global::AwAUI.Text.TextEngine? textEngine = null)
        {
            _pipeline = new RenderPipeline(textEngine ?? new TestTextEngine());
            Page = HtmlPage.Parse("<style>html,body{margin:0;background:#fff}</style>" + html);
            Surface = new HtmlAwAUILayoutSurface(Page);
            _pipeline.SetViewport(new Size(Width, Height), 1);
            _root = new UIRoot { Pipeline = _pipeline, Clock = Clock };
            _root.Mount(Surface);
            Render();
        }

        internal void Render(int advanceMilliseconds = 0)
        {
            Clock.Advance(TimeSpan.FromMilliseconds(advanceMilliseconds));
            _root.RunFrame();
            using var backend = new SoftwareRenderBackend { RasterThreads = 1 };
            using var target = (BitmapRenderTarget)backend.CreateOffscreenTarget(new PixelSize(Width, Height), scale: 1);
            target.Render(_pipeline.Frame, new RenderOptions(global::AwAUI.Color.Transparent));
            _pixels = target.Bitmap.ToRgbaUnpremultiplied();
        }

        internal string Pixel(int x, int y) => Convert.ToHexString(_pixels, (y * Width + x) * 4, 4);
        internal DisplayList PathList(int? width = null) => Assert.Single(Lists(_pipeline.Frame), list =>
            (width is null || list.Bounds.Width == width) && list.Resources.OfType<VectorPath>().Any());

        private static IEnumerable<DisplayList> Lists(DisplayList list)
        {
            yield return list;
            foreach (var nested in list.Resources.OfType<DisplayList>())
                foreach (var child in Lists(nested)) yield return child;
        }

        public void Dispose()
        {
            _root.Unmount();
            Page.Dispose();
        }
    }
}
