using System.Runtime.CompilerServices;
using AngleSharp.Dom;
using ShoneJs.Runtime;

namespace ShoneHtml;

internal sealed partial class HtmlScriptHost
{
    private readonly ConditionalWeakTable<IDocument, DomImplementation> _implementations = new();
    private readonly JsObject _documentTypePrototype = new();
    private readonly JsObject _xmlDocumentPrototype = new();

    private sealed class DomImplementation(IDocument document) : JsObject
    {
        public IDocument Document { get; } = document;
        public override string HostObjectTag => "DOMImplementation";
    }

    private static IDocument ImplementationOwner(JsValue receiver) =>
        (receiver.Data as DomImplementation)?.Document ?? throw TypeError("Expected a DOMImplementation");

    private void BindDomImplementation()
    {
        var prototype = new JsObject { Prototype = _engine.Prototype("Object") };
        Constructor("DOMImplementation", 0, _ => throw TypeError("Illegal constructor"), prototype);
        Accessor(_documentPrototype, "implementation", e => JsValue.From(_implementations.GetValue(Document(e),
            document => new DomImplementation(document) { Prototype = prototype })));
        Method(prototype, "hasFeature", 0, (e, _) => { ImplementationOwner(e); return JsValue.From(true); });
        Method(prototype, "createHTMLDocument", 0, (e, a) =>
        {
            var owner = ImplementationOwner(e);
            var title = Arg(a, 0).Type == JsType.Undefined ? null : a[0].ToJsString();
            if (title is not null) CheckDomText(title, "Title");
            var document = owner.Implementation.CreateHtmlDocument("");
            // An omitted title has no element, whereas even an explicit empty string has a text node.
            if (title is not null)
            {
                var element = document.CreateElement("title");
                element.AppendChild(document.CreateTextNode(title));
                document.Head!.AppendChild(element);
            }
            return Wrap(AccountNode(document));
        });
        Method(prototype, "createDocumentType", 3, (e, a) =>
        {
            var owner = ImplementationOwner(e);
            if (a.Length < 3) throw TypeError("createDocumentType requires three arguments");
            var name = a[0].ToJsString();
            var publicId = a[1].ToJsString();
            var systemId = a[2].ToJsString();
            CheckDomText(name, "Document type name");
            CheckDomText(publicId, "Public identifier");
            CheckDomText(systemId, "System identifier");
            try { return Wrap(AccountNode(owner.Implementation.CreateDocumentType(name, publicId, systemId))); }
            catch (DomException error) { throw DomCreationError(error); }
        });
        Method(prototype, "createDocument", 2, (e, a) =>
        {
            var owner = ImplementationOwner(e);
            if (a.Length < 2) throw TypeError("createDocument requires a namespace and qualified name");
            var ns = NamespaceUri(a[0]);
            var name = a[1].Type == JsType.Null ? "" : a[1].ToJsString();
            var doctype = Arg(a, 2).Type is JsType.Null or JsType.Undefined ? null : DocumentType(a[2]);
            var document = new DetachedXmlDocument(owner, ns switch
            {
                "http://www.w3.org/1999/xhtml" => "application/xhtml+xml",
                "http://www.w3.org/2000/svg" => "image/svg+xml",
                _ => "application/xml"
            });
            // Validate before adopting the caller's doctype, so a failed creation leaves its tree intact.
            var root = name.Length == 0 ? null : CreateNamespacedElement(document, ns, name);
            if (doctype is not null)
            {
                MarkDomDirty(doctype.Parent);
                document.AppendChild(doctype);
            }
            if (root is not null) document.AppendChild(root);
            return Wrap(AccountNode(document));
        });

        _documentTypePrototype.Prototype = _nodePrototype;
        Constructor("DocumentType", 0, _ => throw TypeError("Illegal constructor"), _documentTypePrototype);
        Accessor(_documentTypePrototype, "name", e => JsValue.From(DocumentType(e).Name));
        Accessor(_documentTypePrototype, "publicId", e => JsValue.From(DocumentType(e).PublicIdentifier ?? ""));
        Accessor(_documentTypePrototype, "systemId", e => JsValue.From(DocumentType(e).SystemIdentifier ?? ""));
        _xmlDocumentPrototype.Prototype = _documentPrototype;
        Constructor("XMLDocument", 0, _ => throw TypeError("Illegal constructor"), _xmlDocumentPrototype);
        _engine.SetGlobal("HTMLDocument", _engine.GetGlobal("Document"));

        Method(_documentPrototype, "importNode", 1, (e, a) =>
        {
            var target = Document(e);
            var source = Node(Arg(a, 0));
            if (source is IDocument) throw new JsException(Error("NotSupportedError", "Cannot import a document"));
            return Wrap(AccountNode(target.Import(source, Arg(a, 1).ToBoolean())));
        });
        Method(_documentPrototype, "adoptNode", 1, (e, a) =>
        {
            var target = Document(e);
            var source = Node(Arg(a, 0));
            if (source is IDocument) throw new JsException(Error("NotSupportedError", "Cannot adopt a document"));
            var previousParent = source.Parent;
            var changes = CustomCandidates(source);
            var adopted = target.Adopt(source);
            UpdateTreeStyleLinks(changes);
            MarkDomDirty(previousParent);
            return Wrap(adopted);
        });
    }

    private static IDocumentType DocumentType(JsValue value) => Node(value) as IDocumentType ?? throw TypeError("Expected a document type");
    private static string? NamespaceUri(JsValue value) => value.Type is JsType.Null or JsType.Undefined ? null : value.ToJsString();
    private static JsException DomCreationError(DomException error) => new(Error(error.Name + "Error", error.Message));

    private IElement CreateNamespacedElement(IDocument document, string? ns, string name)
    {
        if (ns is not null) CheckDomText(ns, "Namespace URI");
        CheckDomText(name, "Element name");
        try { return document.CreateElement(ns, name); }
        catch (DomException error) { throw DomCreationError(error); }
    }

    // AngleSharp core supplies the namespace-aware tree but no concrete XML document.
    private sealed class DetachedXmlDocument : AngleSharp.Dom.Document
    {
        public DetachedXmlDocument(IDocument source, string contentType) : base(source.Context, new AngleSharp.Text.TextSource(""))
        {
            Entities = source.Entities;
            ContentType = contentType;
        }

        public override IEntityProvider Entities { get; }
        public override IElement DocumentElement => FirstElementChild!;
        public override Element CreateElementFrom(string name, string? prefix, NodeFlags flags) => (Element)CreateElement(null, name);
        protected override void SetTitle(string? title) { }
        public override Node Clone(AngleSharp.Dom.Document owner, bool deep)
        {
            var clone = new DetachedXmlDocument(this, ContentType);
            CloneDocument(clone, deep);
            return clone;
        }
    }

    private void MarkDomDirty(INode? node, string? attribute = null)
    {
        InvalidateFrameWindows(node, attribute);
        var document = node as IDocument ?? node?.Owner;
        var connected = node is not null && TreeRoot(node, composed: true) == document;
        if (connected && document is not null && (attribute is null || attribute.Equals("id", StringComparison.OrdinalIgnoreCase) ||
            attribute.Equals("name", StringComparison.OrdinalIgnoreCase) || attribute.Equals("form", StringComparison.OrdinalIgnoreCase)))
            DocumentNames.Remove(document);
        if (document == _page.Document)
        {
            // Components often build entire subtrees off-document. They can still read
            // live styles, but their boxes cannot affect the page until insertion.
            if (connected)
            {
                _page.MarkDirty();
                if (attribute is null && node is IParentNode imageTree) TrackInsertedImages(imageTree);
                else if (HasLazyImages) QueueGeometryObservation();
            }
            else _page.MarkDetachedStyleDirty();
            _page.MediaDomChanged(node, attribute);
        }
        if (node is IElement element)
        {
            if (HtmlPage.IsHtmlLink(element) && (attribute is null || attribute.Equals("rel", StringComparison.OrdinalIgnoreCase) ||
                attribute.Equals("disabled", StringComparison.OrdinalIgnoreCase) || attribute.Equals("href", StringComparison.OrdinalIgnoreCase)))
                UpdateStyleLink(element);
            if (_definitions.Count != 0) NotifyAttributes(element);
        }
        PrepareInsertedScripts(node);
    }

    private string DocumentUrl(IDocument document) => document == _page.Document ? _page.Address?.AbsoluteUri ?? "about:blank" : document.Url;

    private Uri? DocumentBaseAddress(IDocument document)
    {
        if (document == _page.Document) return _page.BaseAddress;
        return document.QuerySelector("base[href]")?.GetAttribute("href") is { } href &&
            Uri.TryCreate(href, UriKind.Absolute, out var url) && HtmlResources.IsHttpAddress(url) ? url : null;
    }

    private Uri? ResolveElementAddress(IElement element, string reference) =>
        Uri.TryCreate(DocumentBaseAddress(element.Owner!), reference.Trim(), out var url) && HtmlResources.IsHttpAddress(url) ? url : null;
}
