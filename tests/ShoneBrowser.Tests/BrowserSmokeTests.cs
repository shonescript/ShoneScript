using AwAUI.Headless;
using ShoneBrowser;

namespace ShoneBrowser.Tests;

public sealed class BrowserSmokeTests
{
    [Fact]
    public void CompositionRootUsesAwAUIAndShoneHtml()
    {
        var shell = new BrowserShell();
        Assert.NotNull(shell.Page);
        Assert.NotNull(shell.View);
        var platform = new HeadlessPlatform();
        Assert.Equal("Headless", platform.Name);
    }
}
