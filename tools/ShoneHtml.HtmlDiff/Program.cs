using System.Text;
using ShoneHtml;
using ShoneHtml.HtmlDiff;

namespace ShoneHtml.HtmlDiff;

internal static class Program
{
    [STAThread]
    private static int Main(string[] args)
    {
        var options = CommandLine.Parse(args);
        if (options is null) return 1;

        switch (options.Mode)
        {
            case "lightweight" or "webview":
            {
                var isLight = options.Mode == "lightweight";
                var snapshot = isLight ? RunLightweight(options) : RunWebView(options);
                ScreenshotCoverage.Inspect(snapshot);
                Save(options, options.Mode, snapshot);
                Console.WriteLine(snapshot.Coverage.Summary(isLight ? "轻量引擎" : "WebView"));
                if (snapshot.Probes.Count == 0) return 2;
                return snapshot.Coverage.Complete ? 0 : 5;
            }
            case "selftest":
                return SelfTest.Run();
            case "diff" or "crop":
            {
                var light = Json.Read<Snapshot>(Path.Combine(options.OutputDirectory, "lightweight.json"));
                var web = Json.Read<Snapshot>(Path.Combine(options.OutputDirectory, "webview.json"));
                if (light is null || web is null)
                {
                    Console.Error.WriteLine("缺少输入：需要 lightweight.json 与 webview.json。");
                    return 3;
                }
                if (options.Mode == "diff") return RunDiff(options, light, web);
                var target = Path.Combine(options.OutputDirectory, "case-" + options.CaseId + ".png");
                return DiffEngine.WriteCasePair(target, light, web, options.CaseId) ? 0 : 4;
            }
            case "all":
                var baseline = RunWebView(options);
                // WebView 的 CSS 视口宽度受 DPI 缩放影响，轻量引擎必须对齐到同一宽度才可比。
                if (baseline.ViewportWidth > 0) options.AlignWidth(baseline.ViewportWidth);
                return RunDiff(options, RunLightweight(options), baseline);
            default:
                Console.Error.WriteLine("未知模式：" + options.Mode);
                return 1;
        }
    }

    private static Snapshot RunLightweight(CommandLine options)
    {
        Console.WriteLine($"[1/2] 轻量引擎（{options.Engine}）渲染测试页：{options.Width}×{options.ViewportHeight}…");
        var snapshot = LightweightRunner.Run(options.ToRunOptions());
        Console.WriteLine($"      探针 {snapshot.Probes.Count} 个，脚本错误 {snapshot.ScriptErrors.Count}，耗时 {snapshot.ElapsedMs}ms");
        return snapshot;
    }

    private static void Save(CommandLine options, string name, Snapshot snapshot)
    {
        Directory.CreateDirectory(options.OutputDirectory);
        File.WriteAllText(Path.Combine(options.OutputDirectory, name + ".json"), Json.Write(snapshot));
    }

    private static Snapshot RunWebView(CommandLine options)
    {
        Console.WriteLine($"[2/2] WebView 内核（Chromium 无头）渲染测试页：{options.Width}×{options.ViewportHeight}…");
        var snapshot = ChromiumRunner.Run(options.ToRunOptions());
        Console.WriteLine($"      探针 {snapshot.Probes.Count} 个，页面错误 {snapshot.PageErrors.Count}，耗时 {snapshot.ElapsedMs}ms");
        if (snapshot.Probes.Count == 0)
            Console.Error.WriteLine(string.Join(Environment.NewLine, snapshot.PageErrors.Concat(snapshot.Notes)));
        return snapshot;
    }

    private static int RunDiff(CommandLine options, Snapshot lightweight, Snapshot webview)
    {
        var directory = options.OutputDirectory;
        ScreenshotCoverage.Inspect(lightweight, webview);
        ScreenshotCoverage.Inspect(webview, lightweight);
        if (options.Mode == "all")
        {
            Save(options, "lightweight", lightweight);
            Save(options, "webview", webview);
        }
        var (cases, rows) = DiffEngine.Compare(lightweight, webview);
        DiffEngine.WriteConsole(cases, rows, lightweight, webview);
        DiffEngine.WriteMarkdown(Path.Combine(directory, "diff-report.md"), cases, rows, lightweight, webview);
        DiffEngine.WriteHtml(Path.Combine(directory, "diff-report.html"), cases, rows, lightweight, webview);
        if (lightweight.Probes.Count == 0 || webview.Probes.Count == 0) return 2;
        return lightweight.Coverage.Complete && webview.Coverage.Complete ? 0 : 5;
    }
}

internal sealed class CommandLine
{
    public string Mode { get; private set; } = "all";
    public int Width { get; private set; } = 1280;
    public int ViewportHeight { get; private set; } = 880;
    public int SettleMs { get; private set; } = 1200;
    public int? MaxSegments { get; private set; }
    public JsEngineEnum Engine { get; private set; } = JsEngineEnum.Jaunt;
    public string OutputDirectory { get; private set; } = "out";
    public string HtmlPath { get; private set; } = "";
    public string CaseId { get; private set; } = "";

    public static CommandLine? Parse(string[] args)
    {
        var result = new CommandLine { HtmlPath = Path.Combine(AppContext.BaseDirectory, "pages", "conformance.html") };
        for (var i = 0; i < args.Length; i++)
        {
            var value = i + 1 < args.Length ? args[i + 1] : "";
            switch (args[i].ToLowerInvariant())
            {
                case "--help" or "-h":
                    PrintHelp();
                    return null;
                case "lightweight" or "webview" or "diff" or "all" or "crop" or "selftest":
                    result.Mode = args[i].ToLowerInvariant();
                    break;
                case "--case":
                    result.CaseId = value;
                    i++;
                    break;
                case "--width":
                    result.Width = int.TryParse(value, out var width) ? width : 0;
                    i++;
                    break;
                case "--height":
                    result.ViewportHeight = int.TryParse(value, out var height) ? height : 0;
                    i++;
                    break;
                case "--settle-ms":
                    result.SettleMs = int.Parse(value);
                    i++;
                    break;
                case "--segments":
                    if (!int.TryParse(value, out var segments) || segments < 1)
                    {
                        Console.Error.WriteLine("--segments 需要正整数。");
                        return null;
                    }
                    result.MaxSegments = segments;
                    i++;
                    break;
                case "--engine":
                    result.Engine = value.ToLowerInvariant() switch
                    {
                        "v8" or "clearscript" => JsEngineEnum.ClearScriptV8,
                        "shone" => JsEngineEnum.ShoneJs,
                        _ => JsEngineEnum.Jaunt
                    };
                    i++;
                    break;
                case "--out":
                    result.OutputDirectory = value;
                    i++;
                    break;
                case "--html":
                    result.HtmlPath = value;
                    i++;
                    break;
                default:
                    if (!args[i].StartsWith("-", StringComparison.Ordinal) && result.Mode == "all")
                        result.Mode = args[i].ToLowerInvariant();
                    break;
            }
        }
        if (!Screenshot.Fits(result.Width, result.ViewportHeight))
        {
            Console.Error.WriteLine("视口尺寸无效或超出截图内存安全限制。");
            return null;
        }
        if (!File.Exists(result.HtmlPath))
        {
            Console.Error.WriteLine("找不到测试页：" + result.HtmlPath);
            return null;
        }
        return result;
    }

    /// <summary>把轻量引擎的视口宽度对齐到 WebView 的 CSS 宽度。</summary>
    public void AlignWidth(int cssWidth)
    {
        if (cssWidth > 0) Width = cssWidth;
    }

    public RunOptions ToRunOptions()
    {
        using var reader = new StreamReader(HtmlPath, new UTF8Encoding(true, true), detectEncodingFromByteOrderMarks: false);
        return new(Width, ViewportHeight, SettleMs, MaxSegments, Engine, Path.GetFullPath(OutputDirectory), reader.ReadToEnd());
    }

    private static void PrintHelp()
    {
        Console.WriteLine(@"ShoneHtml 轻量化 HTML 专项一致性测试

用法：
  ShoneHtml.HtmlDiff lightweight [--engine jaunt|shone|v8] [--out DIR]
  ShoneHtml.HtmlDiff webview      [--out DIR]
  ShoneHtml.HtmlDiff diff         [--out DIR]
  ShoneHtml.HtmlDiff all          [--engine jaunt|shone|v8] [--out DIR]
  ShoneHtml.HtmlDiff crop         --case ID [--out DIR]
  ShoneHtml.HtmlDiff selftest

参数：
  --width N        视口宽度，默认 1280
  --height N       视口高度（决定页面布局宽度/首屏高度），默认 880
  --settle-ms N    页面稳定等待，默认 1200
  --segments N     限制轻量引擎最多截取 N 段，默认按页高自动截全页；截图不完整返回 5
  --html PATH      指定测试页，默认 pages/conformance.html
  --out DIR        输出目录，默认 out

WebView 基准走本机 Edge/Chrome 的无头模式（与 WebView2 同内核），
可用环境变量 SHONE_DIFF_BROWSER 指定浏览器可执行文件。

产物：
  out/lightweight.json  轻量引擎测量结果
  out/webview.json      WebView 基准测量结果
  out/lightweight.png   轻量引擎整页截图
  out/webview.png       WebView 整页截图
  out/diff-report.md    逐项差异报告
  out/diff-report.html  含并排截图的交互报告");
    }
}
