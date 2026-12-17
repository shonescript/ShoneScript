using System.Globalization;
using System.Net;
using System.Text;
using System.Text.Json;
using Markdig;
using ShoneJs;
using ShoneJs.Parsing;
using ShoneJs.Runtime;

namespace ShoneHtml;

internal static class HtmlDocumentSource
{
    private const int MaximumJsonLength = 4_000_000;
    private const int MaximumMarkupLength = 8_000_000;
    internal const string RawTextAttribute = "data-shone-document-raw-text";
    internal readonly record struct Markup(string Html, IReadOnlyList<string>? RawText = null);

    private static readonly MarkdownPipeline MarkdownPipeline = new MarkdownPipelineBuilder()
        .UsePipeTables().UseTaskLists().DisableHtml().Build();

    private static readonly HashSet<string> DocumentTags = new(StringComparer.OrdinalIgnoreCase)
    {
        "html", "head", "body", "title", "main", "article", "section", "nav", "aside", "header", "footer",
        "div", "span", "p", "h1", "h2", "h3", "h4", "h5", "h6", "a", "img", "figure", "figcaption",
        "blockquote", "pre", "code", "em", "strong", "b", "i", "u", "s", "small", "sub", "sup", "mark",
        "br", "hr", "ul", "ol", "li", "dl", "dt", "dd", "table", "caption", "thead", "tbody", "tfoot",
        "tr", "th", "td", "details", "summary", "button", "label"
    };

    internal static Markup ToMarkup(string source, HtmlPageOptions options, bool allowEvaluation, CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        if (LooksLikeMarkup(source.AsSpan())) return new(source);
        if (allowEvaluation && TryEvaluate(source, options, token) is { } computed) return computed;
        token.ThrowIfCancellationRequested();
        var html = Markdown.ToHtml(source, MarkdownPipeline);
        token.ThrowIfCancellationRequested();
        return new("<!doctype html>" + html);
    }

    private static bool LooksLikeMarkup(ReadOnlySpan<char> source)
    {
        source = source.TrimStart().TrimStart('\uFEFF').Trim();
        while (source.StartsWith("<!--", StringComparison.Ordinal))
        {
            var end = source.IndexOf("-->", StringComparison.Ordinal);
            if (end < 0) return true;
            source = source[(end + 3)..].TrimStart();
            if (source.IsEmpty) return true;
        }

        if (source.StartsWith("<!doctype html", StringComparison.OrdinalIgnoreCase) &&
            source.Length > 14 && (source[14] == '>' || char.IsWhiteSpace(source[14]))) return true;
        if (source.IsEmpty) return true;
        if (source[0] == '<' && IsTagStart(source, out _)) return true;

        // HTML fragments can start with a text node. Avoid taking Markdown with block syntax
        // or fenced examples just because it contains an HTML end tag.
        if (source[^1] != '>' || source[0] is '#' or '>' or '`' or '*' or '-' or '+' or '[') return false;
        var firstTag = source.IndexOf('<');
        var lastTag = source.LastIndexOf('<');
        return firstTag > 0 && source[..firstTag].IndexOfAny('\r', '\n') < 0 &&
            IsTagStart(source[firstTag..], out var closing) && !closing && IsTagStart(source[lastTag..], out _);
    }

    private static bool IsTagStart(ReadOnlySpan<char> source, out bool closing)
    {
        closing = source.Length > 1 && source[1] == '/';
        var start = closing ? 2 : 1;
        if (source.Length <= start || !char.IsAsciiLetter(source[start])) return false;
        var end = start + 1;
        while (end < source.Length && (char.IsAsciiLetterOrDigit(source[end]) || source[end] == '-')) end++;
        if (end == source.Length || (source[end] is not ('>' or '/') && !char.IsWhiteSpace(source[end])) ||
            (source[end] == '/' && (end + 1 == source.Length || source[end + 1] != '>')) || !source[end..].Contains('>')) return false;
        return true;
    }

    private static Markup? TryEvaluate(string source, HtmlPageOptions options, CancellationToken token)
    {
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(token);
        timeout.CancelAfter(options.ScriptTimeout < options.PageScriptTimeout ? options.ScriptTimeout : options.PageScriptTimeout);
        var engineOptions = new JsEngineOptions { IsolateSymbolRegistry = true };
        if (source.Length > engineOptions.MaximumSourceLength) return null;
        engineOptions.MaximumLoopIterations = options.MaximumLoopIterations;
        engineOptions.MaximumExecutionSteps = options.MaximumExecutionSteps;
        var engine = new JsEngine(engineOptions);
        var json = engine.GetGlobal("JSON");
        var stringify = (JsFunction)((JsObject)json.Data!).Get("stringify").Data!;
        try
        {
            if (engine.Evaluate(source, timeout.Token) is not { Type: JsType.Object } value) return null;
            if (engine.Invoke(stringify, json, [value], timeout.Token).Data is not string serialized ||
                serialized.Length > MaximumJsonLength) return null;
            using var document = JsonDocument.Parse(serialized, new JsonDocumentOptions { MaxDepth = 256 });
            var renderer = new JsonHtmlRenderer(timeout.Token);
            renderer.Write(document.RootElement);
            return renderer.GetMarkup();
        }
        catch (Exception error) when (error is JsSyntaxException or InvalidOperationException or JsonException ||
            error is OperationCanceledException && !token.IsCancellationRequested)
        {
            return null;
        }
    }

    private sealed class JsonHtmlRenderer(CancellationToken token)
    {
        private readonly StringBuilder _html = new("<!doctype html>");
        private List<string>? _rawText;
        private int _rawTextLength;

        public void Write(JsonElement value)
        {
            token.ThrowIfCancellationRequested();
            switch (value.ValueKind)
            {
                case JsonValueKind.Object when value.TryGetProperty("type", out var type) &&
                    type.ValueKind == JsonValueKind.String && type.GetString() is { Length: > 0 } nodeType:
                    WriteNode(value, nodeType);
                    break;
                case JsonValueKind.Object:
                    _html.Append("<dl>");
                    foreach (var property in value.EnumerateObject()) WriteProperty(property);
                    _html.Append("</dl>");
                    break;
                case JsonValueKind.Array:
                    _html.Append("<ul>");
                    foreach (var item in value.EnumerateArray())
                    {
                        _html.Append("<li>");
                        Write(item);
                        _html.Append("</li>");
                    }
                    _html.Append("</ul>");
                    break;
                default:
                    _html.Append(WebUtility.HtmlEncode(ScalarText(value)));
                    break;
            }
            CheckLength();
        }

        private void WriteNode(JsonElement node, string nodeType)
        {
            var tag = nodeType.ToLowerInvariant();
            var rawText = tag is "script" or "style" ? ReadRawText(node, tag) : null;
            var known = rawText is not null || DocumentTags.Contains(nodeType);
            if (!known) tag = "div";
            _html.Append('<').Append(tag);
            if (!known) WriteAttribute("data-type", nodeType);
            if (!node.TryGetProperty("id", out _) && node.TryGetProperty("name", out var name) && name.ValueKind == JsonValueKind.String)
                WriteAttribute("id", name.GetString()!);
            foreach (var property in node.EnumerateObject())
            {
                if (!IsAttribute(tag, property.Name) || !IsScalar(property.Value)) continue;
                var text = ScalarText(property.Value);
                if (property.Name is not ("href" or "src") || IsDocumentUrl(text)) WriteAttribute(property.Name, text);
            }
            if (rawText is not null)
            {
                // The parser installs raw bodies as DOM text so they cannot affect HTML tokenization.
                _rawText ??= [];
                WriteAttribute(RawTextAttribute, _rawText.Count.ToString(CultureInfo.InvariantCulture));
                _rawText.Add(rawText);
                _rawTextLength += rawText.Length;
                _html.Append("></").Append(tag).Append('>');
                return;
            }

            _html.Append('>');
            if (tag is "br" or "hr" or "img") return;

            if (node.TryGetProperty("value", out var value)) Write(value);
            if (node.TryGetProperty("text", out var textValue)) Write(textValue);
            var hasFields = false;
            foreach (var property in node.EnumerateObject())
            {
                if (property.Name is "type" or "name" or "value" or "text" or "children" ||
                    IsAttribute(tag, property.Name) && IsScalar(property.Value)) continue;
                if (!hasFields) _html.Append("<dl>");
                hasFields = true;
                WriteProperty(property);
            }
            if (hasFields) _html.Append("</dl>");
            if (node.TryGetProperty("children", out var children) && children.ValueKind == JsonValueKind.Array)
                foreach (var child in children.EnumerateArray()) Write(child);
            _html.Append("</").Append(tag).Append('>');
        }

        private static string? ReadRawText(JsonElement node, string tag)
        {
            string? body = null;
            foreach (var property in node.EnumerateObject())
            {
                if (property.Name is "type" or "name" || IsAttribute(tag, property.Name) && IsScalar(property.Value)) continue;
                if (property.Name is not ("value" or "text") || property.Value.ValueKind != JsonValueKind.String || body is not null)
                    return null;
                body = property.Value.GetString();
            }
            return body;
        }

        private void WriteProperty(JsonProperty property)
        {
            _html.Append("<dt>").Append(WebUtility.HtmlEncode(property.Name)).Append("</dt><dd>");
            Write(property.Value);
            _html.Append("</dd>");
        }

        private void WriteAttribute(string name, string value)
        {
            _html.Append(' ').Append(name).Append("=\"").Append(WebUtility.HtmlEncode(value)).Append('"');
            CheckLength();
        }

        private void CheckLength()
        {
            if (_html.Length + _rawTextLength > MaximumMarkupLength) throw new JsonException("Generated document is too large.");
        }

        public Markup GetMarkup() => new(_html.ToString(), _rawText);

        private static bool IsAttribute(string tag, string name) => name is "id" or "class" or "lang" or "dir" ||
            tag == "a" && name == "href" || tag == "img" && name is "src" or "alt" or "width" or "height";

        private static bool IsDocumentUrl(string text) => !text.Any(char.IsControl) &&
            Uri.TryCreate(text.Trim(), UriKind.RelativeOrAbsolute, out var uri) &&
            (uri.IsAbsoluteUri ? uri.Scheme is "http" or "https" : !text.TrimStart().Contains(':'));

        private static bool IsScalar(JsonElement value) => value.ValueKind is not (JsonValueKind.Array or JsonValueKind.Object or JsonValueKind.Null);
        private static string ScalarText(JsonElement value) => value.ValueKind == JsonValueKind.String ? value.GetString()! : value.GetRawText();
    }
}
