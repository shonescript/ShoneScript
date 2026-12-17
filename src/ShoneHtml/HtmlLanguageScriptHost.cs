using ShoneCs;
using ShoneLisp;
using ShoneLisp.Runtime;
using ShoneLua;
using ShoneProlog;
using ShonePy;

namespace ShoneHtml;

/// <summary>One lazy interpreter per language. Only the three explicit page capabilities cross runtimes.</summary>
internal sealed class HtmlLanguageScriptHost(HtmlPage page, HtmlPageOptions options, Action<string> setTitle)
{
    private static readonly string[] Levels = ["log", "info", "warn", "error"];
    private readonly int _steps = Math.Min(1_000_000, options.MaximumExecutionSteps);
    private LuaEngine? _lua;
    private PythonEngine? _python;
    private LispEngine? _lisp;
    private PrologEngine? _prolog;
    private RestrictedFormulaSession? _cs;
    private CancellationToken _token;

    public void Execute(string tag, string text, string label, CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        if (_steps == 0) throw new TimeoutException("Execution step limit exceeded");
        _token = token;
        try
        {
            switch (tag)
            {
                case "lua":
                    _lua ??= CreateLua();
                    _lua.Options.CancellationToken = token;
                    _lua.Execute(text, label);
                    break;
                case "py":
                    _python ??= CreatePython();
                    _python.Options.CancellationToken = token;
                    _python.Evaluate(text, label);
                    break;
                case "lisp":
                    _lisp ??= CreateLisp();
                    _lisp.Options.CancellationToken = token;
                    _lisp.Execute(text, label);
                    break;
                case "prolog":
                    _prolog ??= CreateProlog();
                    _prolog.ExecuteIncremental(text, label, token);
                    break;
                case "cs":
                    if (string.IsNullOrWhiteSpace(text)) break;
                    _cs ??= new CSharpEngine().CreateRestrictedSession(Title, SetTitle, Href, Log);
                    _cs.Execute(text, _steps, token);
                    break;
                default: throw new InvalidOperationException($"Unsupported script language: {tag}.");
            }
        }
        catch (Exception ex) when (ex is not (OperationCanceledException or TimeoutException or OutOfMemoryException or IOException))
        {
            token.ThrowIfCancellationRequested();
            if (ex is PythonException { ErrorName: "RecursionError" } || ex.Message is
                "Maximum Prolog execution steps exceeded." or "Maximum search depth exceeded." or
                "Maximum Lua evaluation depth exceeded." or "Maximum Lua call depth exceeded." or
                "Maximum evaluation depth exceeded." or "Maximum Lua execution steps exceeded." or
                "Maximum execution steps exceeded." or "maximum execution steps exceeded")
                throw new TimeoutException(ex.Message, ex);
            throw new InvalidOperationException(ex.Message, ex);
        }
        finally { _token = default; }
    }

    private string Title() { _token.ThrowIfCancellationRequested(); return page.Title; }
    private string Href() { _token.ThrowIfCancellationRequested(); return page.Address?.AbsoluteUri ?? "about:blank"; }
    private void SetTitle(string title)
    {
        _token.ThrowIfCancellationRequested();
        setTitle(title);
        _token.ThrowIfCancellationRequested();
    }

    private void Log(string level, string text)
    {
        _token.ThrowIfCancellationRequested();
        options.OnConsoleOutput?.Invoke(level, text);
        _token.ThrowIfCancellationRequested();
    }

    private LuaEngine CreateLua()
    {
        var engine = new LuaEngine(new() { MaximumSteps = _steps });
        var window = LuaValue.CreateTable();
        var document = LuaValue.CreateTable();
        var location = LuaValue.CreateTable();
        var console = LuaValue.CreateTable();
        document.SetMemberAccessor("title", () => LuaValue.FromString(Title()), v => SetTitle(v.ToString()));
        location.SetMemberAccessor("href", () => LuaValue.FromString(Href()),
            _ => throw new InvalidOperationException("location.href is read-only."));
        foreach (var level in Levels)
            console.SetMember(level, LuaValue.CreateFunction(args =>
            {
                Log(level, string.Join(" ", args));
                return LuaValue.Nil;
            }));
        window.SetMember("document", document);
        window.SetMember("location", location);
        window.SetMember("console", console);
        engine.SetGlobal("window", window);
        engine.SetGlobal("document", document);
        engine.SetGlobal("console", console);
        return engine;
    }

    private sealed class PythonObject : IPyHostObject
    {
        public Dictionary<string, Func<PyValue>> Members { get; } = new(StringComparer.Ordinal);
        public Action<string>? WriteTitle { get; init; }
        public bool TryGetMember(string name, out PyValue value)
        {
            if (Members.TryGetValue(name, out var getter)) { value = getter(); return true; }
            value = PyValue.None;
            return false;
        }
        public bool TrySetMember(string name, PyValue value)
        {
            if (name != "title" || WriteTitle is null) return false;
            WriteTitle(value.ToPythonString());
            return true;
        }
        public override string ToString() => "<host object>";
    }

    private PythonEngine CreatePython()
    {
        var engine = new PythonEngine(new() { MaximumSteps = _steps });
        var document = PyValue.From(new PythonObject { WriteTitle = SetTitle, Members = { ["title"] = () => Title() } });
        var location = PyValue.From(new PythonObject { Members = { ["href"] = () => Href() } });
        var console = new PythonObject();
        foreach (var level in Levels)
        {
            var method = PyValue.From(new PyCallable(args =>
            {
                Log(level, string.Join(" ", args));
                return PyValue.None;
            }, level));
            console.Members[level] = () => method;
        }
        var window = new PythonObject { Members =
        {
            ["document"] = () => document, ["location"] = () => location, ["console"] = () => PyValue.From(console)
        } };
        engine.SetGlobal("window", PyValue.From(window));
        engine.SetGlobal("document", document);
        engine.SetGlobal("console", PyValue.From(console));
        return engine;
    }

    private LispEngine CreateLisp()
    {
        var engine = new LispEngine(new() { MaximumSteps = _steps });
        Register("document-title", 0, _ => LispValue.FromString(Title()));
        Register("location-href", 0, _ => LispValue.FromString(Href()));
        Register("set-document-title!", 1, args => { SetTitle(args[0]); return LispValue.Unspecified; });
        foreach (var level in Levels)
            Register("console-" + level, 0, args => { Log(level, string.Join(" ", args)); return LispValue.Unspecified; }, int.MaxValue);
        return engine;

        void Register(string name, int min, Func<IReadOnlyList<string>, LispValue> call, int? max = null) =>
            engine.SetGlobal(name, LispValue.CreateTextProcedure(name, min, max ?? min, call));
    }

    private PrologEngine CreateProlog()
    {
        var engine = new PrologEngine(new() { MaximumExecutionSteps = _steps, MaximumSolutions = 1 });
        engine.RegisterReader("document_title", Title);
        engine.RegisterReader("location_href", Href);
        engine.RegisterAction("set_document_title", SetTitle);
        foreach (var level in Levels) engine.RegisterAction("console_" + level, text => Log(level, text));
        return engine;
    }
}
