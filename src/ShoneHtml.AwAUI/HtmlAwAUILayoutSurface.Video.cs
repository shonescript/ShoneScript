using AngleSharp.Dom;
using AwAUI.Graphics;
using UiRect = AwAUI.Rect;

namespace ShoneHtml.AwAUI;

public sealed partial class HtmlAwAUILayoutSurface
{
    private readonly HashSet<IElement> _paintedVideoPosters = new(ReferenceEqualityComparer.Instance);
    private readonly HashSet<IElement> _paintedVideoFrames = new(ReferenceEqualityComparer.Instance);

    /// <summary>Distinct videos whose decoded poster was drawn on the last document paint.</summary>
    public int LastVideoPostersPainted => _paintedVideoPosters.Count;

    /// <summary>Distinct videos whose backend frame was drawn on the last document paint.</summary>
    public int LastVideoFramesPainted => _paintedVideoFrames.Count;

    private void ResetVideoMetrics()
    {
        _paintedVideoPosters.Clear();
        _paintedVideoFrames.Clear();
    }

    private void PaintVideo(DrawingContext dc, IElement element, UiRect box, string? fit)
    {
        if (box.IsEmpty || !box.IsFinite) return;
        var media = _page.MediaState(element);
        if (media.VideoFrame is { } decoded)
        {
            PaintImage(dc, decoded, box, fit);
            _paintedVideoFrames.Add(element);
            media.VideoFramePainted();
        }
        else if (_page.GetPixels(element) is not null)
        {
            PaintReplacedImage(dc, element, box, fit);
            _paintedVideoPosters.Add(element);
        }
    }
}
