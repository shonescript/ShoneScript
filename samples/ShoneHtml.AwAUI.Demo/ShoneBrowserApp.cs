using AwAUI;
using AwAUI.Platform;
using AwAUI.UI;
using ShoneHtml;

namespace ShoneBrowser;

public sealed class ShoneBrowserApp : Application
{
    /// <summary>Optional start address supplied by <c>--url</c>.</summary>
    public static string? StartupUrl { get; set; }
    /// <summary>Script engine used by the lightweight renderer.</summary>
    public static JsEngineEnum StartupEngine { get; set; } = JsEngineEnum.Jaunt;
    /// <summary>Starts in the native WebView system kernel instead of the lightweight renderer.</summary>
    public static bool StartupSystemKernel { get; set; }

    public override void OnFrameworkInitializationCompleted()
    {
        var shell = new ShoneBrowser(StartupUrl, StartupEngine, StartupSystemKernel, SiteCatalog.AllSites);
        switch (Lifetime)
        {
            case DesktopApplicationLifetime desktop:
                desktop.MainWindow = new Window(new WindowOptions
                {
                    Title = "ShoneBrowser",
                    Size = new Size(1200, 800)
                }) { Content = shell };
                break;
            case SingleViewApplicationLifetime singleView:
                singleView.MainView = shell;
                break;
        }
    }
}
