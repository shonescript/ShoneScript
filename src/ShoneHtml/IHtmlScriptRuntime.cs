using ShoneJs;
using ShoneJs.Runtime;

namespace ShoneHtml;

// Objects whose indexed or named properties are computed on demand (collections, style, dataset).
internal interface ILiveScriptObject;

// JsValue/JsObject describe the host bindings. Only the selected runtime executes page code.
internal interface IHtmlScriptRuntime : IJavaScriptEngine, IDisposable
{
    JsObject Window { get; }
    JsObject Prototype(string name);
    JsValue GetGlobal(string name);
    void SetGlobal(string name, JsValue value);
    JsValue Invoke(JsFunction function, JsValue receiver, JsValue[] arguments);
    JsValue CreatePromise(out Action<JsValue> resolve, out Action<JsValue> reject);
    void EnqueueMicrotask(Action action);
    void DrainJobs();
}

internal sealed class HtmlShoneScriptRuntime(JsEngine engine) : IHtmlScriptRuntime
{
    internal JsEngine Engine => engine;
    public JsObject Window => (JsObject)GetGlobal("globalThis").Data!;
    public JsObject Prototype(string name) => (JsObject)((JsObject)GetGlobal(name).Data!).Get("prototype").Data!;
    public JsValue GetGlobal(string name) => engine.GetGlobal(name);
    public void SetGlobal(string name, JsValue value) => engine.SetGlobal(name, value);
    public void Execute(string documentName, string source) => ((IJavaScriptEngine)engine).Execute(documentName, source);
    public JsValue Invoke(JsFunction function, JsValue receiver, JsValue[] arguments) => engine.Invoke(function, receiver, arguments);
    public JsValue CreatePromise(out Action<JsValue> resolve, out Action<JsValue> reject) => engine.CreatePromise(out resolve, out reject);
    public void EnqueueMicrotask(Action action) => engine.EnqueueMicrotask(action);
    public void DrainJobs() => engine.DrainJobs();
    public void Dispose() { }
}
