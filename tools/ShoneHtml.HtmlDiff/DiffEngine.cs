using System.Globalization;
using System.Text;
using System.Text.RegularExpressions;
using PngCodec = AwAUI.Imaging.PngCodec;
using ImagingBitmap = AwAUI.Graphics.Bitmap;
using PixelSize = AwAUI.PixelSize;

namespace ShoneHtml.HtmlDiff;

internal sealed class DiffRow
{
    public string Case { get; init; } = "";
    public string Probe { get; init; } = "";
    public string Status { get; init; } = "";
    public string Detail { get; init; } = "";
}

internal sealed class CaseSummary
{
    public string Id { get; init; } = "";
    public string Cat { get; init; } = "";
    public string Title { get; init; } = "";
    public int Probes { get; set; }
    public int Ok { get; set; }
    public int Diff { get; set; }
    public int Unsupported { get; set; }
    public int Missing { get; set; }

    public string Verdict => Missing > 0
        ? "缺失 " + Missing
        : Diff > 0
            ? "差异 " + Diff
            : Unsupported > 0 ? "样式未实现 " + Unsupported : "一致";
}

internal static class DiffEngine
{
    private const double BoxTolerance = 2.0;

    public static (List<CaseSummary> Cases, List<DiffRow> Rows) Compare(Snapshot lightweight, Snapshot webview)
    {
        var rows = new List<DiffRow>();
        var summaries = new Dictionary<string, CaseSummary>(StringComparer.Ordinal);

        CaseSummary Summary(string id, string cat, string title)
        {
            if (!summaries.TryGetValue(id, out var summary))
                summaries[id] = summary = new CaseSummary { Id = id, Cat = cat, Title = title };
            return summary;
        }

        var caseMeta = new Dictionary<string, (string Cat, string Title)>(StringComparer.Ordinal);
        foreach (var entry in webview.Cases.Concat(lightweight.Cases))
            if (entry.Id.Length > 0)
                caseMeta[entry.Id] = (entry.Cat, entry.Title);

        (double X, double Y) Origin(IEnumerable<CaseRow> cases, string id)
        {
            foreach (var entry in cases)
                if (entry.Id == id && entry.Box is { } box) return (box.X, box.Y);
            return (0, 0);
        }

        var lightCaseOrigins = caseMeta.Keys.ToDictionary(id => id, id => Origin(lightweight.Cases, id), StringComparer.Ordinal);
        var webCaseOrigins = caseMeta.Keys.ToDictionary(id => id, id => Origin(webview.Cases, id), StringComparer.Ordinal);

        var lw = lightweight.Probes.ToDictionary(row => row.Id, StringComparer.Ordinal);
        var wv = webview.Probes.ToDictionary(row => row.Id, StringComparer.Ordinal);
        var ids = lw.Keys.Concat(wv.Keys).Distinct(StringComparer.Ordinal).OrderBy(id => id, StringComparer.Ordinal);

        foreach (var id in ids)
        {
            var hasLight = lw.TryGetValue(id, out var light);
            var hasWeb = wv.TryGetValue(id, out var web);
            var caseId = (hasLight ? light!.Case : "") is { Length: > 0 } fromLight
                ? fromLight
                : hasWeb ? web!.Case : "";
            caseMeta.TryGetValue(caseId, out var meta);
            var summary = Summary(caseId, meta.Cat ?? "", meta.Title ?? "");
            summary.Probes++;

            if (!hasWeb || web is null)
            {
                summary.Missing++;
                rows.Add(new DiffRow { Case = caseId, Probe = id, Status = "仅轻量引擎有该元素", Detail = "" });
                continue;
            }
            if (!hasLight || light is null)
            {
                summary.Missing++;
                rows.Add(new DiffRow { Case = caseId, Probe = id, Status = "轻量引擎缺少该元素", Detail = "WebView 侧存在" });
                continue;
            }

            var details = new List<string>();
            var unsupported = new List<string>();
            var hardDiff = false;

            // 几何：两端都使用页面在采样时读取的 getBoundingClientRect。
            // 位置以各自用例卡片左上角为基准，避免整页累计高度漂移淹没单点差异。
            var lightOrigin = lightCaseOrigins.GetValueOrDefault(caseId);
            var webOrigin = webCaseOrigins.GetValueOrDefault(caseId);
            if (light.Box is { } lightBox && web.Box is { } webBox)
            {
                // 无布局盒时 DOMRect 是视口原点的空矩形，不属于用例局部坐标系。
                if (lightBox is { X: 0, Y: 0, W: 0, H: 0 } || webBox is { X: 0, Y: 0, W: 0, H: 0 })
                    lightOrigin = webOrigin = default;
                var lightX = lightBox.X - lightOrigin.X;
                var lightY = lightBox.Y - lightOrigin.Y;
                var webX = webBox.X - webOrigin.X;
                var webY = webBox.Y - webOrigin.Y;
                var delta = System.Math.Max(
                    System.Math.Max(System.Math.Abs(lightX - webX), System.Math.Abs(lightY - webY)),
                    System.Math.Max(System.Math.Abs(lightBox.W - webBox.W), System.Math.Abs(lightBox.H - webBox.H)));
                if (delta > BoxTolerance)
                {
                    hardDiff = true;
                    details.Add(FormattableString.Invariant(
                        $"位置/尺寸（相对用例）轻量[{lightX:0.#},{lightY:0.#} {lightBox.W:0.#}×{lightBox.H:0.#}] vs WebView[{webX:0.#},{webY:0.#} {webBox.W:0.#}×{webBox.H:0.#}] Δ{delta:0.#}px"));
                }
            }
            else if (light.Box is null && web.Box is { } emptyBox && (emptyBox.W > 0.5 || emptyBox.H > 0.5))
            {
                hardDiff = true;
                details.Add("几何 轻量引擎无绘制项（元素未参与布局或被完全裁掉）");
            }
            else if (light.Box is { } lightOnlyBox && web.Box is null && (lightOnlyBox.W > 0.5 || lightOnlyBox.H > 0.5))
            {
                hardDiff = true;
                details.Add("几何 WebView 无盒模型（元素未渲染），轻量引擎有绘制项");
            }

            // 样式 / 属性
            var keys = light.Checks.Keys.Concat(web.Checks.Keys).Distinct(StringComparer.Ordinal)
                .OrderBy(key => key, StringComparer.Ordinal);
            foreach (var key in keys)
            {
                light.Checks.TryGetValue(key, out var lightValue);
                web.Checks.TryGetValue(key, out var webValue);
                lightValue ??= "";
                webValue ??= "";
                if (lightValue.Length == 0 && webValue.Length == 0) continue;
                if (same(lightValue, webValue)) continue;
                if (lightValue.Length == 0)
                {
                    // 轻量引擎的 getComputedStyle 未提供该属性——单独归类，避免与真实不一致混在一起
                    unsupported.Add(key);
                    continue;
                }
                // width/height 恒为 0px 但布局盒有真实尺寸：属计算值缺失，不是样式错误
                if ((key is "width" or "height") && IsZeroLength(lightValue) && light.Box is { } sizeBox &&
                    (key == "width" ? sizeBox.W : sizeBox.H) > 1)
                {
                    unsupported.Add(key + "(计算值恒为0)");
                    continue;
                }
                hardDiff = true;
                details.Add($"样式 {key}：轻量[{Trim(lightValue)}] vs WebView[{Trim(webValue)}]");
            }

            // 文本
            if (!string.Equals(Normalize(light.Text), Normalize(web.Text), StringComparison.Ordinal))
            {
                hardDiff = true;
                details.Add($"文本：轻量[{Trim(light.Text)}] vs WebView[{Trim(web.Text)}]");
            }

            if (!hardDiff && unsupported.Count == 0)
            {
                summary.Ok++;
                continue;
            }
            if (!hardDiff)
            {
                summary.Unsupported++;
                rows.Add(new DiffRow
                {
                    Case = caseId,
                    Probe = id,
                    Status = $"计算样式未实现 {unsupported.Count} 项",
                    Detail = "轻量引擎 getComputedStyle 未返回：" + string.Join("、", unsupported) +
                             "（WebView 侧有值，属实现缺失而非渲染不一致）"
                });
                continue;
            }
            summary.Diff++;
            if (unsupported.Count > 0)
                details.Add($"另有 {unsupported.Count} 项计算样式缺失：{string.Join("、", unsupported.Take(8))}");
            rows.Add(new DiffRow
            {
                Case = caseId,
                Probe = id,
                Status = details.Count > 1 ? $"差异 {details.Count} 处" : "差异 1 处",
                Detail = string.Join("；", details.Take(6))
            });
        }

        // Canvas：像素是否绘制 + 采样点颜色
        var lwCanvas = lightweight.Canvases.ToDictionary(row => row.Name, StringComparer.Ordinal);
        foreach (var web in webview.Canvases)
        {
            var summary = Summary("c-canvas-" + web.Name, "Canvas", "Canvas / " + web.Name);
            summary.Probes++;
            if (!lwCanvas.TryGetValue(web.Name, out var light))
            {
                summary.Missing++;
                rows.Add(new DiffRow { Case = summary.Id, Probe = "canvas:" + web.Name, Status = "轻量引擎无该画布记录", Detail = web.Error ?? "" });
                continue;
            }
            var details = new List<string>();
            if (web.Painted != light.Painted)
                details.Add($"绘制 轻量[{(light.Painted ? "有像素" : "空白")}] vs WebView[{(web.Painted ? "有像素" : "空白")}]");
            if (web.Error is { Length: > 0 } || light.Error is { Length: > 0 })
                details.Add($"取像素 轻量[{light.Error ?? "ok"}] vs WebView[{web.Error ?? "ok"}]");
            if (!sameSamples(light.Sample, web.Sample))
                details.Add($"采样点 轻量[{light.Sample}] vs WebView[{web.Sample}]");
            if (details.Count == 0) { summary.Ok++; continue; }
            summary.Diff++;
            rows.Add(new DiffRow { Case = summary.Id, Probe = "canvas:" + web.Name, Status = "差异", Detail = string.Join("；", details) });
        }

        // 图片解码
        var lightImages = lightweight.Images.ToDictionary(row => row.Probe + "|" + row.Alt, StringComparer.Ordinal);
        foreach (var web in webview.Images)
        {
            var key = web.Probe + "|" + web.Alt;
            if (!lightImages.TryGetValue(key, out var light)) continue;
            var summary = Summary("c-img", "图片", "图片解码");
            summary.Probes++;
            var details = new List<string>();
            if (System.Math.Abs(web.NaturalWidth - light.NaturalWidth) > 0.5 ||
                System.Math.Abs(web.NaturalHeight - light.NaturalHeight) > 0.5)
                details.Add(FormattableString.Invariant(
                    $"原始尺寸 轻量[{light.NaturalWidth}×{light.NaturalHeight}] vs WebView[{web.NaturalWidth}×{web.NaturalHeight}]"));
            if (web.Complete != light.Complete)
                details.Add($"complete 轻量[{light.Complete}] vs WebView[{web.Complete}]");
            if (details.Count == 0) { summary.Ok++; continue; }
            summary.Diff++;
            rows.Add(new DiffRow { Case = summary.Id, Probe = "img:" + (web.Probe.Length > 0 ? web.Probe : web.Alt), Status = "差异", Detail = string.Join("；", details) });
        }

        // 能力探测
        foreach (var (name, webValue) in webview.Capabilities.OrderBy(pair => pair.Key, StringComparer.Ordinal))
        {
            var summary = Summary("c-capabilities", "环境", "能力探测");
            summary.Probes++;
            if (!lightweight.Capabilities.TryGetValue(name, out var lightValue))
            {
                summary.Missing++;
                rows.Add(new DiffRow { Case = summary.Id, Probe = name, Status = "轻量引擎未上报该能力", Detail = "WebView=" + webValue });
                continue;
            }
            if (string.Equals(lightValue, webValue, StringComparison.Ordinal)) { summary.Ok++; continue; }
            summary.Diff++;
            rows.Add(new DiffRow { Case = summary.Id, Probe = name, Status = "能力差异", Detail = $"轻量[{lightValue}] vs WebView[{webValue}]" });
        }

        var ordered = summaries.Values
            .OrderBy(summary => CaseOrder(summary.Id))
            .ThenBy(summary => summary.Id, StringComparer.Ordinal)
            .ToList();
        return (ordered, rows);

        static int CaseOrder(string id)
        {
            var match = Regex.Match(id, @"^c-");
            return match.Success ? 0 : 1;
        }

        static bool same(string a, string b)
        {
            if (string.Equals(a.Trim(), b.Trim(), StringComparison.OrdinalIgnoreCase)) return true;
            if (TryNumber(a, out var na) && TryNumber(b, out var nb)) return System.Math.Abs(na - nb) <= 1.0;
            var left = Canonical(a);
            var right = Canonical(b);
            if (string.Equals(left, right, StringComparison.OrdinalIgnoreCase)) return true;
            // 序列化差异兜底：数字集合一致即视为等价（如 rgb()->hex、url 引号、属性顺序）
            var ln = Numbers(left);
            var rn = Numbers(right);
            return ln.Count > 0 && ln.Count == rn.Count && !ln.Where((value, index) => System.Math.Abs(value - rn[index]) > 0.6).Any();
        }

        static bool IsZeroLength(string value) =>
            TryNumber(value, out var number) && System.Math.Abs(number) < 0.5;

        /// <summary>把 CSS 值规范化：去引号、rgb() 转 #hex、去掉空白与单位。</summary>
        static string Canonical(string value)
        {
            var text = value.Replace("\"", "").Replace("'", "").Replace(" ", "").Replace("\t", "");
            text = Regex.Replace(text, @"rgba?\((\d+),(\d+),(\d+)(?:,([\d.]+))?\)", match =>
            {
                var red = int.Parse(match.Groups[1].Value);
                var green = int.Parse(match.Groups[2].Value);
                var blue = int.Parse(match.Groups[3].Value);
                var alpha = match.Groups[4].Success ? match.Groups[4].Value : "1";
                return alpha is "1" or "1.0"
                    ? $"#{red:x2}{green:x2}{blue:x2}"
                    : $"rgba({red},{green},{blue},{alpha})";
            }, RegexOptions.IgnoreCase);
            text = Regex.Replace(text, @"(#\w{3,8})", match => match.Value.ToLowerInvariant());
            text = Regex.Replace(text, @"(?<=[\d.])px", "");
            return text;
        }

        static List<double> Numbers(string value) =>
            Regex.Matches(value, @"-?\d+(?:\.\d+)?")
                .Select(match => double.Parse(match.Value, CultureInfo.InvariantCulture))
                .OrderBy(number => number)
                .ToList();

        static bool TryNumber(string value, out double number)
        {
            number = 0;
            var text = value.Trim();
            if (text.EndsWith("px", StringComparison.OrdinalIgnoreCase)) text = text[..^2];
            return double.TryParse(text, NumberStyles.Float, CultureInfo.InvariantCulture, out number);
        }

        static bool sameSamples(string a, string b)
        {
            if (string.IsNullOrEmpty(a) || string.IsNullOrEmpty(b)) return a == b;
            var left = Regex.Matches(a, @"=\d+/\d+/\d+/\d+").Select(match => match.Value).ToArray();
            var right = Regex.Matches(b, @"=\d+/\d+/\d+/\d+").Select(match => match.Value).ToArray();
            if (left.Length != right.Length) return false;
            for (var i = 0; i < left.Length; i++)
            {
                var la = left[i][1..].Split('/').Select(int.Parse).ToArray();
                var rb = right[i][1..].Split('/').Select(int.Parse).ToArray();
                for (var c = 0; c < System.Math.Min(la.Length, rb.Length); c++)
                    if (System.Math.Abs(la[c] - rb[c]) > 12) return false;
            }
            return true;
        }
    }

    private static string Normalize(string value) =>
        Regex.Replace(value ?? "", @"\s+", " ").Trim();

    private static string Trim(string value) =>
        value.Length <= 60 ? value : value[..60] + "…";

    public static void WriteConsole(List<CaseSummary> cases, List<DiffRow> rows, Snapshot lightweight, Snapshot webview)
    {
        Console.WriteLine();
        Console.WriteLine("==================== 逐项比对结果 ====================");
        Console.WriteLine($"轻量引擎：DOM {lightweight.DomNodes} 节点 · 布局项 {lightweight.LayoutItems} · 页高 {lightweight.PageHeight:0}px · " +
                          $"探针 {lightweight.Probes.Count} · 脚本错误 {lightweight.ScriptErrors.Count} · 页面错误 {lightweight.PageErrors.Count} · {lightweight.ElapsedMs}ms");
        Console.WriteLine($"WebView ：页高 {webview.PageHeight:0}px · 探针 {webview.Probes.Count} · " +
                          $"页面错误 {webview.PageErrors.Count} · {webview.ElapsedMs}ms");
        foreach (var note in lightweight.Notes) Console.WriteLine("  轻量备注：" + note);
        foreach (var note in webview.Notes) Console.WriteLine("  WebView 备注：" + note);
        foreach (var error in lightweight.ScriptErrors.Take(8)) Console.WriteLine("  轻量脚本错误：" + error);
        foreach (var error in lightweight.PageErrors.Take(8)) Console.WriteLine("  轻量页面错误：" + error);
        foreach (var error in webview.PageErrors.Take(8)) Console.WriteLine("  WebView 页面错误：" + error);

        Console.WriteLine();
        var ok = cases.Sum(entry => entry.Ok);
        var diff = cases.Sum(entry => entry.Diff);
        var unsupported = cases.Sum(entry => entry.Unsupported);
        var missing = cases.Sum(entry => entry.Missing);
        var total = ok + diff + unsupported + missing;
        Console.WriteLine($"探针总数 {total}：一致 {ok} · 差异 {diff} · 样式未实现 {unsupported} · 缺失 {missing}");
        Console.WriteLine();
        Console.WriteLine($"{"用例",-46}{"探针",6}{"一致",6}{"差异",6}{"未实现",7}{"缺失",6}  结论");
        foreach (var entry in cases)
            Console.WriteLine($"{Shorten(entry.Id + " " + entry.Title, 46),-46}{entry.Probes,6}{entry.Ok,6}{entry.Diff,6}{entry.Unsupported,7}{entry.Missing,6}  {entry.Verdict}");

        Console.WriteLine();
        var byCategory = cases.GroupBy(entry => entry.Cat).OrderBy(group => group.Key, StringComparer.Ordinal);
        Console.WriteLine("按类别：");
        foreach (var group in byCategory)
        {
            var gOk = group.Sum(entry => entry.Ok);
            var gDiff = group.Sum(entry => entry.Diff);
            var gMissing = group.Sum(entry => entry.Missing);
            var gUnsupported = group.Sum(entry => entry.Unsupported);
            Console.WriteLine($"  {Shorten(group.Key, 10),-10} 一致 {gOk}/{gOk + gDiff + gMissing + gUnsupported} · " +
                              $"差异 {gDiff} · 样式未实现 {gUnsupported} · 缺失 {gMissing}");
        }
    }

    private static string Shorten(string value, int length) =>
        value.Length <= length ? value : value[..(length - 1)] + "…";

    public static void WriteMarkdown(string path, List<CaseSummary> cases, List<DiffRow> rows,
        Snapshot lightweight, Snapshot webview)
    {
        var builder = new StringBuilder();
        builder.AppendLine("# 轻量化 HTML 专项一致性测试报告");
        builder.AppendLine();
        builder.AppendLine($"> 轻量引擎：`{lightweight.Engine}`（DOM {lightweight.DomNodes} 节点，布局项 {lightweight.LayoutItems}，页高 {lightweight.PageHeight:0}px，{lightweight.ElapsedMs}ms）");
        builder.AppendLine($"> WebView 基准：`{webview.Engine}`（页高 {webview.PageHeight:0}px，{webview.ElapsedMs}ms）");
        builder.AppendLine();
        var ok = cases.Sum(entry => entry.Ok);
        var diff = cases.Sum(entry => entry.Diff);
        var unsupported = cases.Sum(entry => entry.Unsupported);
        var missing = cases.Sum(entry => entry.Missing);
        builder.AppendLine($"**探针合计 {ok + diff + unsupported + missing}：一致 {ok} · 差异 {diff} · 样式未实现 {unsupported} · 缺失 {missing}**");
        builder.AppendLine();
        builder.AppendLine("> 「样式未实现」= 轻量引擎 `getComputedStyle` 未返回该属性（WebView 侧有值），属实现缺失；");
        builder.AppendLine("> 「差异」= 两边都有值但不一致，或几何位置/尺寸超出 2px 容差。");
        builder.AppendLine();
        builder.AppendLine("## 一、按用例汇总");
        builder.AppendLine();
        builder.AppendLine("| 用例 | 类别 | 探针 | 一致 | 差异 | 样式未实现 | 缺失 | 结论 |");
        builder.AppendLine("| --- | --- | ---: | ---: | ---: | ---: | ---: | --- |");
        foreach (var entry in cases)
            builder.AppendLine($"| `{entry.Id}` {entry.Title} | {entry.Cat} | {entry.Probes} | {entry.Ok} | {entry.Diff} | {entry.Unsupported} | {entry.Missing} | {entry.Verdict} |");

        builder.AppendLine();
        builder.AppendLine("## 二、逐项差异明细");
        builder.AppendLine();
        builder.AppendLine("| 用例 | 探针 | 结论 | 详情 |");
        builder.AppendLine("| --- | --- | --- | --- |");
        foreach (var row in rows.Take(500))
            builder.AppendLine($"| `{row.Case}` | `{row.Probe}` | {row.Status} | {Escape(row.Detail)} |");
        if (rows.Count > 500) builder.AppendLine($"| … | | | 其余 {rows.Count - 500} 条见 HTML 报告 |");

        if (lightweight.ScriptErrors.Count > 0)
        {
            builder.AppendLine();
            builder.AppendLine("## 三、轻量引擎脚本错误");
            builder.AppendLine();
            foreach (var error in lightweight.ScriptErrors.Take(40)) builder.AppendLine("- " + error);
        }
        if (lightweight.PageErrors.Count > 0 || webview.PageErrors.Count > 0)
        {
            builder.AppendLine();
            builder.AppendLine("## 四、页面脚本自报错误");
            builder.AppendLine();
            foreach (var error in lightweight.PageErrors.Take(40)) builder.AppendLine("- 轻量：" + error);
            foreach (var error in webview.PageErrors.Take(40)) builder.AppendLine("- WebView：" + error);
        }

        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        File.WriteAllText(path, builder.ToString());
        Console.WriteLine();
        Console.WriteLine("已写出 Markdown 报告：" + path);
    }

    public static void WriteHtml(string path, List<CaseSummary> cases, List<DiffRow> rows,
        Snapshot lightweight, Snapshot webview)
    {
        var lightImage = Encode(lightweight.Screenshot);
        var webImage = Encode(webview.Screenshot);
        var builder = new StringBuilder();
        var ok = cases.Sum(entry => entry.Ok);
        var diff = cases.Sum(entry => entry.Diff);
        var unsupported = cases.Sum(entry => entry.Unsupported);
        var missing = cases.Sum(entry => entry.Missing);

        builder.AppendLine("<!doctype html><html lang=\"zh-CN\"><head><meta charset=\"utf-8\">");
        builder.AppendLine("<title>轻量化 HTML 专项一致性测试报告</title><style>");
        builder.AppendLine(@"body{font-family:'Microsoft YaHei',Segoe UI,Arial,sans-serif;margin:0;background:#f6f8fa;color:#1f2328}
header{background:#0b4f8a;color:#fff;padding:18px 24px}
header h1{margin:0;font-size:20px}header p{margin:6px 0 0;font-size:13px;opacity:.9}
main{padding:18px 24px 60px;max-width:1400px}
.kpi{display:flex;gap:12px;margin:0 0 18px}
.kpi div{background:#fff;border:1px solid #d0d7de;border-radius:8px;padding:10px 16px;min-width:120px}
.kpi b{display:block;font-size:22px}
table{border-collapse:collapse;width:100%;background:#fff;font-size:13px;margin-bottom:24px}
th,td{border:1px solid #d0d7de;padding:6px 8px;text-align:left;vertical-align:top}
th{background:#eaeef2;font-weight:600;position:sticky;top:0}
tr.ok td:nth-child(7),tr.ok td:nth-child(6){color:#1a7f37}
tr.bad td:nth-child(7){color:#b91c1c;font-weight:600}
.case{background:#fff;border:1px solid #d0d7de;border-radius:8px;margin-bottom:18px;overflow:hidden}
.case h3{margin:0;padding:10px 14px;background:#eef3f8;font-size:14px}
.pair{display:flex;gap:10px;padding:10px}
.col{flex:1;min-width:0}
.col h4{margin:0 0 6px;font-size:12px;color:#57606a;font-weight:600}
.shot{position:relative;overflow:auto;border:1px solid #d0d7de;background:#fff}
.shot img{position:absolute;left:0;top:0;max-width:none}
.tag{display:inline-block;padding:1px 8px;border-radius:10px;font-size:12px;margin-left:8px}
.tag.ok{background:#dafbe1;color:#1a7f37}.tag.bad{background:#ffebe9;color:#b91c1c}
details{margin:0 14px 12px}summary{cursor:pointer;color:#0b4f8a;font-size:13px}
code{background:#eaeef2;padding:1px 4px;border-radius:4px}
");
        builder.AppendLine("</style></head><body>");
        builder.AppendLine("<header><h1>轻量化 HTML 专项一致性测试报告</h1>");
        builder.AppendLine($"<p>轻量引擎：{Escape(lightweight.Engine)} · DOM {lightweight.DomNodes} 节点 · 布局项 {lightweight.LayoutItems} · " +
                           $"页高 {lightweight.PageHeight:0}px · {lightweight.ElapsedMs} ms ｜ WebView 基准：页高 {webview.PageHeight:0}px · {webview.ElapsedMs} ms</p></header>");
        builder.AppendLine("<main>");
        builder.AppendLine($"<div class=\"kpi\"><div><span>探针总数</span><b>{ok + diff + unsupported + missing}</b></div>" +
                           $"<div><span>一致</span><b style=\"color:#1a7f37\">{ok}</b></div>" +
                           $"<div><span>差异</span><b style=\"color:#b91c1c\">{diff}</b></div>" +
                           $"<div><span>样式未实现</span><b style=\"color:#9a6700\">{unsupported}</b></div>" +
                           $"<div><span>缺失</span><b style=\"color:#9a6700\">{missing}</b></div></div>");

        builder.AppendLine("<table><thead><tr><th>#</th><th>用例</th><th>类别</th><th>探针</th><th>一致</th><th>差异</th><th>样式未实现</th><th>缺失</th><th>结论</th></tr></thead><tbody>");
        var index = 0;
        foreach (var entry in cases)
        {
            index++;
            var bad = entry.Diff + entry.Missing > 0;
            builder.AppendLine($"<tr class=\"{(bad ? "bad" : "ok")}\"><td>{index}</td><td><code>{Escape(entry.Id)}</code> {Escape(entry.Title)}</td>" +
                               $"<td>{Escape(entry.Cat)}</td><td>{entry.Probes}</td><td>{entry.Ok}</td><td>{entry.Diff}</td>" +
                               $"<td>{entry.Unsupported}</td><td>{entry.Missing}</td><td>{entry.Verdict}</td></tr>");
        }
        builder.AppendLine("</tbody></table>");

        builder.AppendLine("<h2 style=\"font-size:16px\">逐项差异明细</h2>");
        builder.AppendLine("<table><thead><tr><th>用例</th><th>探针</th><th>结论</th><th>详情</th></tr></thead><tbody>");
        foreach (var row in rows.Take(600))
            builder.AppendLine($"<tr><td><code>{Escape(row.Case)}</code></td><td><code>{Escape(row.Probe)}</code></td>" +
                               $"<td>{Escape(row.Status)}</td><td>{Escape(row.Detail)}</td></tr>");
        builder.AppendLine("</tbody></table>");

        if (lightImage is not null && webImage is not null)
        {
            // 两张整页截图各只内联一次，逐用例用 background-position 裁剪，避免报告体积爆炸
            builder.AppendLine($"<style>.shot-light{{background-image:url(data:image/png;base64,{lightImage});" +
                               $"background-repeat:no-repeat;background-size:{lightweight.ViewportWidth}px auto}}" +
                               $".shot-web{{background-image:url(data:image/png;base64,{webImage});" +
                               $"background-repeat:no-repeat;background-size:{webview.ViewportWidth}px auto}}" +
                               ".shot{width:100%;background-color:#fff}</style>");
            builder.AppendLine("<h2 style=\"font-size:16px\">逐用例并排截图</h2>");
            var webCases = webview.Cases.ToDictionary(entry => entry.Id, StringComparer.Ordinal);
            var lightCases = lightweight.Cases.ToDictionary(entry => entry.Id, StringComparer.Ordinal);
            foreach (var entry in cases)
            {
                lightCases.TryGetValue(entry.Id, out var lightCase);
                webCases.TryGetValue(entry.Id, out var webCase);
                var lightBox = lightCase?.Box;
                var webBox = webCase?.Box;
                if (lightBox is null && webBox is null) continue;
                var height = (int)System.Math.Ceiling((double)System.Math.Max(lightBox?.H ?? 0d, webBox?.H ?? 0d)) + 8;
                if (height < 12) height = 12;
                var bad = entry.Diff + entry.Missing > 0;
                builder.AppendLine($"<div class=\"case\"><h3>{Escape(entry.Id)} · {Escape(entry.Title)}" +
                                   $"<span class=\"tag {(bad ? "bad" : "ok")}\">{entry.Verdict}</span></h3><div class=\"pair\">");
                builder.AppendLine($"<div class=\"col\"><h4>轻量引擎</h4>" +
                                   $"<div class=\"shot shot-light\" style=\"height:{height}px;background-position:0 -{(int)(lightBox?.Y ?? 0)}px\"></div></div>");
                builder.AppendLine($"<div class=\"col\"><h4>WebView 基准</h4>" +
                                   $"<div class=\"shot shot-web\" style=\"height:{height}px;background-position:0 -{(int)(webBox?.Y ?? 0)}px\"></div></div>");
                builder.AppendLine("</div>");
                var caseRows = rows.Where(row => row.Case == entry.Id).Take(14).ToList();
                if (caseRows.Count > 0)
                {
                    builder.AppendLine("<details><summary>该用例的差异项</summary><ul>");
                    foreach (var row in caseRows)
                        builder.AppendLine($"<li><code>{Escape(row.Probe)}</code> — {Escape(row.Detail)}</li>");
                    builder.AppendLine("</ul></details>");
                }
                builder.AppendLine("</div>");
            }
        }

        builder.AppendLine("</main></body></html>");
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        File.WriteAllText(path, builder.ToString());
        Console.WriteLine("已写出 HTML 报告：" + path);
    }

    /// <summary>导出单个用例的左右并排对比图，便于直接贴到缺陷单里。</summary>
    public static bool WriteCasePair(string outputPath, Snapshot lightweight, Snapshot webview, string caseId)
    {
        if (lightweight.Screenshot is null || webview.Screenshot is null) return false;
        var lightBox = lightweight.Cases.FirstOrDefault(entry => entry.Id == caseId)?.Box;
        var webBox = webview.Cases.FirstOrDefault(entry => entry.Id == caseId)?.Box;
        if (lightBox is null && webBox is null) return false;

        var lightImage = PngCodec.Load(lightweight.Screenshot);
        var webImage = PngCodec.Load(webview.Screenshot);
        Console.WriteLine($"源图：轻量 {lightImage.Width}×{lightImage.Height}，WebView {webImage.Width}×{webImage.Height}；" +
                          FormattableString.Invariant($"用例盒：轻量[{lightBox}] WebView[{webBox}]"));
        var lightScale = lightImage.Width / (double)System.Math.Max(1, lightweight.ViewportWidth);
        var webScale = webImage.Width / (double)System.Math.Max(1, webview.ViewportWidth);

        var lightCrop = lightBox is null ? null : Stitcher.Crop(lightImage,
            (int)(lightBox.X * lightScale), (int)(lightBox.Y * lightScale),
            (int)(lightBox.W * lightScale), (int)(lightBox.H * lightScale) + 6);
        var webCrop = webBox is null ? null : Stitcher.Crop(webImage,
            (int)(webBox.X * webScale), (int)(webBox.Y * webScale),
            (int)(webBox.W * webScale), (int)(webBox.H * webScale) + 6);
        if (lightCrop is null && webCrop is null) return false;

        var panelWidth = System.Math.Max(lightCrop?.Width ?? 1, (int)System.Math.Round((webCrop?.Width ?? 1) / webScale));
        var lightPanelHeight = lightCrop is null ? 0 : (int)System.Math.Round(lightCrop.Height / lightScale);
        var webPanelHeight = webCrop is null ? 0 : (int)System.Math.Round(webCrop.Height / webScale);
        var panelHeight = System.Math.Max(System.Math.Max(lightPanelHeight, webPanelHeight), 1);
        const int gap = 12;

        var width = panelWidth * 2 + gap;
        var height = panelHeight;
        var canvas = new byte[width * height * 4];
        for (var index = 0; index < canvas.Length; index += 4)
        {
            canvas[index] = 255; canvas[index + 1] = 255; canvas[index + 2] = 255; canvas[index + 3] = 255;
        }

        Blit(lightCrop, canvas, width, 0, 0, panelWidth, panelHeight);
        Blit(webCrop, canvas, width, panelWidth + gap, 0, panelWidth, panelHeight);

        var composed = ImagingBitmap.FromRgbaUnpremultiplied(canvas, new PixelSize(width, height));
        Directory.CreateDirectory(Path.GetDirectoryName(outputPath)!);
        PngCodec.Save(composed, outputPath);
        Console.WriteLine($"已导出用例对比图：{outputPath}（{width}×{height}）");
        return true;

        static void Blit(ImagingBitmap? source, byte[] destination, int destinationWidth,
            int offsetX, int offsetY, int panelWidth, int panelHeight)
        {
            if (source is null) return;
            var rgba = source.ToRgbaUnpremultiplied();
            var sourceStride = source.Width * 4;
            for (var y = 0; y < panelHeight; y++)
            {
                var sourceY = System.Math.Min(source.Height - 1, y * source.Height / panelHeight);
                for (var x = 0; x < panelWidth; x++)
                {
                    var sourceX = System.Math.Min(source.Width - 1, x * source.Width / panelWidth);
                    var from = sourceY * sourceStride + sourceX * 4;
                    var to = ((offsetY + y) * destinationWidth + offsetX + x) * 4;
                    destination[to] = rgba[from];
                    destination[to + 1] = rgba[from + 1];
                    destination[to + 2] = rgba[from + 2];
                    destination[to + 3] = 255;
                }
            }
        }
    }

    private static string? Encode(string? path)    {
        if (path is null || !File.Exists(path)) return null;
        try { return Convert.ToBase64String(File.ReadAllBytes(path)); }
        catch { return null; }
    }

    private static string Escape(string value) =>
        (value ?? "").Replace("&", "&amp;").Replace("<", "&lt;").Replace(">", "&gt;").Replace("|", "\\|");
}
