using AngleSharp.Html.Dom;
using AwAUI;
using AwAUI.Platform;
using AwAUI.Text.Testing;
using AwAUI.UI;

namespace ShoneHtml.AwAUI.Tests;

public sealed class NativeControlInteractionTests
{
    [Fact]
    public void NativeInputRoundTripsThroughFocusSelectionAndBlur()
    {
        using var page = HtmlPage.Parse("""
            <form><input type=search id=q><textarea id=notes></textarea></form>
            <script type=text/rms>
            var q=document.getElementById('q');
            q.addEventListener('input',function(){document.title+='i'});
            q.addEventListener('change',function(){document.title+='c'});
            document.querySelector('form').addEventListener('submit',function(e){e.preventDefault(); document.title+='s'});
            </script>
            """, new() { ScriptEngine = JsEngineEnum.ClearScriptV8 });
        var view = new HtmlBrowserView(page) { UseLayoutSurface = true };
        var root = Mount(view);
        try
        {
            var surface = view.LayoutSurface!;
            Click(root, surface, "q");
            var editor = Assert.IsType<InputElement>(root.Input.TextInputTarget);
            root.Input.DispatchTextInput("中文");
            root.RunFrame();
            Assert.Same(editor, root.Input.TextInputTarget);
            editor.SelectAll();
            root.Input.DispatchTextInput("bing");
            root.RunFrame();
            Assert.Equal("bing", ((IHtmlInputElement)page.Document.GetElementById("q")!).Value);
            Assert.Equal("ii", page.Title);
            root.Input.DispatchKey(new RawKeyEvent(RawKeyEventType.Down, PhysicalKey.Enter, default, false, 0, default), "Enter");
            root.RunFrame();
            Assert.Equal("iics", page.Title);
            Click(root, surface, "notes");
            Assert.True(root.Input.TextInputTarget?.IsMultiline);
            root.Input.DispatchTextInput("line");
            root.RunFrame();
            Assert.Equal("line", ((IHtmlTextAreaElement)page.Document.GetElementById("notes")!).Value);
            Assert.Equal("iics", page.Title);
        }
        finally { root.Unmount(); }
    }

    [Fact]
    public Task NestedScrollMovesObservedBoxAndExitsOnViewportScroll() => Task.Run(() =>
    {
        using var page = HtmlPage.Parse("""
            <style>body{margin:0}#port{width:100px;height:60px;overflow:auto}#target{width:20px;height:20px}</style>
            <div id=port><div style='height:100px'></div><div id=target></div></div><button id=scroll>scroll</button>
            <script>
            var port=document.getElementById('port'), t=document.getElementById('target');
            new IntersectionObserver(function(records){document.title+=records[0].isIntersecting?'1':'0'}).observe(t);
            document.getElementById('scroll').addEventListener('click',function(){port.scrollTop=60});
            </script>
            """, new() { ScriptEngine = JsEngineEnum.ClearScriptV8, GetLayoutMetrics = () => new(480,240) });
        var surface = new HtmlAwAUILayoutSurface(page);
        var root = Mount(surface);
        try
        {
            page.PumpFrame();
            Assert.Equal("0", page.Title);
            root.RunFrame();
            page.ClickElement(page.Document.GetElementById("scroll")!);
            root.RunFrame();
            page.PumpFrame();
            Assert.Equal("01", page.Title);
            root.RunFrame();
            surface.SetScrollOffset(0, 100);
            root.RunFrame();
            page.PumpFrame();
            Assert.Equal("010", page.Title);
        }
        finally { root.Unmount(); }
    });

    [Fact]
    public void SurfaceUpdatesCheckboxRadioAndSelect()
    {
        using var page = HtmlPage.Parse("<input id=check type=checkbox><input id=one name=r type=radio><input id=two name=r type=radio><select id=choice><option selected>A</option><option>B</option></select>");
        var surface = new HtmlAwAUILayoutSurface(page);
        var root = Mount(surface);
        try
        {
            foreach (var id in new[] { "check", "one", "two", "choice" }) Click(root, surface, id);
            Assert.True(((IHtmlInputElement)page.Document.GetElementById("check")!).IsChecked);
            Assert.False(((IHtmlInputElement)page.Document.GetElementById("one")!).IsChecked);
            Assert.True(((IHtmlInputElement)page.Document.GetElementById("two")!).IsChecked);
            Assert.True(((IHtmlSelectElement)page.Document.GetElementById("choice")!).Options[1].IsSelected);
        }
        finally { root.Unmount(); }
    }

    private static UIRoot Mount(Component component)
    {
        var pipeline = new RenderPipeline(new TestTextEngine());
        pipeline.SetViewport(new Size(480, 240), 1);
        var root = new UIRoot { Pipeline = pipeline };
        root.Mount(component);
        root.RunFrame();
        return root;
    }

    private static void Click(UIRoot root, HtmlAwAUILayoutSurface surface, string id)
    {
        var target = surface.Page.Document.GetElementById(id)!;
        var rect = Assert.IsType<Rect>(surface.GetElementRect(target));
        var drawing = Assert.IsType<DrawingSurfaceElement>(surface.SurfaceRef.Current);
        var origin = drawing.GetBoundingClientRect();
        root.Input.Click(drawing, new Point(origin.X + rect.X + 3, origin.Y + rect.Y + 3));
        root.RunFrame();
    }
}
