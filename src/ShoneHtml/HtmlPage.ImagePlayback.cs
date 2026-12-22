using System.Diagnostics;
using AngleSharp.Dom;

namespace ShoneHtml;

public sealed partial class HtmlPage
{
    internal const int MaximumActiveImagePlaybacks = 16;
    private int _activeImagePlaybacks;
    private readonly object _imagePlaybackGate = new();
    private readonly HashSet<ImagePlayback> _imagePlaybacks = [];

    internal int ActiveImagePlaybackCount => Volatile.Read(ref _activeImagePlaybacks);

    internal ImagePlayback? StartImagePlayback(HtmlDecodedImage image)
    {
        // Renderer mirrors only transport still snapshots. No dispatcher means
        // there's no safe place to publish a new frame either.
        if (Context is null || RendererContext is not null || Lifetime.IsCancellationRequested || !image.HasAnimation) return null;
        // In addition to frame zero, reserve the decoder canvas, current frame
        // and a single frame in flight. If either page budget is full, retain the still.
        var extra = 3L * image.Pixels.Width * image.Pixels.Height;
        if (!TryReserveImagePlayback()) return null;
        if (!ReserveImagePixels(extra, out _))
        {
            ReleaseImagePlaybackSlot(null);
            return null;
        }
        var animation = image.TakeAnimation();
        if (animation is null)
        {
            ReleaseImagePlaybackSlot(null);
            return null;
        }
        try
        {
            var playback = new ImagePlayback(this, Context, image.Pixels, animation);
            lock (_imagePlaybackGate)
            {
                if (!playback.SlotReleased) _imagePlaybacks.Add(playback);
            }
            return playback;
        }
        catch
        {
            animation.Dispose();
            ReleaseImagePlaybackSlot(null);
            throw;
        }
    }

    private bool TryReserveImagePlayback()
    {
        while (true)
        {
            var active = Volatile.Read(ref _activeImagePlaybacks);
            if (active >= MaximumActiveImagePlaybacks) return false;
            if (Interlocked.CompareExchange(ref _activeImagePlaybacks, active + 1, active) == active) return true;
        }
    }

    private void ReleaseImagePlaybackSlot(ImagePlayback? playback)
    {
        if (Interlocked.Decrement(ref _activeImagePlaybacks) < 0)
            throw new InvalidOperationException("Image playback slot was released more than once.");
        if (playback is not null)
            lock (_imagePlaybackGate) _imagePlaybacks.Remove(playback);
    }

    private void DetachRemovedImageConsumers()
    {
        ImagePlayback[] playbacks;
        lock (_imagePlaybackGate) playbacks = _imagePlaybacks.ToArray();
        foreach (var playback in playbacks) playback.DetachRemovedConsumers(Document);
    }

    // All elements in a deduplicated asset group share one reader and clock.
    // Replacing an element's source detaches just that consumer, synchronously.
    internal sealed class ImagePlayback
    {
        private readonly CancellationTokenSource _stop;
        private readonly HtmlPage _page;
        private readonly HashSet<HtmlImage> _consumers = [];
        private int _released;
        internal HtmlRendererPixels Current { get; private set; }
        internal Task Completion { get; }
        internal bool SlotReleased => Volatile.Read(ref _released) != 0;

        internal ImagePlayback(HtmlPage page, SynchronizationContext owner, HtmlRendererPixels first, HtmlImageAnimation animation)
        {
            _page = page;
            Current = first;
            _stop = CancellationTokenSource.CreateLinkedTokenSource(page.Lifetime);
            Completion = Task.Run(() => PlayAsync(owner, animation));
        }

        internal void Attach(HtmlImage consumer) => _consumers.Add(consumer);

        internal void Detach(HtmlImage consumer)
        {
            _consumers.Remove(consumer);
            if (_consumers.Count == 0) Cancel();
        }

        internal void DetachRemovedConsumers(IDocument document)
        {
            _consumers.RemoveWhere(consumer => consumer.Element is not { } element || !document.Contains(element));
            if (_consumers.Count == 0) Cancel();
        }

        private void Cancel()
        {
            try { _stop.Cancel(); }
            catch (ObjectDisposedException) { } // finite animation already finished
        }

        private async Task PlayAsync(SynchronizationContext owner, HtmlImageAnimation animation)
        {
            var token = _stop.Token;
            try
            {
                while (!token.IsCancellationRequested)
                {
                    var started = Stopwatch.GetTimestamp();
                    var delay = animation.Duration;
                    if (animation.Next(token) is not { } next) return;
                    var remaining = delay - Stopwatch.GetElapsedTime(started);
                    if (remaining > TimeSpan.Zero) await Task.Delay(remaining, token).ConfigureAwait(false);
                    token.ThrowIfCancellationRequested();
                    // Backpressure: a busy dispatcher never accumulates a queue of RGBA buffers.
                    var shown = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
                    owner.Post(_ =>
                    {
                        try
                        {
                            if (token.IsCancellationRequested) return;
                            Current = next;
                            // Same paint-only path as a CSS image becoming available.
                            _page.BackgroundReady?.Invoke();
                        }
                        finally { shown.TrySetResult(); }
                    }, null);
                    await shown.Task.WaitAsync(token).ConfigureAwait(false);
                }
            }
            catch (OperationCanceledException) when (token.IsCancellationRequested) { }
            catch (Exception error) when (error is ArgumentException or InvalidOperationException or IOException or
                InvalidDataException or NotSupportedException or OverflowException)
            {
                // A corrupt later frame should leave the last good frame visible.
            }
            finally
            {
                try { animation.Dispose(); }
                finally
                {
                    _stop.Dispose();
                    if (Interlocked.Exchange(ref _released, 1) == 0) _page.ReleaseImagePlaybackSlot(this);
                }
            }
        }
    }
}
