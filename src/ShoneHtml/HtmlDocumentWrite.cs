using System.Text;
using AngleSharp.Dom;
using AngleSharp.Html.Parser;
using ShoneJs.Runtime;

namespace ShoneHtml;

internal sealed partial class HtmlScriptHost
{
    private IElement? _writeParent;
    private INode? _writeBefore;
    private (IElement Body, INode? Before)? _headInsertion;
    private readonly List<Script> _writtenScripts = [];
    private int _scriptCount, _nextScriptIndex, _writeDepth;

    private JsValue WriteDocument(IDocument document, JsValue[] args, bool newline)
    {
        if (document is DetachedXmlDocument) throw TypeError("Cannot write to an XML document");
        var active = document == _page.Document;
        // Async/deferred scripts have no parser insertion point. Do not erase the loaded page.
        if (active && _writeParent is null) return JsValue.Undefined;
        if (_writeDepth >= 16) throw BudgetError("Document write nesting limit exceeded");
        var buffer = new StringBuilder();
        foreach (var arg in args)
        {
            var text = arg.ToJsString();
            if (BrowserOptions is { } options && text.Length > options.MaximumResponseBytes - buffer.Length)
                throw BudgetError("Markup exceeds the page size limit");
            buffer.Append(text);
        }
        if (newline) buffer.Append('\n');
        if (buffer.Length == 0) return JsValue.Undefined;
        var html = buffer.ToString();
        CheckDomText(html, "Markup", checkUtf8: true);
        var parent = active ? _writeParent! : document.Body ?? throw TypeError("Document has no body");
        var before = active ? _writeBefore : null;
        var fragment = document.CreateDocumentFragment();
        foreach (var node in new HtmlParser().ParseFragment(html, parent).ToArray()) fragment.AppendChild(node);
        if (parent == document.Head && document.Body is { } body && fragment.ChildNodes.Any(node =>
            node is IElement { LocalName: not ("script" or "style" or "link" or "meta" or "title" or "base" or "template") } ||
            node is IText text && !string.IsNullOrWhiteSpace(text.Data)))
        {
            // AngleSharp has already parsed the rest of the body. Keep its original
            // start as the boundary across consecutive scripts in the head.
            if (_headInsertion?.Body != body) _headInsertion = (body, body.FirstChild);
            _writeParent = parent = body;
            _writeBefore = before = _headInsertion.Value.Before;
        }
        CheckInsert(parent, fragment);
        AccountNode(fragment, includeRoot: false);
        if (active && _loadCompletion is null && _nextScriptIndex == 0)
        {
            var initial = document.QuerySelectorAll("script");
            _nextScriptIndex = initial.Length;
            _scriptCount = initial.Count(IsInlineClassicScript);
        }
        var scripts = active ? fragment.QuerySelectorAll("script").ToArray() : [];
        parent.InsertBefore(fragment, before?.Parent == parent ? before : null);
        MarkDomDirty(parent);
        foreach (var element in scripts)
        {
            if (_loadCompletion is null && !IsInlineClassicScript(element)) continue;
            if (DescribeScript(element, ++_nextScriptIndex) is not { } script) continue;
            if (++_scriptCount > MaximumScripts) throw BudgetError("Page script limit exceeded.");
            // Run nested inline code synchronously in the existing execution budget. Once
            // blocked on a download, resume subsequent scripts through AdvanceParser instead.
            if (!script.External && !script.Module && !_writtenScripts.Any(s => s.External && !s.Async && !s.Deferred))
            {
                var source = $"script[{script.Index}]";
                _writeDepth++;
                try { Run(source, () => ExecuteClassic(element, source, script.Text)); }
                finally { _writeDepth--; }
            }
            else _writtenScripts.Add(script with { Written = true });
        }
        return JsValue.Undefined;
    }
}
