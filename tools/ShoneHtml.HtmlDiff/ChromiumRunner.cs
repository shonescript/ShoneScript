using System.Diagnostics;
using System.Net;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace ShoneHtml.HtmlDiff;

/// <summary>
/// 用本机 Chromium 内核浏览器（WebView2 同内核：Edge，退回 Chrome）的无头模式产出基准：
///  1) <c>--dump-dom</c> 取回页面自检脚本写出的 JSON（与轻量引擎读的是同一份脚本结果）；
///  2) <c>--screenshot</c> 用「整页高度」的视口一次成图，得到与 CSS 像素 1:1 的整页基准图。
/// 走无头模式是为了绕开 0.2.4 WebView2 后端「一次导航只允许一次脚本调用、二次导航静默丢弃」的限制。
/// </summary>
internal static class ChromiumRunner
{
    private static readonly string[] Candidates =
    [
        @"C:\Program Files (x86)\Microsoft\Edge\Application\msedge.exe",
        @"C:\Program Files\Microsoft\Edge\Application\msedge.exe",
        @"C:\Program Files\Google\Chrome\Application\chrome.exe",
        @"C:\Program Files (x86)\Google\Chrome\Application\chrome.exe"
    ];

    public static Snapshot Run(RunOptions options)
    {
        var snapshot = new Snapshot { Engine = "WebView 内核(Chromium 无头)" };
        var stopwatch = Stopwatch.StartNew();
        var browser = FindBrowser(out var browserName);
        if (browser is null)
        {
            snapshot.PageErrors.Add("未找到 Edge / Chrome，无法生成 WebView 基准（可用环境变量 SHONE_DIFF_BROWSER 指定）。");
            return snapshot;
        }
        snapshot.Engine = "WebView 内核(Chromium 无头 · " + browserName + ")";

        Directory.CreateDirectory(options.OutputDirectory);
        var profile = Path.Combine(options.OutputDirectory, "chromium-profile");
        TryDelete(profile);
        Directory.CreateDirectory(profile);
        // 页面副本放在临时 profile 里，跑完随 profile 一起删掉，输出目录只留报告产物。
        var page = Path.Combine(profile, "conformance.html");
        File.WriteAllText(page, options.Html, new UTF8Encoding(false));
        var uri = new Uri(page).AbsoluteUri;

        var budget = System.Math.Max(options.SettleMs, 800) + 3000;

        // 无头窗口的 --window-size 含浏览器自身边距，先测出差值再补偿，保证页面视口就是请求的 CSS 尺寸。
        var windowWidth = options.Width;
        var windowHeight = options.ViewportHeight;
        var dom = "";
        string? json = null;
        for (var attempt = 0; attempt < 3; attempt++)
        {
            dom = RunBrowser(browser, profile, windowWidth, windowHeight,
                "--dump-dom", uri, budget, out var dumpError);
            json = ExtractReport(dom);
            if (json is null)
            {
                snapshot.PageErrors.Add("未从 --dump-dom 提取到页面自检 JSON。" + dumpError);
                snapshot.ElapsedMs = stopwatch.ElapsedMilliseconds;
                return snapshot;
            }
            MeasureViewport(json, out var cssWidth, out var cssHeight);
            if (cssWidth <= 0 || cssHeight <= 0) break;
            var deltaWidth = options.Width - cssWidth;
            var deltaHeight = options.ViewportHeight - cssHeight;
            if (deltaWidth == 0 && deltaHeight == 0) break;
            snapshot.Notes.Add(FormattableString.Invariant(
                $"窗口补偿：请求 {windowWidth}×{windowHeight} 得到视口 {cssWidth}×{cssHeight}，改按 {windowWidth + deltaWidth}×{windowHeight + deltaHeight} 重试。"));
            windowWidth += deltaWidth;
            windowHeight += deltaHeight;
        }
        WriteReport(json!, snapshot);
        // 页面实际视口仍可能与请求值有 1px 级差异，以页面自报值为准。
        snapshot.ViewportWidth = snapshot.ViewportWidth > 0 ? snapshot.ViewportWidth : options.Width;
        snapshot.ViewportHeight = snapshot.ViewportHeight > 0 ? snapshot.ViewportHeight : options.ViewportHeight;

        // 整页截图：把窗口开到整页高度（无头模式不受屏幕尺寸限制），再把多出的窗口边距裁掉。
        var pageHeight = (int)System.Math.Ceiling(System.Math.Max(snapshot.PageHeight, snapshot.ViewportHeight));
        var marginWidth = windowWidth - snapshot.ViewportWidth;
        var marginHeight = windowHeight - snapshot.ViewportHeight;
        var shot = Path.Combine(options.OutputDirectory, "webview.png");
        TryDeleteFile(shot);
        RunBrowser(browser, profile, snapshot.ViewportWidth + marginWidth, pageHeight + marginHeight,
            "--screenshot=" + shot, uri, budget, out var shotError);
        if (File.Exists(shot))
        {
            Stitcher.CropFile(shot, snapshot.ViewportWidth, pageHeight);
            snapshot.Screenshot = shot;
            snapshot.Notes.Add(FormattableString.Invariant(
                $"截图：{snapshot.ViewportWidth}×{pageHeight}（整页单次成图，CSS 视口 {snapshot.ViewportWidth}×{snapshot.ViewportHeight}）"));
        }
        else
        {
            snapshot.Notes.Add("整页截图失败，JSON 比对仍然有效。" + shotError);
        }

        TryDelete(profile);
        snapshot.ElapsedMs = stopwatch.ElapsedMilliseconds;
        return snapshot;
    }

    private static string? FindBrowser(out string name)
    {
        var configured = Environment.GetEnvironmentVariable("SHONE_DIFF_BROWSER");
        if (!string.IsNullOrWhiteSpace(configured) && File.Exists(configured))
        {
            name = Path.GetFileNameWithoutExtension(configured) + "（SHONE_DIFF_BROWSER）";
            return configured;
        }
        foreach (var candidate in Candidates)
        {
            if (!File.Exists(candidate)) continue;
            name = Path.GetFileNameWithoutExtension(candidate) + " " + FileVersion(candidate);
            return candidate;
        }
        name = "";
        return null;
    }

    private static string FileVersion(string path)
    {
        try { return FileVersionInfo.GetVersionInfo(path).ProductVersion ?? ""; }
        catch { return ""; }
    }

    private static string RunBrowser(string exe, string profile, int width, int height, string mode,
        string uri, int budgetMs, out string error)
    {
        var info = new ProcessStartInfo(exe)
        {
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            UseShellExecute = false,
            CreateNoWindow = true,
            StandardOutputEncoding = Encoding.UTF8
        };
        foreach (var argument in new[]
                 {
                     "--headless=new",
                     "--disable-gpu",
                     "--no-first-run",
                     "--no-default-browser-check",
                     "--force-device-scale-factor=1",
                     "--user-data-dir=" + profile,
                     FormattableString.Invariant($"--window-size={width},{height}"),
                     FormattableString.Invariant($"--virtual-time-budget={budgetMs}"),
                     mode,
                     uri
                 })
            info.ArgumentList.Add(argument);

        try
        {
            using var process = Process.Start(info);
            if (process is null)
            {
                error = "浏览器进程启动失败。";
                return "";
            }
            var output = process.StandardOutput.ReadToEnd();
            var stderr = process.StandardError.ReadToEnd();
            if (!process.WaitForExit(180000))
            {
                try { process.Kill(true); } catch { }
                error = "浏览器进程超时。";
                return output;
            }
            error = process.ExitCode == 0 ? "" : $"浏览器退出码 {process.ExitCode}：{LightweightRunner.OneLine(stderr)}";
            return output;
        }
        catch (Exception exception)
        {
            error = "浏览器调用异常：" + LightweightRunner.OneLine(exception.Message);
            return "";
        }
    }

    /// <summary>从 --dump-dom 的 HTML 里抠出 #report-escaped（纯 ASCII）或 #report 的文本。</summary>
    private static string? ExtractReport(string dom)
    {
        var escaped = Regex.Match(dom, "<div id=\"report-escaped\"[^>]*>(.*?)</div>", RegexOptions.Singleline);
        if (escaped.Success && escaped.Groups[1].Value.Length > 0)
        {
            try { return Uri.UnescapeDataString(escaped.Groups[1].Value); }
            catch { }
        }
        var plain = Regex.Match(dom, "<div id=\"report\"[^>]*>(.*?)</div>", RegexOptions.Singleline);
        if (!plain.Success || plain.Groups[1].Value.Length == 0) return null;
        return WebUtility.HtmlDecode(plain.Groups[1].Value);
    }

    /// <summary>把页面自检 JSON 映射到 Snapshot（与轻量引擎同构）。</summary>
    private static void WriteReport(string json, Snapshot snapshot)
    {
        using var document = JsonDocument.Parse(json);
        var root = document.RootElement;

        if (root.TryGetProperty("errors", out var errors))
            snapshot.PageErrors.AddRange(errors.EnumerateArray().Select(item => "页面脚本：" + (item.GetString() ?? "")));
        if (root.TryGetProperty("userAgent", out var ua)) snapshot.UserAgent = ua.GetString();
        if (root.TryGetProperty("pageHeight", out var pageHeight) && pageHeight.TryGetDouble(out var reported))
            snapshot.PageHeight = reported;
        if (root.TryGetProperty("viewportWidth", out var viewportWidth) && viewportWidth.TryGetDouble(out var cssWidth) && cssWidth > 0)
            snapshot.ViewportWidth = (int)System.Math.Round(cssWidth);
        if (root.TryGetProperty("viewportHeight", out var viewportHeight) && viewportHeight.TryGetDouble(out var cssHeight) && cssHeight > 0)
            snapshot.ViewportHeight = (int)System.Math.Round(cssHeight);

        if (root.TryGetProperty("capabilities", out var capabilities))
            foreach (var property in capabilities.EnumerateObject())
                snapshot.Capabilities[property.Name] = property.Value.ValueKind switch
                {
                    JsonValueKind.True => "true",
                    JsonValueKind.False => "false",
                    JsonValueKind.String => property.Value.GetString() ?? "",
                    _ => property.Value.ToString()
                };

        if (root.TryGetProperty("probes", out var probes))
            foreach (var item in probes.EnumerateArray())
            {
                var row = new ProbeRow
                {
                    Id = item.TryGetProperty("id", out var id) ? id.GetString() ?? "" : "",
                    Case = item.TryGetProperty("case", out var caseId) ? caseId.GetString() ?? "" : "",
                    Tag = item.TryGetProperty("tag", out var tag) ? tag.GetString() ?? "" : "",
                    Text = item.TryGetProperty("text", out var text) ? text.GetString() ?? "" : ""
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

    /// <summary>读取页面自报的 CSS 视口尺寸（用于补偿无头窗口的边距）。</summary>
    private static void MeasureViewport(string json, out int width, out int height)
    {
        width = 0;
        height = 0;
        try
        {
            using var document = JsonDocument.Parse(json);
            var root = document.RootElement;
            width = (int)System.Math.Round(Number(root, "viewportWidth"));
            height = (int)System.Math.Round(Number(root, "viewportHeight"));
        }
        catch
        {
            // 解析失败时保持 0，调用方会跳过补偿
        }
    }

    private static double Number(JsonElement element, string name) =>
        element.TryGetProperty(name, out var value) && value.ValueKind == JsonValueKind.Number &&
        value.TryGetDouble(out var number) ? number : 0;

    private static void TryDelete(string directory)
    {
        try { if (Directory.Exists(directory)) Directory.Delete(directory, true); } catch { }
    }

    private static void TryDeleteFile(string path)
    {
        try { if (File.Exists(path)) File.Delete(path); } catch { }
    }
}
