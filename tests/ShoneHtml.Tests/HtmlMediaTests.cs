using static ShoneHtml.Tests.BrowserHttpFixture;

namespace ShoneHtml.Tests;

public sealed class HtmlMediaTests
{
    private const string Wav = "data:audio/wav;base64,UklGRiYAAABXQVZFZm10IBAAAAABAAEAQB8AAEAfAAABAAgAZGF0YQIAAACAgA==";

    private const string Poster = "data:image/gif;base64,R0lGODlhAQABAIAAAAAAAP///ywAAAAAAQABAAACAUwAOw==";
    private const string Video = "data:video/mp4;base64,AAAACGZ0eXAAAAAIbW9vdg==";

    private sealed class Host : IHtmlMediaHost
    {
        internal List<HtmlMediaCommand> Commands { get; } = [];
        internal TaskCompletionSource<byte[]> Opened { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
        public bool CanPlayType(string mime) => mime is "audio/wav" or "video/mp4";
        public void Command(HtmlMedia media, HtmlMediaCommand command)
        {
            Commands.Add(command);
            if (command == HtmlMediaCommand.Open) Opened.TrySetResult(media.Bytes!);
        }
    }

    [Theory]
    [InlineData(JsEngineEnum.ShoneJs)]
    [InlineData(JsEngineEnum.ClearScriptV8)]
    [InlineData(JsEngineEnum.Jaunt)]
    public Task WithoutHostRejectsPlayAndKeepsDomState(JsEngineEnum engine) => Task.Run(() =>
    {
        List<HtmlScriptError> errors = [];
        using var page = HtmlPage.Parse("""
            <video controls muted poster='a.png'></video><script>
            const v = document.querySelector('video');
            v.currentTime = 2; v.volume = 0.25;
            v.play().then(() => document.title = 'wrong', e => {
              document.title = [e.name, v.canPlayType('video/mp4'), v.paused, v.ended,
                  v.volume, v.muted, v.currentTime, v.duration, v.controls, v.poster].join('|');
            });
            </script>
            """, new() { ScriptEngine = engine, OnScriptError = errors.Add });
        page.PumpTasks();
        Assert.Empty(errors);
        Assert.Equal("NotSupportedError||true|false|0.25|true|2|NaN|true|a.png", page.Title);
    });

    [Fact]
    public void VideoProvenanceTracksParserMembershipAndActualPosterRequest()
    {
        using var page = HtmlPage.Parse($$"""
            <video id='initial' poster='{{Poster}}'></video>
            <script>
              document.getElementById('initial').remove();
              const transient = document.createElement('video');
              transient.setAttribute('poster', '{{Poster}}');
              document.body.appendChild(transient);
              transient.remove();
              const later = document.createElement('video');
              later.setAttribute('poster', '{{Poster}}');
              document.body.appendChild(later);
            </script>
            """, new() { ScriptEngine = JsEngineEnum.ShoneJs });

        var diagnostics = page.GetVideoProvenanceDiagnostics();
        Assert.Equal(new HtmlVideoProvenanceDiagnostics(0, 1, 1, 1, 0, 1, 1), diagnostics);
        Assert.Equal(new HtmlVideoDiagnostics(1, 1, 0), page.GetVideoDiagnostics());
    }

    [Fact]
    public async Task InlineAndAsyncScriptsCanRemoveAndInsertVideosInLocalFixture()
    {
        await using var server = new BrowserHttpFixture(request => request.Target switch
        {
            "/" => Response.Text($$"""
                <video id='parser' poster='{{Poster}}'></video>
                <script>
                  document.getElementById('parser').remove();
                  const transient = document.createElement('video');
                  transient.setAttribute('poster', '{{Poster}}');
                  document.body.appendChild(transient);
                  transient.remove();
                </script>
                <button id='delay'>Add video</button><script async src='/late.js'></script>
                """),
            "/late.js" => Response.Text($$"""
                const late = document.createElement('video');
                late.setAttribute('poster', '{{Poster}}');
                document.body.appendChild(late);
                document.getElementById('delay').onclick = () => setTimeout(() => {
                  const after = document.createElement('video');
                  after.id = 'after-load';
                  after.setAttribute('poster', 'data:image/gif;base64,AAAA');
                  document.body.appendChild(after);
                }, 1);
                """),
            _ => new Response("text/plain", [])
        });
        using var browser = new HtmlBrowser(new() { ScriptMode = HtmlBrowserScriptMode.TrustedInProcess });
        await browser.NavigateAsync(server.Root);
        HtmlVideoProvenanceDiagnostics diagnostics = default;
        await browser.RunAsync(() =>
        {
            diagnostics = browser.Page!.GetVideoProvenanceDiagnostics();
            return Task.CompletedTask;
        });
        Assert.Equal(new HtmlVideoProvenanceDiagnostics(0, 1, 1, 1, 0, 1, 1), diagnostics);

        var page = browser.Page!;
        var inserted = new TaskCompletionSource<HtmlVideoProvenanceDiagnostics>(TaskCreationOptions.RunContinuationsAsynchronously);
        await browser.RunAsync(() =>
        {
            page.Changed += () =>
            {
                if (page.Document.GetElementById("after-load") is not null)
                    inserted.TrySetResult(page.GetVideoProvenanceDiagnostics());
            };
            page.ClickElement(page.Document.GetElementById("delay")!);
            return Task.CompletedTask;
        });
        Assert.Equal(new HtmlVideoProvenanceDiagnostics(0, 2, 2, 1, 0, 1, 2),
            await inserted.Task.WaitAsync(TimeSpan.FromSeconds(5)));
    }

    [Fact]
    public void DiagnosticCountsIgnoreAudioAndFailedOrRemovedPosters()
    {
        using var page = HtmlPage.Parse($"""
            <video poster='{Poster}'></video><video poster='data:image/gif;base64,AAAA'></video>
            <video></video><audio poster='{Poster}'></audio>
            """);
        Assert.Equal(new HtmlVideoDiagnostics(3, 1, 0), page.GetVideoDiagnostics());
        var video = page.Document.QuerySelector("video")!;
        video.RemoveAttribute("poster");
        page.MediaState(video).Sync();
        Assert.Equal(new HtmlVideoDiagnostics(3, 0, 0), page.GetVideoDiagnostics());
    }

    [Fact]
    public Task VideoCallbacksRequireNewlyPresentedBackendPixelsAndRespectCancellation() => Task.Run(() =>
    {
        List<HtmlScriptError> errors = [];
        using var page = HtmlPage.Parse($$"""
            <video poster='{{Poster}}' src='{{Video}}'></video><script>
              const v = document.querySelector('video');
              const cancelled = v.requestVideoFrameCallback(() => document.title += 'cancelled');
              v.cancelVideoFrameCallback(cancelled);
              v.requestVideoFrameCallback((now, m) => {
                document.title += [v.readyState, m.width, m.height, m.mediaTime, m.presentedFrames].join('|');
                v.requestVideoFrameCallback(() => document.title += 'next');
              });
            </script>
            """, new() { ScriptEngine = JsEngineEnum.ShoneJs, OnScriptError = errors.Add });
        page.AttachMediaHost(new Host());
        var media = page.MediaState(page.Document.QuerySelector("video")!);
        Assert.Equal(0, media.ReadyState);
        media.ReportMetadata(10, 640, 360);
        media.ReportPlaying();
        media.ReportTime(1);
        media.VideoFramePainted();
        page.PumpTasks();
        Assert.Empty(errors);
        Assert.Equal("", page.Title);
        Assert.Equal(1, media.ReadyState);
        Assert.Equal(new HtmlVideoDiagnostics(1, 1, 0), page.GetVideoDiagnostics());

        // Test the host handoff, not a decoder: the fixture explicitly supplies a pixel buffer.
        var frame = new global::AwAUI.Graphics.Bitmap(new global::AwAUI.PixelSize(4, 2), global::AwAUI.Graphics.PixelFormat.Rgba8888);
        Assert.True(media.ReportVideoFrame(frame, 1));
        Assert.Equal(new HtmlVideoDiagnostics(1, 1, 1), page.GetVideoDiagnostics());
        page.PumpTasks();
        Assert.Equal("", page.Title);
        media.VideoFramePainted();
        page.PumpTasks();
        media.VideoFramePainted();
        page.PumpTasks();
        Assert.Empty(errors);
        Assert.Equal("2|4|2|1|1", page.Title);
        media.Sync(reload: true);
        Assert.True(frame.IsDisposed);
        Assert.Equal(new HtmlVideoDiagnostics(1, 1, 0), page.GetVideoDiagnostics());
        Assert.False(media.ReportVideoFrame(frame, 0));
    });

    [Fact]
    public Task HostReceivesSelectedBytesAndPlayWaitsForActualPlayback() => Task.Run(() =>
    {
        List<HtmlScriptError> errors = [];
        using var page = HtmlPage.Parse($$"""
            <audio id='a'><source type='audio/unknown' src='data:audio/unknown,ignored'>
              <source type='audio/wav' src='{{Wav}}'></audio>
            <script>
              const a = document.getElementById('a');
              a.onclick = () => {
                a.volume = .5; a.muted = true; a.currentTime = 1;
                a.play().then(() => document.title += 'resolved|');
              };
              a.onplaying = () => document.title += 'playing|';
              a.onended = () => document.title += [a.paused, a.ended, a.duration, a.currentTime, a.canPlayType('audio/wav')].join('|');
            </script>
            """, new() { ScriptEngine = JsEngineEnum.ShoneJs, OnScriptError = errors.Add });
        Host host = new();
        page.AttachMediaHost(host);
        var node = page.Document.GetElementById("a")!;
        var state = page.MediaState(node);
        Assert.Equal(Wav, state.CurrentSrc);
        Assert.Equal("RIFF"u8.ToArray(), state.Bytes![..4]);
        state.ReportMetadata(6);
        page.DispatchEvent(node, "click");
        page.PumpTasks();
        Assert.Empty(errors);
        Assert.Equal("", page.Title);
        Assert.False(state.Paused);
        Assert.True(state.Muted);
        Assert.Equal(.5, state.Volume);
        Assert.Equal(1, state.CurrentTime);
        Assert.Equal([HtmlMediaCommand.Open, HtmlMediaCommand.Volume, HtmlMediaCommand.Volume,
            HtmlMediaCommand.Seek, HtmlMediaCommand.Play], host.Commands);
        state.ReportPlaying();
        page.PumpTasks();
        page.PumpTasks();
        Assert.Equal("playing|resolved|", page.Title);
        state.ReportEnded();
        page.PumpTasks();
        Assert.Equal("playing|resolved|true|true|6|6|maybe", page.Title);
        page.DetachMediaHost(host);
        Assert.Equal(HtmlMediaCommand.Close, host.Commands.Last());
        Assert.Null(state.Bytes);
    });

    [Fact]
    public Task SourceChangeAbortsPendingPlayAndRemovalClosesSession() => Task.Run(() =>
    {
        using var page = HtmlPage.Parse($$"""
            <audio id='a' src='{{Wav}}'></audio><script>
              const a = document.getElementById('a');
              a.onclick = () => {
                a.play().catch(e => document.title = e.name);
                a.src = '{{Wav}}#new';
                a.remove();
              };
            </script>
            """, new() { ScriptEngine = JsEngineEnum.ShoneJs });
        Host host = new();
        page.AttachMediaHost(host);
        page.DispatchEvent(page.Document.GetElementById("a")!, "click");
        page.PumpTasks();
        Assert.Equal("AbortError", page.Title);
        Assert.Equal([HtmlMediaCommand.Open, HtmlMediaCommand.Play, HtmlMediaCommand.Close, HtmlMediaCommand.Open, HtmlMediaCommand.Close], host.Commands);
    });

    [Fact]
    public void DeniesUnsafeSourcesPlaylistsAndCspBlockedData()
    {
        using var page = HtmlPage.Parse($"""
            <meta http-equiv='Content-Security-Policy' content="default-src 'none'; img-src data:">
            <video src='{Wav}' poster='data:image/gif;base64,R0lGODlhAQABAIAAAAAAAP///ywAAAAAAQABAAACAUwAOw=='></video>
            <audio src='file:///local.wav'></audio><audio src='javascript:void(0)'></audio>
            """);
        Host host = new();
        page.AttachMediaHost(host);
        Assert.Empty(host.Commands);
        Assert.Equal(1, page.ImageState(page.Document.QuerySelector("video")!).NaturalWidth);
        Assert.Equal(1, page.GetVideoProvenanceDiagnostics().CurrentVideosWithPosterRequestAttempt);
        Assert.False(HtmlPage.IsMediaType("application/vnd.apple.mpegurl"));
        Assert.False(HtmlPage.IsMediaType("audio/x-mpegurl"));
        Assert.Null(page.MediaAddress("https://user:pass@example.org/sound"));
    }

    [Fact]
    public void MislabeledPlaylistIsNotOpenedAndSelectionFallsBackToNextSource()
    {
        using var page = HtmlPage.Parse($"""
            <audio><source type='audio/wav' src='data:audio/wav,%23EXTM3U'><source type='audio/wav' src='{Wav}'></audio>
            """);
        Host host = new();
        page.AttachMediaHost(host);
        Assert.Equal([HtmlMediaCommand.Open], host.Commands);
        Assert.Equal(Wav, page.MediaState(page.Document.QuerySelector("audio")!).CurrentSrc);
    }

    [Fact]
    public void Mp4GateRequiresSelfContainedDataReferences()
    {
        Assert.True(HtmlMediaPayload.IsStandalone("video/mp4", Container([0, 0, 0, 1])));
        Assert.False(HtmlMediaPayload.IsStandalone("video/mp4", Container([0, 0, 0, 0])));
        Assert.False(HtmlMediaPayload.IsStandalone("video/mp4", [.. Box("ftyp"), .. Box("moov", Box("rmra"))]));

        static byte[] Box(string type, byte[]? payload = null)
        {
            payload ??= [];
            var box = new byte[8 + payload.Length];
            System.Buffers.Binary.BinaryPrimitives.WriteInt32BigEndian(box, box.Length);
            System.Text.Encoding.ASCII.GetBytes(type, box.AsSpan(4, 4));
            payload.CopyTo(box, 8);
            return box;
        }

        static byte[] Container(byte[] flags)
        {
            var dataReference = Box("dref", [0, 0, 0, 0, 0, 0, 0, 1, .. Box("url ", flags)]);
            var mediaInfo = Box("minf", Box("dinf", dataReference));
            return [.. Box("ftyp"), .. Box("moov", Box("trak", Box("mdia", mediaInfo)))];
        }
    }

    [Fact]
    public async Task ResponseCspAndResourceBudgetApplyBeforeOpen()
    {
        var bytes = Convert.FromBase64String(Wav.Split(',')[1]);
        await using var server = new BrowserHttpFixture(request => request.Target switch
        {
            "/" => Response.Text("<audio src='/ok'></audio><audio src='/over'></audio>") with
                { Headers = "Content-Security-Policy: media-src 'self'\r\n" },
            _ => new Response("audio/wav", bytes)
        });
        using var browser = new HtmlBrowser(new() { ScriptMode = HtmlBrowserScriptMode.TrustedInProcess,
            MaximumPageResources = 1, MaximumPageResourceBytes = bytes.Length });
        await browser.NavigateAsync(server.Root);
        Host host = new();
        await browser.RunAsync(() =>
        {
            Assert.Null(browser.Page!.MediaAddress("https://example.org/blocked.wav"));
            browser.Page.AttachMediaHost(host);
            return Task.CompletedTask;
        });
        Assert.Equal(bytes, await host.Opened.Task.WaitAsync(TimeSpan.FromSeconds(5)));
        Assert.Equal([HtmlMediaCommand.Open], host.Commands);
    }

    [Fact]
    public async Task CspBlocksMediaRedirectBeforeSecondRequest()
    {
        var requests = new System.Collections.Concurrent.ConcurrentQueue<string>();
        await using var destination = new BrowserHttpFixture(request =>
        {
            requests.Enqueue(request.Target);
            return new Response("audio/wav", Convert.FromBase64String(Wav.Split(',')[1]));
        });
        var redirected = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        await using var origin = new BrowserHttpFixture(request =>
        {
            if (request.Target == "/") return Response.Text("<audio src='/redirect' autoplay></audio>") with
                { Headers = "Content-Security-Policy: media-src 'self'\r\n" };
            redirected.TrySetResult();
            return Response.Redirect(destination.Address("/remote.wav").AbsoluteUri);
        });
        using var browser = new HtmlBrowser(new() { ScriptMode = HtmlBrowserScriptMode.TrustedInProcess });
        await browser.NavigateAsync(origin.Root);
        var host = new Host();
        await browser.RunAsync(() =>
        {
            browser.Page!.AttachMediaHost(host);
            return Task.CompletedTask;
        });
        await redirected.Task.WaitAsync(TimeSpan.FromSeconds(5));
        await WaitForFailure(browser);
        Assert.Empty(host.Commands);
        Assert.Empty(requests);
    }

    [Fact]
    public async Task PublicTransportDoesNotConnectToLoopbackMediaSource()
    {
        var contacted = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        await using var server = new BrowserHttpFixture(_ =>
        {
            contacted.TrySetResult();
            return new Response("audio/wav", Convert.FromBase64String(Wav.Split(',')[1]));
        });
        using var browser = new HtmlBrowser(new() { ScriptMode = HtmlBrowserScriptMode.Disabled });
        await browser.LoadHtmlAsync($"<audio autoplay src='{server.Address("/private.wav")}'></audio>");
        var host = new Host();
        await browser.RunAsync(() =>
        {
            browser.Page!.AttachMediaHost(host);
            return Task.CompletedTask;
        });
        await WaitForFailure(browser);
        Assert.Empty(host.Commands);
        Assert.False(contacted.Task.IsCompleted);
    }

    [Fact]
    public async Task NavigationCancelsAnInFlightMediaDownload()
    {
        var requesting = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var respond = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        await using var server = new BrowserHttpFixture(async (request, token) =>
        {
            if (request.Target == "/") return Response.Text("<audio autoplay src='/pending.wav'></audio>");
            requesting.TrySetResult();
            await respond.Task.WaitAsync(token);
            return new Response("audio/wav", Convert.FromBase64String(Wav.Split(',')[1]));
        });
        using var browser = new HtmlBrowser(new() { ScriptMode = HtmlBrowserScriptMode.TrustedInProcess });
        await browser.NavigateAsync(server.Root);
        var page = browser.Page!;
        var host = new Host();
        await browser.RunAsync(() =>
        {
            page.AttachMediaHost(host);
            return Task.CompletedTask;
        });
        await requesting.Task.WaitAsync(TimeSpan.FromSeconds(5));
        await browser.LoadHtmlAsync("<p>New page</p>");
        respond.TrySetResult();
        Assert.True(page.Lifetime.IsCancellationRequested);
        Assert.Null(page.MediaHost);
        Assert.Empty(host.Commands);
    }

    private static async Task WaitForFailure(HtmlBrowser browser)
    {
        using var deadline = new CancellationTokenSource(TimeSpan.FromSeconds(5));
        while (true)
        {
            var paused = false;
            await browser.RunAsync(() =>
            {
                var page = browser.Page!;
                paused = page.MediaState(page.Document.QuerySelector("audio")!).Paused;
                return Task.CompletedTask;
            });
            if (paused) return;
            await Task.Delay(10, deadline.Token);
        }
    }
}
