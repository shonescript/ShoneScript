using AwAUI;
using AwAUI.Desktop;
using AwAUI.Themes.Fluent;
using AwAUI.WebView.Desktop;
#if SHONE_WINDOWS_WEBVIEW
using AwAUI.WebView.Win32;
#endif
using ShoneBrowser;
using ShoneHtml;

internal static class Program
{
    [STAThread]
    private static int Main(string[] args)
    {
#if SHONE_WINDOWS_WEBVIEW
        DesktopWebView.Register("Windows", () => new Win32WebViewBackend());
#endif

        // Optional launch options so the same demo can be driven site-by-site from a script:
        //   --url https://www.baidu.com/  --engine v8|shone|jaunt  --system
        ShoneBrowserApp.StartupUrl = ArgumentValue(args, "--url");
        ShoneBrowserApp.StartupEngine = ArgumentValue(args, "--engine")?.ToLowerInvariant() switch
        {
            "shone" => JsEngineEnum.ShoneJs,
            "v8" or "clearscript" => JsEngineEnum.ClearScriptV8,
            _ => JsEngineEnum.Jaunt
        };
        ShoneBrowserApp.StartupSystemKernel = Array.IndexOf(args, "--system") >= 0;

        return AwAppBuilder.Create()
            .UsePlatformDetect()
            .UseWebView()
            .UseGpuRenderer(Array.IndexOf(args, "--software") < 0)
            .UseDefaultTextEngine()
            .ConfigureHost(host => host.UseFluentTheme())
            .Run<ShoneBrowserApp>(args);
    }

    private static string? ArgumentValue(string[] args, string name)
    {
        var index = Array.IndexOf(args, name);
        return index >= 0 && index + 1 < args.Length ? args[index + 1] : null;
    }
}
