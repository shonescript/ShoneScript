using System.Collections.Concurrent;
using System.Diagnostics;
using System.Globalization;
using System.Text.Json;
using AngleSharp.Dom;
using AwAUI;
using AwAUI.Graphics;
using AwAUI.Headless;
using AwAUI.Imaging;
using AwAUI.Platform;
using AwAUI.Render;
using AwAUI.Text;
using AwAUI.UI;
using ShoneHtml;
using ShoneHtml.AwAUI;

namespace ShoneHtml.HtmlDiff;

internal sealed record RunOptions(
    int Width,
    int ViewportHeight,
    int SettleMs,
    int MaxSegments,
    JsEngineEnum Engine,
    string OutputDirectory,
    string Html);

internal static class LightweightRunner
{
    /// <summary>用 AwAUI 无头平台 + 软件光栅跑轻量引擎，产出与 WebView 同口径的测量结果与整页截图。</summary>
    public static Snapshot Run(RunOptions options)
    {
        var snapshot = new Snapshot { Engine = "轻量引擎(" + options.Engine + ")" };
        var errors = new List<HtmlScriptError>();
        var stopwatch = Stopwatch.StartNew();
        var context = new PumpContext();

        context.Post(_ =>
        {
            HeadlessPlatform? platform = null;
            HeadlessWindow? window = null;
            SoftwareRenderBackend? renderer = null;
            UIHost? host = null;
            HtmlBrowser? browser = null;
            try
            {
                platform = new HeadlessPlatform();
                window = (HeadlessWindow)platform.CreateWindow(new WindowOptions
                {
                    Title = "ShoneHtml HtmlDiff",
                    Size = new Size(options.Width, options.ViewportHeight)
                });
                renderer = new SoftwareRenderBackend();
                var textEngine = new DefaultTextEngine(SystemFonts.CreateCollection());
                host = new UIHost(window, renderer, textEngine, platform.Dispatcher, platform.GetService<PlatformSettings>());
                host.ClearColor = new Color(1f, 1f, 1f, 1f);

                browser = new HtmlBrowser(new HtmlBrowserOptions
                {
                    ScriptMode = HtmlBrowserScriptMode.TrustedInProcess,
                    AllowTrustedCrossOriginRequests = true,
                    GetDisplayMetrics = () => new HtmlDisplayMetrics(options.Width, options.ViewportHeight, 1),
                    ScriptOptions = new HtmlPageOptions
                    {
                        ScriptEngine = options.Engine,
                        OnScriptError = error => { lock (errors) errors.Add(error); }
                    }
                }, context);

                var view = new HtmlBrowserView(browser)
                {
                    UseLayoutSurface = true,
                    EnableSameOriginFrames = false
                };
                host.Mount(view);
                window.Show();
                platform.RunFrame();

                var loading = browser.LoadHtmlAsync(options.Html);
                var loadBudget = Stopwatch.StartNew();
                while (!loading.IsCompleted && loadBudget.Elapsed < TimeSpan.FromSeconds(30))
                {
                    context.Drain();
                    browser.Page?.PumpTasks();
                    platform.RunFrame();
                    Thread.Sleep(4);
                }
                if (!loading.IsCompleted) throw new TimeoutException("轻量引擎加载测试页超过 30s。");
                loading.GetAwaiter().GetResult();

                // 稳定期：让内联脚本、setTimeout、rAF 与布局收敛。
                var settle = Stopwatch.StartNew();
                while (settle.ElapsedMilliseconds < options.SettleMs)
                {
                    context.Drain();
                    browser.Page?.PumpTasks();
                    platform.RunFrame();
                    Thread.Sleep(16);
                }
                for (var i = 0; i < 3; i++)
                {
                    context.Drain();
                    browser.Page?.PumpTasks();
                    platform.RunFrame();
                }

                var page = browser.Page;
                snapshot.ViewportWidth = options.Width;
                snapshot.ViewportHeight = options.ViewportHeight;
                snapshot.DomNodes = page?.Document.All.Length ?? 0;
                snapshot.PageWidth = view.LayoutSurface?.LastLayout?.Width ?? 0;
                snapshot.PageHeight = view.LayoutSurface?.LastLayout?.Height ?? 0;
                snapshot.LayoutItems = view.LayoutSurface?.LastLayout?.Items.Count ?? 0;
                lock (errors)
                    snapshot.ScriptErrors = errors.Select(error =>
                        $"{error.Source}: {error.Exception.GetType().Name}: {OneLine(error.Exception.Message)}").Take(30).ToList();

                // 页面自检脚本的结果（与 WebView 完全同一份脚本）
                ReadPageReport(page, snapshot);

                // 布局几何：轻量引擎的真实盒模型来自 HtmlLayoutResult，而不是 getBoundingClientRect 回退值
                if (view.LayoutSurface?.LastLayout is { } layout && page is not null)
                    FillGeometry(layout, page, snapshot);

                // 整页分段截图并拼接
                if (window is not null && platform is not null)
                    CaptureScreenshot(platform, window, view, options, snapshot);
            }
            catch (Exception error)
            {
                snapshot.Notes.Add("轻量引擎执行失败：" + OneLine(error.Message));
            }
            finally
            {
                snapshot.ElapsedMs = stopwatch.ElapsedMilliseconds;
                try { browser?.Dispose(); } catch { }
                try { renderer?.Dispose(); } catch { }
                try { window?.Close(); } catch { }
            }
        }, null);

        context.DrainUntilIdle(TimeSpan.FromSeconds(120));
        context.Dispose();
        return snapshot;
    }

    private static void CaptureScreenshot(HeadlessPlatform platform, HeadlessWindow window, HtmlBrowserView view,
        RunOptions options, Snapshot snapshot)
    {
        var frame = window.Framebuffer;
        if (frame is null)
        {
            snapshot.Notes.Add("无头窗口没有可用帧缓冲，跳过截图。");
            return;
        }

        var pageHeight = (int)System.Math.Ceiling(System.Math.Max(snapshot.PageHeight, frame.Height));
        var segment = frame.Height;
        var segments = System.Math.Min(options.MaxSegments,
            System.Math.Max(1, (int)System.Math.Ceiling(pageHeight / (double)segment)));
        var height = System.Math.Min(segments * segment, pageHeight);

        // 无头窗口的 Framebuffer 实例会被后续帧复用，必须在捕获当场拷进目标位图
        var stitched = new Bitmap(new PixelSize(frame.Width, height));
        stitched.Clear(new Color(1f, 1f, 1f, 1f));
        var capturedCount = 0;
        for (var index = 0; index < segments; index++)
        {
            var offset = index * segment;
            view.SetScrollOffset(0, offset);
            for (var i = 0; i < 3; i++)
            {
                view.Page.PumpTasks();
                platform.RunFrame();
            }
            var captured = window.Framebuffer;
            if (captured is null) continue;
            Stitcher.CopyInto(stitched, offset, captured);
            capturedCount++;
        }
        view.SetScrollOffset(0, 0);
        for (var i = 0; i < 3; i++) platform.RunFrame();

        if (capturedCount == 0)
        {
            snapshot.Notes.Add("截图拼接失败。");
            return;
        }

        Directory.CreateDirectory(options.OutputDirectory);
        var path = Path.Combine(options.OutputDirectory, "lightweight.png");
        File.WriteAllBytes(path, PngCodec.Encode(stitched));
        snapshot.Screenshot = path;
        snapshot.Notes.Add(FormattableString.Invariant($"截图：{stitched.Width}×{stitched.Height}（{capturedCount} 段）"));
        stitched.Dispose();
    }

    /// <summary>读取页面自检脚本写入 #report 的 JSON。</summary>
    private static void ReadPageReport(HtmlPage? page, Snapshot snapshot)
    {
        if (page is null)
        {
            snapshot.PageErrors.Add("页面对象为空。");
            return;
        }

        var node = page.Document.GetElementById("report");
        var text = node?.TextContent ?? "";
        if (string.IsNullOrWhiteSpace(text))
        {
            snapshot.PageErrors.Add("未找到 #report：页面自检脚本没有执行成功。");
            return;
        }

        try
        {
            using var document = JsonDocument.Parse(text);
            var root = document.RootElement;
            if (root.TryGetProperty("errors", out var errorList))
                snapshot.PageErrors.AddRange(errorList.EnumerateArray()
                    .Select(item => "页面脚本：" + (item.GetString() ?? "")));
            if (root.TryGetProperty("userAgent", out var ua)) snapshot.UserAgent = ua.GetString();
            if (root.TryGetProperty("pageHeight", out var pageHeight) && pageHeight.TryGetDouble(out var reported) &&
                reported > snapshot.PageHeight)
                snapshot.PageHeight = reported;

            if (root.TryGetProperty("capabilities", out var capabilities))
                foreach (var property in capabilities.EnumerateObject())
                    snapshot.Capabilities[property.Name] = property.Value.ValueKind switch
                    {
                        JsonValueKind.True => "true",
                        JsonValueKind.False => "false",
                        JsonValueKind.String => property.Value.GetString() ?? "",
                        _ => property.Value.ToString()
                    };

            // 探针：样式与文本取页面脚本的实测值；几何随后由布局覆盖
            if (root.TryGetProperty("probes", out var probes))
                foreach (var item in probes.EnumerateArray())
                {
                    var row = new ProbeRow
                    {
                        Id = item.TryGetProperty("id", out var id) ? id.GetString() ?? "" : "",
                        Case = item.TryGetProperty("case", out var caseId) ? caseId.GetString() ?? "" : "",
                        Tag = item.TryGetProperty("tag", out var tag) ? tag.GetString() ?? "" : "",
                        Text = item.TryGetProperty("text", out var textValue) ? textValue.GetString() ?? "" : ""
                    };
                    if (item.TryGetProperty("rect", out var rect) && rect.ValueKind == JsonValueKind.Object)
                        row.Box = new Box
                        {
                            X = Number(rect, "x"), Y = Number(rect, "y"),
                            W = Number(rect, "w"), H = Number(rect, "h")
                        };
                    if (item.TryGetProperty("checks", out var checks))
                        foreach (var property in checks.EnumerateObject())
                            row.Checks[property.Name] = property.Value.GetString() ?? "";
                    if (item.TryGetProperty("missing", out var missing))
                        row.Missing = missing.EnumerateArray().Select(entry => entry.GetString() ?? "")
                            .Where(entry => entry.Length > 0).ToList();
                    snapshot.Probes.Add(row);
                }

            if (root.TryGetProperty("canvases", out var canvases))
                foreach (var item in canvases.EnumerateArray())
                    snapshot.Canvases.Add(new CanvasRow
                    {
                        Name = item.TryGetProperty("name", out var name) ? name.GetString() ?? "" : "",
                        W = (int)Number(item, "w"),
                        H = (int)Number(item, "h"),
                        Painted = item.TryGetProperty("painted", out var painted) && painted.ValueKind == JsonValueKind.True,
                        Lit = (int)Number(item, "lit"),
                        Sample = item.TryGetProperty("sample", out var sample) ? sample.GetString() ?? "" : "",
                        Error = item.TryGetProperty("error", out var canvasError) ? canvasError.GetString() : null
                    });

            if (root.TryGetProperty("images", out var images))
                foreach (var item in images.EnumerateArray())
                    snapshot.Images.Add(new ImageRow
                    {
                        Probe = item.TryGetProperty("probe", out var probe) ? probe.GetString() ?? "" : "",
                        NaturalWidth = Number(item, "naturalWidth"),
                        NaturalHeight = Number(item, "naturalHeight"),
                        Complete = item.TryGetProperty("complete", out var complete) && complete.ValueKind == JsonValueKind.True,
                        Width = Number(item, "width"),
                        Height = Number(item, "height"),
                        Alt = item.TryGetProperty("alt", out var alt) ? alt.GetString() ?? "" : ""
                    });

            if (root.TryGetProperty("cases", out var cases))
                foreach (var item in cases.EnumerateArray())
                {
                    var row = new CaseRow
                    {
                        Id = item.TryGetProperty("id", out var caseId) ? caseId.GetString() ?? "" : "",
                        Cat = item.TryGetProperty("cat", out var cat) ? cat.GetString() ?? "" : "",
                        Title = item.TryGetProperty("title", out var title) ? title.GetString() ?? "" : ""
                    };
                    if (item.TryGetProperty("rect", out var rect) && rect.ValueKind == JsonValueKind.Object)
                        row.Box = new Box
                        {
                            X = Number(rect, "x"), Y = Number(rect, "y"),
                            W = Number(rect, "w"), H = Number(rect, "h")
                        };
                    snapshot.Cases.Add(row);
                }
        }
        catch (Exception error)
        {
            snapshot.PageErrors.Add("解析 #report 失败：" + OneLine(error.Message));
        }
    }

    /// <summary>用 HtmlLayoutResult 的真实绘制项回填探针与用例几何（轻量引擎的权威盒模型）。</summary>
    private static void FillGeometry(ShoneHtml.Layout.HtmlLayoutResult layout, HtmlPage page, Snapshot snapshot)
    {
        var items = layout.Items;
        var probes = page.Document.QuerySelectorAll("[data-probe]").ToArray();
        var boxes = new Dictionary<IElement, Box>();
        foreach (var element in probes)
        {
            double left = double.MaxValue, top = double.MaxValue, right = double.MinValue, bottom = double.MinValue;
            foreach (var item in items)
            {
                if (item.Element is not { } owner) continue;
                if (!ReferenceEquals(owner, element) && !element.Contains(owner)) continue;
                var bounds = item.Bounds;
                if (bounds.Width <= 0 && bounds.Height <= 0) continue;
                left = System.Math.Min(left, bounds.Left);
                top = System.Math.Min(top, bounds.Top);
                right = System.Math.Max(right, bounds.Right);
                bottom = System.Math.Max(bottom, bounds.Bottom);
            }
            if (left <= right && top <= bottom && right - left >= 0 && bottom - top >= 0)
                boxes[element] = new Box { X = left, Y = top, W = right - left, H = bottom - top };
        }

        var byId = new Dictionary<string, IElement>(StringComparer.Ordinal);
        foreach (var element in probes)
            if (element.GetAttribute("data-probe") is { Length: > 0 } id)
                byId[id] = element;

        foreach (var row in snapshot.Probes)
        {
            if (!byId.TryGetValue(row.Id, out var element)) continue;
            if (boxes.TryGetValue(element, out var box))
            {
                row.Box = box;
                row.Note = null;
            }
            else
            {
                row.Box = null;
                row.Note = "无绘制项（未参与布局或完全透明）";
            }
        }

        // 用例卡片：取卡片内所有绘制项的并集
        var sections = page.Document.QuerySelectorAll("section.case").ToArray();
        foreach (var section in sections)
        {
            double left = double.MaxValue, top = double.MaxValue, right = double.MinValue, bottom = double.MinValue;
            foreach (var item in items)
            {
                if (item.Element is not { } owner) continue;
                if (!ReferenceEquals(owner, section) && !section.Contains(owner)) continue;
                var bounds = item.Bounds;
                if (bounds.Width <= 0 && bounds.Height <= 0) continue;
                left = System.Math.Min(left, bounds.Left);
                top = System.Math.Min(top, bounds.Top);
                right = System.Math.Max(right, bounds.Right);
                bottom = System.Math.Max(bottom, bounds.Bottom);
            }
            if (left > right || top > bottom) continue;
            var id = section.Id;
            if (string.IsNullOrEmpty(id)) continue;
            var row = snapshot.Cases.FirstOrDefault(entry => entry.Id == id);
            if (row is null)
            {
                row = new CaseRow
                {
                    Id = id,
                    Cat = section.GetAttribute("data-cat") ?? "",
                    Title = section.GetAttribute("data-title") ?? ""
                };
                snapshot.Cases.Add(row);
            }
            row.Box = new Box { X = left, Y = top, W = right - left, H = bottom - top };
        }
    }

    private static double Number(JsonElement element, string name) =>
        element.TryGetProperty(name, out var value) && value.ValueKind == JsonValueKind.Number &&
        value.TryGetDouble(out var number) ? number : 0;

    internal static string OneLine(string value) =>
        string.Join(' ', value.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries));
}

/// <summary>单线程同步上下文：承载 HtmlBrowser 的回调，由宿主泵循环显式驱动。</summary>
internal sealed class PumpContext : SynchronizationContext, IDisposable
{
    private readonly ConcurrentQueue<(SendOrPostCallback Callback, object? State)> _queue = new();

    public override void Post(SendOrPostCallback callback, object? state) =>
        _queue.Enqueue((callback, state));

    public void Drain()
    {
        while (_queue.TryDequeue(out var work))
        {
            var previous = Current;
            SetSynchronizationContext(this);
            try { work.Callback(work.State); }
            catch (Exception) { /* 页面回调异常不应中断测量 */ }
            finally { SetSynchronizationContext(previous); }
        }
    }

    public void DrainUntilIdle(TimeSpan timeout)
    {
        var stopwatch = Stopwatch.StartNew();
        var idleSince = stopwatch.ElapsedMilliseconds;
        while (stopwatch.Elapsed < timeout)
        {
            if (_queue.IsEmpty)
            {
                if (stopwatch.ElapsedMilliseconds - idleSince > 200) return;
                Thread.Sleep(5);
                continue;
            }
            idleSince = stopwatch.ElapsedMilliseconds;
            Drain();
        }
    }

    public void Dispose() { }
}
