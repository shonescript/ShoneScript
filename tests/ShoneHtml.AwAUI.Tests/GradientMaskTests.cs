using View = ShoneHtml.AwAUI.Tests.InlineSvgTests.View;

namespace ShoneHtml.AwAUI.Tests;

public sealed class GradientMaskTests
{
    [Theory]
    [InlineData("mask-image")]
    [InlineData("mask")]
    [InlineData("-webkit-mask-image")]
    [InlineData("-webkit-mask")]
    public void EdgeFadeMasksTheCompositedSubtreeNotTheFollowingSibling(string property)
    {
        using var view = new View($"""
            <div style='width:120px;background:red;--fade:20px;
                {property}:linear-gradient(90deg,transparent,#000 var(--fade),#000 calc(100% - var(--fade)),transparent)'>
              <div id=child style='height:32px;background:blue'></div>
            </div>
            <div style='height:30px;background:red'></div>
            """);
        var edge = view.Pixel(9, 15);
        Assert.InRange(Convert.ToInt32(edge[..2], 16), 120, 150);
        Assert.Equal(edge[..2], edge[2..4]);
        Assert.Equal("FFFF", edge[4..]);
        Assert.Equal("0000FFFF", view.Pixel(30, 15));
        Assert.Equal(edge, view.Pixel(110, 15));
        Assert.Equal("FF0000FF", view.Pixel(1, 45));
        Assert.Equal("child", view.Surface.HitTest(1, 15)?.Id);
    }

    [Fact]
    public void ExcludedContentBoxCutsOutTheMiddleOfTheGradient()
    {
        using var view = new View("""
            <div style='width:100px;height:40px;padding:8px;background:linear-gradient(to right,red 40%,blue 60%);
                mask:linear-gradient(#000 0 0) content-box exclude,linear-gradient(#000 0 0)'></div>
            """);
        Assert.Equal("FF0000FF", view.Pixel(4, 20));
        Assert.Equal("FFFFFFFF", view.Pixel(25, 20));
        Assert.Equal("0000FFFF", view.Pixel(112, 20));
    }

    [Fact]
    public void LayeredEllipsesPreserveFunctionArgumentsPositionsAndFallbackColor()
    {
        using var view = new View("""
            <div style='width:200px;height:100px;background:
              radial-gradient(ellipse 20% 10% at 20% 50%,rgba(255,0,0,1) 90%,transparent 100%),
              radial-gradient(20px circle at 80% 50%,rgb(0 0 255 / 1) 90%,transparent 100%),#f8f7f5'></div>
            """);
        Assert.Equal("FF0000FF", view.Pixel(65, 50));
        Assert.Equal("F8F7F5FF", view.Pixel(40, 65));
        Assert.Equal("0000FFFF", view.Pixel(160, 65));
        Assert.Equal("F8F7F5FF", view.Pixel(100, 50));
    }

    [Fact]
    public void RepeatingStripesAndRadialMaskUseDifferentAxesAndCanBeReset()
    {
        using var view = new View("""
            <style>div{width:100px;height:60px;background-image:repeating-linear-gradient(90deg,red 0 5px,blue 5px 10px);
                mask-image:radial-gradient(circle 20px at center,black 90%,transparent 100%)} #clear{mask:none}</style>
            <div></div><div id=clear></div>
            """);
        Assert.Equal("FFFFFFFF", view.Pixel(2, 30));
        Assert.Equal("FF0000FF", view.Pixel(42, 30));
        Assert.Equal("0000FFFF", view.Pixel(57, 30));
        Assert.Equal("FF0000FF", view.Pixel(2, 90));
    }
}
