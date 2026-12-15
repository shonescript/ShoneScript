using System.Diagnostics;
using System.Globalization;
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
        BindMediaConstructors();
        BindMessagingConstructors();
        BindPerformanceAndEnvironment();
        BindStorageAndCrypto();
        BindEventAndMediaConstructors();
        BindMatchMedia();
        BindUrlObjectUrls();
        BindConsole();
    }

    private void BindConsole()
    {
        var console = NewObject();
        foreach (var name in new[] { "log", "info", "debug", "warn", "error", "dir", "table", "trace", "group", "groupCollapsed", "groupEnd", "clear", "count", "countReset", "time", "timeEnd", "timeLog", "assert" })
            Method(console, name, 0, (_, _) => JsValue.Undefined);
        Accessor(console, "memory", _ => JsValue.From(NewObject()));
        _engine.SetGlobal("console", JsValue.From(console));
    }

    private void BindElementCapabilityMethods()
    {
        Method(_elementPrototype, "getAnimations", 0, (_, _) => JsValue.From(NewArray()));
        Method(_elementPrototype, "checkVisibility", 0, (e, _) => JsValue.From(IsVisible(Element(e))));
        Method(_elementPrototype, "scrollIntoView", 0, (_, _) => JsValue.Undefined);
        Method(_elementPrototype, "requestPointerLock", 0, (_, _) => JsValue.Undefined);
        Method(_elementPrototype, "requestFullscreen", 0, (_, _) => throw new JsException(Error("NotAllowedError", "Fullscreen requires a user gesture")));
        Method(_elementPrototype, "setPointerCapture", 1, (_, _) => JsValue.Undefined);
        Method(_documentPrototype, "exitPointerLock", 0, (_, _) => JsValue.Undefined);
        Method(_elementPrototype, "animate", 1, (_, _) => JsValue.From(NewObject()));
        Method(_elementPrototype, "getHTML", 0, (e, _) => JsValue.From(Element(e).InnerHtml));
        Method(_elementPrototype, "setHTML", 1, (_, _) => throw new JsException(Error("NotSupportedError", "Sanitizer API is not available")));

        _documentPrototype.DefineOwnProperty("hidden", PropertyDescriptor.Data(JsValue.From(false), writable: false, enumerable: true, configurable: true));
        _documentPrototype.DefineOwnProperty("timeline", PropertyDescriptor.Data(JsValue.From(NewObject()), writable: false, enumerable: true, configurable: true));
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
        _window.DefineOwnProperty("navigation", PropertyDescriptor.Data(JsValue.From(NewObject()), configurable: true));
        _documentPrototype.DefineOwnProperty("documentPictureInPicture", PropertyDescriptor.Data(JsValue.From(NewObject()), configurable: true));
        Method(_documentPrototype, "startViewTransition", 0, (_, _) => throw new JsException(Error("NotSupportedError", "View transitions are not available")));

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
        InstallObserver("MutationObserver", "MutationObserver", observeArgs: 2);
        InstallObserver("IntersectionObserver", "IntersectionObserver", observeArgs: 2);
        InstallObserver("ResizeObserver", "ResizeObserver", observeArgs: 1);
        InstallObserver("PerformanceObserver", "PerformanceObserver", observeArgs: 1);

        var intersectionEntry = NewObject();
        intersectionEntry.DefineOwnProperty("isIntersecting", PropertyDescriptor.Data(JsValue.From(false), configurable: true));
        intersectionEntry.DefineOwnProperty("isVisible", PropertyDescriptor.Data(JsValue.From(false), configurable: true));
        Constructor("IntersectionObserverEntry", 1, _ => JsValue.From(new JsObject { Prototype = intersectionEntry }), intersectionEntry);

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

    private void BindStorageAndCrypto()
    {
        _window.DefineOwnProperty("localStorage", PropertyDescriptor.Data(JsValue.From(new StorageObject()), configurable: true));
        _window.DefineOwnProperty("sessionStorage", PropertyDescriptor.Data(JsValue.From(new StorageObject()), configurable: true));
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
        Method(crypto, "randomUUID", 0, (_, _) => JsValue.From(Guid.NewGuid().ToString("D")));
        Method(crypto, "getRandomValues", 1, (_, args) => Arg(args, 0));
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
        foreach (var name in new[] { "FormData", "Blob", "File", "FileList", "URLPattern", "FileReader", "Range" })
        {
            var prototype = NewObject();
            Constructor(name, 0, _ => JsValue.From(new JsObject { Prototype = prototype }), prototype);
        }

        if (_window.Get("FileReader").Data is JsObject reader)
        {
            foreach (var name in new[] { "readAsText", "readAsArrayBuffer", "readAsDataURL", "abort" })
                Method(reader, name, 1, (_, _) => JsValue.Undefined);
            reader.DefineOwnProperty("readyState", PropertyDescriptor.Data(JsValue.From(2d), configurable: true));
            reader.DefineOwnProperty("result", PropertyDescriptor.Data(JsValue.Null, configurable: true));
        }

        Global("structuredClone", 1, (_, _) => throw new JsException(Error("DataCloneError", "structuredClone is not available")));
        _window.DefineOwnProperty("crossOriginIsolated", PropertyDescriptor.Data(JsValue.From(false), configurable: true));
        _window.DefineOwnProperty("originAgentCluster", PropertyDescriptor.Data(JsValue.From(false), configurable: true));
    }

    private void BindMediaConstructors()
    {
        foreach (var name in new[] { "SVGElement", "SVGSVGElement", "SVGForeignObjectElement", "SVGAnimateElement", "HTMLMediaElement", "HTMLCanvasElement", "KeyframeEffect", "DocumentTimeline", "Path2D", "ImageBitmap", "ImageData", "ImageDecoder", "OffscreenCanvas", "WebGLRenderingContext", "WebGL2RenderingContext", "AudioContext", "OfflineAudioContext", "EyeDropper" })
            Constructor(name, 0, _ => JsValue.From(NewObject()), NewObject());
        var animationPrototype = NewObject();
        Constructor("Animation", 0, _ => JsValue.From(NewObject()), animationPrototype);
        Method(animationPrototype, "commitStyles", 0, (_, _) => JsValue.Undefined);
        foreach (var name in new[] { "HTMLMediaElement", "HTMLCanvasElement" })
            if (_window.Get(name).Data is JsObject ctor && ctor.Get("prototype").Data is JsObject prototype)
                Method(prototype, "captureStream", 0, (_, _) => throw new JsException(Error("NotSupportedError", "Media capture is not available")));
        if (_window.Get("HTMLVideoElement").Data is JsObject videoCtor && videoCtor.Get("prototype").Data is JsObject videoPrototype)
        {
            Method(videoPrototype, "requestVideoFrameCallback", 1, (_, _) => throw new JsException(Error("NotSupportedError", "Video frames are not available")));
            Method(videoPrototype, "requestPictureInPicture", 0, (_, _) => throw new JsException(Error("NotAllowedError", "Picture-in-picture is not available")));
        }
        if (_window.Get("HTMLMediaElement").Data is JsObject mediaCtor && mediaCtor.Get("prototype").Data is JsObject mediaPrototype)
            mediaPrototype.DefineOwnProperty("preservesPitch", PropertyDescriptor.Data(JsValue.From(true), configurable: true));

        _elementPrototype.DefineOwnProperty("createSVGRect", PropertyDescriptor.Data(JsValue.From(new JsFunction(_ => JsValue.From(NewObject()))), configurable: true));
        if (_window.Get("HTMLCanvasElement").Data is JsObject canvasConstructor)
            canvasConstructor.DefineOwnProperty("prototype", PropertyDescriptor.Data(JsValue.From(_canvasPrototype), writable: true, configurable: true));
        Global("createImageBitmap", 1, (_, _) => ResolvedPromise());
        Method(_canvasPrototype, "toBlob", 1, (_, _) => JsValue.Undefined);
        Method(_canvasPrototype, "captureStream", 0, (_, _) => throw new JsException(Error("NotSupportedError", "Canvas capture is not available")));
        var canvasContextConstructor = NewObject();
        canvasContextConstructor.DefineOwnProperty("prototype", PropertyDescriptor.Data(JsValue.From(_canvasContextPrototype), configurable: true));
        _window.DefineOwnProperty("CanvasRenderingContext2D", PropertyDescriptor.Data(JsValue.From(canvasContextConstructor), configurable: true));
        ReflectCompatibilityMediaProperty(_canvasContextPrototype, "filter");
        ReflectCompatibilityMediaProperty(_canvasContextPrototype, "letterSpacing");
        ReflectCompatibilityMediaProperty(_canvasContextPrototype, "fontKerning");
        Method(_canvasContextPrototype, "roundRect", 4, (_, _) => JsValue.Undefined);
        Method(_canvasContextPrototype, "createConicGradient", 3, (_, _) => JsValue.From(NewObject()));
        if (_window.Get("OffscreenCanvas").Data is JsObject offscreen && offscreen.Get("prototype").Data is JsObject offscreenPrototype)
            Method(offscreenPrototype, "getContext", 1, (_, args) => args.Length > 0 && args[0].ToJsString() == "2d" ? JsValue.From(NewObject()) : JsValue.Null);
        foreach (var tag in new[] { "video", "audio" })
        {
            var prototype = _htmlPrototypes.GetValueOrDefault(tag);
            if (prototype is null) continue;
            Method(prototype, "canPlayType", 1, (_, args) => CanPlayType(Arg(args, 0).ToJsString(), tag == "audio"));
            Method(prototype, "captureStream", 0, (_, _) => JsValue.Undefined);
        }
        Method(_imagePrototype, "decode", 0, (_, _) => ResolvedPromise());
        ReflectCompatibilityMediaProperty(_imagePrototype, "loading");
        ReflectCompatibilityMediaProperty(_imagePrototype, "decoding");
        ReflectCompatibilityMediaProperty(_imagePrototype, "fetchPriority");
    }

    private void ReflectCompatibilityMediaProperty(JsObject prototype, string property) =>
        Accessor(prototype, property, _ => JsValue.From(""), (_, _) => { });

    private JsValue CanPlayType(string mime, bool audio)
    {
        var lower = mime.ToLowerInvariant();
        if (audio && (lower.StartsWith("audio/mpeg") || lower.StartsWith("audio/wav") || lower.StartsWith("audio/ogg") || lower.StartsWith("audio/flac")))
            return JsValue.From("maybe");
        if (!audio && (lower.StartsWith("video/webm") || lower.StartsWith("video/ogg")))
            return JsValue.From("maybe");
        return JsValue.From("");
    }

    private JsValue ResolvedPromise()
    {
        var promise = _engine.CreatePromise(out var resolve, out _);
        resolve(JsValue.Undefined);
        return promise;
    }

    private void BindMessagingConstructors()
    {
        foreach (var name in new[] { "BroadcastChannel", "MessageChannel", "MessagePort", "Worker", "SharedWorker", "EventSource", "WebSocket", "XMLHttpRequest" })
            Constructor(name, 0, _ => JsValue.From(NewObject()), NewObject());
        Constructor("TrustedTypePolicy", 0, _ => JsValue.From(NewObject()), NewObject());
        _window.DefineOwnProperty("trustedTypes", PropertyDescriptor.Data(JsValue.From(NewObject()), configurable: true));
    }

    private void BindPerformanceAndEnvironment()
    {
        var performance = NewObject();
        var start = Stopwatch.GetTimestamp();
        Method(performance, "now", 0, (_, _) => JsValue.From((Stopwatch.GetTimestamp() - start) * 1000d / Stopwatch.Frequency));
        Method(performance, "mark", 1, (_, _) => JsValue.Undefined);
        Method(performance, "measure", 1, (_, _) => JsValue.Undefined);
        _window.DefineOwnProperty("performance", PropertyDescriptor.Data(JsValue.From(performance), configurable: true));
        foreach (var name in new[] { "PerformanceObserver", "PerformanceNavigationTiming", "PerformanceResourceTiming", "PerformancePaintTiming", "PerformanceLongTaskTiming", "PerformanceLongAnimationFrameTiming", "PerformanceEventTiming", "LayoutShift", "LargestContentfulPaint", "PerformanceElementTiming", "ElementTiming", "PerformanceMeasure", "PerformanceServerTiming" })
            if (_window.Get(name).Type == JsType.Undefined)
                Constructor(name, 0, _ => JsValue.From(NewObject()), NewObject());

        var navigator = _window.Get("navigator").Data as JsObject;
        if (navigator is not null)
        {
            navigator.DefineOwnProperty("onLine", PropertyDescriptor.Data(JsValue.From(true), configurable: true));
            navigator.DefineOwnProperty("hardwareConcurrency", PropertyDescriptor.Data(JsValue.From((double)Math.Max(1, Environment.ProcessorCount)), configurable: true));
            navigator.DefineOwnProperty("deviceMemory", PropertyDescriptor.Data(JsValue.From(0d), configurable: true));
            navigator.DefineOwnProperty("userAgentData", PropertyDescriptor.Data(JsValue.From(NewObject()), configurable: true));
            navigator.DefineOwnProperty("permissions", PropertyDescriptor.Data(JsValue.From(NewObject()), configurable: true));
            navigator.DefineOwnProperty("mediaCapabilities", PropertyDescriptor.Data(JsValue.From(NewObject()), configurable: true));
        }
        if (_window.Get("screen").Data is JsObject screen)
            screen.DefineOwnProperty("orientation", PropertyDescriptor.Data(JsValue.From(NewObject()), configurable: true));
        if (_window.Get("navigator").Data is JsObject nav && nav.Get("mediaCapabilities").Data is JsObject media)
            Method(media, "decodingInfo", 1, (_, _) => ResolvedPromise());
    }

    private void BindMatchMedia()
    {
        Global("matchMedia", 1, (_, args) =>
        {
            var query = Arg(args, 0).ToJsString().Trim();
            var media = query.Length == 0 ? "not all" : query;
            var matches = query.Contains("width", StringComparison.OrdinalIgnoreCase) ||
                query.Contains("display-mode: browser", StringComparison.OrdinalIgnoreCase) ||
                query.Contains("color-gamut: srgb", StringComparison.OrdinalIgnoreCase);
            var result = NewObject();
            result.DefineOwnProperty("media", PropertyDescriptor.Data(JsValue.From(media), configurable: true));
            result.DefineOwnProperty("matches", PropertyDescriptor.Data(JsValue.From(matches), configurable: true));
            foreach (var name in new[] { "onchange", "addListener", "removeListener", "addEventListener", "removeEventListener" })
                if (name.StartsWith("on", StringComparison.Ordinal)) result.DefineOwnProperty(name, PropertyDescriptor.Data(JsValue.Null, configurable: true));
                else Method(result, name, 1, (_, _) => JsValue.Undefined);
            return JsValue.From(result);
        });

        var viewport = NewObject();
        viewport.DefineOwnProperty("width", PropertyDescriptor.Data(JsValue.From(0d), configurable: true));
        viewport.DefineOwnProperty("height", PropertyDescriptor.Data(JsValue.From(0d), configurable: true));
        viewport.DefineOwnProperty("scale", PropertyDescriptor.Data(JsValue.From(1d), configurable: true));
        _window.DefineOwnProperty("visualViewport", PropertyDescriptor.Data(JsValue.From(viewport), configurable: true));
    }

    private void BindUrlObjectUrls()
    {
        if (_window.Get("URL").Data is not JsObject url)
            return;
        Method(url, "createObjectURL", 1, (_, _) => JsValue.From("blob:shonehtml/inert"));
        Method(url, "revokeObjectURL", 1, (_, _) => JsValue.Undefined);
    }

    private static bool IsVisible(IElement element) => !element.HasAttribute("hidden") && element.GetAttribute("aria-hidden") != "true";

    private sealed class StorageObject : JsObject, ILiveScriptObject
    {
        private readonly List<KeyValuePair<string, string>> _items = [];

        public StorageObject()
        {
            DefineOwnProperty("length", PropertyDescriptor.Accessor(JsValue.From(new JsFunction((_, _) => JsValue.From((double)_items.Count)))));
        }

        public override JsValue Get(string key, JsValue receiver)
        {
            if (key == "getItem") return JsValue.From(new JsFunction((_, args) =>
            {
                var name = args.Length > 0 ? args[0].ToJsString() : "undefined";
                var index = _items.FindIndex(pair => pair.Key == name);
                return index >= 0 ? JsValue.From(_items[index].Value) : JsValue.Null;
            }, 1));
            if (key == "setItem") return JsValue.From(new JsFunction((_, args) =>
            {
                var name = args.Length > 0 ? args[0].ToJsString() : "undefined";
                var value = args.Length > 1 ? args[1].ToJsString() : "undefined";
                var index = _items.FindIndex(pair => pair.Key == name);
                if (index < 0) _items.Add(new(name, value)); else _items[index] = new(name, value);
                return JsValue.Undefined;
            }, 2));
            if (key == "removeItem") return JsValue.From(new JsFunction((_, args) =>
            {
                var name = args.Length > 0 ? args[0].ToJsString() : "undefined";
                _items.RemoveAll(pair => pair.Key == name);
                return JsValue.Undefined;
            }, 1));
            if (key == "clear") return JsValue.From(new JsFunction((_, _) => { _items.Clear(); return JsValue.Undefined; }));
            if (key == "key") return JsValue.From(new JsFunction((_, args) =>
            {
                var index = args.Length > 0 ? (int)args[0].ToNumber() : -1;
                return index >= 0 && index < _items.Count ? JsValue.From(_items[index].Key) : JsValue.Null;
            }, 1));
            if (int.TryParse(key, NumberStyles.None, CultureInfo.InvariantCulture, out var numeric) && numeric >= 0 && numeric < _items.Count)
                return JsValue.From(_items[numeric].Value);
            return base.Get(key, receiver);
        }
    }
}
