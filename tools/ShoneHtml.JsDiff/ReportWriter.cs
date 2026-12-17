using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace ShoneHtml.JsDiff;

public static class ReportWriter
{
    private static readonly System.Text.UTF8Encoding Utf8NoBom = new(false);

    private static readonly DivergenceKind[] DivergenceOrder =
    [
        DivergenceKind.ParseDivergence,
        DivergenceKind.RuntimeDivergence,
        DivergenceKind.ResultDivergence,
        DivergenceKind.ErrorClassDivergence,
        DivergenceKind.ExpectationMiss
    ];

    public static void WriteJson(DiffReport report, string path)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(Path.GetFullPath(path))!);
        var json = JsonSerializer.Serialize(report, new JsonSerializerOptions
        {
            WriteIndented = true,
            Converters = { new JsonStringEnumConverter() }
        });
        File.WriteAllText(path, json, Utf8NoBom);
    }

    public static void WriteMarkdown(DiffReport report, string path)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(Path.GetFullPath(path))!);
        var text = new StringBuilder();
        text.AppendLine("# ClearScriptV8 / ShoneJs JavaScript 解析支持差异报告");
        text.AppendLine();
        text.AppendLine($"- 生成时间（UTC）：{report.GeneratedAtUtc:yyyy-MM-dd HH:mm:ss}");
        text.AppendLine($"- ClearScript V8：{report.V8Version}");
        text.AppendLine($"- ShoneJs：{report.ShoneJsVersion}");
        text.AppendLine($"- 探针库：{Escape(report.CorpusDescription)}");
        text.AppendLine();

        text.AppendLine("## 总览");
        text.AppendLine();
        text.AppendLine("| 指标 | 数量 |");
        text.AppendLine("| --- | ---: |");
        text.AppendLine($"| 探针总数 | {report.Total} |");
        text.AppendLine($"| 双引擎一致 | {report.Matches} |");
        text.AppendLine($"| 双引擎均拒绝 | {report.BothRejects} |");
        text.AppendLine($"| **引擎差异合计** | **{report.Divergences}** |");
        text.AppendLine($"| 与规范不符（双引擎一致但结果错误） | {report.ExpectationMisses} |");
        text.AppendLine();
        foreach (var kind in DivergenceOrder)
        {
            var count = report.Counts.GetValueOrDefault(kind);
            text.AppendLine($"- {Label(kind)}：{count}");
        }
        text.AppendLine();

        text.AppendLine("## 差异清单");
        text.AppendLine();
        foreach (var kind in DivergenceOrder)
        {
            var items = report.Results.Where(r => r.Kind == kind).ToList();
            if (items.Count == 0) continue;
            text.AppendLine($"### {Label(kind)}（{items.Count}）");
            text.AppendLine();
            text.AppendLine("| ID | 分组 | 特性 | V8 | ShoneJs | 说明 |");
            text.AppendLine("| --- | --- | --- | --- | --- | --- |");
            foreach (var item in items)
            {
                text.AppendLine($"| {Escape(item.Case.Id)} | {Escape(item.Case.Group)} | {Escape(item.Case.Feature)} | " +
                                $"{Escape(ShortOutcome(item.Case, item.V8))} | {Escape(ShortOutcome(item.Case, item.ShoneJs))} | " +
                                $"{Escape(item.Summary)} |");
            }
            text.AppendLine();
        }

        var detailed = report.Results.Where(r => r.IsDivergence).ToList();
        if (detailed.Count > 0)
        {
            text.AppendLine("## 差异详情");
            text.AppendLine();
            foreach (var item in detailed)
            {
                text.AppendLine($"### {item.Case.Id} — {Escape(item.Case.Feature)}");
                text.AppendLine();
                text.AppendLine($"- 分组：{Escape(item.Case.Group)}");
                text.AppendLine($"- 语法版本：{Escape(item.Case.Era)}");
                text.AppendLine($"- 检查方式：{(item.Case.IsRun ? "解析 + 执行（比较完成值）" : "仅解析")} / {(item.Case.NeedsDom ? "带 DOM Shim" : "核心 JS")}");
                text.AppendLine($"- 差异类型：{Label(item.Kind)}");
                text.AppendLine($"- V8：解析={item.V8.ParseDisplay}；执行={item.V8.ExecDisplay}");
                text.AppendLine($"- ShoneJs：解析={item.ShoneJs.ParseDisplay}；执行={item.ShoneJs.ExecDisplay}");
                text.AppendLine($"- 说明：{Escape(item.Summary)}");
                if (!string.IsNullOrWhiteSpace(item.Case.Note))
                    text.AppendLine($"- 备注：{Escape(item.Case.Note)}");
                text.AppendLine();
                text.AppendLine("```javascript");
                text.AppendLine(item.Case.Source.Trim());
                text.AppendLine("```");
                text.AppendLine();
            }
        }

        text.AppendLine("## 全量矩阵");
        text.AppendLine();
        text.AppendLine("| ID | 分组 | 特性 | 模式 | V8 解析 | ShoneJs 解析 | V8 结果/错误 | ShoneJs 结果/错误 | 判定 |");
        text.AppendLine("| --- | --- | --- | --- | --- | --- | --- | --- | --- |");
        foreach (var item in report.Results)
        {
            text.AppendLine($"| {Escape(item.Case.Id)} | {Escape(item.Case.Group)} | {Escape(item.Case.Feature)} | " +
                            $"{(item.Case.IsRun ? "run" : "parse")} | {(item.V8.ParseOk ? "OK" : "FAIL")} | " +
                            $"{(item.ShoneJs.ParseOk ? "OK" : "FAIL")} | {Escape(ShortOutcome(item.Case, item.V8))} | " +
                            $"{Escape(ShortOutcome(item.Case, item.ShoneJs))} | {Label(item.Kind)} |");
        }
        text.AppendLine();

        text.AppendLine("## 解读说明");
        text.AppendLine();
        text.AppendLine("- `解析差异`：一个引擎接受、另一个拒绝，属于解析器层面最需要优先修复的问题。");
        text.AppendLine("- `执行差异 / 结果差异 / 错误类型差异`：双方都能解析，但运行时行为不一致。");
        text.AppendLine("- `双引擎均拒绝`：负向对照探针，双方都正确拒绝非法语法，非缺陷。");
        text.AppendLine("- `与规范不符`：双方一致但结果与探针声明的期望值不符，需要核对规范要求与引擎实现。");
        text.AppendLine("- HTML5 探针在执行前为两个引擎注入同一份 `corpus/dom-shim.js`，因此差异来自引擎本身，而非宿主绑定。");
        text.AppendLine("- 真正的 DOM/宿主绑定一致性仍应通过 `ShoneHtml.AwAUI.Tests` 中的页面级奇偶测试验证。");
        text.AppendLine();

        File.WriteAllText(path, text.ToString(), Utf8NoBom);
    }

    public static void WriteConsole(DiffReport report)
    {
        Console.WriteLine();
        Console.WriteLine($"探针总数 {report.Total} | 一致 {report.Matches} | 均拒绝 {report.BothRejects} | " +
                          $"引擎差异 {report.Divergences} | 规范不符 {report.ExpectationMisses}");
        foreach (var kind in DivergenceOrder)
            Console.WriteLine($"  {Label(kind),-24} {report.Counts.GetValueOrDefault(kind)}");
        var diverged = report.Results.Where(r => r.IsDivergence).Take(20).ToList();
        if (diverged.Count > 0)
        {
            Console.WriteLine();
            Console.WriteLine("差异样例（最多 20 条）：");
            foreach (var item in diverged)
                Console.WriteLine($"  {item.Case.Id,-12} {Label(item.Kind),-20} {item.Summary}");
        }
    }

    private static string ShortOutcome(FeatureCase feature, EngineOutcome outcome)
    {
        if (!outcome.ParseOk) return $"parse:{outcome.ParseErrorClass}";
        if (!feature.IsRun) return "parse:OK";
        return outcome.ExecOk ? $"result:{outcome.Result}" : $"throw:{outcome.ExecErrorClass}";
    }

    private static string Label(DivergenceKind kind) => kind switch
    {
        DivergenceKind.Match => "双引擎一致",
        DivergenceKind.BothReject => "双引擎均拒绝",
        DivergenceKind.ParseDivergence => "解析差异",
        DivergenceKind.RuntimeDivergence => "执行差异",
        DivergenceKind.ResultDivergence => "结果差异",
        DivergenceKind.ErrorClassDivergence => "错误类型差异",
        DivergenceKind.ExpectationMiss => "与规范不符",
        _ => kind.ToString()
    };

    private static string Escape(string? value) =>
        (value ?? "").Replace("|", "\\|").Replace("\r", " ").Replace("\n", " ");
}
