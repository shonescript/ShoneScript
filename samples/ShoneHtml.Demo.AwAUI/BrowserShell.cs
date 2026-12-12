using AwAUI.Threading;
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
    private readonly AwAUIContext _browserContext = new();
    private SynchronizationContext? _previousSynchronizationContext;
    private readonly State<string> _address = new("https://ebtool.com/zh-CN/html5-test/");
    private readonly State<string> _status = new("Ready");

    public BrowserShell()
    {
        _browser = new HtmlBrowser(new HtmlBrowserOptions { ScriptMode = HtmlBrowserScriptMode.TrustedInProcess },
            _browserContext);
        _page = HtmlPage.Parse("""
    <!doctype html>
    <html lang="en">
    <head>
      <meta charset="utf-8">
      <title>ShoneHtml Demo</title>
      <style>
        body { margin: 0; padding: 28px; color: #192a3a; background: #edf4f8; }
        h1 { margin: 0 0 12px; font-size: 32px; }
        p { margin: 0 0 16px; }
        section { background: #ffffff; border: 1px solid #c5d6e2; padding: 20px; margin-bottom: 16px; }
        button { background: #165d70; color: #ffffff; border: 1px solid #165d70; padding: 8px 14px; }
        #counter { margin: 16px 0 0; font-weight: bold; }
      </style>
    </head>
    <body>
      <h1>ShoneHtml</h1>
      <section>
        <button id="increment">Increment count</button>
        <p id="counter">Count: 0</p>
      </section>
      <section>
        <p><strong>Script updates</strong></p>
        <p>Each click runs an inline JavaScript listener. It updates the count, changes the window title, and appends an entry to the list below.</p>
        <div id="log"></div>
      </section>
      <script>
        let count = 0;
        document.getElementById('increment').addEventListener('click', function () {
          count = count + 1;
          document.getElementById('counter').textContent = 'Count: ' + count;
          document.title = 'ShoneHtml Demo | Count: ' + count;
          let entry = document.createElement('p');
          entry.textContent = 'Incremented to ' + count;
          document.getElementById('log').appendChild(entry);
        });
      </script>
    </body>
    </html>
    """);
        _view = new HtmlBrowserView(_browser, _page);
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
                        OnSubmit = _ => Navigate()
                    },
                    new Button("Go") { OnClick = _ => Navigate() }
                ]
            },
            new Div { Class = "shone-browser-status", Children = [new UiText(_status.Peek())] },
            _view
        ]
    };

    private async void Navigate()
    {
        var requested = _address.Value.Trim();
        if (requested.Length == 0)
            return;

        _status.Value = "Navigate";
        try
        {
            await _browser.NavigateAsync(requested);
        }
        catch (Exception error)
        {
            _status.Value = error.Message;
        }
    }

    protected override void OnMount()
    {
        _browserContext.Attach();
        _previousSynchronizationContext = SynchronizationContext.Current;
        SynchronizationContext.SetSynchronizationContext(_browserContext);
    }

    protected override void OnUnmount()
    {
        _browser.Dispose();
        _page.Dispose();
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
