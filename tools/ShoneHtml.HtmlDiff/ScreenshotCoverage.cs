using System.Buffers.Binary;
using System.Runtime.InteropServices;
using System.Text.Json.Serialization;
using AwAUI.Graphics;
using AwAUI.Imaging;

namespace ShoneHtml.HtmlDiff;

internal readonly record struct CropRect(int X, int Y, int Width, int Height);

/// <summary>采样早于 DOM 更新时 scrollHeight 可能偏小；截图至少要包含最后一个用例的下边缘。</summary>
internal static class Screenshot
{
    // 编解码器需要额外的 RGBA、副本和滤波缓冲；按像素而不是按视口段数限制分配。
    private const int MaxPixels = 24 * 1024 * 1024;
    private const int MaxEdge = 65535;

    public static bool Fits(int width, int height) => width is > 0 and <= MaxEdge &&
        height is > 0 and <= MaxEdge && (long)width * height <= MaxPixels;

    public static double RequiredHeight(Snapshot snapshot)
    {
        var height = Math.Max(snapshot.PageHeight, snapshot.ViewportHeight);
        foreach (var entry in snapshot.Cases)
            if (entry.Box is { W: > 0, H: > 0 } box)
                height = Math.Max(height, box.Y + box.H);
        return Math.Ceiling(height);
    }

    public static int CaptureHeight(Snapshot snapshot, int? maxSegments = null)
    {
        if (!Fits(snapshot.ViewportWidth, snapshot.ViewportHeight)) throw new InvalidDataException("视口超出截图安全限制。");
        var height = RequiredHeight(snapshot);
        if (maxSegments is int count && height > (long)count * snapshot.ViewportHeight)
        {
            height = (long)count * snapshot.ViewportHeight;
            snapshot.CaptureWarning = $"--segments {count} 显式限制截图高度至 {height}px";
        }
        var limit = Math.Min(MaxEdge, MaxPixels / snapshot.ViewportWidth);
        if (height > limit) snapshot.CaptureWarning = $"截图超过内存安全限制，仅截取前 {limit}px";
        return checked((int)Math.Min(height, limit));
    }

    public static Bitmap Load(string? path)
    {
        if (string.IsNullOrEmpty(path) || !File.Exists(path)) throw new InvalidDataException("截图文件缺失");
        using var stream = File.OpenRead(path);
        Span<byte> header = stackalloc byte[24];
        stream.ReadExactly(header);
        if (!PngCodec.CanDecode(header) || !header[12..16].SequenceEqual("IHDR"u8) ||
            !Fits(BinaryPrimitives.ReadInt32BigEndian(header[16..]), BinaryPrimitives.ReadInt32BigEndian(header[20..])) ||
            stream.Length > MaxPixels * 5L)
            throw new InvalidDataException("PNG 文件无效或超出内存安全限制");
        stream.Position = 0;
        var data = new byte[(int)stream.Length];
        stream.ReadExactly(data);
        if (!data.AsSpan(data.Length - 12, 8).SequenceEqual("\0\0\0\0IEND"u8) ||
            BinaryPrimitives.ReadUInt32BigEndian(data.AsSpan(^4)) != 0xae426082)
            throw new InvalidDataException("PNG 文件不完整");
        return PngCodec.Decode(data);
    }

    // 两端都以 1 CSS px = 1 PNG px 输出。不要把宽度截断误判成整体缩放。
    public static CropRect? Region(Bitmap image, Box? box)
    {
        if (box is not { X: >= 0, Y: >= 0, W: > 0, H: > 0 } ||
            box.X + box.W > image.Width || box.Y + box.H > image.Height) return null;
        var x = (int)Math.Floor(box.X);
        var y = (int)Math.Floor(box.Y);
        return new(x, y, (int)Math.Ceiling(box.X + box.W) - x, (int)Math.Ceiling(box.Y + box.H) - y);
    }

    public static bool HasContent(Bitmap image, CropRect rect)
    {
        var first = MemoryMarshal.Cast<byte, uint>(image.GetRow(rect.Y))[rect.X];
        for (var y = rect.Y; y < rect.Y + rect.Height; y++)
            if (MemoryMarshal.Cast<byte, uint>(image.GetRow(y)).Slice(rect.X, rect.Width).ContainsAnyExcept(first)) return true;
        return false;
    }
}

/// <summary>每次 diff 从实际 PNG 重建，不信任旧快照中的截图备注或上次检查结果。</summary>
internal sealed class ScreenshotCoverage
{
    public int Width { get; private set; }
    public int Height { get; private set; }
    public double RequiredHeight { get; private set; }
    public int Covered => Regions.Count;
    public int Total { get; private set; }
    public List<string> Errors { get; } = [];
    public bool Complete => Errors.Count == 0 && Total > 0 && Covered == Total;
    [JsonIgnore] public Dictionary<string, CropRect> Regions { get; } = new(StringComparer.Ordinal);

    public string Summary(string engine) => $"{engine} 截图覆盖：{Covered}/{Total} 用例，实际 {Width}×{Height}px，需高 {RequiredHeight:0}px · " +
        (Complete ? "完整" : "异常：" + string.Join("；", Errors));

    public static void Inspect(Snapshot snapshot, Snapshot? other = null)
    {
        var result = new ScreenshotCoverage { RequiredHeight = Screenshot.RequiredHeight(snapshot) };
        snapshot.Coverage = result;
        var cases = snapshot.Cases.ToLookup(row => row.Id, StringComparer.Ordinal);
        var ids = cases.Select(group => group.Key).Union(other?.Cases.Select(row => row.Id) ?? []).ToArray();
        result.Total = ids.Length;
        if (snapshot.CaptureWarning is { } warning) result.Errors.Add(warning);
        if (ids.Length == 0) result.Errors.Add("无可核验用例");
        try
        {
            using var image = Screenshot.Load(snapshot.Screenshot);
            result.Width = image.Width;
            result.Height = image.Height;
            if (image.Width != snapshot.ViewportWidth)
            {
                result.Errors.Add($"图宽与 CSS 视口 {snapshot.ViewportWidth}px 不符，无法按 1:1 核验");
                return;
            }
            if (image.Height < result.RequiredHeight) result.Errors.Add("截图高度截断");
            foreach (var id in ids)
            {
                if (string.IsNullOrEmpty(id) || cases[id].Count() != 1 || cases[id].First().Box is not { W: > 0, H: > 0 } box)
                    result.Errors.Add($"{id} 用例盒缺失、重复或无效");
                else if (Screenshot.Region(image, box) is not { } rect)
                    result.Errors.Add($"{id} 超出截图范围");
                else if (!Screenshot.HasContent(image, rect))
                    result.Errors.Add($"{id} 截图空白或纯色");
                else result.Regions[id] = rect;
            }
        }
        catch (Exception error)
        {
            result.Errors.Add("无法核验 PNG：" + LightweightRunner.OneLine(error.Message));
        }
    }
}
