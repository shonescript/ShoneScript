using AwAUI;
using AwAUI.Desktop;
using AwAUI.Themes.Fluent;
using ShoneBrowser;

return AwAppBuilder.Create()
    .UsePlatformDetect()
    .UseGpuRenderer(Array.IndexOf(args, "--software") < 0)
    .UseDefaultTextEngine()
    .ConfigureHost(host => host.UseFluentTheme())
    .Run<BrowserApplication>(args);
