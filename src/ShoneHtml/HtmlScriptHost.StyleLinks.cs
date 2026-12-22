using AngleSharp.Dom;

namespace ShoneHtml;

internal sealed partial class HtmlScriptHost
{
    private readonly Dictionary<IElement, HtmlPage.StyleLink> _pendingStyleLinks = new(ReferenceEqualityComparer.Instance);
    private bool _styleLoadCheckScheduled;

    private void UpdateStyleLink(IElement link)
    {
        if (_primary is { } primary) { primary.UpdateStyleLink(link); return; }
        if (BrowserOptions is not { } options || _page.Lifetime.IsCancellationRequested) return;
        var previous = _page.CurrentStyleLink(link);
        var href = HtmlPage.IsStylesheetLink(link) && TreeRoot(link, true) == _page.Document ? link.GetAttribute("href")?.Trim() : null;
        if (href is null)
        {
            if (previous is not null)
            {
                _page.SetStyleLink(link, null);
                if (_pendingStyleLinks.Remove(link) && _pendingStyleLinks.Count == 0) ScheduleStyleLoadCheck();
            }
            return;
        }

        var address = href.Length != 0 && _page.ResolveAddress(href) is { } url ? HtmlResources.WithoutFragment(url) : null;
        var key = address?.AbsoluteUri ?? href;
        if (previous?.Key == key) return; // Same URL move, rel token change, or fragment-only change.
        var generation = new HtmlPage.StyleLink(key);
        _page.SetStyleLink(link, generation); // Revoke the old sheet before returning to script.
        _pendingStyleLinks[link] = generation; // Register before an immediate failure or cache hit can post.
        if (!_page.ReserveImageRequest(options.MaximumPageResources))
            PostImmediateFailure(HtmlResourceFailureCategory.Budget, "Page resource count limit was exceeded.");
        else if (href.Length == 0)
            PostImmediateFailure(HtmlResourceFailureCategory.MissingReference, "Stylesheet reference is empty.");
        else if (address is null)
            PostImmediateFailure(HtmlResourceFailureCategory.InvalidAddress, "Stylesheet address is invalid or unsupported.");
        else
            _ = AwaitStylesheet(_page.FetchStylesheet(key, options, link));

        void PostImmediateFailure(HtmlResourceFailureCategory category, string message)
        {
            if (PostLoadingTask("stylesheet", () => FinishStyleLink(link, generation, new(null, new(address, "stylesheet", category, message))))) return;
            // The task queue already reports overflow (and aborts an isolated page). Do not
            // accumulate an unbounded set of budget-denied elements when that queue is full.
            _pendingStyleLinks.Remove(link);
            if (_pendingStyleLinks.Count == 0) ScheduleStyleLoadCheck();
        }

        async Task AwaitStylesheet(Task<HtmlPage.StylesheetResult> download)
        {
            HtmlPage.StylesheetResult result;
            try { result = await download.ConfigureAwait(false); }
            catch (OperationCanceledException) when (_page.Lifetime.IsCancellationRequested) { return; }
            if (PostLoadingTask("stylesheet", () => FinishStyleLink(link, generation, result)) || _page.Lifetime.IsCancellationRequested) return;
            Volatile.Write(ref generation.QueueRejected, 1);
            _tasks.PostRecovery(RecoverStylesheetTasks);
        }
    }

    private void FinishStyleLink(IElement link, HtmlPage.StyleLink generation, HtmlPage.StylesheetResult result)
    {
        if (!_pendingStyleLinks.TryGetValue(link, out var current) || current != generation || _page.Lifetime.IsCancellationRequested) return;
        // Recheck against the live tree as well as the ticket: for example the base URL
        // may have changed while this request was in flight, without a link attribute edit.
        UpdateStyleLink(link);
        if (!_pendingStyleLinks.TryGetValue(link, out current) || current != generation) return;
        _pendingStyleLinks.Remove(link);
        if (_page.CurrentStyleLink(link) == generation)
        {
            var success = _page.CommitStylesheet(link, result, BrowserOptions!.MaximumPageResources);
            var type = success ? "load" : "error";
            Dispatch(GetWrapper(link), NewEvent(type, false, false));
            DrainJobs("stylesheet " + type);
            if (_page.CurrentStyleLink(link) == generation)
                _dedicatedJs?.DispatchEvent(link, type, bubbles: false, cancelable: false);
            if (_page.CurrentStyleLink(link) == generation)
                _asyncModuleFallback?.DispatchEvent(link, type, bubbles: false, cancelable: false);
        }
        CompleteIfReady();
    }

    private void ScheduleStyleLoadCheck()
    {
        if (!_domContentLoaded || _readyState == "complete" || _styleLoadCheckScheduled) return;
        _styleLoadCheckScheduled = true;
        if (!PostLoadingTask("stylesheet", Check)) _tasks.PostRecovery(RecoverStylesheetTasks);
        void Check()
        {
            _styleLoadCheckScheduled = false;
            CompleteIfReady();
        }
    }

    private void RecoverStylesheetTasks()
    {
        // I/O threads mark rejected completions but cannot touch the DOM or loading state.
        // Only downloads that reserved a page resource can arrive here.
        _styleLoadCheckScheduled = false;
        foreach (var (link, generation) in _pendingStyleLinks.Where(pair => Volatile.Read(ref pair.Value.QueueRejected) != 0).ToArray())
            FinishStyleLink(link, generation, new(null, new(new Uri(generation.Key), "stylesheet", HtmlResourceFailureCategory.Budget,
                "Stylesheet completion exceeded the page task queue limit.")));
        CompleteIfReady();
    }
}
