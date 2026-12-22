using AngleSharp.Dom;
using System.Net.Http.Headers;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Unicode;
using ShoneJs;
using ShoneJs.Runtime;

namespace ShoneHtml;

internal sealed partial class HtmlScriptHost
{
    private const int MaximumScripts = 256;
    private const int MaximumModuleBytes = 16 * 1024 * 1024;
    private TaskCompletionSource? _loadCompletion;
    private bool _domContentLoaded;
    private int _asyncScripts;
    private bool CanContinueScriptLoading => !_page.Lifetime.IsCancellationRequested && _budget.Failure is null &&
        _loadCompletion?.Task.IsFaulted != true;
    private readonly Dictionary<string, Uri> _moduleImports = new(StringComparer.Ordinal);

    internal static bool IsLanguageTag(string name) => name is "js" or "lua" or "py" or "lisp" or "prolog" or "cs";

    internal static Script[] DiscoverScripts(IDocument document, bool inlineOnly, bool includeRms = true, bool isolated = false) =>
        document.QuerySelectorAll("script, js, lua, py, lisp, prolog, cs")
            .Select((element, index) => DescribeScript(element, index + 1, includeRms, isolated, inlineOnly))
            .OfType<Script>().Take(MaximumScripts + 1).ToArray();

    private Script[] ReserveScripts(Script[] scripts)
    {
        if (scripts.Length > MaximumScripts)
        {
            if (Renderer is not null) throw BudgetError("Page script limit exceeded.");
            _report?.Invoke(new HtmlScriptError("document", new InvalidOperationException("Page script limit exceeded.")) { IsBudgetExceeded = true });
            scripts = scripts[..MaximumScripts];
        }
        _scriptCount = scripts.Length;
        _nextScriptIndex = scripts.LastOrDefault()?.Index ?? 0;
        return scripts;
    }

    public void RunInlineScripts(Script[] scripts)
    {
        foreach (var script in ReserveScripts(scripts))
        {
            if (!CanContinueScriptLoading) return;
            RunInlineScript(script.Element, script.Element.TextContent, script.Index, script.InvalidSource);
        }
        if (!CanContinueScriptLoading) return;
        SetReadyState("interactive");
        FireDomContentLoaded();
        CompleteIfReady();
    }

    private void ConfigureImports()
    {
        if (!IsTrustedInProcess || _page.BaseAddress is not { } baseAddress) return;
        ConfigureModuleImportMap(baseAddress);
        _v8?.ConfigureImports((parent, specifier) => ResolveDynamicModule(parent ?? baseAddress, specifier));
        if (_engine is HtmlShoneScriptRuntime runtime)
            runtime.Engine.DynamicImport = (parent, specifier) =>
                ImportModule(parent is null || parent.Scheme == "about" ? baseAddress : parent, specifier);
        if (_engine is HtmlJauntScriptHost jaunt)
            jaunt.ConfigureDynamicModuleImport((parentId, specifier, attributes, phase, cancellationToken, merge, complete) =>
            {
                var parent = Uri.TryCreate(parentId ?? jaunt.CurrentScriptAddress, UriKind.Absolute, out var scriptAddress)
                    ? scriptAddress : baseAddress;
                _ = LoadDynamicModuleAsync(jaunt, parent, specifier, phase, merge, complete);
            });
    }

    private void ConfigureModuleImportMap(Uri baseAddress)
    {
        var element = _page.Document.QuerySelector("script[type='importmap']");
        if (element is null || element.TextContent.Length > 1_048_576) return;
        try
        {
            using var json = JsonDocument.Parse(element.TextContent);
            if (!json.RootElement.TryGetProperty("imports", out var imports) || imports.ValueKind != JsonValueKind.Object) return;
            foreach (var mapping in imports.EnumerateObject())
            {
                if (mapping.Value.ValueKind != JsonValueKind.String) continue;
                var target = mapping.Value.GetString();
                if (string.IsNullOrWhiteSpace(target) || !TryResolveModuleAddress(baseAddress, target, out var address)) continue;
                if (mapping.Name.EndsWith('/') != target.EndsWith('/')) continue;
                _moduleImports[mapping.Name] = HtmlResources.WithoutFragment(address);
            }
        }
        catch (JsonException) { }
    }

    private bool TryResolveModuleSpecifier(Uri? parent, string specifier, out Uri address)
    {
        if (_moduleImports.TryGetValue(specifier, out address!)) return true;
        foreach (var (prefix, target) in _moduleImports.OrderByDescending(item => item.Key.Length))
        {
            if (!prefix.EndsWith('/', StringComparison.Ordinal) || !specifier.StartsWith(prefix, StringComparison.Ordinal)) continue;
            var suffix = specifier[prefix.Length..];
            if (TryResolveModuleAddress(target, suffix, out address)) return true;
        }
        return TryResolveModuleAddress(parent, specifier, out address);
    }

    public Task StartLoading()
    {
        if (_loadCompletion is { } pending) return pending.Task;
        var completion = _loadCompletion = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var registration = _page.Lifetime.Register(() => completion.TrySetCanceled(_page.Lifetime));
        _ = completion.Task.ContinueWith(_ => registration.Dispose(), CancellationToken.None, TaskContinuationOptions.ExecuteSynchronously, TaskScheduler.Default);
        if (completion.Task.IsCompleted) return completion.Task;
        ConfigureImports();
        InitializeDeferredImages();
        Script[] scripts = Renderer is { } renderer && (renderer.HasCsp || _page.Document.QuerySelectorAll("meta[http-equiv]").Any(meta =>
            string.Equals(meta.GetAttribute("http-equiv")?.Trim(), "content-security-policy", StringComparison.OrdinalIgnoreCase)))
            ? [] : ReserveScripts(DiscoverScripts(_page.Document, false, IsTrustedInProcess, Renderer is not null));
        var parser = new Stack<Script>(scripts.Reverse());
        var deferred = new Queue<Script>();
        AdvanceParser();
        return completion.Task;

        void AdvanceParser()
        {
            while (CanContinueScriptLoading)
            {
                // Resume at the writer's insertion point, including after a blocking download.
                for (var i = _writtenScripts.Count - 1; i >= 0; i--) parser.Push(_writtenScripts[i]);
                _writtenScripts.Clear();
                if (!parser.TryPop(out var script)) break;
                if (script.Async)
                {
                    _asyncScripts++;
                    BeginScript(script, () => { _asyncScripts--; CompleteIfReady(); });
                }
                else if (script.Deferred) deferred.Enqueue(script);
                else
                {
                    if (script.External)
                    {
                        BeginScript(script, AdvanceParser);
                        return;
                    }
                    RunInlineScript(script.Element, script.Text, script.Index, script.InvalidSource);
                }
            }
            if (!CanContinueScriptLoading) return;
            SetReadyState("interactive");
            AdvanceDeferred();
        }

        void AdvanceDeferred()
        {
            if (!CanContinueScriptLoading) return;
            if (deferred.TryDequeue(out var next)) { BeginScript(next, AdvanceDeferred); return; }
            FireDomContentLoaded();
            CompleteIfReady();
        }
    }

    public void NotifyHistory(Uri previous, bool traversing)
    {
        if (traversing) DispatchWindowEvent("popstate");
        if (_page.Address is { } current && previous.Fragment != current.Fragment &&
            HtmlResources.WithoutFragment(previous) == HtmlResources.WithoutFragment(current))
            DispatchWindowEvent("hashchange", previous.AbsoluteUri, current.AbsoluteUri);
    }

    private void FireDomContentLoaded()
    {
        if (!CanContinueScriptLoading) return;
        BeginIndependentCheckpoint();
        _domContentLoaded = true;
        if (_primary is null) _options.OnDomContentLoaded?.Invoke();
        Dispatch(GetWrapper(_page.Document), NewEvent("DOMContentLoaded", true, false));
        DrainJobs("DOMContentLoaded");
        _dedicatedJs?.FireDomContentLoaded();
    }

    private void SetReadyState(string value)
    {
        if (!CanContinueScriptLoading) return;
        BeginIndependentCheckpoint();
        _readyState = value;
        Dispatch(GetWrapper(_page.Document), NewEvent("readystatechange", false, false));
        DrainJobs("readystatechange");
        _dedicatedJs?.SetReadyState(value);
    }

    private void CompleteIfReady()
    {
        if (!_domContentLoaded || _asyncScripts != 0 || _pendingStyleLinks.Count != 0 || !CanContinueScriptLoading || _readyState == "complete") return;
        SetReadyState("complete");
        if (!CanContinueScriptLoading) return;
        FireLoad();
        _dedicatedJs?.FireLoad();
        _page.CaptureInitialScriptLoadVideos();
        _page.PublishChanges();
        _loadCompletion?.TrySetResult();
    }

    private void FireLoad()
    {
        if (!CanContinueScriptLoading) return;
        BeginIndependentCheckpoint();
        Dispatch(_window, NewEvent("load", false, false));
        // Bing's legacy event.custom layer remaps window load listeners onto its onP1 event bus.
        if (_engine is HtmlJauntScriptHost jaunt && _budget.Failure is null && !_checkpointFailed)
            Run("load (onP1)", () => jaunt.DispatchLegacyPageEvent("onP1"));
        DrainJobs("load");
    }

    internal static bool IsExecutableScript(IElement element) => IsExecutableScript(element, includeRms: false);

    private static bool IsExecutableScript(IElement element, bool includeRms) =>
        element.NamespaceUri == "http://www.w3.org/1999/xhtml" &&
        (IsModule(element) || !element.HasAttribute("nomodule") &&
            IsClassicType(element.GetAttribute("type")?.Trim() ?? "", includeRms));

    internal static bool IsJavaScriptMediaType(string? contentType) =>
        contentType?.Split(';', 2)[0].Trim() is { Length: > 0 } media && ClassicTypes.Contains(media);

    private static bool IsModule(IElement element) =>
        string.Equals(element.GetAttribute("type")?.Trim(), "module", StringComparison.OrdinalIgnoreCase);

    private bool IsTrustedInProcess => Renderer is null && (_page.Browser is null ||
        _page.Browser.Options.ScriptMode == HtmlBrowserScriptMode.TrustedInProcess);

    private Script? DescribeScript(IElement element, int index) => DescribeScript(element, index, IsTrustedInProcess, Renderer is not null, false);

    private static Script? DescribeScript(IElement element, int index, bool includeRms, bool isolated, bool inlineOnly)
    {
        if (element.NamespaceUri != "http://www.w3.org/1999/xhtml" || isolated && element.HasAttribute("integrity")) return null;
        if (IsLanguageTag(element.LocalName))
            return new(element, index, false, null, inlineOnly ? "" : element.TextContent, false, false)
            { InvalidSource = element.HasAttribute("src") };
        if (element.LocalName != "script") return null;
        if (inlineOnly) return IsInlineClassicScript(element) ? new(element, index, false, null, "", false, false) : null;
        if (!IsExecutableScript(element, includeRms)) return null;
        var module = IsModule(element);
        var src = element.GetAttribute("src");
        var async = (module || src is not null) && element.HasAttribute("async");
        return new(element, index, module, src, element.TextContent, async, module || src is not null && element.HasAttribute("defer"));
    }

    // Only createElement scripts are eligible. Moving a parser script or inserting
    // markup via innerHTML must not execute it a second time.
    private readonly List<WeakReference<IElement>> _createdScripts = [];

    private void TrackCreatedScript(IElement element)
    {
        if (_primary is not null) { _primary.TrackCreatedScript(element); return; }
        if (_createdScripts.Count >= MaximumScripts) _createdScripts.RemoveAll(w => !w.TryGetTarget(out _));
        if (_createdScripts.Count < MaximumScripts) _createdScripts.Add(new(element));
    }

    private void PrepareInsertedScripts(INode? node)
    {
        if (_primary is not null) { _primary.PrepareInsertedScripts(node); return; }
        if (_createdScripts.Count == 0 || node is null || !node.IsConnected()) return;
        foreach (var candidate in _createdScripts.ToArray())
        {
            if (!candidate.TryGetTarget(out var element)) { _createdScripts.Remove(candidate); continue; }
            if (!element.IsConnected() || element.Owner != _page.Document ||
                !element.HasAttribute("src") && element.TextContent.Length == 0 ||
                DescribeScript(element, _nextScriptIndex + 1) is not { } script) continue;
            if (!_createdScripts.Remove(candidate)) continue;
            if (++_scriptCount > MaximumScripts) throw BudgetError("Page script limit exceeded.");
            _nextScriptIndex++;
            if (!script.External && !script.Module)
            {
                var source = $"script[{script.Index}]";
                Run(source, () => ExecuteClassic(element, source, script.Text, parserBlocking: false));
                continue;
            }
            _asyncScripts++;
            BeginScript(script with { Async = true, Written = true }, () => { _asyncScripts--; CompleteIfReady(); });
        }
    }

    private void BeginScript(Script script, Action done)
    {
        _ = LoadScriptAsync(script, done);
    }

    private async Task LoadScriptAsync(Script script, Action done, ModuleGraph? graph = null, Task? dependency = null)
    {
        var source = $"script[{script.Index}]";
        try
        {
            var isData = script.Src.AsSpan().TrimStart().StartsWith("data:", StringComparison.OrdinalIgnoreCase);
            // V8 can re-enter with the same graph after a pending dependency finishes.
            if (isData && graph is null)
            {
                var text = ReadDataScript(script, out var size);
                if (!script.Module)
                {
                    if (!PostLoadingTask(source, () => EvaluateClassic(text, DataScriptAddress))) FailToSchedule();
                    return;
                }
                // Use the URL (including its fragment), not the decoded text, as module identity.
                // A bounded opaque id keeps long payloads out of System.Uri and diagnostic names.
                var key = SHA256.HashData(MemoryMarshal.AsBytes(script.Src.AsSpan().TrimStart()[5..]));
                var id = new Uri($"data:,shone-module-{Convert.ToHexString(key)}");
                var root = GetModuleSourceAsync(id, () => Task.FromResult(CreateModule(id, text, size)));
                graph = await DownloadGraphAsync(id, root, _page.ReferrerFor(script.Element)).ConfigureAwait(false);
            }
            // Data URLs are already charged by ReadDataScript, including on dynamic insertion.
            var address = script.External && !isData ? graph?.Root ?? ScriptAddress(script) : null;
            if (address is not null) source += $" ({address.AbsoluteUri})";
            if (script.Written && address is not null && graph is null && _page.Browser is { } browser &&
                !_page.ReserveImageRequest(browser.Options.MaximumPageResources))
                throw new HttpRequestException("Page resource count limit exceeded for written script.");
            if (script.Module)
            {
                if (dependency is not null) await dependency.ConfigureAwait(false);
                graph ??= await DownloadGraphAsync(script).ConfigureAwait(false);
                if (!PostLoadingTask(source, () =>
                {
                    if (dependency is null && address is not null && !CheckWrittenScriptBytes(graph.Sources[graph.Root].Source.Size)) return;
                    EvaluateGraph(script, graph, done);
                })) FailToSchedule();
            }
            else
            {
                var resource = await DownloadScriptAsync(address!, module: false, _page.ReferrerFor(script.Element)).ConfigureAwait(false);
                source = $"script[{script.Index}] ({resource.Address.AbsoluteUri})";
                var text = resource.DecodeText();
                var scriptAddress = resource.Address;
                var byteCount = resource.Bytes.Length;
                if (!PostLoadingTask(source, () =>
                {
                    if (!CheckWrittenScriptBytes(byteCount)) return;
                    // Evaluate dynamically inserted chunks in their download turn, as on a cache hit.
                    // A second queue turn per chunk lets render retries rebuild detached trees between dependencies.
                    if (script.Async && !script.Written && text.Length >= 64 * 1024 && _engine is HtmlJauntScriptHost jaunt &&
                        _page.Browser is { } owner && HtmlResources.IsHttpAddress(scriptAddress) && CanContinueScriptLoading)
                    {
                        if (owner.ClassicScripts.Find(source, text) is { } cached) Evaluate(cached, null, default);
                        else QueueClassicCompile(jaunt, source, text, Evaluate);
                    }
                    else Evaluate(null, null, default);
                })) FailToSchedule();

                void Evaluate(Jaunt.JsScript? compiled, Exception? error, TimeSpan compileTime) =>
                    EvaluateClassic(text, scriptAddress, compiled, error, compileTime);
            }
        }
        catch (OperationCanceledException) when (_page.Lifetime.IsCancellationRequested) { }
        catch (RendererBudgetException) { }
        catch (InvalidOperationException error) when (Renderer is not null && IsEngineBudgetError(error))
        {
            TerminateRenderer(error.Message, error);
        }
        catch (Exception error) when (error is HttpRequestException or IOException or OperationCanceledException or InvalidOperationException or
            FormatException or ArgumentException or ShoneJs.Parsing.JsSyntaxException or Jaunt.JsCompileException)
        {
            if (!PostLoadingTask(source, () =>
            {
                _report?.Invoke(new HtmlScriptError(source, error));
                FinishScript(script, done, success: false);
            })) FailToSchedule();
        }

        void EvaluateClassic(string text, Uri scriptAddress, Jaunt.JsScript? compiled = null, Exception? error = null, TimeSpan compileTime = default)
        {
            var success = false;
            Run(source, () =>
            {
                if (error is not null) throw error;
                if (compiled is not null && compileTime != default) _page.Browser!.ClassicScripts.Add(text, compiled);
                ExecuteClassic(script.Element, source, text, parserBlocking: !script.Async && !script.Deferred,
                    scriptUrl: scriptAddress, compiled: compiled);
                success = true;
            }, compileTime: compileTime);
            DrainJobs(source);
            FinishScript(script, done, success);
        }

        bool CheckWrittenScriptBytes(long bytes)
        {
            if (!script.Written || _page.Browser is not { } browser ||
                _page.CountResourceBytes(checked((int)bytes), browser.Options.MaximumPageResourceBytes)) return true;
            _report?.Invoke(new HtmlScriptError(source, new HttpRequestException("Page resource byte limit exceeded for written script.")));
            FinishScript(script, done, success: false);
            return false;
        }
    }

    // Serialize large async parses per page. The owner admits each one after the
    // previous result, so a burst of downloads cannot start unbounded compiler jobs.
    private readonly Queue<Action> _classicCompiles = new();

    private void QueueClassicCompile(HtmlJauntScriptHost jaunt, string source, string text,
        Action<Jaunt.JsScript?, Exception?, TimeSpan> evaluate)
    {
        _classicCompiles.Enqueue(Start);
        if (_classicCompiles.Count == 1) Start();

        void Start()
        {
            var token = _page.Lifetime;
            var limit = _readyState != "complete" && _budget.Remaining < _options.ScriptTimeout
                ? _budget.Remaining : _options.ScriptTimeout;
            if (limit <= TimeSpan.Zero)
            {
                evaluate(null, null, default); // RunWithDeadline reports the exhausted page budget.
                _classicCompiles.Clear();
                return;
            }
            _ = Task.Run(() =>
            {
                if (token.IsCancellationRequested) return;
                var start = System.Diagnostics.Stopwatch.GetTimestamp();
                Jaunt.JsScript? compiled = null;
                Exception? error = null;
                try { compiled = jaunt.CompileClassic(source, text, limit, token); }
                catch (OperationCanceledException) when (token.IsCancellationRequested) { return; }
                catch (Jaunt.JsCompileException ex) { error = ex; }
                catch (Exception ex) { error = new InvalidOperationException("Classic script compilation failed.", ex); }
                var elapsed = System.Diagnostics.Stopwatch.GetElapsedTime(start);
                if (!PostLoadingTask(source, () =>
                {
                    try { evaluate(compiled, error, elapsed); }
                    finally
                    {
                        if (!CanContinueScriptLoading) _classicCompiles.Clear();
                        else
                        {
                            _classicCompiles.Dequeue();
                            if (_classicCompiles.TryPeek(out var next)) next();
                        }
                    }
                })) FailToSchedule();
            });
        }
    }

    private void FailToSchedule()
    {
        if (!_page.Lifetime.IsCancellationRequested)
            _loadCompletion?.TrySetException(new InvalidOperationException("Page script task could not be enqueued."));
    }

    private void FinishScript(Script script, Action done, bool success)
    {
        if (!CanContinueScriptLoading) return;
        if (script.External || !success)
        {
            Dispatch(GetWrapper(script.Element), NewEvent(success ? "load" : "error", false, false));
            DrainJobs(success ? "script load" : "script error");
        }
        _page.PublishChanges();
        done();
    }

    private static readonly Uri DataScriptAddress = new("data:,");
    private const int MaximumDataScriptSize = 2 * 1024 * 1024;

    private string ReadDataScript(Script script, out int size)
    {
        if (!IsTrustedInProcess) throw new HttpRequestException("Invalid script URL.");
        if (script.Src!.Length > MaximumDataScriptSize) throw new HttpRequestException("Data script URL length limit exceeded.");
        if (!_page.ReserveImageRequest(BrowserOptions?.MaximumPageResources ?? DefaultImageRequestLimit))
            throw new HttpRequestException("Page resource count limit exceeded for data script.");

        var url = script.Src.AsSpan().TrimStart()[5..];
        var fragment = url.IndexOf('#');
        if (fragment >= 0) url = url[..fragment];
        var comma = url.IndexOf(',');
        if (comma is <= 0 or > 1024) throw new HttpRequestException("Invalid data script metadata.");
        var metadata = url[..comma].Trim(" \t\n\f\r");
        var base64 = metadata.EndsWith(";base64", StringComparison.OrdinalIgnoreCase);
        if (base64) metadata = metadata[..^7];
        if (!MediaTypeHeaderValue.TryParse(metadata.ToString(), out var media) || !IsJavaScriptMediaType(media.MediaType) ||
            media.Parameters.Any(p => p.Value is null || p.Name.Equals("base64", StringComparison.OrdinalIgnoreCase) ||
                p.Name.Equals("charset", StringComparison.OrdinalIgnoreCase) && !p.Value.Trim('"').Equals("utf-8", StringComparison.OrdinalIgnoreCase)))
            throw new HttpRequestException("Data script requires a UTF-8 JavaScript media type.");

        var pageLimit = BrowserOptions?.MaximumPageResourceBytes ?? MaximumModuleBytes;
        var limit = Math.Min(MaximumDataScriptSize, Math.Min(BrowserOptions?.MaximumResponseBytes ?? MaximumDataScriptSize, pageLimit));
        var payload = url[(comma + 1)..];
        var decoded = base64 ? HtmlDataUrl.TryDecodeBase64(payload, limit, out var bytes)
            : HtmlDataUrl.TryDecodePayload(payload, limit, out bytes);
        if (!decoded || !Utf8.IsValid(bytes)) throw new HttpRequestException("Invalid or oversized data script payload.");
        size = bytes.Length;
        if (!_page.CountResourceBytes(size, pageLimit))
            throw new HttpRequestException("Page resource byte limit exceeded for data script.");
        return Encoding.UTF8.GetString(bytes.AsSpan().StartsWith(Encoding.UTF8.Preamble) ? bytes.AsSpan(3) : bytes);
    }

    private Uri ScriptAddress(Script script)
    {
        var source = script.Src?.Trim();
        if (IsTrustedInProcess && source is not null && source.StartsWith("blob:", StringComparison.OrdinalIgnoreCase) &&
            Uri.TryCreate(source, UriKind.Absolute, out var blob)) return HtmlResources.WithoutFragment(blob);
        if (string.IsNullOrEmpty(source) || Renderer is not null && script.Src!.Length > 8192 ||
            _page.ResolveAddress(source) is not { } address)
            throw new HttpRequestException("Invalid script URL.");
        return HtmlResources.WithoutFragment(address);
    }

    private async Task<HtmlResource> DownloadScriptAsync(Uri address, bool module, HtmlReferrer referrer)
    {
        var renderer = Renderer;
        var origin = renderer?.Origin ?? _page.Address;
        var browser = _page.Browser;
        var trustedCrossOrigin = renderer is null && browser is not null &&
            (browser.Options.ScriptMode == HtmlBrowserScriptMode.TrustedInProcess ||
             browser.Options.ScriptMode == HtmlBrowserScriptMode.Auto && browser.Options.EnableTrustedScripts);
        var localBlob = address.Scheme == "blob" && IsTrustedInProcess;
        if (!localBlob && (origin is null || !HtmlResources.IsHttpAddress(address) ||
            !trustedCrossOrigin && !HtmlResources.SameOrigin(origin, address) ||
            renderer is not null && address.AbsoluteUri.Length > 8192))
            throw new HttpRequestException("Only same-origin HTTP(S) scripts are supported unless TrustedInProcess is explicitly enabled.");
        var resource = localBlob ? ReadBlobScript(address) : renderer is not null
            ? await renderer.LoadAsync(new(HtmlPublicRequestKind.Script, address.AbsoluteUri, "GET", null, null), _page.Lifetime).ConfigureAwait(false)
            : browser is not null
                ? await browser.Resources.LoadAsync(address, _page.Lifetime, referrer: referrer,
                    allowRedirect: (_, next) => trustedCrossOrigin || HtmlResources.SameOrigin(origin!, next)).ConfigureAwait(false)
                : throw new HttpRequestException("Script loading requires a browser document.");
        if (renderer is not null && !HtmlResources.SameOrigin(renderer.Origin, resource.Address))
            throw new HttpRequestException("Script redirect must stay within the document origin.");
        if (!resource.IsSuccess) throw new HttpRequestException($"Script request returned HTTP {(int)resource.Status}.");
        var media = resource.ContentType?.Split(';', 2)[0].Trim();
        if ((module || renderer is not null) && !IsJavaScriptMediaType(media))
            throw new HttpRequestException(module ? "Module response does not have a JavaScript media type." : "Script response does not have a JavaScript media type.");
        if (!module && renderer is null && (media?.StartsWith("image/", StringComparison.OrdinalIgnoreCase) == true ||
            media?.StartsWith("audio/", StringComparison.OrdinalIgnoreCase) == true || media?.StartsWith("video/", StringComparison.OrdinalIgnoreCase) == true ||
            media?.Equals("text/csv", StringComparison.OrdinalIgnoreCase) == true ||
            resource.Headers.TryGetValue("X-Content-Type-Options", out var options) && options.Equals("nosniff", StringComparison.OrdinalIgnoreCase) &&
            (string.IsNullOrEmpty(media) || !ClassicTypes.Contains(media))))
            throw new HttpRequestException("Script response does not have an allowed media type.");
        return resource;
    }

    // Module downloads and parsing share a per-document cache. Only registration and evaluation touch the engine runtime.
    private readonly System.Collections.Concurrent.ConcurrentDictionary<Uri, Lazy<Task<ModuleSource>>> _moduleSources = new();
    private readonly HashSet<Uri> _registeredModules = [];

    private Task<ModuleGraph> DownloadGraphAsync(Script root)
    {
        var referrer = _page.ReferrerFor(root.Element);
        if (root.External) return DownloadGraphAsync(ScriptAddress(root), referrer: referrer);
        var id = new Uri($"about:shone-inline-module-{root.Index}");
        return DownloadGraphAsync(id, Task.FromResult(CreateModule(id, root.Text, root.Text.Length * 2L)), referrer);
    }

    private async Task<ModuleGraph> DownloadGraphAsync(Uri rootRequest, Task<ModuleSource>? rootSource = null, HtmlReferrer? referrer = null)
    {
        var sources = new Dictionary<Uri, ModuleEntry>();
        var requested = new Dictionary<Uri, Uri>();
        var inlineBase = _page.BaseAddress;
        long bytes = 0;
        var key = await Visit(rootRequest, rootSource).ConfigureAwait(false);
        return new ModuleGraph(key, sources, ResolveAsync);

        async Task<ModuleSource> ResolveAsync(Uri parent, string specifier)
        {
            var map = sources[parent].Resolutions;
            if (map.TryGetValue(specifier, out var address)) return sources[address].Source;
            if (!specifier.StartsWith("./", StringComparison.Ordinal) && !specifier.StartsWith("../", StringComparison.Ordinal) &&
                !specifier.StartsWith('/') && !Uri.TryCreate(specifier, UriKind.Absolute, out _))
                throw new HttpRequestException($"Unsupported bare module specifier '{specifier}'.");
            var baseAddress = parent == rootRequest && parent.Scheme == "about" ? inlineBase : parent;
            if (!TryResolveModuleSpecifier(baseAddress, specifier, out var dependency))
                throw new HttpRequestException($"Invalid module specifier '{specifier}'.");
            address = await Visit(HtmlResources.WithoutFragment(dependency)).ConfigureAwait(false);
            map.Add(specifier, address);
            return sources[address].Source;
        }

        async Task<Uri> Visit(Uri url, Task<ModuleSource>? supplied = null)
        {
            if (requested.TryGetValue(url, out var key)) return key;
            if (requested.Count >= MaximumScripts)
            {
                if (Renderer is not null) throw BudgetError("Module dependency count exceeded.");
                throw new InvalidOperationException("Module dependency count exceeded.");
            }
            _page.Lifetime.ThrowIfCancellationRequested();
            var source = await (supplied ?? GetModuleSourceAsync(url, referrer)).ConfigureAwait(false);
            requested.Add(url, source.Address);
            if (sources.ContainsKey(source.Address)) return source.Address;
            bytes += source.Size;
            if (bytes > MaximumModuleBytes)
            {
                if (Renderer is not null) throw BudgetError("Module graph size exceeded.");
                throw new InvalidOperationException("Module graph size exceeded.");
            }
            sources.Add(source.Address, new ModuleEntry(source, new(StringComparer.Ordinal)));
            // V8 requests its dependencies directly during module linking.
            if ((source.Parsed?.RequestedModules ?? source.JauntModule?.RequestedModules) is { } requests)
                foreach (var specifier in requests)
                    await ResolveAsync(source.Address, specifier).ConfigureAwait(false);
            return source.Address;
        }
    }

    private ModuleSource CreateModule(Uri address, string text, long size)
    {
        if (_engine is HtmlJauntScriptHost)
            return new(address, null, text, size, Jaunt.JsCompiler.CompileModule(text, new() { SourceName = address.AbsoluteUri }, _page.Lifetime));
        if (_v8 is not null) return new(address, null, text, size);
        return new(address, _shoneJs.ParseModule(text, _page.Lifetime), null, size);
    }

    private Task<ModuleSource> ResolveDynamicModule(Uri parent, string specifier) =>
        GetModuleSourceAsync(DynamicModuleAddress(parent, specifier));

    private async Task LoadDynamicModuleAsync(HtmlJauntScriptHost jaunt, Uri parent, string specifier, Jaunt.JsDynamicImportPhase phase,
        Action<IReadOnlyDictionary<Uri, ModuleEntry>> merge, Action<Jaunt.JsModuleSource?, Exception?> complete)
    {
        try
        {
            var address = DynamicModuleAddress(parent, specifier);
            IReadOnlyDictionary<Uri, ModuleEntry> sources;
            ModuleSource root;
            if (phase == Jaunt.JsDynamicImportPhase.Source)
            {
                root = await GetModuleSourceAsync(address).ConfigureAwait(false);
                sources = new Dictionary<Uri, ModuleEntry> { [root.Address] = new(root, new(StringComparer.Ordinal)) };
            }
            else
            {
                var graph = await DownloadGraphAsync(address).ConfigureAwait(false);
                sources = graph.Sources;
                root = graph.Sources[graph.Root].Source;
            }
            if (root.JauntModule is null) throw new InvalidOperationException("Dynamic module was not compiled by Jaunt.");
            if (!PostTask("import()", () => jaunt.RunContinuation(() =>
            {
                merge(sources);
                complete(new Jaunt.JsModuleSource(root.Address.AbsoluteUri, root.JauntModule), null);
            }))) FailToSchedule();
        }
        catch (OperationCanceledException) when (_page.Lifetime.IsCancellationRequested) { }
        catch (Exception error) when (error is HttpRequestException or IOException or OperationCanceledException or
            InvalidOperationException or FormatException or ArgumentException or Jaunt.JsCompileException)
        {
            if (!PostTask("import()", () => jaunt.RunContinuation(() => complete(null, error)))) FailToSchedule();
        }
    }

    private bool TryResolveModuleAddress(Uri? parent, string specifier, out Uri address)
    {
        // Blob and data URLs are opaque: URI base resolution against one cannot resolve
        // relative paths. Bundlers pass the absolute URL returned by createObjectURL.
        if (Uri.TryCreate(specifier, UriKind.Absolute, out var absolute))
        {
            if (HtmlResources.IsHttpAddress(absolute) || absolute.Scheme == "blob" && IsTrustedInProcess &&
                _objectUrls.ContainsKey(HtmlResources.WithoutFragment(absolute).AbsoluteUri))
            {
                address = absolute;
                return true;
            }
            address = null!;
            return false;
        }
        if (parent is { IsAbsoluteUri: true, Scheme: "blob" or "data" })
        {
            address = null!;
            return false;
        }
        if (Uri.TryCreate(parent, specifier, out var resolved) && HtmlResources.IsHttpAddress(resolved))
        {
            address = resolved;
            return true;
        }
        address = null!;
        return false;
    }

    private Uri DynamicModuleAddress(Uri parent, string specifier)
    {
        if (!specifier.StartsWith("./", StringComparison.Ordinal) && !specifier.StartsWith("../", StringComparison.Ordinal) &&
            !specifier.StartsWith('/') && !Uri.TryCreate(specifier, UriKind.Absolute, out _) && !_moduleImports.ContainsKey(specifier) &&
            !_moduleImports.Keys.Any(prefix => prefix.EndsWith('/', StringComparison.Ordinal) && specifier.StartsWith(prefix, StringComparison.Ordinal)) ||
            !TryResolveModuleSpecifier(parent, specifier, out var url))
            throw new IOException("Invalid dynamic module specifier.");
        return HtmlResources.WithoutFragment(url);
    }

    private Task<ModuleSource> GetModuleSourceAsync(Uri address, HtmlReferrer? referrer = null) =>
        GetModuleSourceAsync(address, () => DownloadModuleAsync(address, referrer ?? _page.ReferrerFor()));

    private Task<ModuleSource> GetModuleSourceAsync(Uri address, Func<Task<ModuleSource>> load)
    {
        Lazy<Task<ModuleSource>> source;
        lock (_moduleSources)
        {
            if (_moduleSources.Count >= MaximumScripts && !_moduleSources.ContainsKey(address))
                throw new IOException("Module dependency count exceeded.");
            source = _moduleSources.GetOrAdd(address, _ => new Lazy<Task<ModuleSource>>(load));
        }
        return source.Value;
    }

    private JsValue ImportModule(Uri parent, string specifier)
    {
        var promise = _shoneJs.CreatePromise(out var resolve, out var reject);
        _ = LoadAsync();
        return promise;

        async Task LoadAsync()
        {
            try
            {
                var graph = await DownloadGraphAsync(DynamicModuleAddress(parent, specifier)).ConfigureAwait(false);
                // Fetch/parse may finish on a pool thread. Mutate the realm only on the page queue.
                if (!PostTask("import()", () => resolve(EvaluateShoneGraph(graph)))) FailToSchedule();
            }
            catch (OperationCanceledException) when (_page.Lifetime.IsCancellationRequested) { }
            catch (Exception error) when (error is HttpRequestException or IOException or OperationCanceledException or
                InvalidOperationException or FormatException or ArgumentException or ShoneJs.Parsing.JsSyntaxException)
            {
                var name = error is ShoneJs.Parsing.JsSyntaxException ? "SyntaxError" : "TypeError";
                if (!PostTask("import()", () => reject(JsValue.From(new JsError(name, error.Message) { Prototype = _engine.Prototype(name) }))))
                    FailToSchedule();
            }
        }
    }

    private JsValue EvaluateShoneGraph(ModuleGraph graph)
    {
        foreach (var (id, entry) in graph.Sources)
            if (_registeredModules.Add(id))
            {
                var parsed = entry.Source.Parsed ?? _shoneJs.ParseModule(entry.Source.Text ??
                    throw new InvalidOperationException($"Module source '{id}' is not available for async fallback."), _page.Lifetime);
                _shoneJs.RegisterModule(id, parsed, entry.Resolutions);
            }
        return _shoneJs.EvaluateModule(graph.Root, _activeScript);
    }

    private async Task<ModuleSource> DownloadModuleAsync(Uri uri, HtmlReferrer referrer)
    {
        var resource = await DownloadScriptAsync(uri, module: true, referrer).ConfigureAwait(false);
        return CreateModule(HtmlResources.WithoutFragment(resource.Address), resource.DecodeUtf8(), resource.Bytes.Length);
    }

    private void EvaluateGraph(Script script, ModuleGraph graph, Action done)
    {
        var source = script.External ? graph.Root.AbsoluteUri : $"script[{script.Index}]";
        var started = false;
        var settled = 0;
        CancellationTokenSource? moduleDeadline = null;
        var requiresAsyncFallback = false;
        Run(source, () =>
        {
            if (_engine is HtmlJauntScriptHost jaunt)
            {
                try
                {
                    jaunt.EvaluateModule(graph.Root, graph.Sources);
                    PostFinish(true, JsValue.Undefined);
                }
                catch (Jaunt.JsAsyncRequiredException)
                {
                    requiresAsyncFallback = true;
                }
                started = true;
                return;
            }
            JsValue promise;
            if (_v8 is not null)
            {
                promise = _v8.EvaluateModule(graph.Sources[graph.Root].Source, graph.ResolveAsync, out var pending);
                if (pending is not null)
                {
                    _ = LoadScriptAsync(script, done, graph, pending);
                    started = true;
                    return;
                }
                if (promise.Type == JsType.Undefined)
                {
                    PostFinish(true, JsValue.Undefined);
                    started = true;
                    return;
                }
            }
            else promise = EvaluateShoneGraph(graph);
            AttachModulePromise(this, promise);
            started = true;
        });
        if (requiresAsyncFallback)
        {
            // Jaunt's async host bridging cannot resume browser callbacks while a top-level-await
            // module is suspended. Use the async-capable Shone module loader for that graph only.
            var fallback = _asyncModuleFallback ??= new HtmlScriptHost(_page, _options, this, JsEngineEnum.ShoneJs);
            fallback.ConfigureImports();
            fallback.Run(source, () =>
            {
                AttachModulePromise(fallback, fallback.EvaluateShoneGraph(graph));
                started = true;
            });
            if (!started) FinishScript(script, done, success: false);
            return;
        }
        if (!started) FinishScript(script, done, success: false);

        void PostFinish(bool success, JsValue reason)
        {
            if (Interlocked.Exchange(ref settled, 1) != 0) return;
            moduleDeadline?.Cancel();
            if (!PostLoadingTask(source, () =>
            {
                moduleDeadline?.Dispose();
                if (!success) _report?.Invoke(new HtmlScriptError(source, new JsException(reason)));
                FinishScript(script, done, success);
            }))
            {
                moduleDeadline?.Dispose();
                FailToSchedule();
            }
        }

        void AttachModulePromise(HtmlScriptHost host, JsValue promise)
        {
            moduleDeadline = CancellationTokenSource.CreateLinkedTokenSource(_page.Lifetime);
            moduleDeadline.CancelAfter(_options.ScriptTimeout);
            _ = moduleDeadline.Token.Register(() =>
            {
                if (!_page.Lifetime.IsCancellationRequested)
                    PostFinish(false, JsValue.From(new JsError("TimeoutError", "Module evaluation timed out.")));
            });
            var then = (promise.Data as JsObject)?.Get("then").Data as JsFunction ?? throw new InvalidOperationException("Module did not return a promise.");
            then.Call(promise, [host.HostFunction((_, _) => { PostFinish(true, JsValue.Undefined); return JsValue.Undefined; }, 1),
                host.HostFunction((_, args) => { PostFinish(false, Arg(args, 0)); return JsValue.Undefined; }, 1)]);
        }
    }

    internal sealed record Script(IElement Element, int Index, bool Module, string? Src, string Text, bool Async, bool Deferred)
    {
        public bool Written { get; init; }
        public bool InvalidSource { get; init; }
        public bool External => Src is not null;
    }
    internal sealed record ModuleSource(Uri Address, JsParsedModule? Parsed, string? Text, long Size, Jaunt.JsModule? JauntModule = null);
    internal sealed record ModuleEntry(ModuleSource Source, Dictionary<string, Uri> Resolutions);
    private sealed record ModuleGraph(Uri Root, Dictionary<Uri, ModuleEntry> Sources, Func<Uri, string, Task<ModuleSource>> ResolveAsync);
}
