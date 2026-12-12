using AwAUI;
using AwAUI.Desktop;
using AwAUI.Platform;
using AwAUI.Themes.Fluent;
using AwAUI.UI;
using ShoneHtml;
using ShoneHtml.AwAUI;

return AwAppBuilder.Create()
    .UsePlatformDetect()
    .UseGpuRenderer()
    .UseDefaultTextEngine()
    .ConfigureHost(host => host.UseFluentTheme())
    .Run<DemoApplication>(args);

sealed class DemoApplication : Application
{
    public override void OnFrameworkInitializationCompleted()
    {
        var page = HtmlPage.Parse("""
            <!doctype html><html><head><title>ShoneHtml AwAUI Demo</title>
            <style>body { padding: 24px; font-family: sans-serif; } .card { padding: 16px; background: #eef; }</style>
            </head><body><div class='card'><h1>ShoneHtml + AwAUI</h1><button id='click'>Click</button></div></body></html>
            """);
        var content = new HtmlDocumentComponent(page);
        switch (Lifetime)
        {
            case DesktopApplicationLifetime desktop:
                desktop.MainWindow = new Window(new WindowOptions { Title = "ShoneHtml AwAUI Demo", Size = new Size(900, 600) }) { Content = content };
                break;
            case SingleViewApplicationLifetime singleView:
                singleView.MainView = content;
                break;
        }
    }
}
