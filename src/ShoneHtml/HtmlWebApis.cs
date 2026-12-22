using AngleSharp.Dom;
using ShoneJs.Runtime;

namespace ShoneHtml;

internal sealed partial class HtmlScriptHost
{
    private readonly Dictionary<int, Timer> _timers = [];
    private int _nextTimer;
    private bool _timersDisposed;

    private void BindWebApis()
    {
        BindEnvironment();
        BindEvent();
        BindNavigation();
        if (_projected is null) BindDynamicFunction();
        else ShoneJs.Runtime.Builtins.TextCodecBuiltins.Install(_engine.SetGlobal, _engine.Prototype("Object"),
            _engine.Prototype("Uint8Array"), _engine.Prototype("ArrayBuffer"), _projected);
        BindUrl();
        BindStreams();
        BindCompressionStreams();
        BindFetch();
        BindJauntWebAssembly();
        BindScheduling();
        BindCompatibilityApis();
        Global("setTimeout", 2, (_, args) => ScheduleTimer(args, repeat: false));
        Global("setInterval", 2, (_, args) => ScheduleTimer(args, repeat: true));
        Global("clearTimeout", 1, (_, args) => { ClearTimer((int)Arg(args, 0).ToNumber()); return JsValue.Undefined; });
        Global("clearInterval", 1, (_, args) => { ClearTimer((int)Arg(args, 0).ToNumber()); return JsValue.Undefined; });
        if (_engine is not HtmlJauntScriptHost)
            Global("queueMicrotask", 1, (_, args) =>
            {
                if (Arg(args, 0).Data is not JsFunction callback) throw TypeError("Expected a function");
                _engine.EnqueueMicrotask(() => Run("queueMicrotask", () => _engine.Invoke(callback, JsValue.Undefined, [])));
                return JsValue.Undefined;
            });
    }

    private void BindEnvironment()
    {
        // This host has no modal dialog UI. Use the browser's suppressed-dialog results.
        Global("alert", 0, (_, _) => JsValue.Undefined);
        Global("confirm", 0, (_, _) => JsValue.From(false));
        Global("prompt", 0, (_, _) => JsValue.Null);
        // Each script host represents a single top-level browsing context.
        foreach (var name in new[] { "self", "top", "parent", "frames" })
            Accessor(_window, name, _ => JsValue.From(_window));
        Accessor(_window, "length", _ => JsValue.From((double)Names(_page.Document).Frames.Count));
        Accessor(_window, "frameElement", _ => JsValue.Null);
        var windowName = string.Empty;
        _window.DefineOwnProperty("name", PropertyDescriptor.Accessor(
            HostFunction((_, _) => JsValue.From(windowName), 0),
            HostFunction((_, args) =>
            {
                windowName = Arg(args, 0).ToJsString();
                return JsValue.Undefined;
            }, 1), enumerable: true, configurable: true));
        Accessor(_window, "event", _ => _currentEvent, configurable: true);
        Accessor(_window, "opener", _ => JsValue.Null);
        Accessor(_window, "closed", _ => JsValue.From(_page.Lifetime.IsCancellationRequested));

        Accessor(_documentPrototype, "visibilityState", e => JsValue.From(Document(e) == _page.Document ? "visible" : "hidden"));
        Accessor(_documentPrototype, "compatMode", e => JsValue.From(Document(e).CompatMode));
        Accessor(_documentPrototype, "contentType", e => JsValue.From(Document(e).ContentType));
        foreach (var name in new[] { "characterSet", "charset", "inputEncoding" })
            Accessor(_documentPrototype, name, e => JsValue.From(Document(e).CharacterSet.ToUpperInvariant()));

        // Match the Accept-Language preferences in HtmlResources, not the machine's locale.
        var languages = NewArray();
        foreach (var language in new[] { "zh-CN", "zh", "en" })
            languages.DefineOwnProperty(languages.Length.ToString(System.Globalization.CultureInfo.InvariantCulture),
                PropertyDescriptor.Data(JsValue.From(language), enumerable: true));
        languages.DefineOwnProperty("length", new PropertyDescriptor { Writable = false });
        languages.PreventExtensions();
        var navigator = NewObject();
        var ua = _page.Browser?.Options.UserAgent ?? HtmlBrowser.DefaultUserAgent;
        var chrome = System.Text.RegularExpressions.Regex.Match(ua, @"Chrome/(?<full>(?<major>[0-9]+)(?:\.[0-9]+)*)");
        Accessor(navigator, "userAgent", _ => JsValue.From(ua));
        Accessor(navigator, "platform", _ => JsValue.From(HtmlBrowser.Platform));
        // NavigatorID's legacy string fields are read directly by older scripts.
        var appVersion = ua.StartsWith("Mozilla/", StringComparison.Ordinal) ? ua[8..] : ua;
        Accessor(navigator, "appVersion", _ => JsValue.From(appVersion));
        Accessor(navigator, "appCodeName", _ => JsValue.From("Mozilla"));
        Accessor(navigator, "appName", _ => JsValue.From("Netscape"));
        Accessor(navigator, "product", _ => JsValue.From("Gecko"));
        Accessor(navigator, "productSub", _ => JsValue.From(chrome.Success ? "20030107" : "20100101"));
        Accessor(navigator, "vendor", _ => JsValue.From(chrome.Success ? "Google Inc." : ""));
        Accessor(navigator, "vendorSub", _ => JsValue.From(""));
        var userAgentData = NewObject();
        // Both client hints describe the same brands; only the version precision differs.
        JsArray BrandList(string version)
        {
            var list = NewArray();
            void AddBrand(string name)
            {
                var brand = NewObject();
                brand.DefineOwnProperty("brand", PropertyDescriptor.Data(JsValue.From(name), enumerable: true));
                brand.DefineOwnProperty("version", PropertyDescriptor.Data(JsValue.From(version), enumerable: true));
                list.Add(JsValue.From(brand));
            }
            AddBrand("Chromium");
            if (chrome.Success) AddBrand("Google Chrome");
            return list;
        }
        var brands = BrandList(chrome.Success ? chrome.Groups["major"].Value : "1");
        Accessor(userAgentData, "brands", _ => JsValue.From(brands));
        Accessor(userAgentData, "mobile", _ => JsValue.From(false));
        Accessor(userAgentData, "platform", _ => JsValue.From(OperatingSystem.IsWindows() ? "Windows" : OperatingSystem.IsMacOS() ? "macOS" : "Linux"));
        Method(userAgentData, "getHighEntropyValues", 1, (receiver, args) =>
        {
            var result = NewObject();
            void SetHint(string name, JsValue value) => result.DefineOwnProperty(name,
                PropertyDescriptor.Data(value, writable: true, enumerable: true, configurable: true));
            SetHint("brands", JsValue.From(brands));
            SetHint("mobile", JsValue.From(false));
            SetHint("platform", userAgentData.Get("platform"));
            SetHint("platformVersion", JsValue.From("10.0"));
            SetHint("architecture", JsValue.From("x86"));
            SetHint("bitness", JsValue.From("64"));
            if (ReadStringArray(Arg(args, 0))?.Contains("fullVersionList") == true)
                SetHint("fullVersionList", JsValue.From(BrandList(chrome.Success ? chrome.Groups["full"].Value : "1.0.0.0")));
            var promise = _engine.CreatePromise(out var resolve, out _);
            resolve(JsValue.From(result));
            return promise;
        });
        Accessor(navigator, "userAgentData", _ => JsValue.From(userAgentData));
        Accessor(navigator, "language", _ => languages.Get("0"));
        Accessor(navigator, "languages", _ => JsValue.From(languages));
        Accessor(navigator, "cookieEnabled", _ => JsValue.From(_page.Browser is not null && _page.Address is { Scheme: "http" or "https" }));
        Method(navigator, "javaEnabled", 0, (_, _) => JsValue.From(false));
        Accessor(navigator, "maxTouchPoints", _ => JsValue.From(0d));
        Accessor(_window, "navigator", _ => JsValue.From(navigator));

        // Offscreen hosts can provide a viewport without a physical display.
        HtmlDisplayMetrics Metrics()
        {
            if (_page.Browser?.Options.GetDisplayMetrics?.Invoke() is { } display) return display;
            var viewport = _page.GetLayoutMetrics();
            return new((int)Math.Min(int.MaxValue, viewport.Width), (int)Math.Min(int.MaxValue, viewport.Height), 1);
        }
        var screen = NewEventTarget();
        // The host supplies display dimensions but no separate work area.
        foreach (var name in new[] { "width", "availWidth" })
            Accessor(screen, name, _ => JsValue.From((double)Math.Max(0, Metrics().Width)));
        foreach (var name in new[] { "height", "availHeight" })
            Accessor(screen, name, _ => JsValue.From((double)Math.Max(0, Metrics().Height)));
        Accessor(_window, "screen", _ => JsValue.From(screen));
        Accessor(_window, "innerWidth", _ => JsValue.From(_page.GetLayoutMetrics().Width));
        Accessor(_window, "innerHeight", _ => JsValue.From(_page.GetLayoutMetrics().Height));
        Accessor(_window, "outerWidth", _ => JsValue.From(_page.GetLayoutMetrics().Width));
        Accessor(_window, "outerHeight", _ => JsValue.From(_page.GetLayoutMetrics().Height));
        Accessor(_window, "scrollX", _ => JsValue.From(_page.GetLayoutMetrics().ScrollX));
        Accessor(_window, "scrollY", _ => JsValue.From(_page.GetLayoutMetrics().ScrollY));
        Accessor(_window, "pageXOffset", _ => JsValue.From(_page.GetLayoutMetrics().ScrollX));
        Accessor(_window, "pageYOffset", _ => JsValue.From(_page.GetLayoutMetrics().ScrollY));
        Method(_window, "scrollTo", 0, (_, args) => Scroll(args, relative: false));
        _window.DefineOwnProperty("scroll", _window.GetOwnProperty("scrollTo")!);
        Method(_window, "scrollBy", 0, (_, args) => Scroll(args, relative: true));
        Accessor(_window, "devicePixelRatio", _ => JsValue.From(_page.DevicePixelRatio));

        var css = NewObject();
        Method(css, "supports", 1, (_, args) =>
        {
            if (args.Length == 0) throw TypeError("CSS.supports requires at least one argument");
            var subject = args[0].ToJsString();
            var value = args.Length >= 2 ? args[1].ToJsString() : null;
            if (HtmlCssSupport.TrySupports(subject, value) is { } supported)
                return JsValue.From(supported);
            return JsValue.From(value is not null
                ? HtmlStyles.SupportsDeclaration(subject, value)
                : HtmlStyles.SupportsCondition(subject));
        });
        _engine.SetGlobal("CSS", JsValue.From(css));
        Global("getComputedStyle", 1, (_, args) =>
        {
            if (Arg(args, 0).Data is not NodeObject node || node.Node is not IElement element)
                throw TypeError("Expected an element");
            return JsValue.From(ComputedStyleObject(element));
        });
    }

    private JsValue Scroll(JsValue[] args, bool relative, IElement? element = null)
    {
        var current = element is null ? _page.GetLayoutMetrics() : ScrollElementMetrics(element);
        var options = Arg(args, 0).Data as JsObject;
        double Coordinate(string name, int index, double offset)
        {
            var value = options?.Get(name) ?? Arg(args, index);
            if (value.Type == JsType.Undefined) return offset;
            var number = value.ToNumber();
            if (!double.IsFinite(number)) return offset;
            return relative ? offset + number : number;
        }
        var x = Coordinate("left", 0, current.ScrollX);
        var y = Coordinate("top", 1, current.ScrollY);
        if (element is null) SetPageScroll(x, y);
        else SetElementScroll(element, x, y);
        return JsValue.Undefined;
    }

    private JsObject ComputedStyleObject(IElement element)
    {
        var values = _page.GetScriptStyle(element);
        var revision = _page.StyleRevision;
        IReadOnlyDictionary<string, string> Current()
        {
            if (revision != _page.StyleRevision)
            {
                values = _page.GetScriptStyle(element);
                revision = _page.StyleRevision;
            }
            return values;
        }
        JsValue Read(string name) => JsValue.From(Current().GetValueOrDefault(name, ""));
        // Keep the original property names even when a live read refreshes the values.
        var initial = values;
        if (_engine is HtmlJauntScriptHost)
            return new DeferredComputedStyle(initial, Read, Bind) { Prototype = _engine.Prototype("Object") };
        var result = NewObject();
        Bind(result);
        return result;

        void Bind(JsObject result)
        {
            foreach (var key in initial.Keys)
            {
                var name = key.Trim().ToLowerInvariant();
                if (name.Length == 0) continue;
                Accessor(result, name, _ => Read(name));
                var camel = string.Concat(name.Split('-').Select((part, index) => index == 0 ? part : part.Length == 0 ? "" : char.ToUpperInvariant(part[0]) + part[1..]));
                if (camel != name) Accessor(result, camel, _ => Read(name));
            }
            Method(result, "getPropertyValue", 1, (_, args) => Read(Arg(args, 0).ToJsString()));
            Method(result, "getPropertyPriority", 1, (_, _) => JsValue.From(""));
            Method(result, "item", 1, (_, args) =>
            {
                var index = (int)Arg(args, 0).ToNumber();
                var current = Current();
                return index >= 0 && index < current.Count ? JsValue.From(current.Keys.ElementAt(index)) : JsValue.From("");
            });
            Accessor(result, "length", _ => JsValue.From((double)Current().Count));
        }
    }

    // A fresh weakly projected record, not an ILiveScriptObject (those keep stable wrappers).
    internal sealed class DeferredComputedStyle(IReadOnlyDictionary<string, string> initial,
        Func<string, JsValue> read, Action<JsObject> bind) : JsObject
    {
        public override JsValue Get(string key, JsValue receiver)
        {
            if (key.Length != 0 && key == key.Trim())
            {
                if (initial.ContainsKey(key) && key == key.ToLowerInvariant()) return read(key);
                if (char.IsAsciiLetterLower(key[0]) && !key.Contains('-'))
                {
                    var property = Keb(key);
                    if (initial.ContainsKey(property)) return read(property);
                }
            }
            return base.Get(key, receiver);
        }

        private void EnsureBound()
        {
            if (_bound) return;
            bind(this);
            _bound = true;
        }

        private bool _bound;
        public override PropertyDescriptor? GetOwnProperty(string key)
        {
            EnsureBound();
            return base.GetOwnProperty(key);
        }

        public override IEnumerable<string> OwnPropertyKeys()
        {
            EnsureBound();
            return base.OwnPropertyKeys();
        }
    }

    private void Global(string name, int arity, Func<JsValue, JsValue[], JsValue> call) => _engine.SetGlobal(name, HostFunction(call, arity));

    private void Constructor(string name, int arity, Func<JsValue[], JsValue> create, JsObject? prototype = null, bool callable = false,
        Func<JsValue[], JsFunction, JsValue>? constructWithTarget = null)
    {
        JsValue Call(JsValue _, JsValue[] args) => callable ? create(args) : throw TypeError($"Use new {name}()");
        var function = constructWithTarget is null ? new JsFunction(Call, arity, create) : new JsFunction(Call, arity, constructWithTarget);
        function.Prototype = _functionPrototype;
        function.DefineOwnProperty("name", PropertyDescriptor.Data(JsValue.From(name), configurable: true));
        if (prototype is not null)
        {
            function.DefineOwnProperty("prototype", PropertyDescriptor.Data(JsValue.From(prototype)));
            prototype.DefineOwnProperty("constructor", PropertyDescriptor.Data(JsValue.From(function), writable: true, configurable: true));
        }
        _projected?.RegisterConstructor(function, create);
        _engine.SetGlobal(name, JsValue.From(function));
    }

    private readonly Dictionary<int, BlobWorker> _workerTimerOwners = [];

    private JsValue ScheduleTimer(JsValue[] args, bool repeat, BlobWorker? worker = null)
    {
        var callback = Arg(args, 0).Data as JsFunction;
        var source = callback is null && IsTrustedInProcess ? Arg(args, 0).Data as string : null;
        if (callback is null && source is null) throw TypeError("Timer callbacks must be functions");
        var number = Arg(args, 1).ToNumber();
        var milliseconds = double.IsFinite(number) ? (int)Math.Clamp(number, 1, int.MaxValue) : 1;
        var arguments = args.Length > 2 ? args[2..] : [];
        lock (_timers)
        {
            if (_timersDisposed || _page.Lifetime.IsCancellationRequested) return JsValue.From(0d);
            if (_timers.Count + _frameCallbacks.Count >= _options.MaximumTimers) throw BudgetError("Page timer limit exceeded");
            var id = ++_nextTimer;
            var taskSource = worker is not null ? "Worker setTimeout" : repeat ? "setInterval" : "setTimeout";
            var timer = new Timer(_ =>
            {
                if (!PostTask(taskSource, () =>
                {
                    lock (_timers) if (!_timers.ContainsKey(id)) return;
                    if (!repeat) ClearTimer(id, worker);
                    try
                    {
                        if (callback is not null) _engine.Invoke(callback, JsValue.From(_window), arguments);
                        else _engine.Execute(repeat ? "setInterval" : "setTimeout", source!);
                    }
                    finally
                    {
                        if (repeat) lock (_timers)
                            if (_timers.TryGetValue(id, out var active)) active.Change(milliseconds, Timeout.Infinite);
                    }
                })) ClearTimer(id, worker);
            });
            _timers.Add(id, timer);
            if (worker is not null) _workerTimerOwners.Add(id, worker);
            timer.Change(milliseconds, Timeout.Infinite);
            return JsValue.From((double)id);
        }
    }

    private void ClearTimer(int id, BlobWorker? worker = null)
    {
        lock (_timers)
        {
            if (_workerTimerOwners.GetValueOrDefault(id) != worker) return;
            _workerTimerOwners.Remove(id);
            if (_timers.Remove(id, out var active)) active.Dispose();
        }
    }

    private void DisposeTimers()
    {
        lock (_timers)
        {
            _timersDisposed = true;
            _frameTimer?.Dispose();
            _frameCallbacks.Clear();
            foreach (var timer in _timers.Values) timer.Dispose();
            _timers.Clear();
            _workerTimerOwners.Clear();
        }
    }

    private void BindNavigation()
    {
        var location = NewObject();
        var browser = _page.Browser;
        var renderer = Renderer;
        Uri Current() => _page.Address ?? new Uri("about:blank");
        void Navigate(string text, bool replace = false)
        {
            if (renderer is null && browser is null) return;
            if ((renderer is not null && text.Length > 8192) || !Uri.TryCreate(Current(), text, out var url) || !HtmlResources.IsHttpAddress(url))
                throw TypeError("Invalid navigation URL");
            if (renderer is not null)
            {
                if (url.AbsoluteUri.Length > 8192) throw TypeError("Invalid navigation URL");
                renderer.Navigate(new(url.AbsoluteUri, "GET", Replace: replace));
            }
            else _ = replace ? browser!.NavigateReplacingAsync(url) : browser!.NavigateAsync(url);
        }
        Method(_window, "open", 0, (_, args) =>
        {
            var text = Arg(args, 0).Type == JsType.Undefined ? "" : args[0].ToJsString().Trim();
            var target = Arg(args, 1).Type == JsType.Undefined ? "_blank" : args[1].ToJsString();
            var features = Arg(args, 2).Type == JsType.Undefined ? "" : args[2].ToJsString();
            if (target.Length == 0) target = "_blank";
            var current = HtmlPage.IsCurrentWindowTarget(target) ||
                (!target.Equals("_blank", StringComparison.OrdinalIgnoreCase) && target == _window.Get("name").ToJsString());
            if (text.Length == 0 && current) return JsValue.From(_window);
            if (renderer is not null && text.Length > 8192) return JsValue.Null;
            var address = text.Length == 0 || text.Equals("about:blank", StringComparison.OrdinalIgnoreCase)
                ? new Uri("about:blank") : _page.ResolveAddress(text);
            if (address is null) return JsValue.Null;
            if (current)
            {
                if (address.Scheme == "about")
                {
                    // Loading local HTML may complete synchronously. Don't dispose this realm mid-call.
                    browser?.Context.Post(state =>
                    {
                        if (!_page.Lifetime.IsCancellationRequested) browser.LoadHtmlAsync("");
                    }, null);
                }
                else Navigate(address.AbsoluteUri);
                return JsValue.From(_window);
            }
            // A separate host window never exposes its document or opener to the calling realm.
            if (HasTrustedUserActivation && !_openedWindowDuringActivation && renderer is null &&
                !_page.Lifetime.IsCancellationRequested && browser?.Options.OpenWindow is { } openWindow)
            {
                _openedWindowDuringActivation = true;
                openWindow(new(address, target, features));
            }
            return JsValue.Null;
        });
        foreach (var name in UrlParts)
        {
            Accessor(location, name, _ => JsValue.From(UrlPart(Current(), name)), name is "origin" or "username" or "password" ? null : (_, value) =>
            {
                if (name == "href") Navigate(value.ToJsString());
                else if (ChangeUrl(Current(), name, value.ToJsString()) is { } updated && updated.AbsoluteUri != Current().AbsoluteUri)
                    Navigate(updated.AbsoluteUri);
            });
        }
        Method(location, "assign", 1, (_, a) => { Navigate(Arg(a, 0).ToJsString()); return JsValue.Undefined; });
        Method(location, "replace", 1, (_, a) => { Navigate(Arg(a, 0).ToJsString(), true); return JsValue.Undefined; });
        if (renderer is null)
            Method(location, "reload", 0, (_, _) => { if (browser is not null) _ = browser.RefreshAsync(); return JsValue.Undefined; });
        Method(location, "toString", 0, (_, _) => JsValue.From(Current().AbsoluteUri));
        Accessor(_window, "location", _ => JsValue.From(location), (_, value) => Navigate(value.ToJsString()));
        Accessor(_documentPrototype, "location", e => Document(e) == _page.Document ? JsValue.From(location) : JsValue.Null,
            (e, value) => { if (Document(e) == _page.Document) Navigate(value.ToJsString()); });
        Accessor(_window, "origin", _ => JsValue.From(UrlPart(Current(), "origin")));
        Accessor(_documentPrototype, "documentURI", e => JsValue.From(DocumentUrl(Document(e))));
        Accessor(_documentPrototype, "domain", _ => JsValue.From(Current().IdnHost));

        // Session history belongs to the browser, not to the renderer document.
        if (renderer is not null) return;
        var history = NewObject();
        Accessor(history, "length", _ => JsValue.From((double)(browser?.HistoryLength ?? 1)));
        Accessor(history, "state", _ => ReadHistoryState());
        Method(history, "back", 0, (_, _) => { if (browser is not null) _ = browser.GoAsync(-1); return JsValue.Undefined; });
        Method(history, "forward", 0, (_, _) => { if (browser is not null) _ = browser.GoAsync(1); return JsValue.Undefined; });
        Method(history, "go", 0, (receiver, a) => { if (browser is not null) _ = browser.GoAsync(Arg(a, 0).Type == JsType.Undefined ? 0 : (int)Arg(a, 0).ToNumber()); return JsValue.Undefined; });
        foreach (var replace in new[] { false, true })
        {
            Method(history, replace ? "replaceState" : "pushState", 2, (_, a) =>
            {
                if (browser is null) return JsValue.Undefined;
                var address = Current();
                if (a.Length > 2 && a[2].Type is not (JsType.Null or JsType.Undefined) && a[2].ToJsString() is { Length: > 0 } text)
                {
                    if (!Uri.TryCreate(_page.BaseAddress, text, out var next) || !HtmlResources.IsHttpAddress(next) || !HtmlResources.SameOrigin(address, next))
                        throw new JsException(Error("SecurityError", "History URLs must be same-origin"));
                    address = next;
                }
                var state = Json("stringify", Arg(a, 0));
                if (state.Type == JsType.String && state.ToJsString().Length > 262144) throw TypeError("History state exceeds page limit");
                browser.SetHistoryAddress(_page, address, replace, state.Type == JsType.String ? state.ToJsString() : null);
                return JsValue.Undefined;
            });
        }
        _engine.SetGlobal("history", JsValue.From(history));
    }

    private JsValue ReadHistoryState() => _page.Browser?.HistoryState is string json ? Json("parse", JsValue.From(json)) : JsValue.Null;

    private JsValue Json(string operation, JsValue input) => _jsonMethods[operation].Call(input);
    private readonly Dictionary<string, JsFunction> _jsonMethods = new(StringComparer.Ordinal);

    private static JsValue Error(string name, string message) => JsValue.From(new JsError(name, message));
}
