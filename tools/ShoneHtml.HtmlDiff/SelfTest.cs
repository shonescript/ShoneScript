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

        var source = new Bitmap(new PixelSize(width, height));
        source.Clear(new Color(1f, 1f, 1f, 1f));
        for (var x = 0; x < width; x++)
        {
            SetPixel(source, x, markerTop, 0, 0, 0);
            SetPixel(source, x, markerMiddle, 255, 0, 0);
        }

        var encoded = PngCodec.Encode(source);
        var decoded = PngCodec.Decode(encoded);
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
        var stitched = Stitcher.Stitch(width, height, frames);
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
                 Describe(stitched, 8010) == "紫" && Describe(stitched, 11990) == "紫";
        Console.WriteLine(ok ? "自检通过" : "自检失败");
        return ok ? 0 : 1;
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
