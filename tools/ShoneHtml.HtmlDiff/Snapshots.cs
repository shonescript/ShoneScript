using System.Text.Json;
using System.Text.Json.Serialization;
using AwAUI;
using AwAUI.Graphics;

namespace ShoneHtml.HtmlDiff;

/// <summary>CSS 像素盒。</summary>
internal sealed class Box
{
    public double X { get; set; }
    public double Y { get; set; }
    public double W { get; set; }
    public double H { get; set; }

    public bool IsEmpty => W <= 0 && H <= 0;

    public override string ToString() =>
        FormattableString.Invariant($"{X:0.#},{Y:0.#} {W:0.#}×{H:0.#}");
}

internal sealed class ProbeRow
{
    public string Id { get; set; } = "";
    public string Case { get; set; } = "";
    public string Tag { get; set; } = "";
    public string Text { get; set; } = "";
    public Box? Box { get; set; }
    public Dictionary<string, string> Checks { get; set; } = new();
    public List<string> Missing { get; set; } = new();
    public string? Note { get; set; }
}

internal sealed class CanvasRow
{
    public string Name { get; set; } = "";
    public int W { get; set; }
    public int H { get; set; }
    public bool Painted { get; set; }
    public int Lit { get; set; }
    public string Sample { get; set; } = "";
    public string? Error { get; set; }
    public string Source { get; set; } = "";
}

internal sealed class ImageRow
{
    public string Probe { get; set; } = "";
    public double NaturalWidth { get; set; }
    public double NaturalHeight { get; set; }
    public bool Complete { get; set; }
    public double Width { get; set; }
    public double Height { get; set; }
    public string Alt { get; set; } = "";
}

internal sealed class CaseRow
{
    public string Id { get; set; } = "";
    public string Cat { get; set; } = "";
    public string Title { get; set; } = "";
    public Box? Box { get; set; }
}

/// <summary>一个引擎对同一份测试页的完整测量结果。</summary>
internal sealed class Snapshot
{
    public string Engine { get; set; } = "";
    public int ViewportWidth { get; set; }
    public int ViewportHeight { get; set; }
    public double PageHeight { get; set; }
    public double PageWidth { get; set; }
    public long ElapsedMs { get; set; }
    public int DomNodes { get; set; }
    public int LayoutItems { get; set; }
    public List<CaseRow> Cases { get; set; } = new();
    public List<ProbeRow> Probes { get; set; } = new();
    public List<CanvasRow> Canvases { get; set; } = new();
    public List<ImageRow> Images { get; set; } = new();
    public Dictionary<string, string> Capabilities { get; set; } = new();
    public List<string> ScriptErrors { get; set; } = new();
    public List<string> PageErrors { get; set; } = new();
    public List<string> Notes { get; set; } = new();
    public string? Screenshot { get; set; }
    public string? CaptureWarning { get; set; }
    public ScreenshotCoverage Coverage { get; set; } = new();
    public string? UserAgent { get; set; }
}

internal static class Json
{
    public static readonly JsonSerializerOptions Options = new()
    {
        WriteIndented = true,
        DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull,
        Encoder = System.Text.Encodings.Web.JavaScriptEncoder.UnsafeRelaxedJsonEscaping
    };

    public static string Write<T>(T value) => JsonSerializer.Serialize(value, Options);

    public static T? Read<T>(string path) where T : class =>
        File.Exists(path) ? JsonSerializer.Deserialize<T>(File.ReadAllText(path), Options) : null;
}

/// <summary>把分段截取的帧拼成一张整页截图（RGBA，1:1 像素对应 CSS 像素）。</summary>
internal static class Stitcher
{
    /// <summary>把一帧逐行拷贝到目标位图的指定纵向偏移处（目标位图必须是新建的、内容不再变化的实例）。</summary>
    public static void CopyInto(Bitmap destination, int offset, Bitmap frame)
    {
        if (frame.Width != destination.Width) return;
        var rows = System.Math.Min(frame.Height, destination.Height - offset);
        for (var y = 0; y < rows; y++)
        {
            if (offset + y < 0) continue;
            var src = frame.GetRow(y);
            var target = destination.GetRow(offset + y);
            src.Slice(0, System.Math.Min(src.Length, target.Length)).CopyTo(target);
        }
    }

    public static Bitmap? Stitch(int width, int height, IReadOnlyList<(int Offset, Bitmap Frame)> frames)
    {
        if (frames.Count == 0 || width <= 0 || height <= 0) return null;
        var dest = new Bitmap(new PixelSize(width, height));
        dest.Clear(new Color(1f, 1f, 1f, 1f));
        foreach (var (offset, frame) in frames) CopyInto(dest, offset, frame);
        return dest;
    }

    public static Bitmap CropCase(Snapshot snapshot, string caseId)
    {
        using var source = Screenshot.Load(snapshot.Screenshot);
        var box = snapshot.Cases.SingleOrDefault(entry => entry.Id == caseId)?.Box;
        if (source.Width != snapshot.ViewportWidth || Screenshot.Region(source, box) is not { } rect ||
            !Screenshot.HasContent(source, rect))
            throw new InvalidDataException($"{snapshot.Engine} 的 {caseId} 用例盒缺失、空白或未完整覆盖。");
        var result = new Bitmap(new PixelSize(rect.Width, rect.Height));
        for (var y = 0; y < rect.Height; y++)
            source.GetRow(rect.Y + y).Slice(rect.X * 4, rect.Width * 4).CopyTo(result.GetRow(y));
        return result;
    }
}
