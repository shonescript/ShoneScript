using AwAUI.UI;
using ShoneHtml;
using ShoneHtml.AwAUI;
using UiInput = AwAUI.UI.Input;
using UiText = AwAUI.UI.Text;

namespace ShoneBrowser;

public sealed class BrowserShell : Component
{
    private readonly HtmlPage _page;
    private readonly HtmlBrowser _browser;
    private readonly HtmlBrowserView _view;
    private readonly State<string> _address = new("about:blank");
    private readonly State<string> _status = new("Ready");

    public BrowserShell()
    {
        _browser = new HtmlBrowser(new HtmlBrowserOptions { ScriptMode = HtmlBrowserScriptMode.Disabled });
        _page = HtmlPage.Parse("""
            <!doctype html><html><head><title>ShoneBrowser</title><style>
            body { font-family: sans-serif; padding: 24px; } button { padding: 6px 12px; }
            </style></head><body><h1>ShoneBrowser</h1><p>AwAUI + ShoneHtml</p>
            <button id="hello">Click me</button></body></html>
            """);
        _view = new HtmlBrowserView(_page);
    }

    public HtmlPage Page => _page;
    public HtmlBrowserView View => _view;

    protected override Node Build() => new Div
    {
        Class = "shone-browser-shell",
        Children =
        [
            new Div
            {
                Class = "shone-browser-toolbar",
                Children =
                [
                    new Button("Back") { OnClick = eventArgs => { _status.Value = "Back"; _browser.GoBackAsync(); } },
                    new Button("Forward") { OnClick = eventArgs => { _status.Value = "Forward"; _browser.GoForwardAsync(); } },
                    new UiInput
                    {
                        Value = _address.Peek(),
                        Placeholder = "Address",
                        OnInput = input => _address.Value = input.Value ?? "",
                        OnSubmit = _ => _status.Value = "Navigate"
                    },
                    new Button("Go") { OnClick = _ => _status.Value = "Navigate" }
                ]
            },
            new Div { Class = "shone-browser-status", Children = [new UiText(_status.Peek())] },
            _view
        ]
    };

    protected override void OnUnmount()
    {
        _browser.Dispose();
        _page.Dispose();
    }
}
