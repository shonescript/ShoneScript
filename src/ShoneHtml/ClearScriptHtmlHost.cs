using AngleSharp.Dom;
using Microsoft.ClearScript;
using Microsoft.ClearScript.V8;
using ShoneJs;

namespace ShoneHtml;

/// <summary>One V8 context per trusted inline document. Only primitive values cross the DOM bridge.</summary>
internal sealed class ClearScriptHtmlHost : IHtmlScriptHost, IJavaScriptEngine
{
    private readonly HtmlPage _page;
    private readonly Action<HtmlScriptError>? _report;
    private readonly V8ScriptEngine _engine = new();
    private readonly ScriptObject _dispatch;
    private readonly Dictionary<IElement, int> _ids = new(ReferenceEqualityComparer.Instance);
    private readonly List<IElement> _elements = [];

    public ClearScriptHtmlHost(HtmlPage page, HtmlPageOptions options)
    {
        _page = page;
        _report = options.OnScriptError;
        try
        {
            _engine.DisableExtensionMethods = true;
            _engine.ContinuationCallback = () => !page.Lifetime.IsCancellationRequested;
            _engine.AddHostObject("__dom", new Func<int, string, string, string, object?>(Dom));
            _dispatch = (ScriptObject)_engine.Evaluate("dom.js", Bootstrap);
        }
        catch
        {
            _engine.Dispose();
            throw;
        }
    }

    private int Id(IElement? element)
    {
        if (element is null) return 0;
        if (_ids.TryGetValue(element, out var id)) return id;
        _elements.Add(element);
        return _ids[element] = _elements.Count;
    }

    private object? Dom(int id, string operation, string key, string value)
    {
        var document = _page.Document;
        switch (operation)
        {
            case "byId": return Id(document.GetElementById(key));
            case "create": return Id(document.CreateElement(key));
            case "query": return Id(id == 0 ? document.QuerySelector(key) : _elements[id - 1].QuerySelector(key));
        }
        var element = _elements[id - 1];
        switch (operation)
        {
            case "parent": return Id(element.ParentElement);
            case "text": return element.TextContent;
            case "html": return element.InnerHtml;
            case "attr": return element.GetAttribute(key);
            case "setText": element.TextContent = value; break;
            case "setHtml": element.InnerHtml = value; break;
            case "setAttr": element.SetAttribute(key, value); break;
            case "removeAttr": element.RemoveAttribute(key); break;
            case "append": element.AppendChild(_elements[int.Parse(key) - 1]); break;
            case "remove": element.Remove(); break;
            default: throw new ArgumentException(operation);
        }
        _page.MarkDirty();
        return null;
    }

    void IJavaScriptEngine.Execute(string documentName, string source) => _engine.Execute(documentName, source);

    public void RunInlineScript(string text, int index)
    {
        var name = $"script[{index}]";
        try { ((IJavaScriptEngine)this).Execute(name, text); }
        catch (ScriptEngineException error) { _report?.Invoke(new(name, error)); }
    }

    public void FinishParsing()
    {
        Dispatch(0, "DOMContentLoaded", true, false);
        Dispatch(-1, "load", false, false);
    }

    private bool Dispatch(int id, string type, bool bubbles, bool cancelable)
    {
        try { return _dispatch.Invoke(false, id, type, bubbles, cancelable) is not false; }
        catch (ScriptEngineException error)
        {
            _report?.Invoke(new(type, error));
            return true;
        }
    }

    public bool DispatchEvent(IElement target, string type, bool bubbles, bool cancelable)
    {
        var result = Dispatch(Id(target), type, bubbles, cancelable);
        _page.PublishChanges();
        return result;
    }

    // No navigation, form validation or timer queue in the inline-only host.
    public void NotifyHistory(Uri previous, bool traversing) { }
    public bool ValidateForm(IElement element, bool report) => true;
    public void PumpFrame() { }
    public void PumpTasks() { }
    public void Dispose() => _engine.Dispose();

    private const string Bootstrap = """
        (dom => {
            const cache = new Map(), listeners = new WeakMap(), ids = new WeakMap();
            function events(target) {
                const handlers = new Map();
                listeners.set(target, handlers);
                target.addEventListener = (type, fn) => {
                    if (!handlers.has(type)) handlers.set(type, new Set());
                    handlers.get(type).add(fn);
                };
                target.removeEventListener = (type, fn) => handlers.get(type)?.delete(fn);
                return target;
            }
            function wrap(id) {
                if (!id) return null;
                if (cache.has(id)) return cache.get(id);
                const call = (op, key = '', value = '') => dom(id, op, String(key), String(value));
                const node = events({
                    get textContent() { return call('text'); },
                    set textContent(v) { call('setText', '', v ?? ''); },
                    get innerHTML() { return call('html'); },
                    set innerHTML(v) { call('setHtml', '', v ?? ''); },
                    get id() { return call('attr', 'id') ?? ''; },
                    set id(v) { call('setAttr', 'id', v); },
                    get className() { return call('attr', 'class') ?? ''; },
                    set className(v) { call('setAttr', 'class', v); },
                    get parentElement() { return wrap(call('parent')); },
                    getAttribute: key => call('attr', key),
                    setAttribute: (key, value) => call('setAttr', key, value),
                    removeAttribute: key => call('removeAttr', key),
                    querySelector: selector => wrap(call('query', selector)),
                    appendChild(child) { call('append', ids.get(child)); return child; },
                    remove: () => call('remove')
                });
                cache.set(id, node);
                ids.set(node, id);
                return node;
            }
            globalThis.window = events(globalThis);
            globalThis.document = events({
                readyState: 'loading',
                get body() { return this.querySelector('body'); },
                get documentElement() { return this.querySelector('html'); },
                getElementById: key => wrap(dom(0, 'byId', String(key), '')),
                querySelector: key => wrap(dom(0, 'query', String(key), '')),
                createElement: tag => wrap(dom(0, 'create', String(tag), ''))
            });
            return (id, type, bubbles, cancelable) => {
                if (id === 0) document.readyState = 'interactive';
                if (id === -1) document.readyState = 'complete';
                const target = id < 0 ? window : id === 0 ? document : wrap(id);
                const path = [target];
                if (bubbles && target !== window) {
                    for (let p = target.parentElement; p; p = p.parentElement) path.push(p);
                    if (target !== document) path.push(document);
                    path.push(window);
                }
                let stopped = false;
                const event = { type, target, bubbles, cancelable, defaultPrevented: false,
                    preventDefault() { if (cancelable) this.defaultPrevented = true; },
                    stopPropagation() { stopped = true; }
                };
                for (const current of path) {
                    event.currentTarget = current;
                    for (const fn of listeners.get(current).get(type) ?? []) fn.call(current, event);
                    if (current['on' + type]?.call(current, event) === false) event.preventDefault();
                    if (stopped) break;
                }
                return !event.defaultPrevented;
            };
        })(__dom)
        """;
}
