using AwAUI;
using AwAUI.Platform;
using AwAUI.Text.Testing;
using AwAUI.UI;
using ShoneHtml.SiteCompare;

namespace ShoneBrowser.Tests;

public sealed class BrowserAddressBarTests
{
    [Fact]
    public void CommonSitesAndManualAddressesUseTheSameNavigationCallback()
    {
        var address = new State<string>(SiteCatalog.Fishbowl.Url);
        var visited = new List<string>();
        var pipeline = new RenderPipeline(new TestTextEngine());
        pipeline.SetViewport(new Size(900, 600), 1);
        var root = new UIRoot { Pipeline = pipeline };
        root.Mount(new BrowserAddressBar { Address = address, Navigate = () => visited.Add(address.Peek()) });
        try
        {
            root.RunFrame();
            var trigger = Elements(root.RootElement).Single(e => e.Id == "common-sites");
            var editor = Assert.IsType<InputElement>(Elements(root.RootElement).Single(e => e.Id == "address-bar"));
            var bounds = trigger.GetBoundingClientRect();
            root.Input.Click(trigger, new Point(bounds.X + 3, bounds.Y + 3));
            root.RunFrame();
            var options = Elements(root.RootElement).Where(e => e.HasClass("aw-combobox-item")).ToArray();
            Assert.Equal(32, options.Length);
            Assert.Equal(32, SiteCatalog.Sites.Select(site => site.Url).Distinct().Count());
            var bing = options[2];
            bounds = bing.GetBoundingClientRect();
            root.Input.Click(bing, new Point(bounds.X + 3, bounds.Y + 3));
            root.RunFrame();
            Assert.Equal("https://cn.bing.com/", Assert.Single(visited));
            Assert.Equal(visited[0], editor.Value);
            editor.Focus();
            editor.SelectAll();
            root.Input.DispatchTextInput("example.test");
            root.RunFrame();
            root.Input.DispatchKey(new RawKeyEvent(RawKeyEventType.Down, PhysicalKey.Enter, default, false, 0, default), "Enter");
            Assert.Equal(new[] { "https://cn.bing.com/", "example.test" }, visited);
        }
        finally { root.Unmount(); }
    }

    private static IEnumerable<Element> Elements(Element root)
    {
        yield return root;
        foreach (var child in root.Children)
            foreach (var element in Elements(child)) yield return element;
    }
}
