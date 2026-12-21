using System.Runtime.CompilerServices;
using AngleSharp.Dom;
using AngleSharp.Html.Dom;
using ShoneJs;
using ShoneJs.Parsing;
using ShoneJs.Runtime;

namespace ShoneHtml;

internal sealed partial class HtmlScriptHost : IHtmlScriptHost
{
    private static readonly HashSet<string> ClassicTypes = new(StringComparer.OrdinalIgnoreCase)
    {
        "", "text/javascript", "application/javascript", "text/ecmascript", "application/ecmascript",
        "application/x-ecmascript", "application/x-javascript", "text/jscript", "text/livescript",
        "text/x-ecmascript", "text/x-javascript", "text/javascript1.0", "text/javascript1.1",
        "text/javascript1.2", "text/javascript1.3", "text/javascript1.4", "text/javascript1.5"
    };

    private readonly HtmlPage _page;
    private HtmlRendererDocument? Renderer => _page.RendererContext;
    private HtmlBrowserOptions? BrowserOptions => Renderer?.Options ?? _page.Browser?.Options;
    private RendererBudgetException? _rendererFailure;
    private readonly IHtmlScriptRuntime _engine;
    private HtmlV8ScriptHost? _v8 => _engine as HtmlV8ScriptHost;
    private IProjectedScriptRuntime? _projected => _engine as IProjectedScriptRuntime;
    private JsEngine _shoneJs => ((HtmlShoneScriptRuntime)_engine).Engine;
    private readonly HtmlTaskQueue _tasks;
    private int _dispatchDepth;
    private int _trustedUserActivationDepth;
    private bool _checkpointFailed, _checkpointActive, _insideJobDrain;
    private readonly Action<HtmlScriptError>? _report;
    private readonly HtmlPageOptions _options;
    // A second realm owns its bindings and jobs, but not a second page budget.
    private readonly HtmlScriptHost? _primary;
    private HtmlScriptHost? _dedicatedJs;
    private HtmlScriptHost? _asyncModuleFallback;
    private HtmlLanguageScriptHost? _languages;
    private readonly LoadBudget _budget;
    private CancellationToken _activeScript;
    private sealed class LoadBudget(TimeSpan remaining)
    {
        public TimeSpan Remaining = remaining;
        public Exception? Failure;
        public int Count, NextIndex;
    }
    private readonly ConditionalWeakTable<INode, NodeObject> _wrappers = new();
    private readonly JsObject _window;
    private readonly JsObject? _functionPrototype;
    private readonly JsObject _nodePrototype;
    private readonly JsObject _elementPrototype;
    private readonly JsObject _htmlElementPrototype;
    private readonly JsObject _fragmentPrototype;
    private readonly JsObject _documentPrototype;
    private readonly JsObject _imagePrototype;
    private readonly JsObject _canvasPrototype;

    public HtmlScriptHost(HtmlPage page, HtmlPageOptions options, HtmlScriptHost? primary = null, JsEngineEnum? engineOverride = null)
    {
        _page = page;
        _report = options.OnScriptError;
        _options = options;
        _primary = primary;
        _budget = primary?._budget ?? new LoadBudget(options.PageScriptTimeout);
        var engineOptions = new JsEngineOptions
        {
            EnableStructuredClone = true,
            CaptureDepthDiagnostics = Renderer is null && options.CaptureShoneJsDepthDiagnostics,
            MaximumLoopIterations = options.MaximumLoopIterations,
            MaximumExecutionSteps = options.MaximumExecutionSteps,
            CancellationToken = page.Lifetime
        };
        if (Renderer is null)
        {
            // In-process HTML is caller-trusted and often scans concatenated framework payloads.
            // Keep hard ceilings, while the ordinary engine and isolated renderer retain defaults.
            engineOptions.MaximumRegExpInputLength = 4 * 1024 * 1024;
            engineOptions.MaximumStringSplitResults = 262_144;
        }
        if (Renderer is { } renderer)
        {
            engineOptions.MaximumExecutionSteps = Math.Min(engineOptions.MaximumExecutionSteps, 10_000_000);
            engineOptions.MaximumPendingJobs = 1024;
            engineOptions.MaximumSourceLength = Math.Min(engineOptions.MaximumSourceLength, renderer.Options.MaximumResponseBytes);
            _createdNodes = Measure(page.Document, renderer.Options.MaximumDocumentDepth, renderer.Options.MaximumDocumentNodes, includeRoot: true);
        }
        var requestedEngine = engineOverride ?? (primary is null ? options.ScriptEngine : JsEngineEnum.ShoneJs);
        // The isolated renderer keeps its restricted ShoneJs realm; Jaunt's projected host is for trusted in-process pages.
        var effectiveEngine = Renderer is not null && requestedEngine == JsEngineEnum.Jaunt ? JsEngineEnum.ShoneJs : requestedEngine;
        _engine = effectiveEngine switch
        {
            JsEngineEnum.ShoneJs => new HtmlShoneScriptRuntime(new JsEngine(engineOptions)),
            JsEngineEnum.ClearScriptV8 when Renderer is null => new HtmlV8ScriptHost(page.Lifetime),
            JsEngineEnum.Jaunt => new HtmlJauntScriptHost(page.Lifetime, new Jaunt.JsEngineOptions
            {
                Limits = new Jaunt.JsLimits
                {
                    Timeout = options.ScriptTimeout,
                    // Web scripts can probe recursion depth inside try/catch. Do not poison
                    // the entire realm for that probe. Local scripts keep the hard guard.
                    CatchableStackOverflow = page.Address?.Scheme is "http" or "https",
                    MaxPendingJobs = Renderer is null ? 1_000_000 : 1024,
                    MaxOutputBytes = Renderer?.Options.MaximumResponseBytes ?? 64L * 1024 * 1024
                },
                CompileOptions = new Jaunt.JsCompileOptions
                {
                    MaxSourceLength = Renderer?.Options.MaximumResponseBytes ?? 16 * 1024 * 1024,
                    Timeout = options.ScriptTimeout
                }
            }, options.MaximumExecutionSteps, _report),
            _ => throw new NotSupportedException("Unsupported JavaScript engine for this document.")
        };
        _tasks = new HtmlTaskQueue(page.Context, page.Lifetime, RunTask);
        var objectPrototype = _engine.Prototype("Object");
        _functionPrototype = _projected is null ? _engine.Prototype("Function") : null;
        _eventTargetPrototype = new JsObject { Prototype = objectPrototype };
        _nodePrototype = new JsObject { Prototype = _eventTargetPrototype };
        _elementPrototype = new JsObject { Prototype = _nodePrototype };
        _htmlElementPrototype = new JsObject { Prototype = _elementPrototype };
        _fragmentPrototype = new JsObject { Prototype = _nodePrototype };
        _documentPrototype = new JsObject { Prototype = _nodePrototype };
        _imagePrototype = new JsObject { Prototype = _htmlElementPrototype };
        _window = _engine.Window;
        _canvasPrototype = new JsObject { Prototype = _htmlElementPrototype };
        try
        {
            BindNode();
            BindElement();
            BindCanvas();
            BindDocument();
            BindDomProperties();
            BindAttributes();
            BindHtmlElementSemantics();
            BindDomTree();
            BindDomTokens();
            if (_engine is HtmlShoneScriptRuntime)
            {
                var array = _engine.Prototype("Array");
                var iterator = (JsSymbol)((JsObject)_engine.GetGlobal("Symbol").Data!).Get("iterator").Data!;
                foreach (var proto in new[] { _nodeListPrototype, _collectionPrototype, _tokenListPrototype })
                    proto.DefineOwnProperty(iterator, array.GetOwnProperty("values")!);
                foreach (var name in new[] { "entries", "keys", "values" })
                    _nodeListPrototype.DefineOwnProperty(name, array.GetOwnProperty(name)!);
            }
            BindWebComponents();
            BindStyleSheets();
            BindDomImplementation();
            BindListeners(_window);
            _engine.SetGlobal("window", JsValue.From(_window));
            _engine.SetGlobal("document", Wrap(page.Document));
            BindWebApis();
            // Link WebIDL interface objects after their base constructors have been registered.
            foreach (var prototype in _htmlPrototypes.Values.Append(_imagePrototype).Append(_canvasPrototype)
                .Concat([_htmlElementPrototype, _elementPrototype, _nodePrototype, _documentPrototype, _fragmentPrototype,
                    _shadowRootPrototype, _textPrototype, _commentPrototype, _textPrototype.Prototype!, _htmlPrototypes["video"].Prototype!,
                    _attrPrototype, _namedNodeMapPrototype, _svgElement, _svgRoot, _svgShape, _svgImage]))
            {
                if (prototype.Get("constructor").Data is JsFunction ctor && prototype.Prototype?.Get("constructor").Data is JsFunction parent && ctor != parent)
                    ctor.Prototype = parent;
            }
            BindNamedProperties();
            _projected?.InstallBindings();
        }
        catch
        {
            Dispose();
            throw;
        }
    }

    public static bool IsInlineClassicScript(IElement script) =>
        script.NamespaceUri == "http://www.w3.org/1999/xhtml" &&
        !script.HasAttribute("src") &&
        !script.HasAttribute("nomodule") &&
        IsClassicType(script.GetAttribute("type")?.Trim() ?? "", includeRms: true);

    private IElement? _currentScript;

    private static bool IsClassicType(string type, bool includeRms) =>
        ClassicTypes.Contains(type) || includeRms && type.Equals("text/rms", StringComparison.OrdinalIgnoreCase);

    public void RunInlineScript(IElement element, string text, int index, bool invalidSource = false)
    {
        var tag = element.LocalName;
        var source = $"{tag}[{index}]";
        if (invalidSource || tag != "script" && element.HasAttribute("src"))
        {
            _report?.Invoke(new(source, new InvalidOperationException($"<{tag}> only supports inline text, not src.")));
            return;
        }
        if (tag == "js" && Renderer is null && _engine is not HtmlJauntScriptHost)
        {
            if (_dedicatedJs is null)
            {
                _dedicatedJs = new HtmlScriptHost(_page, _options, this, JsEngineEnum.Jaunt);
                _dedicatedJs.ConfigureImports();
            }
            _dedicatedJs.RunInlineScript(element, text, index);
            return;
        }
        BeginIndependentCheckpoint();
        if (tag is "script" or "js") Run(source, () => ExecuteClassic(element, source, text));
        else Run(source, () =>
        {
            if (tag == "cs" && Renderer is not null)
                throw new InvalidOperationException("C# formulas require trusted in-process content.");
            _languages ??= new HtmlLanguageScriptHost(_page, _options, SetTitle);
            _languages.Execute(tag, text, source, _activeScript.CanBeCanceled ? _activeScript : _page.Lifetime);
        });
        DrainJobs(source);

        void SetTitle(string title)
        {
            if (Renderer is not null) CheckDomText(title, "Title");
            _page.Document.Title = title;
            MarkDomDirty(_page.Document);
        }
    }

    private void ExecuteClassic(IElement element, string source, string text, bool parserBlocking = true, Uri? scriptUrl = null)
    {
        var previous = (_currentScript, _writeParent, _writeBefore);
        _currentScript = element;
        _writeParent = parserBlocking ? element.ParentElement : null;
        _writeBefore = element.NextSibling;
        try
        {
            // An RMS loader treats inline blocks as indexed data and executes them after
            // their dependencies. Only use our legacy fallback on pages without a loader.
            if (scriptUrl is null && string.Equals(element.GetAttribute("type")?.Trim(), "text/rms", StringComparison.OrdinalIgnoreCase) &&
                ReadScriptProperty(_window, "rms").Data is JsObject rms && ReadScriptProperty(rms, "js").Data is JsFunction)
                return;
            if (_engine is HtmlShoneScriptRuntime runtime)
                runtime.Engine.EvaluateScript(text, scriptUrl ?? _page.BaseAddress, runtime.ExecutionToken);
            else if (_engine is HtmlJauntScriptHost jaunt)
                jaunt.ExecuteWithReferrer(source, text, scriptUrl ?? _page.BaseAddress);
            else _engine.Execute(source, text);
        }
        finally { (_currentScript, _writeParent, _writeBefore) = previous; }
    }

    public bool DispatchClick(IElement target) => DispatchEvent(target, "click");

    public bool DispatchEvent(IElement target, string type, bool bubbles = true, bool cancelable = true, bool trustedUserActivation = false) =>
        DispatchHostEvent(GetWrapper(target), NewEvent(type, bubbles, cancelable, trustedUserActivation)) &
        (_dedicatedJs?.DispatchEvent(target, type, bubbles, cancelable, trustedUserActivation) ?? true);

    internal bool DispatchKeyboardEvent(IElement target, string type, string key, bool shiftKey, bool ctrlKey, bool altKey, bool metaKey, bool isComposing)
    {
        var evt = NewEvent(type, bubbles: true, cancelable: true, trustedUserActivation: type == "keydown");
        evt.DefineOwnProperty("key", PropertyDescriptor.Data(JsValue.From(key)));
        evt.DefineOwnProperty("code", PropertyDescriptor.Data(JsValue.From(key == " " ? "Space" : key)));
        evt.DefineOwnProperty("repeat", PropertyDescriptor.Data(JsValue.From(false)));
        evt.DefineOwnProperty("isComposing", PropertyDescriptor.Data(JsValue.From(isComposing)));
        var keyCode = isComposing ? 229 : key switch
        {
            "Enter" => 13, "Backspace" => 8, "Tab" => 9, "Escape" => 27, "Delete" => 46,
            "ArrowLeft" => 37, "ArrowUp" => 38, "ArrowRight" => 39, "ArrowDown" => 40,
            _ => key.Length == 1 ? char.ToUpperInvariant(key[0]) : 0
        };
        evt.DefineOwnProperty("keyCode", PropertyDescriptor.Data(JsValue.From((double)keyCode)));
        evt.DefineOwnProperty("which", PropertyDescriptor.Data(JsValue.From((double)keyCode)));
        evt.DefineOwnProperty("shiftKey", PropertyDescriptor.Data(JsValue.From(shiftKey)));
        evt.DefineOwnProperty("ctrlKey", PropertyDescriptor.Data(JsValue.From(ctrlKey)));
        evt.DefineOwnProperty("altKey", PropertyDescriptor.Data(JsValue.From(altKey)));
        evt.DefineOwnProperty("metaKey", PropertyDescriptor.Data(JsValue.From(metaKey)));
        return DispatchHostEvent(GetWrapper(target), evt) &
            (_dedicatedJs?.DispatchKeyboardEvent(target, type, key, shiftKey, ctrlKey, altKey, metaKey, isComposing) ?? true);
    }

    private bool HasTrustedUserActivation => _trustedUserActivationDepth > 0;

    private void ShowInputPicker(string type)
    {
        var callback = _page.Browser?.Options.ShowInputPicker;
        if (callback is null) throw new JsException(Error("NotSupportedError", "Input picker is not available"));
        callback(type);
    }

    public void DispatchWindowEvent(string type, string? oldUrl = null, string? newUrl = null)
    {
        var evt = NewEvent(type, false, false);
        if (oldUrl is not null) evt.DefineOwnProperty("oldURL", PropertyDescriptor.Data(JsValue.From(oldUrl)));
        if (newUrl is not null) evt.DefineOwnProperty("newURL", PropertyDescriptor.Data(JsValue.From(newUrl)));
        if (type == "popstate") evt.DefineOwnProperty("state", PropertyDescriptor.Data(ReadHistoryState()));
        DispatchHostEvent(_window, evt);
        _dedicatedJs?.DispatchWindowEvent(type, oldUrl, newUrl);
    }

    public void PumpTasks()
    {
        ThrowIfRendererFailed();
        QueueGeometryObservation();
        _tasks.Pump();
        _dedicatedJs?.PumpTasks();
    }

    // Stable host hook: one explicit pump is one task-queue turn.
    public void PumpFrame() => PumpTasks();

    public bool HasPendingTasks => _tasks.HasPendingTasks || (_dedicatedJs?.HasPendingTasks ?? false);

    private bool PostTask(string source, Action action, HtmlScriptErrorKind kind = HtmlScriptErrorKind.Other) =>
        PostLoadingTask(source, () => Run(source, action, kind: kind));

    // Parser continuations must finish even when the script they invoke times out.
    private bool PostLoadingTask(string source, Action action)
    {
        if (_tasks.Post(source, action)) return true;
        if (!_page.Lifetime.IsCancellationRequested) TerminateRenderer("Page task queue limit exceeded.");
        return false;
    }

    private void TerminateRenderer(string reason, Exception? cause = null)
    {
        if (Renderer is not { } renderer || Volatile.Read(ref _rendererFailure) is not null) return;
        var failure = new RendererBudgetException(reason, cause);
        if (Interlocked.CompareExchange(ref _rendererFailure, failure, null) is not null) return;
        _loadCompletion?.TrySetException(failure);
        renderer.Abort();
    }

    private void ThrowIfRendererFailed()
    {
        if (Volatile.Read(ref _rendererFailure) is { } failure) throw new RendererBudgetException(failure.Message, failure.InnerException);
    }

    private sealed class RendererBudgetException(string reason, Exception? cause = null) : IOException(reason, cause);

    private void RunTask(string source, Action action)
    {
        if (_page.Lifetime.IsCancellationRequested) return;
        try
        {
            BeginIndependentCheckpoint();
            Run(source, action, guard: false);
            DrainJobs(source);
            _page.PublishChanges();
        }
        catch (RendererBudgetException)
        {
            // Abort already signaled the worker loop; do not let this callback escape the owner thread.
        }
        catch (OperationCanceledException) when (Renderer is not null && _page.Lifetime.IsCancellationRequested)
        {
        }
    }

    public void Dispose()
    {
        _dedicatedJs?.Dispose();
        _asyncModuleFallback?.Dispose();
        _languages = null;
        _tasks.Dispose();
        DisposeMutationObservers();
        _geometryObservers.Clear();
        _deferredImages.Clear();
        _loadingLazyImages.Clear();
        foreach (var worker in _blobWorkers.ToArray()) CloseWorker(worker);
        DisposeTimers();
        DisposeWasmInstances();
        _engine.Dispose();
    }

    private void BindNode()
    {
        Accessor(_nodePrototype, "textContent", receiver => NullableString(Node(receiver).TextContent), (receiver, value) =>
        {
            var node = Node(receiver);
            if (node is IDocument)
                return;
            var text = value.Type is JsType.Null ? "" : value.ToJsString();
            if (BrowserOptions is not null && text.Length != 0)
            {
                if (Renderer is not null && node.NodeType is not (NodeType.Element or NodeType.DocumentFragment))
                    CheckDomText(text, "Text");
                else
                {
                    var textNode = CreateText(text);
                    if (node.NodeType is NodeType.Element or NodeType.DocumentFragment) CheckInsert(node, textNode);
                }
            }
            var previous = CustomChildren(node);
            node.TextContent = text;
            ReactToTreeChange(previous);
            MarkDomDirty(node);
        });
        Accessor(_nodePrototype, "parentNode", receiver => Wrap(Node(receiver).Parent));
        Accessor(_nodePrototype, "parentElement", receiver => Wrap(Node(receiver).ParentElement));
        Method(_nodePrototype, "appendChild", 1, (receiver, args) =>
        {
            var parent = Node(receiver);
            var child = Node(Arg(args, 0));
            CheckInsert(parent, child);
            var previous = child.Parent;
            var changes = CustomCandidates(child);
            var result = parent.AppendChild(child);
            ReactToTreeChange(changes);
            MarkDomDirty(previous);
            MarkDomDirty(parent);
            return Wrap(result);
        });
        Method(_nodePrototype, "removeChild", 1, (receiver, args) =>
        {
            var result = Node(receiver).RemoveChild(Node(Arg(args, 0)));
            ReactToTreeChange(CustomCandidates(result));
            MarkDomDirty(Node(receiver));
            return Wrap(result);
        });
    }

    private void BindElement()
    {
        Constructor("Element", 0, _ => throw TypeError("Illegal constructor"), _elementPrototype);
        Accessor(_elementPrototype, "tagName", receiver => JsValue.From(Element(receiver).TagName));
        AttributeProperty("id", "id");
        AttributeProperty("className", "class");
        Method(_elementPrototype, "querySelector", 1, (receiver, args) => Wrap(Element(receiver).QuerySelector(Arg(args, 0).ToJsString())));
        Method(_elementPrototype, "getAttribute", 1, (receiver, args) =>
        {
            var element = Element(receiver);
            var name = Arg(args, 0).ToJsString();
            return NullableString(name.Equals("style", StringComparison.OrdinalIgnoreCase) ? AuthorStyle(element) : element.GetAttribute(name));
        });
        Method(_elementPrototype, "setAttribute", 2, (receiver, args) =>
        {
            var name = Arg(args, 0).ToJsString();
            var value = Arg(args, 1).ToJsString();
            if (Renderer is not null)
            {
                CheckDomText(name, "Attribute name");
                CheckDomText(value, "Attribute value");
            }
            var element = Element(receiver);
            if (name.Equals("style", StringComparison.OrdinalIgnoreCase))
            {
                SetStyle(element, value);
                return JsValue.Undefined;
            }
            element.SetAttribute(name, value);
            ResetCanvasDimension(element, name);
            if (element is IHtmlImageElement image)
            {
                if (name.Equals("src", StringComparison.OrdinalIgnoreCase)) UpdateImageSource(image);
                else if (name.Equals("loading", StringComparison.OrdinalIgnoreCase)) OnImageLoadingChanged(image);
            }
            MarkDomDirty(element, name);
            return JsValue.Undefined;
        });
        Method(_elementPrototype, "removeAttribute", 1, (receiver, args) =>
        {
            var element = Element(receiver);
            var name = Arg(args, 0).ToJsString();
            var existed = element.HasAttribute(name);
            element.RemoveAttribute(name);
            if (existed)
            {
                if (name.Equals("style", StringComparison.OrdinalIgnoreCase)) OnAuthorStyleSet(element, "");
                ResetCanvasDimension(element, name);
                if (element is IHtmlImageElement image)
                {
                    if (name.Equals("src", StringComparison.OrdinalIgnoreCase)) UpdateImageSource(image);
                    else if (name.Equals("loading", StringComparison.OrdinalIgnoreCase)) OnImageLoadingChanged(image);
                }
            }
            MarkDomDirty(element, name);
            return JsValue.Undefined;
        });
        Method(_elementPrototype, "remove", 0, (receiver, _) =>
        {
            var element = Element(receiver);
            if (element.Parent is { } parent)
            {
                parent.RemoveChild(element);
                ReactToTreeChange(CustomCandidates(element));
                MarkDomDirty(parent);
            }
            return JsValue.Undefined;
        });
    }

    private void AttributeProperty(string property, string attribute) =>
        Accessor(_elementPrototype, property, receiver => JsValue.From(Element(receiver).GetAttribute(attribute) ?? ""), (receiver, value) =>
        {
            var text = value.ToJsString();
            if (Renderer is not null) CheckDomText(text, "Attribute value");
            Element(receiver).SetAttribute(attribute, text);
            MarkDomDirty(Element(receiver), attribute);
        });

    private void BindDocument()
    {
        Accessor(_documentPrototype, "currentScript", e => Wrap(Document(e) == _page.Document ? _currentScript : null));
        Method(_documentPrototype, "write", 0, (e, args) => WriteDocument(Document(e), args, newline: false));
        Method(_documentPrototype, "writeln", 0, (e, args) => WriteDocument(Document(e), args, newline: true));
        Accessor(_documentPrototype, "body", receiver => Wrap(Document(receiver).Body));
        Accessor(_documentPrototype, "documentElement", receiver => Wrap(Document(receiver).DocumentElement));
        Accessor(_documentPrototype, "title", receiver => JsValue.From(Document(receiver).Title ?? ""), (receiver, value) =>
        {
            var text = value.ToJsString();
            if (Renderer is not null) CheckDomText(text, "Title");
            Document(receiver).Title = text;
            MarkDomDirty(Document(receiver));
        });
        Method(_documentPrototype, "getElementById", 1, (receiver, args) => Wrap(Document(receiver).GetElementById(Arg(args, 0).ToJsString())));
        Method(_documentPrototype, "querySelector", 1, (receiver, args) => Wrap(Document(receiver).QuerySelector(Arg(args, 0).ToJsString())));
        Method(_documentPrototype, "createElement", 1, (receiver, args) =>
        {
            var document = Document(receiver);
            var name = Arg(args, 0).ToJsString();
            return WrapCreatedElement(AccountNode(document is DetachedXmlDocument
                ? CreateNamespacedElement(document, document.ContentType == "application/xhtml+xml" ? "http://www.w3.org/1999/xhtml" : null, name)
                : document.CreateElement(name)));
        });
        Method(_documentPrototype, "createTextNode", 1, (receiver, args) => Wrap(CreateText(Arg(args, 0).ToJsString(), Document(receiver))));
        // 兼容旧式事件创建：接口名只影响类型归属，这里统一返回可 initEvent 的通用 Event。
        Method(_documentPrototype, "createEvent", 1, (_, _) =>
            JsValue.From(NewEvent("", bubbles: false, cancelable: false)));
    }

    private void BeginIndependentCheckpoint()
    {
        if (_checkpointActive || _activeScript.CanBeCanceled || _dispatchDepth != 0) return;
        _checkpointFailed = false;
        _asyncModuleFallback?.BeginIndependentCheckpoint();
    }

    private void DrainJobs(string source)
    {
        ThrowIfRendererFailed();
        if (_checkpointFailed || _checkpointActive || _budget.Failure is not null || _page.Lifetime.IsCancellationRequested) return;
        _checkpointActive = true;
        try
        {
            Exception? error;
            _insideJobDrain = true;
            try
            {
                error = Run($"{source} Promise jobs", () => { _engine.DrainJobs(); _projected?.DrainJobs(); },
                    kind: HtmlScriptErrorKind.PromiseCheckpoint);
            }
            finally { _insideJobDrain = false; }
            if (_page.Lifetime.IsCancellationRequested) return;
            _checkpointFailed = error is not null;
            if (error is not null)
            {
                // ShoneJs has already discarded the residual jobs from this failed checkpoint.
                // Do not immediately re-enter it from a loading continuation in the same turn.
                if (!JsDepthDiagnostic.IsDepthGuardFailure(error)) FailScriptLoading($"Promise checkpoint failed during {source}.", error);
                return;
            }
            _asyncModuleFallback?.DrainJobs(source);
            FlushMutationObservers(source);
            if (Renderer is { } renderer && !_page.Lifetime.IsCancellationRequested)
                Measure(_page.Document, renderer.Options.MaximumDocumentDepth, renderer.Options.MaximumDocumentNodes, includeRoot: true);
        }
        finally { _checkpointActive = false; }
    }

    private Exception? Run(string source, Action action, bool guard = true, HtmlScriptErrorKind kind = HtmlScriptErrorKind.Other)
    {
        ThrowIfRendererFailed();
        var nested = _activeScript.CanBeCanceled;
        try
        {
            if (_page.Lifetime.IsCancellationRequested) return null;
            if (guard && _budget.Failure is { } failure) return failure;
            if (!guard || Renderer is not null || nested) action();
            else RunWithDeadline(action);
        }
        catch (OperationCanceledException) when (_page.Lifetime.IsCancellationRequested)
        {
            return null;
        }
        catch (InvalidOperationException error) when (Renderer is not null && IsEngineBudgetError(error))
        {
            TerminateRenderer(error.Message, error);
            throw new RendererBudgetException(error.Message, error);
        }
        catch (Microsoft.ClearScript.ScriptInterruptedException) when (_page.Lifetime.IsCancellationRequested)
        {
            return null;
        }
        catch (Exception error) when ((error is TimeoutException or JsException or JsSyntaxException or InvalidOperationException or
            Microsoft.ClearScript.ScriptEngineException or Jaunt.JsCompileException or Jaunt.JsException or Jaunt.JsLimitExceededException) &&
            !(nested && _engine is HtmlJauntScriptHost { IsFaulted: true }) &&
            (!_insideJobDrain || kind == HtmlScriptErrorKind.PromiseCheckpoint || !JsDepthDiagnostic.IsDepthGuardFailure(error)))
        {
            // A terminal Jaunt fault belongs to the outer budget scope. Catching it in a
            // nested listener would let sibling listeners re-enter the broken engine.
            _report?.Invoke(new HtmlScriptError(source, error)
            {
                Kind = kind,
                ScriptStack = HtmlJauntScriptHost.GetDiagnosticStack(error),
                PostMessageReceiverCategory = HtmlJauntScriptHost.GetPostMessageReceiverCategory(error),
                IsBudgetExceeded = error is TimeoutException or Jaunt.JsLimitExceededException or Jaunt.JsCompileException { Code: "CompileTimeout" } ||
                    error is JsException { IsBudgetExceeded: true } ||
                    error is InvalidOperationException failure && IsEngineBudgetError(failure)
            });
            if (_budget.Failure is { } terminal) FailScriptLoading($"Script loading stopped during {source}.", terminal);
            return error;
        }
        ThrowIfRendererFailed();
        return null;
    }

    private void FailScriptLoading(string message, Exception cause)
    {
        var completion = (_primary ?? this)._loadCompletion;
        if (_page.Lifetime.IsCancellationRequested || completion is not { Task.IsCompleted: false }) return;
        _budget.Failure ??= cause;
        completion.TrySetException(new InvalidOperationException(message, cause));
    }

    private void RunWithDeadline(Action action)
    {
        var loading = _readyState != "complete";
        var pageLimit = loading && _budget.Remaining <= _options.ScriptTimeout;
        var limit = pageLimit ? _budget.Remaining : _options.ScriptTimeout;
        if (limit <= TimeSpan.Zero)
            throw (_budget.Failure = new TimeoutException("Page script time budget exceeded."));
        using var deadline = CancellationTokenSource.CreateLinkedTokenSource(_page.Lifetime);
        _activeScript = deadline.Token;
        var start = System.Diagnostics.Stopwatch.GetTimestamp();
        try
        {
            deadline.CancelAfter(limit);
            _engine.RunWithCancellation(action, _activeScript);
            _activeScript.ThrowIfCancellationRequested();
        }
        catch (Exception error) when (!_page.Lifetime.IsCancellationRequested && (deadline.IsCancellationRequested ||
            error is Jaunt.JsLimitExceededException { Kind: Jaunt.JsLimitKind.Timeout } or Jaunt.JsCompileException { Code: "CompileTimeout" }))
        {
            var timeout = new TimeoutException(pageLimit ? "Page script time budget exceeded." : "Script execution time budget exceeded.", error);
            if (_engine is HtmlJauntScriptHost { IsFaulted: true }) StopFaultedRealm(timeout);
            else if (pageLimit) _budget.Failure = timeout;
            throw timeout;
        }
        catch (Exception error) when (_engine is HtmlJauntScriptHost { IsFaulted: true })
        {
            StopFaultedRealm(error);
            throw;
        }
        finally
        {
            _activeScript = default;
            if (loading)
            {
                _budget.Remaining -= System.Diagnostics.Stopwatch.GetElapsedTime(start);
            }
        }
    }

    private void StopFaultedRealm(Exception cause)
    {
        // Jaunt cannot resume after a hard limit. Keep the rendered DOM and original
        // diagnostic, and let parser/resource bookkeeping finish without running JS.
        _budget.Failure ??= cause;
        DisposeTimers();
        _geometryObservers.Clear();
        DisposeMutationObservers();
    }

    private static bool IsEngineBudgetError(InvalidOperationException error) => error is not JsException && error.Message is
        "Execution limit exceeded" or "Execution step limit exceeded" or "Execution nesting limit exceeded" or "Call depth limit exceeded" or
        "Microtask queue limit exceeded" or "Promise reaction limit exceeded" or "Source length limit exceeded" or "Page task queue limit exceeded.";

    private NodeObject GetWrapper(INode node) => _wrappers.GetValue(node, CreateWrapper);

    private NodeObject CreateWrapper(INode node)
    {
        NodeObject wrapper = node is IHtmlFormElement or (IDocument and not DetachedXmlDocument)
            ? new NamedNodeObject(this, node) : new NodeObject(node);
        wrapper.Prototype = node switch
        {
            DetachedXmlDocument => _xmlDocumentPrototype,
            IDocument => _documentPrototype,
            IDocumentType => _documentTypePrototype,
            IElement element when HtmlCanvas.IsCanvas(element) => _canvasPrototype,
            IHtmlImageElement => _imagePrototype,
            IElement element when element.NamespaceUri == "http://www.w3.org/1999/xhtml" => GetHtmlElementPrototype(element),
            IElement { NamespaceUri: SvgNamespace } svg => SvgPrototype(svg.LocalName),
            IElement => _elementPrototype,
            IShadowRoot => _shadowRootPrototype,
            IDocumentFragment => _fragmentPrototype,
            IText => _textPrototype,
            IComment => _commentPrototype,
            IAttr => _attrPrototype,
            _ => _nodePrototype
        };
        return wrapper;
    }

    private JsValue Wrap(INode? node) => node is null ? JsValue.Null : JsValue.From(GetWrapper(node));
    private static INode Node(JsValue receiver) => (receiver.Data as NodeObject)?.Node ?? throw TypeError("Expected a DOM node");
    private static IElement Element(JsValue receiver) => Node(receiver) as IElement ?? throw TypeError("Expected an element");
    private static IDocument Document(JsValue receiver) => Node(receiver) as IDocument ?? throw TypeError("Expected a document");
    private static JsException TypeError(string message) => new(JsValue.From(new JsError("TypeError", message)));
    private static JsValue Arg(JsValue[] args, int index) => index < args.Length ? args[index] : JsValue.Undefined;
    private static JsValue NullableString(string? value) => value is null ? JsValue.Null : JsValue.From(value);

    private void Method(JsObject target, string name, int arity, Func<JsValue, JsValue[], JsValue> call) =>
        target.DefineOwnProperty(name, PropertyDescriptor.Data(HostFunction(call, arity), writable: true, configurable: true));

    private void Accessor(JsObject target, string name, Func<JsValue, JsValue> get, Action<JsValue, JsValue>? set = null, bool configurable = false) =>
        target.DefineOwnProperty(name, PropertyDescriptor.Accessor(
            HostFunction((receiver, _) => get(receiver), 0),
            set is null ? null : HostFunction((receiver, args) =>
            {
                set(receiver, Arg(args, 0));
                return JsValue.Undefined;
            }, 1), configurable: configurable));

    private JsValue HostFunction(Func<JsValue, JsValue[], JsValue> call, int arity) =>
        JsValue.From(new JsFunction((receiver, args) =>
        {
            try
            {
                return call(receiver, args);
            }
            catch (DomException error)
            {
                throw TypeError(error.Message);
            }
        }, arity) { Prototype = _functionPrototype });

    internal class NodeObject(INode node) : JsObject
    {
        public INode Node { get; } = node;
        public override string? HostObjectTag => Node switch
        {
            IHtmlElement element when element.LocalName is "meter" or "progress" or "output" or "datalist" or "template" or
                "slot" or "picture" or "track" or "source" or "search" or "menu" or "hgroup" or "mark" or "time" or "ruby" or "wbr" =>
                Prototype?.Get("constructor").Data is JsFunction known && known.Get("name").Data is string { Length: > 0 } knownName ? knownName : "HTMLElement",
            IHtmlUnknownElement unknown when unknown.LocalName.Contains('-') => "HTMLElement",
            IHtmlUnknownElement => "HTMLUnknownElement",
            IHtmlElement => Prototype?.Get("constructor").Data is JsFunction constructor && constructor.Get("name").Data is string { Length: > 0 } name
                ? name : "HTMLElement",
            IShadowRoot => "ShadowRoot",
            IDocumentFragment => "DocumentFragment",
            IText => "Text",
            IComment => "Comment",
            IAttr => "Attr",
            DetachedXmlDocument => "XMLDocument",
            IDocument => "Document",
            IDocumentType => "DocumentType",
            _ => null
        };
    }
}
