using System.Xml;
using AngleSharp.Dom;
using AngleSharp.Html.Parser;
using ShoneJs.Runtime;

namespace ShoneHtml;

internal sealed partial class HtmlScriptHost
{
    private void BindDomSerialization()
    {
        var parserPrototype = NewObject();
        Method(parserPrototype, "parseFromString", 2, (_, a) =>
        {
            var type = Arg(a, 1).ToJsString().Split(';', 2)[0].Trim().ToLowerInvariant();
            if (type is not ("text/html" or "text/xml" or "application/xml" or "application/xhtml+xml" or "image/svg+xml"))
                throw TypeError("Unsupported DOMParser MIME type");
            var markup = a[0].ToJsString();
            CheckDomText(markup, "Markup", checkUtf8: true);
            IDocument document = type == "text/html" ? new HtmlParser().ParseDocument(markup) : ParseXmlDocument(markup, type);
            return Wrap(AccountNode(document));
        });
        Constructor("DOMParser", 0, _ => JsValue.From(new JsObject { Prototype = parserPrototype }), parserPrototype);

        var serializerPrototype = NewObject();
        Method(serializerPrototype, "serializeToString", 1, (_, a) =>
        {
            var writer = new StringWriter(System.Globalization.CultureInfo.InvariantCulture);
            Node(Arg(a, 0)).ToHtml(writer, AngleSharp.Html.HtmlMarkupFormatter.Instance);
            return JsValue.From(writer.ToString());
        });
        Constructor("XMLSerializer", 0, _ => JsValue.From(new JsObject { Prototype = serializerPrototype }), serializerPrototype);
    }

    private IDocument ParseXmlDocument(string markup, string type)
    {
        var document = new DetachedXmlDocument(_page.Document, type);
        // Accept a doctype, but never load its subset or expand user-defined entities.
        using var reader = XmlReader.Create(new StringReader(markup), new XmlReaderSettings
        {
            DtdProcessing = DtdProcessing.Ignore,
            XmlResolver = null
        });
        INode parent = document;
        var options = BrowserOptions;
        var remaining = (options?.MaximumDocumentNodes ?? 20_000) - _createdNodes - 1;
        var depthLimit = options?.MaximumDocumentDepth ?? 512;
        try
        {
            while (reader.Read())
            {
                _activeScript.ThrowIfCancellationRequested();
                if (reader.NodeType == XmlNodeType.EndElement)
                {
                    parent = parent.Parent!;
                    continue;
                }
                if (reader.NodeType == XmlNodeType.XmlDeclaration || parent == document && reader.NodeType == XmlNodeType.Whitespace)
                    continue;
                // Bound the tree as it is built, including malformed inputs that never reach AccountNode.
                if (--remaining < 0 || reader.Depth >= depthLimit)
                    throw BudgetError("Page DOM size or depth limit exceeded");
                switch (reader.NodeType)
                {
                    case XmlNodeType.Element:
                        var element = document.CreateElement(reader.NamespaceURI.Length == 0 ? null : reader.NamespaceURI, reader.Name);
                        while (reader.MoveToNextAttribute())
                        {
                            _activeScript.ThrowIfCancellationRequested();
                            element.SetAttribute(reader.NamespaceURI.Length == 0 ? null : reader.NamespaceURI, reader.Name, reader.Value);
                        }
                        reader.MoveToElement();
                        parent.AppendChild(element);
                        if (!reader.IsEmptyElement) parent = element;
                        break;
                    case XmlNodeType.Comment:
                        parent.AppendChild(document.CreateComment(reader.Value));
                        break;
                    case XmlNodeType.ProcessingInstruction:
                        parent.AppendChild(document.CreateProcessingInstruction(reader.Name, reader.Value));
                        break;
                    case XmlNodeType.Text or XmlNodeType.CDATA or XmlNodeType.Whitespace or XmlNodeType.SignificantWhitespace:
                        parent.AppendChild(document.CreateTextNode(reader.Value));
                        break;
                }
            }
            return document;
        }
        catch (Exception error) when (error is XmlException or DomException)
        {
            // Do not expose a partial tree or host-specific diagnostics to script.
            var failed = new DetachedXmlDocument(_page.Document, type);
            var root = failed.CreateElement("http://www.mozilla.org/newlayout/xml/parsererror.xml", "parsererror");
            root.TextContent = "Invalid XML";
            failed.AppendChild(root);
            return failed;
        }
    }
}
