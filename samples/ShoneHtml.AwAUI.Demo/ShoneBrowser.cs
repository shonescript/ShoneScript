using System;
using AwAUI;
using AwAUI.Platform;
using AwAUI.Threading;
using ShoneHtml.SiteCompare;
using AwAUI.UI;
using AwAUI.WebView;
using ShoneHtml;
using ShoneHtml.AwAUI;
using UiButton = AwAUI.UI.Button;
using UiText = AwAUI.UI.Text;

namespace ShoneBrowser;

public sealed class ShoneBrowser : Component
{
    private readonly HtmlBrowser _browser;
    private readonly HtmlBrowserView _view;
    private readonly AwAUIContext _browserContext = new();
    private readonly WebViewController _webViewController;
    private readonly Action _browserChangedHandler;
    private readonly Action<WebViewStateChangedEventArgs> _webViewStateHandler;
    private readonly Action<WebViewInitializationFailedEventArgs> _webViewInitializationFailedHandler;
    private readonly Action<WebNavigationStartingEventArgs> _webViewNavigationStartingHandler;
    private readonly Action<WebNavigationCompletedEventArgs> _webViewNavigationCompletedHandler;
    private SynchronizationContext? _previousSynchronizationContext;
    private Timer? _framePump;
    private IReducedMotionPreference? _reducedMotionPreference;
    private bool _mounted;
    private bool _lightContextInstalled;

    private Uri? _lastCommittedAddress;
    private readonly State<string> _address;
    private readonly State<string> _status = new("ShoneHtml轻量模式准备中");
    private readonly State<bool> _useSystemKernel;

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

    public ShoneBrowser() : this(null, JsEngineEnum.ClearScriptV8, false)
    {
    }

    /// <summary>Creates the browser shell with an optional start address, script engine and kernel.</summary>
    public ShoneBrowser(string? startUrl, JsEngineEnum engine, bool systemKernel)
    {
        _address = new State<string>(string.IsNullOrWhiteSpace(startUrl) ? SiteCatalog.Default.Url : startUrl);
        _useSystemKernel = new State<bool>(systemKernel);
        _browser = new HtmlBrowser(new HtmlBrowserOptions
        {
            ScriptMode = HtmlBrowserScriptMode.TrustedInProcess,
            AllowTrustedCrossOriginRequests = true,
            ScriptOptions = new HtmlPageOptions { ScriptEngine = engine },
            OpenWindow = OpenWindow,
            GetLayoutMetrics = GetViewportMetrics
        }, _browserContext);
        _view = new HtmlBrowserView(_browser)
        {
            // Keep the shared layout surface as the lightweight renderer path.
            UseLayoutSurface = true,
            EnableSameOriginFrames = true
        };

        _webViewController = new WebViewController(new WebViewCreationOptions
        {
            DetachPolicy = WebViewDetachPolicy.KeepAlive
        });
        _browserChangedHandler = OnBrowserChanged;
        _webViewStateHandler = e => _status.Value = $"系统内核：{e.CurrentState}";
        _webViewInitializationFailedHandler = e => _status.Value = $"系统内核初始化失败：{e.Message}";
        _webViewNavigationStartingHandler = e =>
        {
            _address.Value = e.Uri.AbsoluteUri;
            _status.Value = $"正在加载：{e.Uri}";
        };
        _webViewNavigationCompletedHandler = e =>
        {
            _address.Value = e.Uri.AbsoluteUri;
            _status.Value = e.IsSuccess ? $"已加载：{e.Uri}" : $"加载失败：{e.ErrorMessage}";
        };
        _webViewController.StateChanged += _webViewStateHandler;
        _webViewController.NavigationStarting += _webViewNavigationStartingHandler;
        _webViewController.NavigationCompleted += _webViewNavigationCompletedHandler;
    }

    private readonly Ref<Element> _contentHost = new();
    private HtmlLayoutMetrics GetViewportMetrics() =>
        _contentHost.Current?.GetBoundingClientRect() is { Width: > 0, Height: > 0 } bounds
            ? new(bounds.Width, bounds.Height) : default;

    public HtmlPage Page => _view.Page;
    public HtmlBrowserView View => _view;

    protected override Node Build()
    {
        var nativeMode = _useSystemKernel.Value;
        var toolbarChildren = new NodeList
        {
            new UiButton("后退") { OnClick = _ => NavigateHistory(-1) },
            new UiButton("前进") { OnClick = _ => NavigateHistory(1) },
            new UiButton("刷新") { OnClick = _ => Reload() },
            new AddressBar { Address = _address, Navigate = Navigate },
            new UiButton("前往") { OnClick = _ => Navigate() },
            new UiButton(nativeMode ? "ShoneHtml >" : "WebView >") { OnClick = _ => SwitchWebEngine() }
        };
        if (!nativeMode)
        {
            toolbarChildren.Add(new UiButton("开始页") { OnClick = _ => LoadStartHtml() });
            toolbarChildren.Add(new UiButton("文档节点") { OnClick = _ => LoadDocumentNodes() });
            toolbarChildren.Add(new UiButton("V8") { OnClick = _ => SwitchScriptEngine(JsEngineEnum.ClearScriptV8) });
            toolbarChildren.Add(new UiButton("Jaunt") { OnClick = _ => SwitchScriptEngine(JsEngineEnum.Jaunt) });
            toolbarChildren.Add(new UiButton("ShoneJs") { OnClick = _ => SwitchScriptEngine(JsEngineEnum.ShoneJs) });
        }

        Node content = nativeMode
            ? new WebView
            {
                Controller = _webViewController,
                OnInitializationFailed = _webViewInitializationFailedHandler,
                Style = "flex: 1; width: 100%; min-height: 0;"
            }
            : _view;

        return new Div
        {
            Class = "shone-browser-shell",
            Style = "width: 100%; height: 100%; display: flex; flex-direction: column; min-height: 0;",
            Children =
            [
                new Div
                {
                    Class = "shone-browser-toolbar",
                    Style = "position: relative; display: flex; align-items: center; gap: 6px; flex-wrap: wrap;",
                    Children = toolbarChildren
                },
                new Div
                {
                    Class = "shone-browser-status",
                    Children = nativeMode
                        ? [new UiText(_status.Value), new UiText("系统内核直接联网，不经过 ShoneHtml HtmlPublicNetwork transport")]
                        : [new UiText(_status.Value), new UiText("轻量模式允许跨域请求，仅打开可信网页")]
                },
                // The HTML view owns its scroll controller. Scrolling this shell instead
                // hides the new offset from DOM geometry and IntersectionObserver.
                new Div { Ref = _contentHost, Style = "flex: 1; display: flex; flex-direction: column; min-height: 0; overflow: hidden;", Children = [content] }
            ]
        };
    }

    private void OpenWindow(HtmlWindowOpenRequest request)
    {
        // Create the second host after the current DOM event has finished dispatching.
        _browserContext.Post(_ =>
        {
            if (!_mounted || _useSystemKernel.Peek()) return;
            if (HostWindow is null)
            {
                _address.Value = request.Address.AbsoluteUri;
                Navigate();
                return;
            }
            var child = new Window(new WindowOptions { Title = "ShoneBrowser", Size = new Size(1200, 800) })
            {
                Content = new ShoneBrowser(request.Address.AbsoluteUri, _browser.ScriptEngine, false)
            };
            child.Show();
        }, null);
    }

    private void Navigate()
    {
        var requested = _address.Peek().Trim();
        if (requested.Length == 0) return;

        if (_useSystemKernel.Peek())
        {
            if (!requested.Contains("://", StringComparison.Ordinal))
                requested = "https://" + requested;
            if (!Uri.TryCreate(requested, UriKind.Absolute, out var uri))
            {
                _status.Value = "网址格式无效";
                return;
            }
            _address.Value = uri.AbsoluteUri;
            _webViewController.Navigate(uri);
        }
        else
        {
            _ = RunNavigationAsync(() => requested == "about:blank" ? _browser.LoadHtmlAsync("") : _browser.NavigateAsync(requested));
        }
    }

    private void NavigateHistory(int delta)
    {
        if (_useSystemKernel.Peek())
        {
            if (delta < 0) _webViewController.GoBack();
            else _webViewController.GoForward();
        }
        else
        {
            _ = RunNavigationAsync(delta < 0 ? _browser.GoBackAsync : _browser.GoForwardAsync);
        }
    }

    private void Reload()
    {
        if (_useSystemKernel.Peek()) _webViewController.Reload();
        else _ = RunNavigationAsync(_browser.RefreshAsync);
    }

    private void SwitchWebEngine()
    {
        bool useSystemKernel = !_useSystemKernel.Peek();
        _useSystemKernel.Value = useSystemKernel;
        if (useSystemKernel)
        {
            StopFramePump();
            _browser.Stop();
            RestoreLightweightContext();
            Navigate();
        }
        else
        {
            InstallLightweightContext();
            StartFramePump();
            Navigate();
        }
    }

    private void SwitchScriptEngine(JsEngineEnum engine) =>
        _ = RunNavigationAsync(() => _view.SwitchScriptEngineAsync(engine));

    private void LoadStartHtml() =>
        _ = RunNavigationAsync(() => _browser.LoadHtmlAsync(StartHtml));

    private void LoadDocumentNodes() =>
        _ = RunNavigationAsync(() => _browser.LoadHtmlAsync(DocumentNodeSource));

    private async Task RunNavigationAsync(Func<Task> navigate)
    {
        try
        {
            await navigate();
        }
        catch (Exception error)
        {
            if (IsMounted && !_useSystemKernel.Peek()) _status.Value = error.Message;
        }
    }

    private void OnBrowserChanged()
    {
        if (_useSystemKernel.Peek()) return;
        var hint = !_browser.IsLoading && _browser.Page?.WebGlRequested == true
            ? " · 轻量引擎不支持 WebGL，如显示异常请切换系统引擎" : "";
        _status.Value = $"{_browser.ScriptEngine}：{(_browser.Status is { Length: > 0 } status ? status : "Ready")}{hint}";
        if (!_browser.IsLoading && _browser.Address is { } address && address != _lastCommittedAddress)
        {
            _lastCommittedAddress = address;
            _address.Value = address.AbsoluteUri;
        }
    }

    private void InstallLightweightContext()
    {
        if (_lightContextInstalled) return;
        _previousSynchronizationContext = SynchronizationContext.Current;
        SynchronizationContext.SetSynchronizationContext(_browserContext);
        _lightContextInstalled = true;
    }

    private void RestoreLightweightContext()
    {
        if (!_lightContextInstalled) return;
        if (ReferenceEquals(SynchronizationContext.Current, _browserContext))
            SynchronizationContext.SetSynchronizationContext(_previousSynchronizationContext);
        _lightContextInstalled = false;
    }

    private void StartFramePump()
    {
        if (!_mounted || _framePump is not null) return;
        _framePump = new Timer(_ =>
        {
            try
            {
                _browserContext.Post(_ =>
                {
                    if (_mounted && !_useSystemKernel.Peek()) _view.Page.PumpTasks();
                }, null);
            }
            catch (ObjectDisposedException) { }
        }, null, 16, 16);
    }

    private void StopFramePump()
    {
        _framePump?.Dispose();
        _framePump = null;
    }

    protected override void OnMount()
    {
        // Disposal also dispatches through the browser context, even if the native view was never switched.
        _browserContext.Attach();
        _browser.Changed += _browserChangedHandler;
        _mounted = true;
        // Publish the preference before navigation can run any inline matchMedia queries.
        _reducedMotionPreference = Root?.Host?.Window.GetFeature<IReducedMotionPreference>();
        if (_reducedMotionPreference is { } preference)
        {
            preference.PrefersReducedMotionChanged += OnReducedMotionChanged;
            _browser.PrefersReducedMotion = preference.PrefersReducedMotion;
        }
        else if (Root?.Pipeline is RenderPipeline pipeline)
            _browser.PrefersReducedMotion = pipeline.StyleEngine.Environment.Media.PrefersReducedMotion;
        if (_useSystemKernel.Peek()) Navigate();
        else
        {
            InstallLightweightContext();
            StartFramePump();
            Navigate();
        }
    }

    private void OnReducedMotionChanged(bool value) => _browserContext.Post(_ =>
    {
        if (_mounted) _browser.PrefersReducedMotion = value;
    }, null);

    protected override void OnUnmount()
    {
        _mounted = false;
        if (_reducedMotionPreference is { } preference)
            preference.PrefersReducedMotionChanged -= OnReducedMotionChanged;
        _reducedMotionPreference = null;
        StopFramePump();
        _browser.Changed -= _browserChangedHandler;
        RestoreLightweightContext();
        _webViewController.StateChanged -= _webViewStateHandler;
        _webViewController.NavigationStarting -= _webViewNavigationStartingHandler;
        _webViewController.NavigationCompleted -= _webViewNavigationCompletedHandler;
        _webViewController.Dispose();
        _browser.Dispose();
        if (ReferenceEquals(SynchronizationContext.Current, _browserContext))
            SynchronizationContext.SetSynchronizationContext(_previousSynchronizationContext);
    }

    private sealed class AwAUIContext : SynchronizationContext
    {
        private IDispatcher? _dispatcher;

        internal void Attach() => _dispatcher = Reactive.CurrentThreadDispatcher ??
            throw new InvalidOperationException("AwAUI UI dispatcher is not available.");

        public override void Post(SendOrPostCallback callback, object? state)
        {
            var dispatcher = _dispatcher ?? throw new InvalidOperationException("AwAUI UI dispatcher is not attached.");
            dispatcher.Post(() => Invoke(callback, state));
        }

        public override void Send(SendOrPostCallback callback, object? state)
        {
            var dispatcher = _dispatcher ?? throw new InvalidOperationException("AwAUI UI dispatcher is not attached.");
            if (dispatcher.CheckAccess())
            {
                Invoke(callback, state);
                return;
            }

            var completion = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            dispatcher.Post(() =>
            {
                try
                {
                    Invoke(callback, state);
                    completion.SetResult();
                }
                catch (Exception error)
                {
                    completion.SetException(error);
                }
            });
            completion.Task.GetAwaiter().GetResult();
        }

        private void Invoke(SendOrPostCallback callback, object? state)
        {
            var previous = Current;
            SetSynchronizationContext(this);
            try { callback(state); }
            finally { SetSynchronizationContext(previous); }
        }
    }
}
