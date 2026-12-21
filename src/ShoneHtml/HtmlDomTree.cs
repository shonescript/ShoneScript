using AngleSharp.Dom;
using ShoneJs.Runtime;

namespace ShoneHtml;

internal sealed partial class HtmlScriptHost
{
    private readonly JsObject _textPrototype = new(), _commentPrototype = new();

    private void BindDomTree()
    {
        Constructor("Node", 0, _ => throw TypeError("Illegal constructor"), _nodePrototype);
        Constructor("Element", 0, _ => throw TypeError("Illegal constructor"), _elementPrototype);
        Constructor("HTMLElement", 0, ConstructProjectedHtmlElement, _htmlElementPrototype,
            constructWithTarget: Renderer is null && _engine is HtmlShoneScriptRuntime ? (_, target) => ConstructHtmlElement(target) : null);
        var character = new JsObject { Prototype = _nodePrototype };
        Constructor("CharacterData", 0, _ => throw TypeError("Illegal constructor"), character);
        _textPrototype.Prototype = _commentPrototype.Prototype = character;
        Constructor("Text", 0, a => Wrap(CreateText(a.Length == 0 ? "" : a[0].ToJsString())), _textPrototype);
        Constructor("Comment", 0, a =>
        {
            var value = a.Length == 0 ? "" : a[0].ToJsString();
            CheckDomText(value, "Comment");
            return Wrap(AccountNode(_page.Document.CreateComment(value)));
        }, _commentPrototype);
        Accessor(character, "data", e => JsValue.From(CharacterData(e).Data), (e, v) =>
        {
            var node = CharacterData(e);
            var value = v.Type == JsType.Null ? "" : v.ToJsString();
            CheckDomText(value, "Character data");
            node.Data = value;
            MarkDomDirty(node);
        });
        Accessor(character, "length", e => JsValue.From((double)CharacterData(e).Length));
        Accessor(character, "previousElementSibling", e => Wrap(CharacterData(e).PreviousElementSibling));
        Accessor(character, "nextElementSibling", e => Wrap(CharacterData(e).NextElementSibling));
        Method(character, "substringData", 2, (e, a) => EditCharacterData(CharacterData(e), a, DataOperation.Substring));
        Method(character, "appendData", 1, (e, a) => EditCharacterData(CharacterData(e), a, DataOperation.Append));
        Method(character, "insertData", 2, (e, a) => EditCharacterData(CharacterData(e), a, DataOperation.Insert));
        Method(character, "deleteData", 2, (e, a) => EditCharacterData(CharacterData(e), a, DataOperation.Delete));
        Method(character, "replaceData", 3, (e, a) => EditCharacterData(CharacterData(e), a, DataOperation.Replace));
        Accessor(_textPrototype, "wholeText", e => JsValue.From(TextNode(e).Text));
        Method(_textPrototype, "splitText", 1, (e, a) =>
        {
            var text = TextNode(e);
            if (a.Length == 0) throw TypeError("Expected a text offset");
            var offset = CharacterOffset(text, a[0]);
            var rest = CreateText(text.Data[offset..], text.Owner);
            if (text.Parent is { } parent)
            {
                CheckInsert(parent, rest);
                parent.InsertBefore(rest, text.NextSibling);
            }
            text.Data = text.Data[..offset];
            MarkDomDirty(text.Parent ?? text);
            return Wrap(rest);
        });
        Method(_nodePrototype, "normalize", 0, (e, _) =>
        {
            var node = Node(e);
            node.Normalize();
            MarkDomDirty(node);
            return JsValue.Undefined;
        });
        Constructor("Document", 0, _ => throw TypeError("Illegal constructor"), _documentPrototype);
        Constructor("DocumentFragment", 0, _ => Wrap(AccountNode(_page.Document.CreateDocumentFragment())), _fragmentPrototype);

        Method(_fragmentPrototype, "getElementById", 1, (e, a) => Wrap(Fragment(e).GetElementById(Arg(a, 0).ToJsString())));
        Method(_fragmentPrototype, "querySelector", 1, (e, a) => Wrap(Fragment(e).QuerySelector(Arg(a, 0).ToJsString())));
        Method(_fragmentPrototype, "querySelectorAll", 1, (e, a) =>
        {
            var matches = Fragment(e).QuerySelectorAll(Arg(a, 0).ToJsString()).ToArray();
            return NodeList(() => matches);
        });
        foreach (var prototype in new[] { _elementPrototype, _fragmentPrototype, _documentPrototype })
        {
            Method(prototype, "prepend", 0, (e, a) => MutateChildren(Node(e), a, ChildMutation.Prepend));
            Method(prototype, "append", 0, (e, a) => MutateChildren(Node(e), a, ChildMutation.Append));
            Method(prototype, "replaceChildren", 0, (e, a) => MutateChildren(Node(e), a, ChildMutation.ReplaceChildren));
        }
        foreach (var prototype in new[] { _elementPrototype, character, _documentTypePrototype })
        {
            Method(prototype, "before", 0, (e, a) => MutateChildren(Node(e), a, ChildMutation.Before));
            Method(prototype, "after", 0, (e, a) => MutateChildren(Node(e), a, ChildMutation.After));
            Method(prototype, "replaceWith", 0, (e, a) => MutateChildren(Node(e), a, ChildMutation.ReplaceWith));
            Method(prototype, "remove", 0, (e, _) => MutateChildren(Node(e), [], ChildMutation.ReplaceWith));
        }
        Method(_elementPrototype, "getHTML", 0, (e, _) => JsValue.From(Element(e).InnerHtml));
        Method(_elementPrototype, "insertAdjacentElement", 2, (e, a) => InsertAdjacent(Element(e), a, AdjacentKind.Element));
        Method(_elementPrototype, "insertAdjacentText", 2, (e, a) => InsertAdjacent(Element(e), a, AdjacentKind.Text));
        Method(_elementPrototype, "insertAdjacentHTML", 2, (e, a) => InsertAdjacent(Element(e), a, AdjacentKind.Html));
        Method(_elementPrototype, "toggleAttribute", 1, (e, a) =>
        {
            var element = Element(e);
            if (a.Length == 0) throw TypeError("toggleAttribute requires an attribute name");
            var name = a[0].ToJsString();
            if (!IsDomName(name)) throw new JsException(Error("InvalidCharacterError", "Invalid attribute name"));
            CheckDomText(name, "Attribute name");
            var had = element.HasAttribute(name);
            var force = a.Length == 1 ? !had : a[1].ToBoolean();
            if (force == had) return JsValue.From(had);
            if (force) element.SetAttribute(name, ""); else element.RemoveAttribute(name);
            OnPlainAttributeChanged(element, name, removed: !force);
            MarkDomDirty(element, name);
            return JsValue.From(force);
        });
        BindTraversal();
        BindDomSerialization();
    }

    private static ICharacterData CharacterData(JsValue value) => Node(value) as ICharacterData ?? throw TypeError("Expected character data");
    private static IText TextNode(JsValue value) => Node(value) as IText ?? throw TypeError("Expected a text node");

    private int CharacterOffset(ICharacterData node, JsValue value)
    {
        var offset = DomUnsignedLong(value);
        if (offset > node.Length) throw new JsException(NewDomException("IndexSizeError", "Offset exceeds the length of the data"));
        return (int)offset;
    }

    private enum DataOperation { Substring, Append, Insert, Delete, Replace }

    private JsValue EditCharacterData(ICharacterData node, JsValue[] args, DataOperation operation)
    {
        var required = operation switch { DataOperation.Append => 1, DataOperation.Replace => 3, _ => 2 };
        if (args.Length < required) throw TypeError("Missing character data arguments");
        var start = operation == DataOperation.Append ? node.Length : CharacterOffset(node, args[0]);
        var count = operation is DataOperation.Append or DataOperation.Insert
            ? 0 : (int)Math.Min(DomUnsignedLong(args[1]), (uint)(node.Length - start));
        if (operation == DataOperation.Substring) return JsValue.From(node.Data.Substring(start, count));
        var value = operation == DataOperation.Delete ? "" : args[required - 1].ToJsString();
        var result = string.Concat(node.Data.AsSpan(0, start), value, node.Data.AsSpan(start + count));
        CheckDomText(result, "Character data");
        node.Data = result;
        MarkDomDirty(node);
        return JsValue.Undefined;
    }

    private enum AdjacentKind { Element, Text, Html }

    private JsValue InsertAdjacent(IElement target, JsValue[] args, AdjacentKind kind)
    {
        if (args.Length < 2) throw TypeError("Expected an insertion position and content");
        var position = args[0].ToJsString();
        var element = kind == AdjacentKind.Element ? Element(args[1]) : null;
        var text = element is null ? args[1].ToJsString() : "";
        (INode? parent, INode? before) = position.ToLowerInvariant() switch
        {
            "beforebegin" => (target.Parent, target),
            "afterbegin" => (target, target.FirstChild),
            "beforeend" => (target, null),
            "afterend" => (target.Parent, target.NextSibling),
            _ => throw new JsException(NewDomException("SyntaxError", "Invalid insertion position"))
        };
        if (kind == AdjacentKind.Html && parent is null or IDocument)
            throw new JsException(NewDomException("NoModificationAllowedError", "Cannot insert markup without a non-document parent"));
        if (parent is null) return element is null ? JsValue.Undefined : JsValue.Null;
        if (parent is IDocument)
            throw new JsException(NewDomException("HierarchyRequestError", "Cannot insert text or a second document element"));

        INode child;
        if (kind == AdjacentKind.Html) child = StageMarkup(parent, text, adjacent: true);
        else
        {
            child = element ?? CreateText(text, target.Owner);
            CheckInsert(parent, child);
        }
        var previous = child.Parent;
        var changes = CustomCandidates(child);
        parent.InsertBefore(child, ReferenceEquals(before, child) ? child.NextSibling : before);
        ReactToTreeChange(changes);
        if (previous is not null && previous != parent) MarkDomDirty(previous);
        MarkDomDirty(parent);
        return element is null ? JsValue.Undefined : Wrap(element);
    }

    private static bool IsDomName(string text)
    {
        try { System.Xml.XmlConvert.VerifyName(text); return true; }
        catch (System.Xml.XmlException) { return false; }
    }

    private static IDocumentFragment Fragment(JsValue value) => Node(value) as IDocumentFragment ?? throw TypeError("Expected a document fragment");

    private enum ChildMutation { Prepend, Append, ReplaceChildren, Before, After, ReplaceWith }

    private JsValue MutateChildren(INode target, JsValue[] args, ChildMutation operation)
    {
        var sibling = operation is ChildMutation.Before or ChildMutation.After or ChildMutation.ReplaceWith;
        if (sibling && target is not (IElement or ICharacterData or IDocumentType)) throw TypeError("Expected a child node");
        if (!sibling && target is not IParentNode) throw TypeError("Expected a parent node");
        var owner = target as IDocument ?? target.Owner!;
        var children = new INode[args.Length];
        for (var i = 0; i < args.Length; i++)
            children[i] = args[i].Data is NodeObject node ? node.Node : CreateText(args[i].ToJsString(), owner);
        var parent = sibling ? target.Parent : target;
        if (parent is null) return JsValue.Undefined;
        var replaceAll = operation == ChildMutation.ReplaceChildren;
        var replace = operation == ChildMutation.ReplaceWith;
        if (children.Length == 0 && !replaceAll)
        {
            if (replace)
            {
                parent.RemoveChild(target);
                ReactToTreeChange(CustomCandidates(target));
                MarkDomDirty(parent);
            }
            return JsValue.Undefined;
        }

        var moving = new HashSet<INode>(children, ReferenceEqualityComparer.Instance);
        HashSet<INode>? oldParents = null;
        foreach (var child in moving)
        {
            if (child is IDocument or IAttr || child is IDocumentType && (parent is not IDocument || children.Length != 1))
                throw new JsException(NewDomException("HierarchyRequestError", "Invalid child node"));
            if (replace && child.Contains(parent)) throw TypeError("A replacement cannot contain its parent");
            CheckInsert(parent, child);
            if (child.Parent is { } previousParent && previousParent != parent)
                (oldParents ??= new(ReferenceEqualityComparer.Instance)).Add(previousParent);
        }
        // Find the first surviving reference node before moving any arguments.
        var before = operation switch
        {
            ChildMutation.Prepend => parent.FirstChild,
            ChildMutation.Before => target,
            ChildMutation.After or ChildMutation.ReplaceWith => target.NextSibling,
            _ => null
        };
        while (before is not null && moving.Contains(before)) before = before.NextSibling;
        if (parent is IDocument document)
            ValidateDocumentChildren(document, children, before, replaceAll, replace ? target : null);

        var previous = replaceAll ? CustomChildren(parent) : replace ? CustomCandidates(target) : null;
        var changes = CustomCandidates(children);
        INode? insertion = null;
        if (children.Length == 1) insertion = children[0];
        else if (children.Length > 1)
        {
            insertion = owner.CreateDocumentFragment();
            foreach (var child in children) insertion.AppendChild(child);
        }
        if (replaceAll)
        {
            foreach (var child in parent.ChildNodes.ToArray()) parent.RemoveChild(child);
        }
        else if (replace && target.Parent == parent) parent.RemoveChild(target);
        if (insertion is not null) parent.InsertBefore(insertion, before);
        ReactToTreeChange(previous);
        ReactToTreeChange(changes);
        if (oldParents is not null)
            foreach (var oldParent in oldParents) MarkDomDirty(oldParent);
        MarkDomDirty(parent);
        return JsValue.Undefined;
    }

    private void ValidateDocumentChildren(IDocument document, INode[] children, INode? before, bool replaceAll, INode? replaced)
    {
        // Check the final document order before detaching anything from the live tree.
        var inserted = children.SelectMany(node => node is IDocumentFragment ? node.ChildNodes.AsEnumerable() : [node])
            .Distinct<INode>(ReferenceEqualityComparer.Instance).ToArray();
        var result = document.ChildNodes.Where(node => !replaceAll && node != replaced && !inserted.Contains(node)).ToList();
        result.InsertRange(before is null ? result.Count : result.IndexOf(before), inserted);
        if (result.Any(node => node is IText) || result.Count(node => node is IElement) > 1 ||
            result.Count(node => node is IDocumentType) > 1 || result.SkipWhile(node => node is not IElement).Any(node => node is IDocumentType))
            throw new JsException(NewDomException("HierarchyRequestError", "Invalid document children"));
    }

    private void BindTraversal()
    {
        var walker = NewObject();
        var iterator = NewObject();
        foreach (var (name, prototype) in new[] { ("TreeWalker", walker), ("NodeIterator", iterator) })
        {
            Constructor(name, 0, _ => throw TypeError("Illegal constructor"), prototype);
            Accessor(prototype, "root", e => Wrap(Cursor(e).Root));
            Accessor(prototype, "whatToShow", e => JsValue.From((double)Cursor(e).Mask));
            Accessor(prototype, "filter", e => Cursor(e).Filter);
        }
        Accessor(walker, "currentNode", e => Wrap(Walker(e).Current), (e, v) => Walker(e).Current = Node(v));
        Method(walker, "nextNode", 0, (e, _) => Wrap(Walker(e).ToNext()));
        Method(walker, "previousNode", 0, (e, _) => Wrap(Walker(e).ToPrevious()));
        Method(walker, "parentNode", 0, (e, _) => Wrap(Walker(e).ToParent()));
        Method(walker, "firstChild", 0, (e, _) => Wrap(Walker(e).ToFirst()));
        Method(walker, "lastChild", 0, (e, _) => Wrap(Walker(e).ToLast()));
        Method(walker, "nextSibling", 0, (e, _) => Wrap(Walker(e).ToNextSibling()));
        Method(walker, "previousSibling", 0, (e, _) => Wrap(Walker(e).ToPreviousSibling()));
        Accessor(iterator, "referenceNode", e => Wrap(Iterator(e).Reference));
        Accessor(iterator, "pointerBeforeReferenceNode", e => JsValue.From(Iterator(e).IsBeforeReference));
        Method(iterator, "nextNode", 0, (e, _) => Wrap(Iterator(e).Next()));
        Method(iterator, "previousNode", 0, (e, _) => Wrap(Iterator(e).Previous()));
        Method(iterator, "detach", 0, (e, _) => { Iterator(e); return JsValue.Undefined; });
        Method(_documentPrototype, "createTreeWalker", 1, (e, a) => CreateCursor(e, a, walker, tree: true));
        Method(_documentPrototype, "createNodeIterator", 1, (e, a) => CreateCursor(e, a, iterator, tree: false));

        var constants = NewObject();
        foreach (var (name, value) in new (string, uint)[] {
            ("FILTER_ACCEPT", 1), ("FILTER_REJECT", 2), ("FILTER_SKIP", 3), ("SHOW_ALL", uint.MaxValue),
            ("SHOW_ELEMENT", 1), ("SHOW_ATTRIBUTE", 2), ("SHOW_TEXT", 4), ("SHOW_CDATA_SECTION", 8),
            ("SHOW_ENTITY_REFERENCE", 16), ("SHOW_ENTITY", 32), ("SHOW_PROCESSING_INSTRUCTION", 64),
            ("SHOW_COMMENT", 128), ("SHOW_DOCUMENT", 256), ("SHOW_DOCUMENT_TYPE", 512),
            ("SHOW_DOCUMENT_FRAGMENT", 1024), ("SHOW_NOTATION", 2048) })
            constants.DefineOwnProperty(name, PropertyDescriptor.Data(JsValue.From((double)value), enumerable: true));
        _engine.SetGlobal("NodeFilter", JsValue.From(constants));
    }

    private JsValue CreateCursor(JsValue receiver, JsValue[] args, JsObject prototype, bool tree)
    {
        var doc = Document(receiver);
        var root = Node(Arg(args, 0));
        var mask = Arg(args, 1).Type == JsType.Undefined ? uint.MaxValue : DomUnsignedLong(args[1]);
        var filter = Arg(args, 2);
        if (filter.Type is JsType.Null or JsType.Undefined) filter = JsValue.Null;
        else if (filter.Data is not JsObject) throw TypeError("Expected a node filter");
        var active = false;
        FilterResult Apply(INode node)
        {
            if (active) throw new JsException(Error("InvalidStateError", "A node filter cannot recursively call its traversal"));
            active = true;
            try
            {
                var method = filter.Data as JsFunction ?? ((JsObject)filter.Data!).Get("acceptNode").Data as JsFunction
                    ?? throw TypeError("Expected an acceptNode callback");
                return (ushort)DomUnsignedLong(_engine.Invoke(method, filter.Data is JsFunction ? JsValue.Undefined : filter, [Wrap(node)])) switch
                {
                    1 => FilterResult.Accept,
                    2 when tree => FilterResult.Reject,
                    _ => FilterResult.Skip
                };
            }
            finally { active = false; }
        }
        NodeFilter? callback = filter.Type == JsType.Null ? null : Apply;
        object traversal = tree ? doc.CreateTreeWalker(root, (FilterSettings)mask, callback) : doc.CreateNodeIterator(root, (FilterSettings)mask, callback);
        return JsValue.From(new DomCursor(root, mask, filter, traversal) { Prototype = prototype });
    }

    private static uint DomUnsignedLong(JsValue value)
    {
        var number = value.ToNumber();
        return double.IsFinite(number) ? (uint)((Math.Truncate(number) % 4294967296d + 4294967296d) % 4294967296d) : 0;
    }
    private static DomCursor Cursor(JsValue e) => e.Data as DomCursor ?? throw TypeError("Expected a DOM traversal object");
    private static ITreeWalker Walker(JsValue e) => Cursor(e).Traversal as ITreeWalker ?? throw TypeError("Expected a TreeWalker");
    private static INodeIterator Iterator(JsValue e) => Cursor(e).Traversal as INodeIterator ?? throw TypeError("Expected a NodeIterator");
    private sealed class DomCursor(INode root, uint mask, JsValue filter, object traversal) : JsObject
    {
        public INode Root { get; } = root;
        public uint Mask { get; } = mask;
        public JsValue Filter { get; } = filter;
        public object Traversal { get; } = traversal;
    }
}
