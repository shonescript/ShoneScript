// Copyright (c) 2026 Shone
// SPDX-License-Identifier: MIT

using ShoneHtml.Layout;

namespace ShoneHtml.Tests;

public sealed class HtmlMediaLayoutTests
{
    private static HtmlLayoutResult Layout(string markup, Func<AngleSharp.Dom.IElement, Size?>? imageSize = null) =>
        new HtmlLayout().Get(
            HtmlPage.Parse("<!doctype html><style>body{margin:0;font-size:10px;line-height:16px}</style>" + markup).Document,
            1, 400, (text, _) => new(text.Length * 6, 10), imageSize: imageSize);

    private static HtmlDrawItem Box(HtmlLayoutResult result, string id) =>
        result.Items.Single(i => i.Element.Id == id && i.Text is null);

    [Fact]
    public void VideoUsesIntrinsicMetadataOrDefaultAndExposesPosterAndNativeOverlay()
    {
        var result = Layout("""
            <video id="metadata" poster="poster.png" style="object-fit:contain"></video>
            <video id="default" controls></video>
            """, element => element.Id == "metadata" ? new Size(640, 360) : null);

        var metadata = Box(result, "metadata");
        Assert.Equal(640, metadata.Bounds.Width);
        Assert.Equal(360, metadata.Bounds.Height);
        Assert.Equal(metadata.Bounds, metadata.ImageBounds);
        Assert.Equal(metadata.Bounds, metadata.ControlBounds);

        var fallback = Box(result, "default");
        Assert.Equal(300, fallback.Bounds.Width);
        Assert.Equal(150, fallback.Bounds.Height);
        Assert.Null(fallback.ImageBounds);
        Assert.Equal(fallback.Bounds, fallback.ControlBounds);
    }

    [Fact]
    public void VideoCssDimensionsOverrideIntrinsicSizeAndFallbackChildrenAreNotLaidOut()
    {
        var result = Layout("""
            <video id="video" poster="poster.png" style="width:200px;height:100px;object-fit:cover">
              <span id="fallback">Video fallback</span>
            </video>
            """, _ => new Size(1280, 720));

        var video = Box(result, "video");
        Assert.Equal(200, video.Bounds.Width);
        Assert.Equal(100, video.Bounds.Height);
        Assert.Equal(video.Bounds, video.ImageBounds);
        Assert.Equal(video.Bounds, video.ControlBounds);
        Assert.DoesNotContain(result.Items, i => i.Element.Id == "fallback" || i.Text == "Video fallback");
    }

    [Fact]
    public void AudioControlsUseNativeControlBoundsAndUncontrolledAudioIsHidden()
    {
        var result = Layout("""
            <audio id="controls" controls></audio>
            <audio id="hidden"><source src="sound.ogg"><span id="fallback">Audio fallback</span></audio>
            """);

        var audio = Box(result, "controls");
        Assert.Equal(300, audio.Bounds.Width);
        Assert.Equal(54, audio.Bounds.Height);
        Assert.Equal(audio.Bounds, audio.ControlBounds);
        Assert.Null(audio.ImageBounds);
        Assert.DoesNotContain(result.Items, i => i.Element.Id == "hidden" || i.Element.Id == "fallback" || i.Text == "Audio fallback");
    }
}
