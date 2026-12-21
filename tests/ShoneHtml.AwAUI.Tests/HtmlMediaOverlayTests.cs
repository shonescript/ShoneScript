using AwAUI;
using AwAUI.Graphics;
using AwAUI.Media;
using AwAUI.Text.Testing;
using AwAUI.UI;
using ShoneHtml.AwAUI;
using Xunit;

namespace ShoneHtml.AwAUI.Tests;

public sealed class HtmlMediaOverlayTests
{
    private const string Wav = "data:audio/wav;base64,UklGRiYAAABXQVZFZm10IBAAAAABAAEAQB8AAEAfAAABAAgAZGF0YQIAAACAgA==";

    [Fact]
    public void ByteStreamsPlaybackCallbacksAndOverlayFollowScrollAndUnmount()
    {
        var mp4 = new byte[] { 0, 0, 0, 8, (byte)'f', (byte)'t', (byte)'y', (byte)'p', 0, 0, 0, 8, (byte)'m', (byte)'o', (byte)'o', (byte)'v' };
        var videoSource = "data:video/mp4;base64," + Convert.ToBase64String(mp4);
        var previousBackend = MediaRegistry.DefaultBackend;
        var backend = new HeadlessMediaBackend { AutoReadyOnOpen = true, DefaultDuration = TimeSpan.FromSeconds(30) };
        MediaRegistry.RegisterDefault(backend);
        using var page = HtmlPage.Parse($$"""
            <style>body{margin:0}#spacer{height:80px}audio{width:180px;height:40px}video{width:220px;height:124px;object-fit:cover}</style>
            <div id=spacer></div>
            <audio id=audio controls src="{{Wav}}"></audio>
            <video id=video controls poster="data:image/gif;base64,R0lGODlhAQABAIAAAAAAAP///ywAAAAAAQABAAACAUwAOw==" src="{{videoSource}}"></video>
            """);
        var surface = new HtmlAwAUILayoutSurface(page);
        var root = Mount(surface);
        try
        {
            var audio = page.Document.GetElementById("audio")!;
            var video = page.Document.GetElementById("video")!;
            Assert.NotNull(page.MediaHost);
            Assert.NotEmpty(page.MediaState(page.Document.GetElementById("audio")!).CurrentSrc);
            Assert.NotNull(page.MediaState(page.Document.GetElementById("audio")!).Bytes);
            Assert.NotNull(page.MediaState(page.Document.GetElementById("video")!).Bytes);
            Assert.Contains(surface.LastLayout!.Items, item => item.Element == video && item.ControlBounds.HasValue && item.ImageBounds.HasValue);
            Assert.Equal(1, page.ImageState(video).NaturalWidth);
            Assert.Equal(1, page.ImageState(video).NaturalHeight);
            Assert.True(surface.TryGetMediaOverlayBounds(video, out _));
            Assert.True(backend.Capabilities.HasFlag(MediaCapabilities.Audio));
            var audioInstance = Assert.IsType<HeadlessMediaPlayerInstance>(Assert.Single(backend.CreatedInstances, instance => instance.Kind == MediaKind.Audio));
            var audioSource = audioInstance.CurrentSource!;
            Assert.Equal(MediaSourceKind.Stream, audioSource.Kind);
            Assert.Equal("audio/wav", audioSource.MimeType);
            Assert.Equal("video/mp4", page.MediaState(video).ContentType);
            Assert.NotNull(page.MediaState(video).Bytes);

            Assert.True(surface.TryGetMediaOverlayBounds(audio, out var audioBounds));
            Assert.True(surface.TryGetMediaOverlayBounds(video, out var videoBounds));
            Assert.True(audioBounds.Width > 0 && audioBounds.Height > 0);
            Assert.True(videoBounds.Width > 0 && videoBounds.Height > 0);

            var videoMedia = page.MediaState(video);
            videoMedia.ReportMetadata(30, 1920, 1080);
            root.RunFrame();
            Assert.Equal(1920, videoMedia.VideoWidth);
            Assert.Equal(1080, videoMedia.VideoHeight);
            videoMedia.ReportPlaying();
            videoMedia.ReportTime(2);
            root.RunFrame();
            Assert.Equal(new HtmlVideoDiagnostics(1, 1, 0), page.GetVideoDiagnostics());
            Assert.Equal(1, surface.LastVideoPostersPainted);
            Assert.Equal(0, surface.LastVideoFramesPainted);

            var media = page.MediaState(audio);
            media.Play();
            root.RunFrame();
            Assert.False(media.Paused);
            audioInstance.Advance(TimeSpan.FromSeconds(2));
            root.RunFrame();
            Assert.Equal(2, media.CurrentTime, 1);

            var oldY = videoBounds.Y;
            surface.SetScrollOffset(0, 24);
            root.RunFrame();
            Assert.True(surface.TryGetMediaOverlayBounds(video, out var moved));
            Assert.InRange(moved.Y, oldY - 25, oldY - 23);

            media.Pause();
            Assert.True(media.Paused);
            root.Unmount();
            Assert.All(backend.CreatedInstances, instance => Assert.True(instance.IsDisposed));
        }
        finally
        {
            root.Unmount();
            MediaRegistry.Reset();
            if (previousBackend is not null) MediaRegistry.RegisterDefault(previousBackend);
        }
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void BackendPixelHandoffPaintsWithOrWithoutPosterAndResetsOnError(bool hasPoster)
    {
        var previous = MediaRegistry.DefaultBackend;
        MediaRegistry.RegisterDefault(new HeadlessMediaBackend());
        var poster = hasPoster ? "poster='data:image/gif;base64,R0lGODlhAQABAIAAAAAAAP///ywAAAAAAQABAAACAUwAOw=='" : "";
        using var page = HtmlPage.Parse($"""
            <video style='width:140px;height:70px' {poster} src='data:video/mp4;base64,AAAACGZ0eXAAAAAIbW9vdg=='></video>
            """);
        var surface = new HtmlAwAUILayoutSurface(page);
        var root = Mount(surface);
        try
        {
            var video = page.MediaState(page.Document.QuerySelector("video")!);
            video.ReportMetadata(10, 4, 2);
            root.RunFrame();
            var layout = surface.LayoutVersion;
            Assert.Equal(hasPoster ? 1 : 0, surface.LastVideoPostersPainted);
            Assert.Equal(0, surface.LastVideoFramesPainted);
            var frame = new Bitmap(new PixelSize(4, 2), PixelFormat.Rgba8888);
            Assert.True(video.ReportVideoFrame(frame, 1)); // explicit test host handoff, not headless playback
            Assert.Equal(1, page.GetVideoDiagnostics().VideoFramesReady);
            Assert.Equal(0, surface.LastVideoFramesPainted);
            root.RunFrame();
            Assert.Equal(layout, surface.LayoutVersion);
            Assert.Equal(1, surface.LastVideoFramesPainted);
            Assert.Equal(0, surface.LastVideoPostersPainted);
            video.ReportError();
            root.RunFrame();
            Assert.True(frame.IsDisposed);
            Assert.Equal(0, surface.LastVideoFramesPainted);
            Assert.Equal(hasPoster ? 1 : 0, surface.LastVideoPostersPainted);
        }
        finally
        {
            root.Unmount();
            MediaRegistry.Reset();
            if (previous is not null) MediaRegistry.RegisterDefault(previous);
        }
    }

    [Fact]
    public void MissingBackendDoesNotCreateMediaSessions()
    {
        var previousBackend = MediaRegistry.DefaultBackend;
        MediaRegistry.Reset();
        using var page = HtmlPage.Parse($"""
            <audio controls src='{Wav}'></audio>
            <video style='width:140px;height:70px' poster='data:image/gif;base64,R0lGODlhAQABAIAAAAAAAP///ywAAAAAAQABAAACAUwAOw=='></video>
            <video style='display:none' poster='data:image/gif;base64,R0lGODlhAQABAIAAAAAAAP///ywAAAAAAQABAAACAUwAOw=='></video>
            """);
        var surface = new HtmlAwAUILayoutSurface(page);
        var root = Mount(surface);
        try
        {
            Assert.Null(page.MediaHost);
            Assert.Equal(new HtmlVideoDiagnostics(2, 2, 0), page.GetVideoDiagnostics());
            Assert.Equal(1, surface.LastVideoPostersPainted);
            Assert.Equal(0, surface.LastVideoFramesPainted);
            Assert.False(surface.TryGetMediaOverlayBounds(page.Document.QuerySelector("audio")!, out _));
        }
        finally
        {
            root.Unmount();
            if (previousBackend is not null) MediaRegistry.RegisterDefault(previousBackend);
        }
    }

    [Fact]
    public async Task InlinePlayQueuesBeforeFirstFrameAndNavigationClosesPlayer()
    {
        var previousBackend = MediaRegistry.DefaultBackend;
        var backend = new HeadlessMediaBackend { AutoReadyOnOpen = true };
        MediaRegistry.RegisterDefault(backend);
        using var browser = new HtmlBrowser(new() { ScriptMode = HtmlBrowserScriptMode.TrustedInProcess });
        UIRoot? root = null;
        try
        {
            await browser.RunAsync(() =>
            {
                root = Mount(new HtmlBrowserView(browser) { UseLayoutSurface = true });
                return Task.CompletedTask;
            });
            await browser.LoadHtmlAsync($$"""
                <audio src='{{Wav}}'></audio><script>
                const audio = document.querySelector('audio');
                const support = audio.canPlayType('audio/wav');
                audio.play().then(() => document.title = 'started:' + support,
                    error => document.title = error.name);
                </script>
                """);
            await browser.RunAsync(() =>
            {
                var page = browser.Page!;
                Assert.False(page.MediaState(page.Document.QuerySelector("audio")!).Paused);
                root!.RunFrame();
                page.PumpTasks();
                Assert.Single(backend.CreatedInstances);
                Assert.Equal("started:maybe", page.Title);
                return Task.CompletedTask;
            });
            await browser.LoadHtmlAsync("<p>Next page</p>");
            Assert.True(Assert.Single(backend.CreatedInstances).IsDisposed);
        }
        finally
        {
            await browser.RunAsync(() => { root?.Unmount(); return Task.CompletedTask; });
            MediaRegistry.Reset();
            if (previousBackend is not null) MediaRegistry.RegisterDefault(previousBackend);
        }
    }

    private static UIRoot Mount(Component component)
    {
        var pipeline = new RenderPipeline(new TestTextEngine());
        pipeline.SetViewport(new Size(480, 240), 1);
        var root = new UIRoot { Pipeline = pipeline };
        root.Mount(component);
        root.RunFrame();
        return root;
    }
}
