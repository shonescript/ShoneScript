using ShoneJs;
using ShoneJs.Runtime;

namespace ShoneHtml;

// Objects whose indexed or named properties are computed on demand (collections, style, dataset).
internal interface ILiveScriptObject;

// JsValue/JsObject describe the host bindings. Only the selected runtime executes page code.
internal interface IHtmlScriptRuntime : IJavaScriptEngine, IDisposable
{
    void RunWithCancellation(Action action, CancellationToken token);
    JsObject Window { get; }
    JsObject Prototype(string name);
    JsValue GetGlobal(string name);
    void SetGlobal(string name, JsValue value);
    JsValue Invoke(JsFunction function, JsValue receiver, JsValue[] arguments);
    JsValue CreatePromise(out Action<JsValue> resolve, out Action<JsValue> reject);
    void EnqueueMicrotask(Action action);
    void DrainJobs();
}

// Engines with their own object model project the shared DOM bindings into a separate realm.
internal interface IProjectedScriptRuntime : IHtmlScriptRuntime
{
    void RegisterConstructor(JsFunction function, Func<JsValue[], JsValue> create);
    void InstallBindings();
    JsValue GetHandler(JsObject target, string name);
    void UpgradeElement(JsObject element, JsFunction constructor, JsObject prototype);
    bool BindClampedPixels(JsObject source, ShoneJs.Runtime.Builtins.TypedArrayBuiltins.ViewObject view);
    void ReadPixels(JsValue data, Span<byte> bytes);
}

internal sealed class HtmlShoneScriptRuntime(JsEngine engine) : IHtmlScriptRuntime
{
    internal JsEngine Engine => engine;
    internal CancellationToken ExecutionToken { get; private set; }
    public void RunWithCancellation(Action action, CancellationToken token)
    {
        ExecutionToken = token;
        try { action(); }
        finally { ExecutionToken = default; }
    }
    public JsObject Window => (JsObject)GetGlobal("globalThis").Data!;
    public JsObject Prototype(string name) => (JsObject)((JsObject)GetGlobal(name).Data!).Get("prototype").Data!;
    public JsValue GetGlobal(string name) => engine.GetGlobal(name);
    public void SetGlobal(string name, JsValue value) => engine.SetGlobal(name, value);
    public void Execute(string documentName, string source) => engine.Evaluate(source, ExecutionToken);
    public JsValue Invoke(JsFunction function, JsValue receiver, JsValue[] arguments) => engine.Invoke(function, receiver, arguments, ExecutionToken);
    public JsValue CreatePromise(out Action<JsValue> resolve, out Action<JsValue> reject) => engine.CreatePromise(out resolve, out reject);
    public void EnqueueMicrotask(Action action) => engine.EnqueueMicrotask(action);
    public void DrainJobs() => engine.DrainJobs(ExecutionToken);
    public void Dispose() { }
}
