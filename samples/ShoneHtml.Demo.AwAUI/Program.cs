using AwAUI;
using AwAUI.Desktop;
using AwAUI.Themes.Fluent;
using AwAUI.WebView.Desktop;
#if SHONE_WINDOWS_WEBVIEW
using AwAUI.WebView.Win32;
#endif
using ShoneBrowser;

internal static class Program
{
    [STAThread]
    private static int Main(string[] args)
    {
#if SHONE_WINDOWS_WEBVIEW
        DesktopWebView.Register("Windows", () => new Win32WebViewBackend());
#endif

        return AwAppBuilder.Create()
            .UsePlatformDetect()
            .UseWebView()
            .UseGpuRenderer(Array.IndexOf(args, "--software") < 0)
            .UseDefaultTextEngine()
            .ConfigureHost(host => host.UseFluentTheme())
            .Run<BrowserApplication>(args);
    }
}
