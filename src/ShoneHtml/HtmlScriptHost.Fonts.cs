using ShoneJs.Runtime;

namespace ShoneHtml;

internal sealed partial class HtmlScriptHost
{
    private sealed class FontFaceSet : StandaloneEventTarget
    {
        public override string HostObjectTag => "FontFaceSet";
    }

    private readonly FontFaceSet _documentFonts = new();
    private readonly List<(HtmlFontRule Rule, Action<JsValue> Resolve, Action<JsValue> Reject)> _fontWaiters = [];
    private JsValue? _fontsReady;
    private Action<JsValue>? _resolveFontsReady;
    private bool _fontLoadError;

    private void BindFontFaceSet()
    {
        var prototype = new JsObject { Prototype = _eventTargetPrototype };
        Constructor("FontFaceSet", 0, _ => throw TypeError("Illegal constructor"), prototype);
        _documentFonts.Prototype = prototype;
        var set = JsValue.From(_documentFonts);
        Accessor(_documentPrototype, "fonts", self => Document(self) == _page.Document ? set : JsValue.Undefined);
        Accessor(prototype, "size", _ => JsValue.From((double)_page.ScriptFontFaces().Length));
        Accessor(prototype, "status", _ => JsValue.From(_page.PendingFonts > 0 ? "loading" : "loaded"));
        Accessor(prototype, "ready", self =>
        {
            // A mounted surface can discover newly used faces during this flush.
            _page.LayoutBoxesProvider?.Invoke();
            return _fontsReady ??= _page.PendingFonts == 0 ? Resolved(set) : _engine.CreatePromise(out _resolveFontsReady, out _);
        });
        Method(prototype, "check", 1, (_, args) => QueryFont(args, false));
        Method(prototype, "load", 1, (_, args) => QueryFont(args, true));
    }

    private JsValue QueryFont(JsValue[] args, bool load)
    {
        var shorthand = Arg(args, 0).ToJsString();
        if (shorthand.Length > 1024 || !CanvasFont.TryParse(shorthand, out var font))
        {
            var error = NewDomException("SyntaxError", "Invalid font shorthand.");
            return load ? Rejected(error) : throw new JsException(error);
        }
        var text = args.Length > 1 ? args[1].ToJsString() : " ";
        if (text.Length > 4096) throw BudgetError("Font check text too long");
        var rule = HtmlFontRule.Match(_page.ScriptFontFaces(), font.Families, text, font.Bold, font.Italic);
        // check() asks whether the text needs a download, not whether a system font exists.
        if (rule is null) return load ? Resolved(JsValue.From(NewArray())) : JsValue.From(true);
        var download = _page.RequestFont(rule, load);
        if (!load) return JsValue.From(download is { Loading: false, Engine: not null });
        if (download is null) return Rejected(NewDomException("NetworkError", "Font unavailable."));
        if (!download.Loading) return Resolved(LoadedFont(rule));
        if (_fontWaiters.Count >= 128) throw BudgetError("Too many pending font loads");
        var promise = _engine.CreatePromise(out var resolve, out var reject);
        _fontWaiters.Add((rule, resolve, reject));
        return promise;
    }

    private JsValue LoadedFont(HtmlFontRule rule)
    {
        var face = NewObject();
        face.Set("family", JsValue.From(rule.Family));
        face.Set("status", JsValue.From("loaded"));
        face.Set("weight", JsValue.From(rule.Weight.ToString(System.Globalization.CultureInfo.InvariantCulture)));
        face.Set("style", JsValue.From(rule.Italic ? "italic" : "normal"));
        var result = NewArray();
        result.Add(JsValue.From(face));
        return JsValue.From(result);
    }

    internal void FontLoadingStarted()
    {
        if (_resolveFontsReady is null) _fontsReady = null;
        PostTask("fonts", () => Dispatch(_documentFonts, NewEvent("loading", false, false)));
    }

    internal void FontLoadingChanged(bool failed)
    {
        _fontLoadError |= failed;
        if (_page.PendingFonts != 0) return;
        PostTask("fonts", () =>
        {
            for (var i = _fontWaiters.Count - 1; i >= 0; i--)
            {
                var (rule, resolve, reject) = _fontWaiters[i];
                var download = _page.RequestFont(rule, true);
                if (download is { Loading: true }) continue;
                _fontWaiters.RemoveAt(i);
                if (download is null) reject(NewDomException("NetworkError", "Font unavailable."));
                else resolve(LoadedFont(rule));
            }
            if (_page.PendingFonts != 0) return;
            _resolveFontsReady?.Invoke(JsValue.From(_documentFonts));
            _resolveFontsReady = null;
            Dispatch(_documentFonts, NewEvent("loadingdone", false, false));
            if (_fontLoadError) Dispatch(_documentFonts, NewEvent("loadingerror", false, false));
            _fontLoadError = false;
        });
    }
}
