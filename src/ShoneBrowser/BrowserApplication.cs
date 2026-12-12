using AwAUI;
using AwAUI.Platform;
using AwAUI.UI;

namespace ShoneBrowser;

public sealed class BrowserApplication : Application
{
    public override void OnFrameworkInitializationCompleted()
    {
        var shell = new BrowserShell();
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
