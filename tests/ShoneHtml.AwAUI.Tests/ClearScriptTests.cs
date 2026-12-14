using AwAUI;
using AwAUI.UI;
using AwAUI.Text.Testing;

namespace ShoneHtml.AwAUI.Tests;

public sealed class ClearScriptTests
{
    [Fact]
    public void InlineViewReplaysHtmlAndReplacesSurface()
    {
        const string html = """
            <div id="item">initial</div>
            <script>const item = document.getElementById('item');</script>
            <script>
                item.textContent = 'ready';
                item.addEventListener('click', () => item.textContent = 'clicked');
            </script>
            """;
        var errors = new List<HtmlScriptError>();
        var view = new HtmlBrowserView(html, HtmlScriptEngine.ShoneJs, errors.Add);
        var pipeline = new RenderPipeline(new TestTextEngine());
        pipeline.SetViewport(new Size(240, 120), 1);
        var root = new UIRoot { Pipeline = pipeline };
        root.Mount(view);
        try
        {
            root.RunFrame();
            var first = view.Page;
            view.SwitchScriptEngine(HtmlScriptEngine.ClearScriptV8);
            root.RunFrame();
            Assert.Empty(errors);
            Assert.NotSame(first, view.Page);
            Assert.Same(view.Page, view.LayoutSurface!.Page);
            Assert.Contains(view.LayoutSurface.LastLayout!.Items, i => i.Text == "ready");
            view.Page.Click(view.Page.Document.GetElementById("item")!);
            root.RunFrame();
            Assert.Contains(view.LayoutSurface.LastLayout!.Items, i => i.Text == "clicked");
            view.SwitchScriptEngine(HtmlScriptEngine.ShoneJs);
            root.RunFrame();
            Assert.Contains(view.LayoutSurface!.LastLayout!.Items, i => i.Text == "ready");
            Assert.Empty(errors);
        }
        finally { root.Unmount(); }
    }

    [Fact]
    public void V8ReportsErrorsAndContinuesWithDomEvents()
    {
        var errors = new List<HtmlScriptError>();
        using var page = HtmlPage.Parse("""
            <script>throw new Error('expected')</script>
            <script>
                document.addEventListener('DOMContentLoaded', () => {
                    const child = document.createElement('div');
                    child.id = 'child';
                    document.body.appendChild(child);
                    document.body.onclick = e => { e.target.textContent = document.readyState; e.preventDefault(); };
                });
            </script>
            """, new() { ScriptEngine = HtmlScriptEngine.ClearScriptV8, OnScriptError = errors.Add });
        Assert.Equal("script[1]", Assert.Single(errors).Source);
        var child = page.Document.GetElementById("child")!;
        Assert.False(page.DispatchEvent(child, "click", cancelable: true));
        Assert.Equal("complete", child.TextContent);
    }
}
