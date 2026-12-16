using System.Text;
using AwAUI;
using AwAUI.Graphics;
using AwAUI.Render;
using AwAUI.Text.Testing;
using AwAUI.UI;

namespace ShoneHtml.AwAUI.Tests;

public sealed class ImageObjectFitTests
{
    [Theory]
    [InlineData("fill", "", ".##.")]
    [InlineData("fill", "preserveAspectRatio='none'", "####")]
    [InlineData("fill", "preserveAspectRatio='xMinYMin meet'", "##..")]
    [InlineData("fill", "preserveAspectRatio='xMidYMid slice'", "####")]
    [InlineData("contain", "preserveAspectRatio='none'", ".##.")]
    [InlineData("cover", "", "####")]
    public void SvgMapsViewBoxIntoCssObjectSize(string fit, string aspect, string expected)
    {
        var svg = Encoding.UTF8.GetBytes($"""
            <svg xmlns='http://www.w3.org/2000/svg' viewBox='0 0 20 20' {aspect}>
              <rect width='20' height='20' fill='white'/>
            </svg>
            """);
        Assert.Equal(expected, RenderRow(svg, "image/svg+xml", fit));
    }

    [Theory]
    [InlineData("fill", "####")]
    [InlineData("contain", ".##.")]
    [InlineData("cover", "####")]
    public void BitmapStillUsesCssObjectFit(string fit, string expected)
    {
        var png = Convert.FromBase64String("iVBORw0KGgoAAAANSUhEUgAAAAEAAAABCAQAAAC1HAwCAAAAC0lEQVR42mP8/x8AAwMCAO+aX1sAAAAASUVORK5CYII=");
        Assert.Equal(expected, RenderRow(png, "image/png", fit));
    }

    private static string RenderRow(byte[] bytes, string contentType, string fit)
    {
        using var page = HtmlPage.Parse($"""
            <!doctype html><body style='margin:0'><img id='image' width='80' height='40'
                style='display:block;background:black;object-fit:{fit}'>
            """);
        var pixels = Assert.IsType<HtmlRendererPixels>(HtmlImageDecoder.Decode(bytes, contentType: contentType));
        page.ImageState(page.Document.GetElementById("image")!).Load(bytes, pixels, "test:image");
        var pipeline = new RenderPipeline(new TestTextEngine());
        pipeline.SetViewport(new Size(100, 60), 1);
        var root = new UIRoot { Pipeline = pipeline };
        root.Mount(new HtmlAwAUILayoutSurface(page));
        try
        {
            root.RunFrame();
            using var backend = new SoftwareRenderBackend { RasterThreads = 1 };
            using var target = (BitmapRenderTarget)backend.CreateOffscreenTarget(new PixelSize(100, 60), 1);
            target.Render(pipeline.Frame, new RenderOptions(global::AwAUI.Color.Black));
            var rgba = target.Bitmap.ToRgbaUnpremultiplied();
            return new string(new[] { 10, 30, 50, 70 }.Select(x => rgba[(20 * 100 + x) * 4] > 128 ? '#' : '.').ToArray());
        }
        finally { root.Unmount(); }
    }
}
