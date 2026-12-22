using System.Diagnostics;
using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using ShoneJs.Runtime.Builtins;
using AngleSharp.Dom;
using ShoneJs.Runtime;

namespace ShoneHtml;

/// <summary>Low-risk browser capability surface used by feature detection pages.</summary>
internal sealed partial class HtmlScriptHost
{
    private void BindCompatibilityApis()
    {
        BindElementCapabilityMethods();
        BindDomCapabilityMethods();
        BindObserverConstructors();
        BindDataConstructors();
        BindFontFaceSet();
        BindMediaConstructors();
        BindAnimations();
        BindDomExceptionAndPlugins();
        BindMessagingConstructors();
        BindPerformanceAndEnvironment();
        BindStorageAndCrypto();
        BindBase64();
        BindEventAndMediaConstructors();
        BindMatchMedia();
        BindUrlObjectUrls();
        BindConsole();
    }

    private void BindConsole()
    {
        var console = NewObject();
        foreach (var name in new[] { "log", "info", "debug", "warn", "error", "dir", "table", "trace", "group", "groupCollapsed", "groupEnd", "clear", "count", "countReset", "time", "timeEnd", "timeLog", "assert" })
            Method(console, name, 0, (_, args) =>
            {
                if (name is "log" or "info" or "warn" or "error")
                    _options.OnConsoleOutput?.Invoke(name, string.Join(" ", args.Select(value => value.Data is JsError error
                        ? $"{error.Name}: {error.Message}" : value.ToJsString())));
                return JsValue.Undefined;
            });
        Accessor(console, "memory", _ => JsValue.From(NewObject()));
        _engine.SetGlobal("console", JsValue.From(console));
    }

    private void WarnConsole(string message)
    {
        // The default JS console is silent; keep host diagnostics visible to the debugger too.
        Trace.TraceWarning(message);
        try
        {
            var console = ReadScriptProperty(_window, "console");
            if (console.Data is JsObject target && ReadScriptProperty(target, "warn").Data is JsFunction warn)
                _engine.Invoke(warn, console, [JsValue.From(message)]);
        }
        catch (Exception ex) when (ex is JsException or Microsoft.ClearScript.ScriptEngineException)
        {
            // A page-provided console hook must not break feature detection.
        }
    }

    private void BindElementCapabilityMethods()
    {
        Method(_elementPrototype, "checkVisibility", 0, (e, _) => JsValue.From(IsVisible(Element(e))));
        Method(_elementPrototype, "scrollIntoView", 0, (_, _) => JsValue.Undefined);
        Method(_elementPrototype, "requestPointerLock", 0, (_, _) => JsValue.Undefined);
        Method(_elementPrototype, "requestFullscreen", 0, (_, _) => throw new JsException(Error("NotAllowedError", "Fullscreen requires a user gesture")));
        Method(_elementPrototype, "setPointerCapture", 1, (_, _) => JsValue.Undefined);
        Method(_documentPrototype, "exitPointerLock", 0, (_, _) => JsValue.Undefined);
        Method(_elementPrototype, "getHTML", 0, (e, _) => JsValue.From(Element(e).InnerHtml));
        Method(_elementPrototype, "setHTML", 1, (_, _) => throw new JsException(Error("NotSupportedError", "Sanitizer API is not available")));

        Accessor(_documentPrototype, "hidden", e => JsValue.From(Document(e) != _page.Document));
        _documentPrototype.DefineOwnProperty("prerendering", PropertyDescriptor.Data(JsValue.From(false), configurable: true));
        _documentPrototype.DefineOwnProperty("pictureInPictureEnabled", PropertyDescriptor.Data(JsValue.From(false), configurable: true));
        _window.DefineOwnProperty("documentPictureInPicture", PropertyDescriptor.Data(JsValue.From(NewObject()), configurable: true));
        foreach (var name in new[] { "onpageshow", "onfreeze", "onresume" })
        {
            _window.DefineOwnProperty(name, PropertyDescriptor.Data(JsValue.Null, writable: true, configurable: true));
            _documentPrototype.DefineOwnProperty(name, PropertyDescriptor.Data(JsValue.Null, writable: true, configurable: true));
        }
        _window.DefineOwnProperty("isSecureContext", PropertyDescriptor.Data(JsValue.From(_page.Address?.Scheme is "https"), writable: false, enumerable: true, configurable: true));
    }

    private void BindDomCapabilityMethods()
    {
        Global("getSelection", 0, (_, _) => JsValue.From(NewObject()));
        Method(_documentPrototype, "evaluate", 1, (_, _) => throw new JsException(Error("NotSupportedError", "XPath is not available")));
        Constructor("Selection", 0, _ => JsValue.From(NewObject()), NewObject());
        if (_window.Get("Selection").Data is JsObject selection && selection.Get("prototype").Data is JsObject selectionPrototype)
            Method(selectionPrototype, "getComposedRanges", 0, (_, _) => JsValue.From(NewArray()));
        Constructor("ReportingObserver", 1, _ => JsValue.From(NewObject()), NewObject());
        Global("getScreenDetails", 0, (_, _) => throw new JsException(Error("NotAllowedError", "Screen details require user permission")));
        var navigation = NewEventTarget();
        _window.DefineOwnProperty("navigation", PropertyDescriptor.Data(JsValue.From(navigation), configurable: true));
        _documentPrototype.DefineOwnProperty("documentPictureInPicture", PropertyDescriptor.Data(JsValue.From(NewObject()), configurable: true));
        // Leave startViewTransition absent until snapshots are supported. A throwing stub
        // breaks feature detection and prevents sites from applying their non-animated update.

        var css = _window.Get("CSS").Data as JsObject;
        if (css is not null)
        {
            css.DefineOwnProperty("highlights", PropertyDescriptor.Data(JsValue.From(NewObject()), configurable: true));
            css.DefineOwnProperty("paintWorklet", PropertyDescriptor.Data(JsValue.From(NewObject()), configurable: true));
            Method(css, "registerProperty", 1, (_, _) => JsValue.Undefined);
            Constructor("CSSUnitValue", 2, _ => JsValue.From(NewObject()), NewObject());
        }
        foreach (var name in new[] { "ScrollTimeline", "ViewTimeline", "CloseWatcher", "EditContext" })
            if (_window.Get(name).Type == JsType.Undefined)
                Constructor(name, 0, _ => JsValue.From(NewObject()), NewObject());
    }

    private void BindObserverConstructors()
    {
        BindMutationObserver();
        BindGeometryObservers();
        InstallObserver("PerformanceObserver", "PerformanceObserver", observeArgs: 1);

        if (_window.Get("PerformanceObserver").Data is JsObject performanceObserver)
        {
            var types = NewArray();
            foreach (var type in new[] { "navigation", "resource", "mark", "measure", "paint", "longtask", "event", "layout-shift", "largest-contentful-paint" })
                types.Add(JsValue.From(type));
            performanceObserver.DefineOwnProperty("supportedEntryTypes", PropertyDescriptor.Data(JsValue.From(types), configurable: true));
        }
    }

    private void InstallObserver(string globalName, string prototypeName, int observeArgs)
    {
        var prototype = NewObject();
        Constructor(globalName, 1, _ => JsValue.From(new JsObject { Prototype = prototype }), prototype);
        Method(prototype, "observe", observeArgs, (_, _) => JsValue.Undefined);
        Method(prototype, "disconnect", 0, (_, _) => JsValue.Undefined);
        Method(prototype, "takeRecords", 0, (_, _) => JsValue.From(NewArray()));
    }

    private void BindBase64()
    {
        Global("btoa", 1, (_, args) =>
        {
            if (args.Length == 0) throw TypeError("btoa requires a string");
            var text = args[0].ToJsString();
            if (text.Any(c => c > 255)) throw new JsException(Error("InvalidCharacterError", "Expected a binary string"));
            return JsValue.From(Convert.ToBase64String(Encoding.Latin1.GetBytes(text)));
        });
        Global("atob", 1, (_, args) =>
        {
            if (args.Length == 0) throw TypeError("atob requires a string");
            var text = args[0].ToJsString();
            if (text.AsSpan().ContainsAny(" \t\r\n\f"))
                text = string.Concat(text.Where(c => c is not (' ' or '\t' or '\r' or '\n' or '\f')));
            // Browser decoding accepts omitted padding, but not partially padded input.
            if (text.Length % 4 != 0 && !text.Contains('=')) text += new string('=', 4 - text.Length % 4);
            try { return JsValue.From(Encoding.Latin1.GetString(Convert.FromBase64String(text))); }
            catch (FormatException) { throw new JsException(Error("InvalidCharacterError", "Invalid base64 string")); }
        });
    }

    private void BindStorageAndCrypto()
    {
        var prototype = NewObject();
        Constructor("Storage", 0, _ => throw TypeError("Illegal constructor"), prototype);
        static StorageObject Storage(JsValue self) => self.Data as StorageObject ?? throw TypeError("Expected a Storage receiver");
        static OrderedDictionary<string, string> Items(JsValue self) => Storage(self).Items;
        Accessor(prototype, "length", self => JsValue.From((double)Items(self).Count));
        Method(prototype, "getItem", 1, (self, args) => Items(self).TryGetValue(Arg(args, 0).ToJsString(), out var value)
            ? JsValue.From(value) : JsValue.Null);
        Method(prototype, "setItem", 2, (self, args) =>
        {
            var storage = Storage(self);
            storage.Items[Arg(args, 0).ToJsString()] = Arg(args, 1).ToJsString();
            storage.Sync();
            return JsValue.Undefined;
        });
        Method(prototype, "removeItem", 1, (self, args) =>
        {
            var storage = Storage(self);
            storage.Items.Remove(Arg(args, 0).ToJsString());
            storage.Sync();
            return JsValue.Undefined;
        });
        Method(prototype, "clear", 0, (self, _) => { var storage = Storage(self); storage.Items.Clear(); storage.Sync(); return JsValue.Undefined; });
        Method(prototype, "key", 1, (self, args) =>
        {
            var items = Items(self);
            var index = (int)Arg(args, 0).ToNumber();
            return index >= 0 && index < items.Count ? JsValue.From(items.GetAt(index).Key) : JsValue.Null;
        });
        foreach (var name in new[] { "localStorage", "sessionStorage" })
        {
            var backend = _page.Browser?.GetStorage(_page.Address, name == "sessionStorage");
            _window.DefineOwnProperty(name, PropertyDescriptor.Data(JsValue.From(new StorageObject(prototype, backend)), configurable: true));
        }
        var storage = NewObject();
        Method(storage, "estimate", 0, (_, _) =>
        {
            var promise = _engine.CreatePromise(out var resolve, out _);
            var estimate = NewObject();
            estimate.DefineOwnProperty("usage", PropertyDescriptor.Data(JsValue.From(0d), configurable: true));
            estimate.DefineOwnProperty("quota", PropertyDescriptor.Data(JsValue.From(5d * 1024 * 1024), configurable: true));
            resolve(JsValue.From(estimate));
            return promise;
        });
        Method(storage, "persist", 0, (_, _) =>
        {
            var promise = _engine.CreatePromise(out var resolve, out _);
            resolve(JsValue.From(false));
            return promise;
        });
        var navigator = _window.Get("navigator").Data as JsObject;
        navigator?.DefineOwnProperty("storage", PropertyDescriptor.Data(JsValue.From(storage), configurable: true));

        var crypto = NewObject();
        var subtle = NewObject();
        Method(subtle, "digest", 2, (_, args) =>
        {
            var promise = _engine.CreatePromise(out var resolve, out var reject);
            try
            {
                var algorithm = Arg(args, 0).Data is JsObject descriptor ? descriptor.Get("name").ToJsString() : Arg(args, 0).ToJsString();
                if (!algorithm.Equals("SHA-256", StringComparison.OrdinalIgnoreCase))
                    throw new JsException(Error("NotSupportedError", $"The digest algorithm '{algorithm}' is not supported"));
                var input = Arg(args, 1);
                var bytes = _projected?.ReadBuffer(input, 64 * 1024 * 1024) ?? TypedArrayBuiltins.CopyBytes(input, 64 * 1024 * 1024);
                resolve(CreateArrayBuffer(SHA256.HashData(bytes)));
            }
            catch (JsException error) { reject(error.Value); }
            return promise;
        });
        crypto.DefineOwnProperty("subtle", PropertyDescriptor.Data(JsValue.From(subtle), writable: false, configurable: false));
        Method(crypto, "randomUUID", 0, (_, _) => JsValue.From(Guid.NewGuid().ToString("D")));
        Method(crypto, "getRandomValues", 1, (_, args) =>
        {
            if (Arg(args, 0).Data is not JsObject view || view.Get("length").Type != JsType.Number)
                throw new JsException(Error("TypeError", "Expected an integer TypedArray"));
            var length = (int)view.Get("length").ToNumber();
            if (length < 0 || length > 16 * 1024 * 1024)
                throw new JsException(Error("QuotaExceededError", "Random value buffer is too large"));
            var bytes = new byte[length];
            RandomNumberGenerator.Fill(bytes);
            for (var index = 0; index < length; index++)
                view.Set(index.ToString(CultureInfo.InvariantCulture), JsValue.From((double)bytes[index]), JsValue.From(view));
            return Arg(args, 0);
        });
        _window.DefineOwnProperty("crypto", PropertyDescriptor.Data(JsValue.From(crypto), configurable: true));
        _documentPrototype.DefineOwnProperty("permissionsPolicy", PropertyDescriptor.Data(JsValue.From(NewObject()), configurable: true));
        _documentPrototype.DefineOwnProperty("featurePolicy", PropertyDescriptor.Data(JsValue.From(NewObject()), configurable: true));
        _documentPrototype.DefineOwnProperty("prerendering", PropertyDescriptor.Data(JsValue.From(false), configurable: true));
    }

    private void BindEventAndMediaConstructors()
    {
        foreach (var name in new[] { "PointerEvent", "DragEvent", "CompositionEvent", "InputEvent", "TextTrack", "FontFace", "CSSLayerBlockRule", "CSSContainerRule", "CSSScopeRule", "CSSPropertyRule", "CSSStartingStyleRule", "Sanitizer" })
            if (_window.Get(name).Type == JsType.Undefined)
                Constructor(name, 0, _ => JsValue.From(NewObject()), NewObject());
        var mediaRecorder = NewObject();
        Method(mediaRecorder, "isTypeSupported", 1, (_, _) => JsValue.From(false));
        Constructor("MediaRecorder", 1, _ => JsValue.From(NewObject()), NewObject());
        if (_window.Get("MediaRecorder").Data is JsObject recorder && mediaRecorder.Get("isTypeSupported").Data is JsFunction isTypeSupported)
            recorder.DefineOwnProperty("isTypeSupported", PropertyDescriptor.Data(JsValue.From(isTypeSupported), configurable: true));
        var navigator = _window.Get("navigator").Data as JsObject;
        navigator?.DefineOwnProperty("scheduling", PropertyDescriptor.Data(JsValue.From(NewObject()), configurable: true));
        if (navigator?.Get("scheduling").Data is JsObject scheduling)
            Method(scheduling, "isInputPending", 0, (_, _) => JsValue.From(false));
        var performance = _window.Get("performance").Data as JsObject;
        performance?.DefineOwnProperty("memory", PropertyDescriptor.Data(JsValue.From(NewObject()), configurable: true));
        if (performance is not null)
            Method(performance, "measureUserAgentSpecificMemory", 0, (_, _) => throw new JsException(Error("NotSupportedError", "Memory measurement is not available")));
    }

    private void BindDataConstructors()
    {
        BindBlob();
        foreach (var name in new[] { "FormData", "File", "FileList", "URLPattern", "FileReader", "Range" })
        {
            var prototype = NewObject();
            Constructor(name, 0, _ => JsValue.From(new JsObject { Prototype = prototype }), prototype);
        }

        // No persistence backend: network documents receive an asynchronous open error
        // so cache-first clients can run their normal network fallback.
        foreach (var name in new[] { "IDBIndex", "IDBObjectStore", "IDBKeyRange", "IDBCursor", "IDBFactory",
            "IDBDatabase", "IDBTransaction", "IDBRequest", "IDBOpenDBRequest", "IDBCursorWithValue", "IDBVersionChangeEvent" })
        {
            var parent = name switch
            {
                "IDBOpenDBRequest" => "IDBRequest", "IDBCursorWithValue" => "IDBCursor", "IDBVersionChangeEvent" => "Event",
                "IDBDatabase" or "IDBTransaction" or "IDBRequest" => "EventTarget", _ => null
            };
            var prototype = NewObject();
            if (parent is not null && _window.Get(parent).Data is JsObject ctor) prototype.Prototype = ctor.Get("prototype").Data as JsObject;
            Constructor(name, 0, _ => throw TypeError("Illegal constructor"), prototype);
        }

        if (_page.Address?.Scheme is "https" or "http" && _window.Get("IDBFactory").Data is JsObject factoryCtor &&
            _window.Get("IDBOpenDBRequest").Data is JsObject requestCtor)
        {
            var factory = new JsObject { Prototype = factoryCtor.Get("prototype").Data as JsObject };
            Method(factory, "open", 1, (_, args) =>
            {
                if (args.Length == 0) throw TypeError("Expected a database name");
                var request = new StandaloneEventTarget { Prototype = requestCtor.Get("prototype").Data as JsObject };
                // Project accessors up front: projected objects do not mirror later
                // host-side additions or replacements of data descriptors.
                var failure = JsValue.Null;
                Accessor(request, "readyState", _ => JsValue.From(failure.Type == JsType.Null ? "pending" : "done"));
                Accessor(request, "error", _ => failure);
                PostTask("database open", () =>
                {
                    failure = NewDomException("UnknownError", "Database storage is unavailable");
                    Dispatch(request, NewEvent("error", true, true));
                });
                return JsValue.From(request);
            });
            _engine.SetGlobal("indexedDB", JsValue.From(factory));
        }

        if (_window.Get("FileReader").Data is JsObject reader)
        {
            foreach (var name in new[] { "readAsText", "readAsArrayBuffer", "readAsDataURL", "abort" })
                Method(reader, name, 1, (_, _) => JsValue.Undefined);
            reader.DefineOwnProperty("readyState", PropertyDescriptor.Data(JsValue.From(2d), configurable: true));
            reader.DefineOwnProperty("result", PropertyDescriptor.Data(JsValue.Null, configurable: true));
        }

        if (_engine is not HtmlShoneScriptRuntime)
            Global("structuredClone", 1, (_, _) => throw new JsException(Error("DataCloneError", "structuredClone is not available")));
        _window.DefineOwnProperty("crossOriginIsolated", PropertyDescriptor.Data(JsValue.From(false), configurable: true));
        _window.DefineOwnProperty("originAgentCluster", PropertyDescriptor.Data(JsValue.From(false), configurable: true));
    }

    private readonly JsObject _domExceptionPrototype = new();

    internal sealed class DomExceptionObject(string name, string message) : JsObject
    {
        public string Name { get; } = name;
        public string Message { get; } = message;
        internal bool IsSelfInsertion { get; init; }
        public override string HostObjectTag => "DOMException";
    }

    private JsValue NewDomException(string name, string message, bool selfInsertion = false) =>
        JsValue.From(new DomExceptionObject(name, message) { Prototype = _domExceptionPrototype, IsSelfInsertion = selfInsertion });

    private void BindDomExceptionAndPlugins()
    {
        // Project DOMException as its own interface; a JsError is converted to a native JS Error.
        _domExceptionPrototype.Prototype = _engine.Prototype("Error");
        static DomExceptionObject Receiver(JsValue self) => self.Data as DomExceptionObject ?? throw TypeError("Expected a DOMException");
        Accessor(_domExceptionPrototype, "name", self => JsValue.From(Receiver(self).Name), configurable: true);
        Accessor(_domExceptionPrototype, "message", self => JsValue.From(Receiver(self).Message), configurable: true);
        Accessor(_domExceptionPrototype, "code", self => JsValue.From(Receiver(self).Name switch
        {
            "IndexSizeError" => 1d, "DOMStringSizeError" => 2d, "HierarchyRequestError" => 3d,
            "WrongDocumentError" => 4d, "InvalidCharacterError" => 5d, "NoDataAllowedError" => 6d,
            "NoModificationAllowedError" => 7d, "NotFoundError" => 8d, "NotSupportedError" => 9d,
            "InUseAttributeError" => 10d, "InvalidStateError" => 11d, "SyntaxError" => 12d,
            "InvalidModificationError" => 13d, "NamespaceError" => 14d, "InvalidAccessError" => 15d,
            "ValidationError" => 16d, "TypeMismatchError" => 17d, "SecurityError" => 18d,
            "NetworkError" => 19d, "AbortError" => 20d, "URLMismatchError" => 21d,
            "QuotaExceededError" => 22d, "TimeoutError" => 23d, "InvalidNodeTypeError" => 24d,
            "DataCloneError" => 25d, _ => 0d
        }), configurable: true);
        Constructor("DOMException", 2, args =>
        {
            var message = Arg(args, 0);
            var name = Arg(args, 1);
            return NewDomException(name.Type == JsType.Undefined ? "Error" : name.ToJsString(),
                message.Type == JsType.Undefined ? "" : message.ToJsString());
        }, _domExceptionPrototype);
        var pluginPrototype = NewObject();
        Constructor("PluginArray", 0, _ => throw TypeError("Illegal constructor"), pluginPrototype);
        var plugins = new JsObject { Prototype = pluginPrototype };
        Accessor(plugins, "length", _ => JsValue.From(0d));
        Method(plugins, "item", 1, (_, _) => JsValue.Null);
        Method(plugins, "namedItem", 1, (_, _) => JsValue.Null);
        Method(plugins, "refresh", 0, (_, _) => JsValue.Undefined);
        if (_window.Get("navigator").Data is JsObject navigator)
            navigator.DefineOwnProperty("plugins", PropertyDescriptor.Data(JsValue.From(plugins), writable: false, configurable: true));
        Constructor("Audio", 1, args =>
        {
            var audio = AccountNode(_page.Document.CreateElement("audio"));
            if (args.Length > 0 && args[0].Type != JsType.Undefined) audio.SetAttribute("src", args[0].ToJsString());
            return WrapCreatedElement(audio);
        }, _htmlPrototypes["audio"], callable: true);
    }

    private void BindMediaConstructors()
    {
        BindSvgGeometry();
        foreach (var name in new[] { "SVGForeignObjectElement", "SVGAnimateElement", "ImageDecoder", "WebGLRenderingContext", "WebGL2RenderingContext", "AudioContext", "OfflineAudioContext", "EyeDropper" })
            Constructor(name, 0, _ => JsValue.From(NewObject()), NewObject());
        var media = new JsObject { Prototype = _htmlElementPrototype };
        HtmlMedia State(JsValue self) => self.Data is NodeObject { Node: IElement { NamespaceUri: "http://www.w3.org/1999/xhtml", LocalName: "audio" or "video" } node }
            ? _page.MediaState(node) : throw TypeError("Expected an HTMLMediaElement");
        Method(media, "pause", 0, (self, _) => { State(self).Pause(); return JsValue.Undefined; });
        Method(media, "load", 0, (self, _) => { State(self).Sync(reload: true); return JsValue.Undefined; });
        Method(media, "play", 0, (self, _) =>
        {
            var state = State(self);
            var promise = _engine.CreatePromise(out var resolve, out var reject);
            state.Play(error =>
            {
                if (error is null) resolve(JsValue.Undefined);
                else reject(Error(error, "Media playback is unavailable or was interrupted"));
            });
            return promise;
        });
        Method(media, "canPlayType", 1, (self, args) => JsValue.From(State(self).CanPlayType(Arg(args, 0).ToJsString()) ? "maybe" : ""));
        Accessor(media, "currentSrc", self => JsValue.From(State(self).CurrentSrc));
        Accessor(media, "readyState", self => JsValue.From((double)State(self).ReadyState));
        Accessor(media, "paused", self => JsValue.From(State(self).Paused));
        Accessor(media, "ended", self => JsValue.From(State(self).Ended));
        Accessor(media, "currentTime", self => JsValue.From(State(self).CurrentTime), (self, value) =>
        {
            var time = value.ToNumber();
            if (!double.IsFinite(time)) throw TypeError("Media time must be finite");
            State(self).Seek(time);
        });
        Accessor(media, "duration", self => JsValue.From(State(self).Duration));
        Accessor(media, "volume", self => JsValue.From(State(self).Volume), (self, value) =>
        {
            var volume = value.ToNumber();
            if (!double.IsFinite(volume)) throw TypeError("Media volume must be finite");
            if (volume is < 0 or > 1) throw new JsException(Error("IndexSizeError", "Volume must be between zero and one"));
            var state = State(self);
            state.SetVolume(volume, state.Muted);
        });
        Accessor(media, "muted", self => JsValue.From(State(self).Muted), (self, value) => State(self).SetMuted(value.ToBoolean()));
        foreach (var attribute in new[] { "controls", "autoplay", "loop" }) ReflectBoolean(media, attribute, attribute);
        ReflectBoolean(media, "defaultMuted", "muted");
        ReflectString(_htmlPrototypes["source"], "type", "type");
        ReflectUrl(_htmlPrototypes["video"], "poster");
        foreach (var dimension in new[] { "width", "height" })
            Accessor(_htmlPrototypes["video"], dimension,
                self => JsValue.From(uint.TryParse(State(self).Element.GetAttribute(dimension), NumberStyles.None, CultureInfo.InvariantCulture, out var size) ? (double)size : 0d),
                (self, value) =>
                {
                    var n = Math.Truncate(value.ToNumber());
                    var size = double.IsFinite(n) ? (uint)((n % 4294967296d + 4294967296d) % 4294967296d) : 0;
                    SetReflectedString(State(self).Element, dimension, size.ToString(CultureInfo.InvariantCulture));
                });
        Accessor(_htmlPrototypes["video"], "videoWidth", self => JsValue.From((double)State(self).VideoWidth));
        Accessor(_htmlPrototypes["video"], "videoHeight", self => JsValue.From((double)State(self).VideoHeight));
        foreach (var name in new[] { "play", "playing", "pause", "ended", "volumechange", "timeupdate", "durationchange", "loadedmetadata", "loadeddata", "loadstart", "seeking", "seeked" })
            media.DefineOwnProperty("on" + name, PropertyDescriptor.Data(JsValue.Null, writable: true, configurable: true));
        Constructor("HTMLMediaElement", 0, _ => throw TypeError("Illegal constructor"), media);
        _htmlPrototypes["video"].Prototype = _htmlPrototypes["audio"].Prototype = media;
        Constructor("HTMLCanvasElement", 0, _ => throw TypeError("Illegal constructor"), _canvasPrototype);
        foreach (var name in new[] { "HTMLMediaElement", "HTMLCanvasElement" })
            if (_window.Get(name).Data is JsObject ctor && ctor.Get("prototype").Data is JsObject prototype)
                Method(prototype, "captureStream", 0, (_, _) => throw new JsException(Error("NotSupportedError", "Media capture is not available")));
        if (_window.Get("HTMLVideoElement").Data is JsObject videoCtor && videoCtor.Get("prototype").Data is JsObject videoPrototype)
        {
            HtmlMedia VideoState(JsValue self) => State(self) is { Element.LocalName: "video" } video
                ? video : throw TypeError("Expected an HTMLVideoElement");
            Method(videoPrototype, "requestVideoFrameCallback", 1, (self, args) =>
            {
                if (Arg(args, 0).Data is not JsFunction callback) throw TypeError("Expected a video frame callback");
                var id = VideoState(self).RequestVideoFrameCallback((width, height, time, count) =>
                {
                    var metadata = NewObject();
                    void Field(string key, double value) => metadata.DefineOwnProperty(key,
                        PropertyDescriptor.Data(JsValue.From(value), writable: true, enumerable: true, configurable: true));
                    Field("width", width);
                    Field("height", height);
                    Field("mediaTime", time);
                    Field("presentedFrames", count);
                    _engine.Invoke(callback, JsValue.From(_window), [JsValue.From(SchedulingTime), JsValue.From(metadata)]);
                });
                if (id == 0) throw BudgetError("Too many pending video frame callbacks");
                return JsValue.From((double)id);
            });
            Method(videoPrototype, "cancelVideoFrameCallback", 1, (self, args) =>
            {
                VideoState(self).CancelVideoFrameCallback(ToId(Arg(args, 0)));
                return JsValue.Undefined;
            });
            Method(videoPrototype, "requestPictureInPicture", 0, (_, _) => throw new JsException(Error("NotAllowedError", "Picture-in-picture is not available")));
        }
        _elementPrototype.DefineOwnProperty("createSVGRect", PropertyDescriptor.Data(JsValue.From(new JsFunction(_ => JsValue.From(NewObject()))), configurable: true));
        BindCanvasImages();
        Method(_canvasPrototype, "captureStream", 0, (_, _) => throw new JsException(Error("NotSupportedError", "Canvas capture is not available")));
        Constructor("CanvasRenderingContext2D", 0, _ => throw TypeError("Illegal constructor"), _canvasContextPrototype);
        Method(_imagePrototype, "decode", 0, (_, _) => ResolvedPromise());
        ReflectCompatibilityMediaProperty(_imagePrototype, "loading");
        ReflectCompatibilityMediaProperty(_imagePrototype, "decoding");
        ReflectCompatibilityMediaProperty(_imagePrototype, "fetchPriority");
    }

    private void ReflectCompatibilityMediaProperty(JsObject prototype, string property) =>
        Accessor(prototype, property, _ => JsValue.From(""), (_, _) => { });

    internal bool QueueMediaTask(Action action) => PostTask("media", action);

    private JsValue ResolvedPromise()
    {
        var promise = _engine.CreatePromise(out var resolve, out _);
        resolve(JsValue.Undefined);
        return promise;
    }

    private void BindMessagingConstructors()
    {
        BindXmlHttpRequest();
        BindMessaging();
        // Do not advertise nonfunctional Worker/SharedWorker event-target stubs.
        if (IsTrustedInProcess && _engine is HtmlJauntScriptHost parent) BindBlobWorker(parent);
        foreach (var name in new[] { "EventSource", "WebSocket" })
        {
            var prototype = new JsObject { Prototype = _eventTargetPrototype };
            Constructor(name, 0, _ => JsValue.From(new StandaloneEventTarget { Prototype = prototype }), prototype);
        }
        var policyPrototype = NewObject();
        Constructor("TrustedTypePolicy", 0, _ => throw TypeError("Illegal constructor"), policyPrototype);
        var policies = new Dictionary<string, JsObject>(StringComparer.Ordinal);
        var trustedTypes = NewObject();
        Method(trustedTypes, "createPolicy", 2, (_, args) =>
        {
            var name = Arg(args, 0).ToJsString();
            if (name.Length == 0 || Arg(args, 1).Data is not JsObject rules)
                throw TypeError("TrustedTypes.createPolicy requires a name and policy rules");
            if (policies.TryGetValue(name, out var existing)) return JsValue.From(existing);

            var policy = new JsObject { Prototype = policyPrototype };
            foreach (var methodName in new[] { "createHTML", "createScript", "createScriptURL" })
            {
                var rule = rules.Get(methodName).Data as JsFunction;
                policy.DefineOwnProperty(methodName, PropertyDescriptor.Data(JsValue.From(new JsFunction((_, values) =>
                {
                    var input = values.Length == 0 ? JsValue.Undefined : values[0];
                    return rule is null
                        ? JsValue.From(input.ToJsString())
                        : rule.Call(JsValue.From(policy), [JsValue.From(input.ToJsString())]);
                }))));
            }
            policies.Add(name, policy);
            return JsValue.From(policy);
        });
        Method(trustedTypes, "getPolicy", 1, (_, args) =>
            policies.TryGetValue(Arg(args, 0).ToJsString(), out var policy) ? JsValue.From(policy) : JsValue.Null);
        foreach (var predicate in new[] { "isHTML", "isScript", "isScriptURL" })
            Method(trustedTypes, predicate, 1, (_, _) => JsValue.From(false));
        trustedTypes.DefineOwnProperty("emptyHTML", PropertyDescriptor.Data(JsValue.From(""), writable: false));
        trustedTypes.DefineOwnProperty("emptyScript", PropertyDescriptor.Data(JsValue.From(""), writable: false));
        _window.DefineOwnProperty("trustedTypes", PropertyDescriptor.Data(JsValue.From(trustedTypes), configurable: true));
    }

    private sealed class PerformanceObject : StandaloneEventTarget
    {
        public override string HostObjectTag => "Performance";
    }

    private void BindPerformanceAndEnvironment()
    {
        var performancePrototype = new JsObject { Prototype = _eventTargetPrototype };
        Constructor("Performance", 0, _ => throw TypeError("Illegal constructor"), performancePrototype);
        ((JsFunction)_window.Get("Performance").Data!).Prototype = (JsFunction)_window.Get("EventTarget").Data!;
        var performance = new PerformanceObject { Prototype = performancePrototype };
        BindUserTiming(performance, performancePrototype);
        // Window.performance is [Replaceable]: classic scripts may shadow the native object.
        _window.DefineOwnProperty("performance", PropertyDescriptor.Data(JsValue.From(performance), writable: true, configurable: true));
        foreach (var name in new[] { "PerformanceObserver", "PerformanceNavigationTiming", "PerformanceResourceTiming", "PerformancePaintTiming", "PerformanceLongTaskTiming", "PerformanceLongAnimationFrameTiming", "PerformanceEventTiming", "LayoutShift", "LargestContentfulPaint", "PerformanceElementTiming", "ElementTiming", "PerformanceMeasure", "PerformanceServerTiming" })
            if (_window.Get(name).Type == JsType.Undefined)
                Constructor(name, 0, _ => JsValue.From(NewObject()), NewObject());

        var navigator = _window.Get("navigator").Data as JsObject;
        if (navigator is not null)
        {
            // No browser plug-ins or built-in PDF viewer are installed in this host.
            var mimeTypes = NewObject();
            mimeTypes.DefineOwnProperty("length", PropertyDescriptor.Data(JsValue.From(0d)));
            Method(mimeTypes, "item", 1, (_, _) => JsValue.Null);
            Method(mimeTypes, "namedItem", 1, (_, _) => JsValue.Null);
            navigator.DefineOwnProperty("mimeTypes", PropertyDescriptor.Data(JsValue.From(mimeTypes), configurable: true));
            if (_page.Address?.Scheme == "https" && IsTrustedInProcess)
            {
                // This host has no persistent worker registrations or controlling worker.
                var workers = new StandaloneEventTarget { Prototype = _eventTargetPrototype };
                workers.DefineOwnProperty("controller", PropertyDescriptor.Data(JsValue.Null));
                Method(workers, "getRegistration", 0, (_, _) => ResolvedPromise());
                Method(workers, "getRegistrations", 0, (_, _) =>
                {
                    var promise = _engine.CreatePromise(out var resolve, out _);
                    resolve(JsValue.From(NewArray()));
                    return promise;
                });
                Method(workers, "register", 1, (_, _) =>
                {
                    var promise = _engine.CreatePromise(out _, out var reject);
                    reject(Error("NotSupportedError", "Service workers are not available"));
                    return promise;
                });
                navigator.DefineOwnProperty("serviceWorker", PropertyDescriptor.Data(JsValue.From(workers), configurable: true));
            }
            navigator.DefineOwnProperty("onLine", PropertyDescriptor.Data(JsValue.From(true), configurable: true));
            navigator.DefineOwnProperty("hardwareConcurrency", PropertyDescriptor.Data(JsValue.From((double)Math.Max(1, Environment.ProcessorCount)), configurable: true));
            navigator.DefineOwnProperty("deviceMemory", PropertyDescriptor.Data(JsValue.From(0d), configurable: true));
            navigator.DefineOwnProperty("permissions", PropertyDescriptor.Data(JsValue.From(NewObject()), configurable: true));
            navigator.DefineOwnProperty("mediaCapabilities", PropertyDescriptor.Data(JsValue.From(NewObject()), configurable: true));
        }
        if (_window.Get("screen").Data is JsObject screen)
            screen.DefineOwnProperty("orientation", PropertyDescriptor.Data(JsValue.From(NewEventTarget()), configurable: true));
        if (_window.Get("navigator").Data is JsObject nav && nav.Get("mediaCapabilities").Data is JsObject media)
            Method(media, "decodingInfo", 1, (_, _) => ResolvedPromise());
    }

    private long _performanceOrigin;

    private void BindUserTiming(PerformanceObject performance, JsObject prototype)
    {
        void TimingMethod(string name, int arity, Func<JsValue[], JsValue> call) => Method(prototype, name, arity, (self, args) =>
            ReferenceEquals(self.Data, performance) ? call(args) : throw TypeError("Expected a Performance receiver"));

        _performanceOrigin = Stopwatch.GetTimestamp();
        double Now() => Stopwatch.GetElapsedTime(_performanceOrigin).TotalMilliseconds;
        var origin = JsValue.From((double)DateTimeOffset.UtcNow.ToUnixTimeMilliseconds());
        performance.DefineOwnProperty("timeOrigin", PropertyDescriptor.Data(origin, writable: false));
        // Legacy Navigation Timing uses epoch milliseconds, not performance.now() offsets.
        var timing = NewObject();
        timing.DefineOwnProperty("navigationStart", PropertyDescriptor.Data(origin, writable: false, enumerable: true));
        var navigation = NewObject();
        navigation.DefineOwnProperty("type", PropertyDescriptor.Data(JsValue.From(0d), writable: false, enumerable: true));
        performance.DefineOwnProperty("timing", PropertyDescriptor.Data(JsValue.From(timing), writable: false, configurable: true));
        performance.DefineOwnProperty("navigation", PropertyDescriptor.Data(JsValue.From(navigation), writable: false, configurable: true));
        TimingMethod("now", 0, _ => JsValue.From(Now()));
        var entries = new List<(string Name, string Type, double Start, JsValue Value)>();
        JsValue Record(string name, string type, double time, double duration)
        {
            var entry = NewObject();
            entry.DefineOwnProperty("name", PropertyDescriptor.Data(JsValue.From(name), enumerable: true));
            entry.DefineOwnProperty("entryType", PropertyDescriptor.Data(JsValue.From(type), enumerable: true));
            entry.DefineOwnProperty("startTime", PropertyDescriptor.Data(JsValue.From(time), enumerable: true));
            entry.DefineOwnProperty("duration", PropertyDescriptor.Data(JsValue.From(duration), enumerable: true));
            // Keep the per-page user timing buffer bounded, even when a script never clears it.
            if (entries.Count >= 1024) entries.RemoveAt(0);
            var value = JsValue.From(entry);
            entries.Add((name, type, time, value));
            return value;
        }
        double Time(JsValue value, double fallback)
        {
            if (value.Type == JsType.Undefined) return fallback;
            if (value.Type == JsType.Number)
            {
                var time = value.ToNumber();
                return double.IsFinite(time) && time >= 0 ? time : throw TypeError("Invalid timestamp");
            }
            var name = value.ToJsString();
            // Legacy Navigation Timing names used by measure() are relative to
            // timeOrigin, not user marks. clearMarks() must not remove this origin.
            if (name == "navigationStart") return 0;
            var index = entries.FindLastIndex(entry => entry.Type == "mark" && entry.Name == name);
            if (index >= 0) return entries[index].Start;
            // Some pages schedule measurements before optional startup scripts run.
            // In compatibility mode treat a missing endpoint as omitted, without
            // inventing a mark or relaxing timestamp validation.
            if (_options.AllowMissingPerformanceMarks ?? (_page.Address?.Scheme is "http" or "https" && IsTrustedInProcess))
                return fallback;
            var message = $"Unknown performance mark: {(name.Length <= 100 ? name : name[..100] + "…")}";
            throw new JsException(NewDomException("SyntaxError", message), message);
        }
        JsValue Entries(string? name, string? type)
        {
            var result = NewArray();
            foreach (var entry in entries.OrderBy(item => item.Start))
                if ((name is null || entry.Name == name) && (type is null || entry.Type == type)) result.Add(entry.Value);
            return JsValue.From(result);
        }
        TimingMethod("mark", 1, a =>
        {
            if (a.Length == 0) throw TypeError("Expected a mark name");
            var name = a[0].ToJsString();
            var options = Arg(a, 1);
            if (!AbstractOperations.IsNullish(options) && options.Data is not JsObject)
                throw TypeError("Expected a PerformanceMarkOptions dictionary");
            var time = (options.Data as JsObject)?.Get("startTime") ?? JsValue.Undefined;
            // Unlike measure's start/end, mark's startTime is a numeric WebIDL double, not a mark name.
            var markTime = time.Type == JsType.Undefined ? Now() : time.ToNumber();
            if (!double.IsFinite(markTime) || markTime < 0) throw TypeError("Invalid mark startTime");
            if (name is "navigationStart" or "unloadEventStart" or "unloadEventEnd" or "redirectStart" or "redirectEnd"
                or "fetchStart" or "domainLookupStart" or "domainLookupEnd" or "connectStart" or "connectEnd" or "secureConnectionStart"
                or "requestStart" or "responseStart" or "responseEnd" or "domLoading" or "domInteractive" or "domContentLoadedEventStart"
                or "domContentLoadedEventEnd" or "domComplete" or "loadEventStart" or "loadEventEnd")
            {
                const string message = "Mark name is reserved by Navigation Timing";
                throw new JsException(NewDomException("SyntaxError", message), message);
            }
            return Record(name, "mark", markTime, 0);
        });
        TimingMethod("measure", 1, a =>
        {
            var options = Arg(a, 1).Data as JsObject;
            var from = Time(options?.Get("start") ?? Arg(a, 1), 0);
            var to = Time(options?.Get("end") ?? Arg(a, 2), Now());
            return Record(Arg(a, 0).ToJsString(), "measure", from, to - from);
        });
        TimingMethod("getEntries", 0, _ => Entries(null, null));
        TimingMethod("getEntriesByType", 1, a => Entries(null, Arg(a, 0).ToJsString()));
        TimingMethod("getEntriesByName", 1, a => Entries(Arg(a, 0).ToJsString(), Arg(a, 1).Type == JsType.Undefined ? null : a[1].ToJsString()));
        foreach (var (method, type) in new[] { ("clearMarks", "mark"), ("clearMeasures", "measure") })
            TimingMethod(method, 0, a =>
            {
                var name = Arg(a, 0).Type == JsType.Undefined ? null : a[0].ToJsString();
                entries.RemoveAll(entry => entry.Type == type && (name is null || entry.Name == name));
                return JsValue.Undefined;
            });
    }

    private sealed class MediaQueryList(string media) : StandaloneEventTarget
    {
        public string Media => media;
        public bool LastMatch;
        public JsValue OnChange = JsValue.Null;
    }

    // Keep only observed lists alive. Feature detection often creates many one-shot queries.
    private readonly HashSet<MediaQueryList> _mediaQueries = [];
    private HtmlLayoutMetrics _mediaViewport;
    private bool _mediaMotion, _mediaQueued;

    private HtmlLayoutMetrics MediaViewport()
    {
        var metrics = _page.GetLayoutMetrics();
        return new(metrics.Width, metrics.Height) { ViewportRange = metrics.ViewportRange };
    }

    private void ObserveMedia(MediaQueryList list)
    {
        if (list.OnChange.Data is not JsFunction && !(_listeners.TryGetValue(list, out var types) &&
            types.TryGetValue("change", out var listeners) && listeners.Count != 0))
        {
            _mediaQueries.Remove(list);
            return;
        }
        if (!_mediaQueries.Add(list)) return;
        var viewport = MediaViewport();
        var motion = _page.PrefersReducedMotion;
        if (_mediaQueries.Count == 1) (_mediaViewport, _mediaMotion) = (viewport, motion);
        list.LastMatch = HtmlStyles.MatchHostMedia(list.Media, viewport, motion);
    }

    internal void QueueMediaChanges()
    {
        _dedicatedJs?.QueueMediaChanges();
        PollMediaChanges();
    }

    private void PollMediaChanges()
    {
        if (_mediaQueued || _mediaQueries.Count == 0 || _page.Lifetime.IsCancellationRequested ||
            (_mediaMotion == _page.PrefersReducedMotion && _mediaViewport == MediaViewport())) return;
        _mediaQueued = true;
        if (!PostTask("media queries", () =>
        {
            _mediaQueued = false;
            _mediaViewport = MediaViewport();
            _mediaMotion = _page.PrefersReducedMotion;
            foreach (var list in _mediaQueries.ToArray())
            {
                var match = HtmlStyles.MatchHostMedia(list.Media, _mediaViewport, _mediaMotion);
                if (match == list.LastMatch) continue;
                list.LastMatch = match;
                var evt = NewEvent("change", false, false);
                EntryField(evt, "media", JsValue.From(list.Media));
                EntryField(evt, "matches", JsValue.From(match));
                Dispatch(list, evt);
                ObserveMedia(list); // A once listener may have been removed during dispatch.
            }
        })) _mediaQueued = false;
    }

    private void BindMatchMedia()
    {
        Global("matchMedia", 1, (_, args) =>
        {
            var query = Arg(args, 0).ToJsString().Trim();
            var media = query.Length == 0 ? "not all" : query;
            var result = new MediaQueryList(media) { Prototype = _eventTargetPrototype };
            result.DefineOwnProperty("media", PropertyDescriptor.Data(JsValue.From(media), configurable: true));
            Accessor(result, "matches", _ => JsValue.From(HtmlStyles.MatchHostMedia(media, _page.GetLayoutMetrics(), _page.PrefersReducedMotion)));
            Accessor(result, "onchange", _ => result.OnChange, (_, value) =>
            {
                result.OnChange = value.Data is JsFunction ? value : JsValue.Null;
                ObserveMedia(result);
            });
            foreach (var name in new[] { "addListener", "removeListener" })
            {
                var method = (JsFunction)_eventTargetPrototype.Get(name == "addListener" ? "addEventListener" : "removeEventListener").Data!;
                Method(result, name, 1, (receiver, a) => method.Call(receiver, [JsValue.From("change"), Arg(a, 0)]));
            }
            return JsValue.From(result);
        });

        var viewport = NewEventTarget();
        Accessor(viewport, "width", _ => JsValue.From(_page.GetLayoutMetrics().Width));
        Accessor(viewport, "height", _ => JsValue.From(_page.GetLayoutMetrics().Height));
        // The visual viewport is not independently panned or pinch-zoomed.
        Accessor(viewport, "offsetLeft", _ => JsValue.From(0d));
        Accessor(viewport, "offsetTop", _ => JsValue.From(0d));
        Accessor(viewport, "pageLeft", _ => JsValue.From(_page.GetLayoutMetrics().ScrollX));
        Accessor(viewport, "pageTop", _ => JsValue.From(_page.GetLayoutMetrics().ScrollY));
        viewport.DefineOwnProperty("scale", PropertyDescriptor.Data(JsValue.From(1d), configurable: true));
        _window.DefineOwnProperty("visualViewport", PropertyDescriptor.Data(JsValue.From(viewport), configurable: true));
    }

    private static bool IsVisible(IElement element) => !element.HasAttribute("hidden") && element.GetAttribute("aria-hidden") != "true";

    private sealed class StorageObject : JsObject, ILiveScriptObject
    {
        private readonly Dictionary<string, string>? _backend;
        public OrderedDictionary<string, string> Items { get; } = new(StringComparer.Ordinal);

        public StorageObject(JsObject prototype, Dictionary<string, string>? backend)
        {
            Prototype = prototype;
            _backend = backend;
            if (backend is not null)
                foreach (var (key, value) in backend) Items[key] = value;
        }

        internal void Sync() { if (_backend is null) return; _backend.Clear(); foreach (var (key, value) in Items) _backend[key] = value; }
        public override string HostObjectTag => "Storage";
        public override IEnumerable<string> OwnPropertyKeys() => Items.Keys.Where(key => !Prototype!.HasProperty(key));
        public override PropertyDescriptor? GetOwnProperty(string key) =>
            Items.TryGetValue(key, out var value) && !Prototype!.HasProperty(key)
                ? PropertyDescriptor.Data(JsValue.From(value), writable: true, enumerable: true, configurable: true) : null;
        public override bool DefineOwnProperty(string key, PropertyDescriptor descriptor)
        {
            if (descriptor.Value is not { } value) return false;
            Items[key] = value.ToJsString();
            Sync();
            return true;
        }
        public override bool Delete(string key) { Items.Remove(key); Sync(); return true; }
    }
}
