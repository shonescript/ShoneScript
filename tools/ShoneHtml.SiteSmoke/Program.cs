using System.Collections.Concurrent;
using System.Globalization;
using ShoneHtml;

Site[] sites =
[
    new("bing", "Bing", "https://cn.bing.com/"),
    new("baidu", "百度", "https://www.baidu.com/"),
    new("cnblogs", "博客园", "https://www.cnblogs.com/"),
    new("zhihu", "知乎", "https://www.zhihu.com/"),
    new("bilibili", "哔哩哔哩", "https://www.bilibili.com/"),
    new("taobao", "淘宝", "https://www.taobao.com/"),
    new("github", "GitHub", "https://github.com/"),
    new("google", "Google", "https://www.google.com/")
];

if (!TryParseArguments(args, sites, out var selected, out var timeout, out var error))
{
    Console.Error.WriteLine(error);
    Console.Error.WriteLine("Usage: ShoneHtml.SiteSmoke [--site bing|baidu|cnblogs|zhihu|bilibili|taobao|github|google] [--timeout-seconds N]");
    return 2;
}

Console.WriteLine($"ShoneHtml manual site smoke; script mode Disabled; timeout {timeout.TotalSeconds.ToString(CultureInfo.InvariantCulture)}s per site");
Console.WriteLine("Sites are navigated sequentially through HtmlBrowser. This tool is intentionally not an automated test.");
var failures = 0;

foreach (var site in selected)
{
    using var context = new SingleThreadSynchronizationContext();
    HtmlBrowser? browser = null;
    try
    {
        browser = await context.InvokeAsync(() => Task.FromResult(new HtmlBrowser(new HtmlBrowserOptions
        {
            ScriptMode = HtmlBrowserScriptMode.Disabled,
            RequestTimeout = timeout,
            ScriptOptions = new HtmlPageOptions { EnableScripts = false }
        }, context)));

        var navigation = context.InvokeAsync(async () =>
        {
            await browser.NavigateAsync(site.Url);
            var page = browser.Page;
            // Page and its AngleSharp document are read on the context that owns the browser.
            var title = page?.Title ?? "";
            var scriptCount = page?.Document.QuerySelectorAll("script").Length ?? 0;
            var hasDomContent = page?.Document.DocumentElement?.TextContent.Any(char.IsLetterOrDigit) == true;
            var resourceFailures = page?.ResourceFailures.ToArray() ?? [];
            return new Snapshot(browser.Address?.AbsoluteUri, browser.Status, browser.IsLoading,
                title, scriptCount, hasDomContent, resourceFailures);
        });

        Snapshot snapshot;
        try
        {
            snapshot = await navigation.WaitAsync(timeout + TimeSpan.FromSeconds(1));
        }
        catch (TimeoutException)
        {
            failures++;
            Console.WriteLine($"FAIL {site.Name} | status=Timeout | url={site.Url} | title=<unavailable> | scriptCount=unknown | resourceErrors=0 | categories=Timeout,NetworkOrPolicy");
            continue;
        }

        var categories = Classify(snapshot);
        var passed = categories.All(category => category is "OK" or "PageScriptsDisabled");
        if (!passed) failures++;
        var address = snapshot.Address ?? site.Url;
        var titleOutput = string.IsNullOrWhiteSpace(snapshot.Title) ? "<empty>" : OneLine(snapshot.Title);
        var result = passed ? "PASS" : "FAIL";
        Console.WriteLine($"{result} {site.Name} | status={OneLine(snapshot.Status)} | url={address} | title={titleOutput} | scriptCount={snapshot.ScriptCount} | resourceErrors={snapshot.ResourceFailures.Length} | categories={string.Join(',', categories)}");
        foreach (var resourceFailure in snapshot.ResourceFailures)
        {
            var failedAddress = resourceFailure.Address?.AbsoluteUri ?? "<unresolved>";
            Console.WriteLine($"  resource kind={OneLine(resourceFailure.Kind)} category={resourceFailure.Category} url={failedAddress} message={OneLine(resourceFailure.Message)}");
        }
    }
    catch (Exception exception)
    {
        failures++;
        Console.WriteLine($"FAIL {site.Name} | status=NetworkOrPolicy: {OneLine(exception.Message)} | url={site.Url} | title=<unavailable> | scriptCount=unknown | resourceErrors=0 | categories=NetworkOrPolicy");
    }
    finally
    {
        if (browser is not null)
        {
            try { await context.InvokeAsync(() => { browser.Dispose(); return Task.CompletedTask; }); }
            catch (ObjectDisposedException) { }
        }
    }
}

Console.WriteLine($"Summary: {selected.Length - failures}/{selected.Length} passed");
return failures == 0 ? 0 : 1;

static string[] Classify(Snapshot snapshot)
{
    var result = new List<string>();
    var timedOut = snapshot.Status.Contains("timed out", StringComparison.OrdinalIgnoreCase);
    if (timedOut)
        result.Add("Timeout");
    var statusParts = snapshot.Status.Split(' ', 3, StringSplitOptions.RemoveEmptyEntries);
    if (statusParts.Length >= 2 && statusParts[0].Equals("HTTP", StringComparison.OrdinalIgnoreCase) &&
        int.TryParse(statusParts[1], NumberStyles.None, CultureInfo.InvariantCulture, out var httpCode) && httpCode is >= 100 and <= 599)
        result.Add("HttpStatus");
    if (snapshot.Address is null && !timedOut && !result.Contains("HttpStatus"))
        result.Add("NetworkOrPolicy");

    if (snapshot.ScriptCount > 0)
        result.Add("PageScriptsDisabled");
    if (snapshot.ResourceFailures.Length > 0)
        result.Add("PageResourcesUnavailable");
    var emptyContent = string.IsNullOrWhiteSpace(snapshot.Title) || !snapshot.HasDomContent;
    if (emptyContent)
        result.Add("NoTitleOrEmptyDom");
    if (emptyContent && snapshot.ScriptCount > 0)
        result.Add("ScriptDisabledContentLikely");

    if (result.Count == 0 || result.All(category => category is "PageScriptsDisabled"))
        result.Add("OK");
    return result.ToArray();
}

static string OneLine(string value) => string.Join(' ', value.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries));

static bool TryParseArguments(string[] args, Site[] sites, out Site[] selected, out TimeSpan timeout, out string error)
{
    selected = sites;
    timeout = TimeSpan.FromSeconds(12);
    error = "";
    string? siteName = null;

    for (var index = 0; index < args.Length; index++)
    {
        switch (args[index])
        {
            case "--site" when index + 1 < args.Length:
                siteName = args[++index];
                break;
            case "--timeout-seconds" when index + 1 < args.Length:
                if (!int.TryParse(args[++index], NumberStyles.None, CultureInfo.InvariantCulture, out var seconds) || seconds is < 1 or > 15)
                {
                    error = "--timeout-seconds must be an integer from 1 to 15.";
                    return false;
                }
                timeout = TimeSpan.FromSeconds(seconds);
                break;
            default:
                error = $"Unknown or incomplete option: {args[index]}";
                return false;
        }
    }

    if (siteName is not null)
    {
        var found = sites.FirstOrDefault(site => site.Key.Equals(siteName, StringComparison.OrdinalIgnoreCase));
        if (found is null)
        {
            error = $"Unknown site '{siteName}'. Choose: {string.Join('|', sites.Select(site => site.Key))}.";
            return false;
        }
        selected = [found];
    }
    return true;
}

sealed record Site(string Key, string Name, string Url);
sealed record Snapshot(string? Address, string Status, bool IsLoading, string Title, int ScriptCount,
    bool HasDomContent, HtmlResourceFailure[] ResourceFailures);

sealed class SingleThreadSynchronizationContext : SynchronizationContext, IDisposable
{
    private readonly BlockingCollection<(SendOrPostCallback Callback, object? State)> _queue = new();
    private readonly Thread _thread;

    public SingleThreadSynchronizationContext()
    {
        _thread = new Thread(() =>
        {
            SetSynchronizationContext(this);
            foreach (var (callback, state) in _queue.GetConsumingEnumerable())
                callback(state);
        }) { IsBackground = true, Name = "ShoneHtml site smoke context" };
        _thread.Start();
    }

    public override void Post(SendOrPostCallback callback, object? state)
    {
        try { _queue.Add((callback, state)); }
        catch (InvalidOperationException) { }
    }

    public Task<T> InvokeAsync<T>(Func<Task<T>> action)
    {
        var completion = new TaskCompletionSource<T>(TaskCreationOptions.RunContinuationsAsynchronously);
        Post(async _ =>
        {
            try { completion.TrySetResult(await action()); }
            catch (Exception exception) { completion.TrySetException(exception); }
        }, null);
        return completion.Task;
    }

    public Task InvokeAsync(Func<Task> action)
    {
        var completion = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        Post(async _ =>
        {
            try { await action(); completion.TrySetResult(); }
            catch (Exception exception) { completion.TrySetException(exception); }
        }, null);
        return completion.Task;
    }

    public void Dispose()
    {
        _queue.CompleteAdding();
        if (Thread.CurrentThread != _thread)
            _thread.Join(TimeSpan.FromSeconds(1));
        _queue.Dispose();
    }
}
