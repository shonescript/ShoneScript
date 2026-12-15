using System.Runtime.CompilerServices;
using Aprillz.MewUI;
using ShoneHtml;

if (args is ["--verify-browser-worker"])
    return BrowserWorker.Verify();

const string html = """
    <!doctype html>
    <html lang="zh-CN">
    <head>
      <meta charset="utf-8">
      <title>Shone3D 浏览器渲染测试</title>
      <style>
        body { margin: 20px; font-family: 'Microsoft YaHei', sans-serif; color: #202830; }
        h1 { font-size: 24px; }
        h2 { font-size: 18px; color: #245a88; }
        .panel { margin: 12px 0; padding: 12px; border: 1px solid #8899aa; }
        .hint { color: #526170; font-size: 14px; }
        .sample { color: #174570; background-color: #e0efff; padding: 8px; }
        .active { color: #164528; background-color: #c8f2d4; }
        pre { background-color: #f0f2f4; padding: 8px; }
        img { border: 1px solid black; }
      </style>
    </head>
    <body>
      <h1>Shone3D 渲染检查页</h1>
    
      <div class="panel">
        <h2>1. 文本与排版</h2>
        <p>中文 / English / 0123456789：<strong>粗体</strong>、<em>Italic</em>、<u>下划线</u>。</p>
        <p>实体：A &amp; B，2 &lt; 3。<br>这句话应该另起一行。</p>
        <pre>A   B
      C</pre>
        <ol><li>第一项</li><li>第二项</li></ol>
        <p class="hint">预期：实体显示为符号；预格式文本保留空格和换行；列表编号为 1、2。缩窄窗口时，普通段落应自动折行。</p>
      </div>
    
      <div class="panel">
        <h2>2. Png图像</h2>
        <img width="180" height="60" alt="测试图加载失败"
          src="https://xqimg.imedao.com/18cafd6fcd467fa93fe1bf7e.png">
        <p class="hint">预期：雪球LOG。</p>
      </div>
    
      <div class="panel">
        <h2>3. Svg图像</h2>
        <img width="120" height="60" alt="测试图加载失败"
          src="data:image/svg+xml,%3Csvg%20xmlns='http://www.w3.org/2000/svg'%20viewBox='0%200%20120%2060'%3E%3Crect%20width='120'%20height='60'%20fill='%23245a88'/%3E%3Ccircle%20cx='60'%20cy='30'%20r='20'%20fill='%23ffcc44'/%3E%3C/svg%3E">
        <p class="hint">预期：120 × 60 的蓝色矩形，中央有一个黄色圆，图像外有 1 像素黑框。</p>
      </div>
    
      <div class="panel">
        <h2>4. 脚本、点击与样式刷新</h2>
        <p id="status">脚本尚未执行</p>
        <button id="step" type="button">点击测试</button>
        <p id="sample" class="sample">点击次数：0</p>
        <p class="hint">预期：打开时显示“脚本已执行”。第一次点击后次数为 1、底色变绿；第二次为 2、恢复浅蓝。刷新页面后回到 0。</p>
      </div>
    
      <script>
        var count = 0;
        var sample = document.getElementById('sample');
        document.getElementById('step').onclick = function () {
          count = count + 1;
          sample.textContent = '点击次数：' + count;
          sample.className = count % 2 === 1 ? 'sample active' : 'sample';
        };
        document.getElementById('status').textContent = '脚本已执行';
      </script>
    </body>
    </html>
    """;

var application = Application.Create();
if (OperatingSystem.IsWindows())
    ConfigureWindows();
else if (OperatingSystem.IsLinux())
    ConfigureLinux();
else if (OperatingSystem.IsMacOS())
    ConfigureMacOS();
else
    throw new PlatformNotSupportedException("The ShoneHtml demo supports Windows, Linux X11, and macOS.");

var scriptMode = HtmlBrowserScriptMode.TrustedInProcess;
//var scriptMode = args.Contains("--no-scripts", StringComparer.Ordinal) ? HtmlBrowserScriptMode.Disabled :
//    args.Contains("--trusted-scripts", StringComparer.Ordinal) ? HtmlBrowserScriptMode.TrustedInProcess :
//    HtmlBrowserScriptMode.Auto;
var address = args.FirstOrDefault(arg => !arg.StartsWith("--", StringComparison.Ordinal));
application.BuildMainWindow(() => BrowserWindow.Create(address, html, scriptMode)).Run();
return 0;

// RID-specific publishes omit the backend assemblies for other operating systems.
[MethodImpl(MethodImplOptions.NoInlining)]
void ConfigureWindows() => application.UseWin32().UseDirect2D();

[MethodImpl(MethodImplOptions.NoInlining)]
void ConfigureLinux() => application.UseX11().UseMewVGX11();

[MethodImpl(MethodImplOptions.NoInlining)]
void ConfigureMacOS() => application.UseMacOS().UseMewVGMetal();
