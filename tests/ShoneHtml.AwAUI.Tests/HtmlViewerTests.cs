using AwAUI;
using AwAUI.Headless;
using AwAUI.Text.Testing;
using AwAUI.UI;

namespace ShoneHtml.AwAUI.Tests;

public sealed class HtmlViewerTests
{
    [Fact]
    public void ViewerHostsOnlyTheViewportAndRunsTrustedHtmlWithJaunt()
    {
        var previousDispatcher = Reactive.CurrentThreadDispatcher;
        var previousContext = SynchronizationContext.Current;
        var platform = new HeadlessPlatform();
        var pipeline = new RenderPipeline(new TestTextEngine());
        pipeline.SetViewport(new Size(480, 320), 1);
        var root = new UIRoot(platform.Dispatcher) { Pipeline = pipeline };
        var viewer = new HtmlViewer();
        try
        {
            root.Mount(viewer);
            root.RunFrame();
            Assert.Same(viewer.View.ViewportRef.Current, Assert.Single(root.RootElement.Children));
            Assert.Equal(JsEngineEnum.Jaunt, viewer.View.ScriptEngine);
            Assert.Null(viewer.Browser.Address);

            var load = viewer.Browser.LoadHtmlAsync("<script>document.title = 'ready'</script>");
            Assert.True(SpinWait.SpinUntil(() =>
            {
                platform.RunFrame();
                return load.IsCompleted;
            }, TimeSpan.FromSeconds(5)));
            Assert.True(load.IsCompletedSuccessfully, load.Exception?.ToString());
            root.RunFrame();
            Assert.Equal("ready", viewer.Page.Title);
            Assert.Same(viewer.Page, viewer.View.LayoutSurface?.Page);
            Assert.False(viewer.Browser.CanGoBack);
        }
        finally
        {
            root.Unmount();
            Reactive.CurrentThreadDispatcher = previousDispatcher;
        }
        Assert.Same(previousContext, SynchronizationContext.Current);
        Assert.True(viewer.Page.Lifetime.IsCancellationRequested);
    }
}
