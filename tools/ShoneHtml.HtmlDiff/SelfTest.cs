using System.Text;
using AwAUI;
using AwAUI.Graphics;
using AwAUI.Imaging;

namespace ShoneHtml.HtmlDiff;

/// <summary>自检：验证 PNG 编解码与分段拼接的像素行对应关系是否正确（排查截图错位用）。</summary>
internal static class SelfTest
{
    public static int Run()
    {
        const int width = 32;
        const int height = 12000;
        const int markerTop = 40;
        const int markerMiddle = 6000;

        using var source = new Bitmap(new PixelSize(width, height));
        source.Clear(new Color(1f, 1f, 1f, 1f));
        for (var x = 0; x < width; x++)
        {
            SetPixel(source, x, markerTop, 0, 0, 0);
            SetPixel(source, x, markerMiddle, 255, 0, 0);
        }

        var encoded = PngCodec.Encode(source);
        using var decoded = PngCodec.Decode(encoded);
        Console.WriteLine($"原始 {width}×{height}，回读 {decoded.Width}×{decoded.Height}");
        Console.WriteLine($"  行 {markerTop} 期望黑，实际 {Describe(decoded, markerTop)}");
        Console.WriteLine($"  行 {markerMiddle} 期望红，实际 {Describe(decoded, markerMiddle)}");

        // 分段拼接：3 段各 4000 行，段内用不同颜色，检查拼接后各行归属
        var frames = new List<(int Offset, Bitmap Frame)>();
        var colors = new[] { (0, 0, 255), (0, 160, 0), (200, 0, 200) };
        for (var index = 0; index < 3; index++)
        {
            var frame = new Bitmap(new PixelSize(width, 4000));
            var color = colors[index];
            frame.Clear(new Color(color.Item1 / 255f, color.Item2 / 255f, color.Item3 / 255f, 1f));
            frames.Add((index * 4000, frame));
        }
        using var stitched = Stitcher.Stitch(width, height - 7, frames);
        foreach (var frame in frames) frame.Frame.Dispose();
        if (stitched is null)
        {
            Console.WriteLine("拼接失败");
            return 1;
        }
        Console.WriteLine($"拼接 {stitched.Width}×{stitched.Height}");
        foreach (var y in new[] { 10, 3990, 4010, 7990, 8010, 11990 })
            Console.WriteLine($"  行 {y}：{Describe(stitched, y)}");

        var ok = Describe(decoded, markerTop) == "黑" && Describe(decoded, markerMiddle) == "红" &&
                 Describe(stitched, 10) == "蓝" && Describe(stitched, 4010) == "绿" &&
                 Describe(stitched, 8010) == "紫" && Describe(stitched, 11990) == "紫" &&
                 Describe(stitched, 3999) == "蓝" && Describe(stitched, 4000) == "绿" &&
                 Describe(stitched, 11992) == "紫" && stitched.Height == height - 7;
        var temp = Directory.CreateTempSubdirectory("html-diff-test-");
        try { VerifyCoverage(temp.FullName); }
        catch (Exception error) { Console.Error.WriteLine(error.Message); ok = false; }
        finally { temp.Delete(true); }
        Console.WriteLine(ok ? "自检通过" : "自检失败");
        return ok ? 0 : 1;
    }

    private static void VerifyCoverage(string dir)
    {
        static void Check(bool success, string message)
        {
            if (!success) throw new InvalidOperationException(message);
        }
        var path = Path.Combine(dir, "screen.png");
        var light = new Snapshot
        {
            Engine = "自测：预期拒绝裁剪",
            ViewportWidth = 8, ViewportHeight = 5, PageHeight = 51.1, Screenshot = path,
            Cases = [new CaseRow { Id = "last", Box = new Box { X = 2.5, Y = 51.5, W = 3.8, H = 2.8 } }],
            Probes = [new ProbeRow { Id = "p", Case = "last" }]
        };
        var web = new Snapshot
        {
            ViewportWidth = 8, ViewportHeight = 5, PageHeight = 55, Screenshot = path,
            Cases = [new CaseRow { Id = "last", Box = new Box { X = 1, Y = 50, W = 3, H = 2 } }],
            Probes = [new ProbeRow { Id = "p", Case = "last" }]
        };
        Check(CommandLine.Parse([]) is { MaxSegments: null } && Screenshot.CaptureHeight(light) == 55,
            "默认应超过十段并向上取整覆盖末例");
        Check(Screenshot.CaptureHeight(light, int.MaxValue) == 55 && Screenshot.CaptureHeight(light, 2) == 10,
            "显式限制或乘法溢出处理错误");
        light.CaptureWarning = null;
        var huge = new Snapshot { ViewportWidth = 4096, ViewportHeight = 768, PageHeight = double.MaxValue };
        Check(Screenshot.Fits(4096, Screenshot.CaptureHeight(huge)) && huge.CaptureWarning != null, "超高页面内存保护未生效");

        using var source = new Bitmap(new PixelSize(8, 55));
        source.Clear(new Color(1f, 1f, 1f, 1f));
        PngCodec.Save(source, path);
        ScreenshotCoverage.Inspect(light);
        Check(!light.Coverage.Complete && light.Coverage.Covered == 0, "整块空白不能算完整截图");
        SetPixel(source, 1, 50, 0, 0, 255);
        SetPixel(source, 2, 51, 255, 0, 0);
        SetPixel(source, 6, 54, 0, 0, 0);
        PngCodec.Save(source, path);
        ScreenshotCoverage.Inspect(light, web);
        ScreenshotCoverage.Inspect(web, light);
        Check(light.Coverage.Complete && web.Coverage.Complete, "最后一行恰在图内应完整");
        var pair = Path.Combine(dir, "pair.png");
        Check(DiffEngine.WriteCasePair(pair, light, web, "last"), "完整截图裁剪失败");
        using var image = Screenshot.Load(pair);
        Check(image.Width == 22 && image.Height == 4 && Describe(image, 0) == "红" &&
            image.GetRow(3)[4 * 4] == 0 && image.GetRow(0)[17 * 4] == 0 && image.GetRow(2)[17 * 4] == 255,
            "非零起点、非整数边缘或不同尺寸的裁剪发生了偏移/拉伸");

        using var shortImage = new Bitmap(new PixelSize(8, 54));
        Stitcher.CopyInto(shortImage, 0, source);
        PngCodec.Save(shortImage, path);
        ScreenshotCoverage.Inspect(light, web);
        var (cases, rows) = DiffEngine.Compare(light, web);
        Check(cases.Single().Ok == 1 && !light.Coverage.Complete && light.Coverage.Covered == 0,
            "探针一致不能掩盖实际 PNG 缺少最后一行");
        Check(!DiffEngine.WriteCasePair(Path.Combine(dir, "bad.png"), light, web, "last"), "裁剪不得悄悄返回单边图");
        var md = Path.Combine(dir, "report.md");
        var html = Path.Combine(dir, "report.html");
        DiffEngine.WriteMarkdown(md, cases, rows, light, web);
        DiffEngine.WriteHtml(html, cases, rows, light, web);
        foreach (var file in new[] { md, html })
        {
            var report = new UTF8Encoding(false, true).GetString(File.ReadAllBytes(file));
            Check(!report.StartsWith('\uFEFF'), "报告应使用无 BOM 的 UTF-8");
            Check(report.Contains("截图覆盖：0/1") && report.Contains("last 超出截图范围"), "报告缺少截断诊断");
        }
        File.WriteAllBytes(path, [1, 2, 3]);
        ScreenshotCoverage.Inspect(web);
        Check(!web.Coverage.Complete, "损坏的 PNG 不能算完整");
        File.Delete(path);
        ScreenshotCoverage.Inspect(web);
        Check(!web.Coverage.Complete, "缺失的 PNG 不能算完整");
    }

    private static void SetPixel(Bitmap bitmap, int x, int y, byte red, byte green, byte blue)
    {
        var row = bitmap.GetRow(y);
        var offset = x * 4;
        row[offset] = red;
        row[offset + 1] = green;
        row[offset + 2] = blue;
        row[offset + 3] = 255;
    }

    private static string Describe(Bitmap bitmap, int y)
    {
        if (y < 0 || y >= bitmap.Height) return "越界";
        var row = bitmap.GetRow(y);
        var red = row[0];
        var green = row[1];
        var blue = row[2];
        if (red < 40 && green < 40 && blue < 40) return "黑";
        if (red > 200 && green < 60 && blue < 60) return "红";
        if (blue > 200 && red < 60 && green < 60) return "蓝";
        if (green > 120 && red < 60 && blue < 60) return "绿";
        if (red > 160 && blue > 160 && green < 60) return "紫";
        if (red > 240 && green > 240 && blue > 240) return "白";
        return $"其他({red},{green},{blue})";
    }
}
