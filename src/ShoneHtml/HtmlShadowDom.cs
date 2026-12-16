using System.Runtime.CompilerServices;
using AngleSharp.Dom;
using AngleSharp.Html.Dom;

namespace ShoneHtml;

/// <summary>Keep the DOM intact; project shadow children and named/default slots only for rendering.</summary>
internal static class HtmlShadowDom
{
    private static readonly ConditionalWeakTable<IElement, IShadowRoot> Roots = new();
    private static readonly ConditionalWeakTable<IShadowRoot, object> Declarative = new();

    internal static void Register(IElement host, IShadowRoot root) => Roots.Add(host, root);
    internal static IShadowRoot? GetRoot(IElement host) => Roots.TryGetValue(host, out var root) ? root : null;
    internal static bool Claim(IShadowRoot root) => Declarative.Remove(root);

    // AngleSharp 1.10 parses declarative templates itself. Register the resulting trees before
    // scripts, including nested roots; do not descend into the contents of ordinary templates.
    internal static void ApplyDeclarativeRoots(IDocument document, CancellationToken token = default)
    {
        var pending = new Stack<INode>();
        pending.Push(document);
        while (pending.TryPop(out var node))
        {
            token.ThrowIfCancellationRequested();
            if (node is IElement { ShadowRoot: { } root } host)
            {
                Register(host, root);
                Declarative.Add(root, new());
                pending.Push(root);
            }
            for (var child = node.LastChild; child is not null; child = child.PreviousSibling) pending.Push(child);
        }
    }

    internal static IShadowRoot? Scope(INode node)
    {
        while (node.Parent is { } parent) node = parent;
        return node as IShadowRoot;
    }

    internal static IElement? StyleParent(IElement element) => element.Parent is IShadowRoot root ? root.Host :
        element.ParentElement is { } parent && GetRoot(parent) is { } shadow ? Slot(shadow, Name(element)) ?? parent : element.ParentElement;

    private static string Name(INode node) => (node as IElement)?.GetAttribute("slot") ?? "";
    private static IElement? Slot(IShadowRoot root, string name) => root.QuerySelectorAll("slot")
        .FirstOrDefault(slot => (slot.GetAttribute("name") ?? "") == name);

    private static INode? Assigned(INode? child, string name)
    {
        for (; child is not null; child = child.NextSibling)
            if (child is IText or IElement && Name(child) == name) return child;
        return null;
    }

    internal static INode? FirstChild(IElement element)
    {
        if (GetRoot(element) is { } shadow) return shadow.FirstChild;
        if (element.LocalName == "slot" && Scope(element) is { } root)
        {
            var name = element.GetAttribute("name") ?? "";
            if (Slot(root, name) == element && Assigned(root.Host.FirstChild, name) is { } child) return child;
        }
        return element.FirstChild;
    }

    internal static INode? NextSibling(IElement parent, INode child) => parent.LocalName == "slot" && child.Parent != parent
        ? Assigned(child.NextSibling, parent.GetAttribute("name") ?? "") : child.NextSibling;

    internal static IEnumerable<INode> Children(IElement element)
    {
        for (var node = FirstChild(element); node is not null; node = NextSibling(element, node)) yield return node;
    }
}
