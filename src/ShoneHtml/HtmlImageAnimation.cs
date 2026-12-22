using Sdcb.SimdCodecs;
using Sdcb.SimdCodecs.Abstractions;

namespace ShoneHtml;

// Owns the reader until the page starts playback. Still consumers (Canvas,
// posters, snapshots) get frame zero and dispose the reader immediately.
internal sealed class HtmlDecodedImage(HtmlRendererPixels pixels, HtmlImageAnimation? animation = null) : IDisposable
{
    internal HtmlRendererPixels Pixels { get; } = pixels;
    // Lifetime cancellation can release an in-flight decode while the owner starts playback.
    internal bool HasAnimation => Volatile.Read(ref animation) is not null;
    internal HtmlImageAnimation? TakeAnimation() => Interlocked.Exchange(ref animation, null);

    public void Dispose() => TakeAnimation()?.Dispose();
}

internal sealed class HtmlImageAnimation : IDisposable
{
    // Bound both the frame index and the work of one pass. No array of
    // decompressed frames: SimdCodecs keeps its own compositing canvas.
    internal const int MaximumFrames = 512;
    internal const long MaximumCyclePixels = 64_000_000;
    private readonly IImageFrameReader _reader;
    private readonly int _width, _height;
    private int _index = -1;
    private int _playsRemaining;
    internal TimeSpan Duration { get; private set; }

    private HtmlImageAnimation(IImageFrameReader reader, ImageInfo info)
    {
        _reader = reader;
        _width = info.Width;
        _height = info.Height;
        // Already normalized to total plays (including GIF's initial play).
        _playsRemaining = reader.LoopCount ?? 1;
    }

    internal static HtmlDecodedImage? Open(byte[] source, ImageInfo info, CancellationToken token, out bool exceededBudget)
    {
        exceededBudget = info.FrameCount > MaximumFrames || (long)info.Width * info.Height * info.FrameCount > MaximumCyclePixels;
        if (exceededBudget || !ImageCodecs.TryOpenFrames(source, out var reader)) return null;
        try
        {
            if (reader.FrameCount != info.FrameCount || reader.LoopCount < 0) return null;
            var animation = new HtmlImageAnimation(reader, info);
            if (animation.Next(token) is not { } pixels) return null;
            if (reader.FrameCount == 1) return new(pixels);
            reader = null; // ownership passes to the decoded image
            return new(pixels, animation);
        }
        finally { reader?.Dispose(); }
    }

    internal HtmlRendererPixels? Next(CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        var index = _index + 1;
        if (index == _reader.FrameCount)
        {
            if (_playsRemaining == 1) return null;
            if (_playsRemaining > 1) _playsRemaining--;
            index = 0;
        }
        if (!_reader.TryGetFrameInfo(index, out var frame) || frame.Info.Width != _width || frame.Info.Height != _height)
            return null;
        // Never mutate pixels already handed to a renderer, a snapshot or Canvas.
        var rgba = new byte[checked(_width * _height * 4)];
        if (!_reader.TryDecodeFrameInto(index, rgba, _width * 4, PixelFormat.Rgba32, cancellationToken: token)) return null;
        token.ThrowIfCancellationRequested();
        _index = index;
        // Treat absent / implausibly short delays like browsers, not a busy loop.
        Duration = frame.Duration is { TotalMilliseconds: >= 11 } delay ? delay : TimeSpan.FromMilliseconds(100);
        return new(_width, _height, rgba);
    }

    public void Dispose() => _reader.Dispose();
}
