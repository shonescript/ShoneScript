using AwAUI;
using AwAUI.Headless;
using AwAUI.Platform;
using AwAUI.Text.Testing;
using AwAUI.UI;

namespace ShoneHtml.AwAUI.Tests;

public sealed class HtmlAnimationSurfaceTests
{
    [Fact]
    public void ClockRepaintsAnimatedBoxWithoutLayout()
    {
        using var page = HtmlPage.Parse("""
            <style>
              body { margin:0; background:white }
              div { width:20px; height:20px; background:red; animation:shift 1s linear infinite }
              @keyframes shift { to { transform:translateX(100px) } }
            </style><div id='box'></div>
            """);
        var surface = new HtmlAwAUILayoutSurface(page);
        var clock = new ManualUIClock();
        var pipeline = new RenderPipeline(new TestTextEngine());
        pipeline.SetViewport(new Size(140, 40), 1);
        var root = new UIRoot { Pipeline = pipeline, Clock = clock };
        root.Mount(surface);
        try
        {
            root.RunFrame();
            var initial = surface.LastLayout;
            Assert.Equal("box", surface.HitTest(5, 5)?.Id);
            clock.Advance(TimeSpan.FromMilliseconds(500));
            root.RunFrame();
            Assert.Same(initial, surface.LastLayout);
            Assert.Equal("box", surface.HitTest(55, 5)?.Id);
            Assert.NotEqual("box", surface.HitTest(5, 5)?.Id);
            using var backend = new global::AwAUI.Render.SoftwareRenderBackend { RasterThreads = 1 };
            using var target = (global::AwAUI.Render.BitmapRenderTarget)backend.CreateOffscreenTarget(new PixelSize(140, 40), 1);
            target.Render(pipeline.Frame, new(Color.Transparent));
            var bytes = target.Bitmap.ToRgbaUnpremultiplied();
            Assert.Equal("FF0000FF", Convert.ToHexString(bytes, (5 * 140 + 55) * 4, 4));
        }
        finally { root.Unmount(); }
    }
}
