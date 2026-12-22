using AwAUI;
using AwAUI.Platform;
using AwAUI.UI;
using AwAUI.WebView;
using UiButton = AwAUI.UI.Button;
using UiText = AwAUI.UI.Text;

namespace ShoneHtml.AwAUI;

public class WebViewer : HtmlViewer
{
    protected readonly WebViewController _webViewController;
    protected readonly Action<WebViewStateChangedEventArgs> _webViewStateHandler;
    protected readonly Action<WebViewInitializationFailedEventArgs> _webViewInitializationFailedHandler;
    protected readonly Action<WebNavigationStartingEventArgs> _webViewNavigationStartingHandler;
    protected readonly Action<WebNavigationCompletedEventArgs> _webViewNavigationCompletedHandler;

    protected bool _hasToolBars;
    protected Uri? _lastCommittedAddress;
    protected readonly State<string> _address;
    protected readonly State<string> _status = new("准备中");
    protected readonly State<bool> _useSystemKernel;
    protected NodeList buttons = new NodeList();

    public NodeList ToolbarChildren => buttons;

    public WebViewer(bool hasToolBars) : this(null, JsEngineEnum.Jaunt, false, hasToolBars)
    {
    }

    /// <summary>Creates the browser shell with an optional start address, script engine and kernel.</summary>
    public WebViewer(string? startUrl, JsEngineEnum engine = JsEngineEnum.Jaunt, bool systemKernel = false, bool hasToolBars = true, Site[]? sites = null)
        : base(engine, true, true)
    {
        _hasToolBars = hasToolBars;
        _address = new State<string>(startUrl ?? "https://www.cnblogs.com/");
        _useSystemKernel = new State<bool>(systemKernel);
        if (_hasToolBars) InitUiButtons(sites ?? []);

        _webViewController = new WebViewController(new WebViewCreationOptions
        {
            DetachPolicy = WebViewDetachPolicy.KeepAlive
        });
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

    protected virtual void InitUiButtons(params Site[] sites)
    {
        if (!_hasToolBars) return;
        buttons.Add(new UiButton("←") { OnClick = _ => NavigateHistory(-1) });
        buttons.Add(new UiButton("→") { OnClick = _ => NavigateHistory(1) });
        buttons.Add(new UiButton("◎") { OnClick = _ => Reload() });
        buttons.Add(new AddressBar(sites) { Address = _address, Navigate = Navigate });
        buttons.Add(new UiButton("»") { OnClick = _ => Navigate() });
    }

    protected override Node Build()
    {
        var nativeMode = _useSystemKernel.Value;
        Node content = nativeMode
            ? new WebView
            {
                Controller = _webViewController,
                OnInitializationFailed = _webViewInitializationFailedHandler,
                Style = "flex: 1; width: 100%; min-height: 0;"
            }
            : base.Build();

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
                    Children = buttons
                },
                // The HTML view owns its scroll controller. Scrolling this shell instead
                // hides the new offset from DOM geometry and IntersectionObserver.
                new Div { Style = "flex: 1; display: flex; flex-direction: column; min-height: 0; overflow: hidden;", Children = [content] },
                new Div
                {
                    Class = "shone-browser-status",
                    Style = "position: relative; display: flex; flex-direction: row; gap: 6px; min-height: 0; overflow: hidden;",
                    Children = [new UiText($" 渲染模式 {(nativeMode? "WebView" : "ShoneHtml")}; JS引擎 {_status.Value}")]
                }
            ]
        };
    }

    protected override void OnOpenWindow(HtmlWindowOpenRequest request)
    {
        if (_useSystemKernel.Peek()) return;
        if (HostWindow is null)
        {
            _address.Value = request.Address.AbsoluteUri;
            Navigate();
            return;
        }
        var child = new Window(new WindowOptions { Title = "WebViewer", Size = new Size(1200, 800) })
        {
            Content = new WebViewer(request.Address.AbsoluteUri, Browser.ScriptEngine, false, false)
        };
        child.Show();
    }

    protected void Navigate()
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
            _ = RunNavigationAsync(() => NavigateLightweightAsync(requested));
        }
    }

    protected void NavigateHistory(int delta)
    {
        if (_useSystemKernel.Peek())
        {
            if (delta < 0) _webViewController.GoBack();
            else _webViewController.GoForward();
        }
        else
        {
            _ = RunNavigationAsync(delta < 0 ? Browser.GoBackAsync : Browser.GoForwardAsync);
        }
    }

    protected void Reload()
    {
        if (_useSystemKernel.Peek()) _webViewController.Reload();
        else _ = RunNavigationAsync(Browser.RefreshAsync);
    }

    protected void SwitchWebEngine()
    {
        bool useSystemKernel = !_useSystemKernel.Peek();
        _useSystemKernel.Value = useSystemKernel;
        if (useSystemKernel)
        {
            Browser.Stop();
            DeactivateViewer();
        }
        else ActivateViewer();
        Navigate();
    }

    protected void SwitchScriptEngine(JsEngineEnum engine) =>
        _ = RunNavigationAsync(() => View.SwitchScriptEngineAsync(engine));

    protected async Task RunNavigationAsync(Func<Task> navigate)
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

    protected void OnBrowserChanged()
    {
        if (_useSystemKernel.Peek()) return;
        var hint = !Browser.IsLoading && Browser.Page?.WebGlRequested == true
            ? " · 轻量引擎不支持 WebGL，如显示异常请切换系统引擎" : "";
        _status.Value = $"{Browser.ScriptEngine}：{(Browser.Status is { Length: > 0 } status ? status : "Ready")}{hint}";
        if (!Browser.IsLoading && Browser.Address is { } address && address != _lastCommittedAddress)
        {
            _lastCommittedAddress = address;
            _address.Value = address.AbsoluteUri;
        }
    }

    protected override void OnViewerReady()
    {
        Browser.Changed += OnBrowserChanged;
        if (!_useSystemKernel.Peek()) ActivateViewer();
        Navigate();
    }

    protected override void OnUnmount()
    {
        Browser.Changed -= OnBrowserChanged;
        _webViewController.StateChanged -= _webViewStateHandler;
        _webViewController.NavigationStarting -= _webViewNavigationStartingHandler;
        _webViewController.NavigationCompleted -= _webViewNavigationCompletedHandler;
        _webViewController.Dispose();
        base.OnUnmount();
    }
}
