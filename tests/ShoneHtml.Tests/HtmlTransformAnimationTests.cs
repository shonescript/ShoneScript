using ShoneHtml.Layout;

namespace ShoneHtml.Tests;

public sealed class HtmlTransformAnimationTests
{
    [Fact]
    public void VendorPrefixedTransformStyleAliasFeedsComputedTransform()
    {
        using var page = HtmlPage.Parse("""
            <style>#from-sheet { -webkit-transform: rotate(45deg); }</style>
            <div id="from-script" style="width:13px;height:128px"></div>
            <div id="from-sheet" style="width:13px;height:128px"></div>
            <script>
              const needle = document.getElementById('from-script');
              needle.style.WebkitTransform = 'translate(0px, 50px) rotate(45deg) translate(0px, -50px)';
              needle.style.WebkitTransformOrigin = '50px 50px';
            </script>
            """);

        var scriptTransform = page.GetComputedStyle(page.Document.GetElementById("from-script")!)["transform"];
        var sheetTransform = page.GetComputedStyle(page.Document.GetElementById("from-sheet")!)["transform"];
        Assert.StartsWith("matrix(", scriptTransform);
        Assert.StartsWith("matrix(", sheetTransform);
        Assert.DoesNotContain("-webkit-transform", page.Document.GetElementById("from-script")!.GetAttribute("style"));
    }

    [Theory]
    [InlineData(500, 320)]
    [InlineData(240, 240)]
    public void PercentageImageUsesCappedFlexItemAndAnimatesWithoutRelayout(double viewport, double size)
    {
        using var page = HtmlPage.Parse("""
            <style>
              body { margin:0; display:flex; justify-content:center; align-items:center }
              div { position:relative; width:min(100%,320px); aspect-ratio:1; overflow:hidden }
              img { position:absolute; width:78%; left:50%; top:50%; transform:translate(-50%,-50%);
                    animation: drift 4s ease-in-out infinite }
              @keyframes drift {
                0%, 100% { transform:translate(-50%,-50%) rotate(-2deg) }
                50% { transform:translate(-40%,-50%) rotate(2deg) }
              }
            </style><div><img src='a'></div>
            """);
        var result = new HtmlLayout().Get(page.Document, page.Version, viewport, (_, _) => default,
            viewportHeight: 500, imageSize: _ => new Size(800, 400));
        var frame = new HtmlScrollFrame(result, new Rect(0, 0, viewport, 500), default);
        var region = Assert.Single(result.ScrollRegions);
        Assert.Equal(size, region.Port.Width);
        Assert.Equal(size, region.Port.Height);
        HtmlDrawItem Image() => Assert.Single(frame.VisibleItems(), x => x.Element.LocalName == "img");
        var start = Image();
        Assert.Equal(size * .78, start.LayoutBounds.Width, 6);
        Assert.Equal(size * .39, start.LayoutBounds.Height, 6);
        Assert.True(start.Bounds.Width > start.LayoutBounds.Width);
        frame.AnimationTime = TimeSpan.FromSeconds(2);
        var middle = Image();
        Assert.Equal(start.LayoutBounds, middle.LayoutBounds);
        Assert.Equal(size * .078, middle.Bounds.X - start.Bounds.X, 6);
        Assert.Equal(middle.Bounds, middle.ImageBounds);
        frame.AnimationTime = TimeSpan.FromSeconds(4);
        Assert.Equal(start.Bounds, Image().Bounds);
    }

    [Fact]
    public void PrefixedTransformDeclarationsAndCssomStyleAliasesUseStandardTransform()
    {
        using var page = HtmlPage.Parse("""
            <style>#from-sheet { -webkit-transform: rotate(45deg); }</style>
            <div id="from-script" style="width:13px;height:128px"></div>
            <div id="from-sheet" style="width:13px;height:128px"></div>
            <script>
              const needle = document.getElementById('from-script');
              needle.style.WebkitTransform = 'translate(0px, 50px) rotate(45deg) translate(0px, -50px)';
              needle.style.WebkitTransformOrigin = '50px 50px';
            </script>
            """);

        var scriptElement = page.Document.GetElementById("from-script")!;
        var sheetElement = page.Document.GetElementById("from-sheet")!;
        Assert.StartsWith("matrix(", page.GetComputedStyle(scriptElement)["transform"]);
        Assert.StartsWith("matrix(", page.GetComputedStyle(sheetElement)["transform"]);
        Assert.DoesNotContain("-webkit-transform", scriptElement.GetAttribute("style"));
    }

    [Fact]
    public void MirroredMotionReplacesBaseTransformAndMovesHitTargetUntilEnd()
    {
        using var page = HtmlPage.Parse("""
            <style>
              body { margin:0 }
              div { width:40px; height:20px; transform:translateX(12px); animation: slide 2000ms linear }
              @keyframes slide {
                from { transform:translate(0,0) scaleX(1) }
                to { transform:translate(100px,0) scaleX(-1) }
              }
            </style><div id='target'></div>
            """);
        var result = new HtmlLayout().Get(page.Document, page.Version, 300, (_, _) => default);
        var frame = new HtmlScrollFrame(result, new Rect(0, 0, 300, 200), default);
        Rect Target() => Assert.Single(frame.VisibleItems(), x => x.Element.Id == "target").Bounds;
        Assert.Equal(0, Target().X);
        frame.AnimationTime = TimeSpan.FromSeconds(1.5);
        Assert.Equal(new Rect(85, 0, 20, 20), Target());
        Assert.Equal("target", frame.HitTest(new Point(86, 2))?.Element.Id);
        frame.AnimationTime = TimeSpan.FromSeconds(2);
        Assert.Equal(12, Target().X);
    }
}
