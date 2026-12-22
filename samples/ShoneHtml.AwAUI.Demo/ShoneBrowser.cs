using ShoneHtml;
using ShoneHtml.AwAUI;
using UiButton = AwAUI.UI.Button;

namespace ShoneBrowser;

public sealed class ShoneBrowser : WebViewer
{
    private const string StartHtml = """
    <!doctype html>
    <html lang="zh-CN">
    <head>
      <meta charset="utf-8">
      <title>Shone3D 浏览器渲染测试</title>
      <style>
        body { margin: 20px; font-family: 'Microsoft YaHei', sans-serif; color: CanvasText; background-color: Canvas; }
        h1 { font-size: 24px; }
        h2 { font-size: 18px; color: light-dark(#245a88, #7db7e8); }
        .panel { margin: 12px 0; padding: 12px; border: 1px solid ButtonBorder; }
        .hint { color: GrayText; font-size: 14px; }
        .sample { color: #174570; background-color: #e0efff; padding: 8px; }
        .active { color: #164528; background-color: #c8f2d4; }
        pre { background-color: light-dark(#f0f2f4, #1f2937); padding: 8px; }
        img { border: 1px solid CanvasText; }
        .logo-image { background-color: #17324d; }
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
        <img class="logo-image" width="180" height="60" alt="测试图加载失败"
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

    private const string DocumentNodeSource = """
        html {
            head {
                style.'p { color: navy; }',
                script.'document.title = "示例";',
            },
            body {
                h1.'标题',
                p.'A < B & C',
            },
        }
        """;

    public ShoneBrowser() : this(null, JsEngineEnum.Jaunt, false, SiteCatalog.AllSites)
    {
    }

    /// <summary>Creates the browser shell with an optional start address, script engine and kernel.</summary>
    public ShoneBrowser(string? startUrl, JsEngineEnum engine, bool systemKernel, Site[]? sites = null)
        : base(startUrl, engine, systemKernel, sites)
    {
    }

    protected override void InitUiButtons(params Site[] sites)
    {
        base.InitUiButtons(sites);
        var nativeMode = _useSystemKernel.Value;
        buttons.Add(new UiButton(nativeMode ? "ShoneHtml»" : "WebView»") { OnClick = _ => SwitchWebEngine() });
        if (!nativeMode)
        {
            buttons.Add(new UiButton("开始页") { OnClick = async _ => LoadStartHtml() });
            buttons.Add(new UiButton("文档节点") { OnClick = async _ => LoadDocumentNodes() });

            buttons.Add(new UiButton("V8") { OnClick = _ => SwitchScriptEngine(JsEngineEnum.ClearScriptV8) });
            buttons.Add(new UiButton("Jaunt") { OnClick = _ => SwitchScriptEngine(JsEngineEnum.Jaunt) });
            buttons.Add(new UiButton("ShoneJs") { OnClick = _ => SwitchScriptEngine(JsEngineEnum.ShoneJs) });
        }
    }

    async void LoadStartHtml() =>
        await RunNavigationAsync(() => Browser.LoadHtmlAsync(StartHtml));

    async void LoadDocumentNodes() =>
        await RunNavigationAsync(() => Browser.LoadHtmlAsync(DocumentNodeSource));
}
