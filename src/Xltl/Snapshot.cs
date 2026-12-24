using System.Text;
using Wire = Xltl.Protocol;

namespace Xltl;

/// <summary>Limits for <see cref="Locator.SnapshotAsync"/> and <see cref="App.SnapshotAsync"/>.</summary>
public sealed record SnapshotOptions : LocatorOptions
{
    /// <summary>How many levels below each root to walk. Default 40.</summary>
    public int MaxDepth { get; init; } = 40;

    /// <summary>Most elements to include in total. Default 2000. <see cref="UiSnapshot.Truncated"/> tells when it was hit.</summary>
    public int MaxNodes { get; init; } = 2000;

    /// <summary>Include offscreen elements (scrolled out of view, collapsed, minimized) and their subtrees. Default false.</summary>
    public bool IncludeOffscreen { get; init; }
}

/// <summary>
/// The UI Automation tree under a locator or an app's windows at one moment, like Playwright's aria snapshot.
/// <see cref="ToString"/> renders it as compact YAML-like text in which each element has a ref, such as <c>e5</c>,
/// that <see cref="Find"/> turns back into the element and its <see cref="UiNode.Locator"/>.
/// </summary>
public sealed class UiSnapshot
{
    private readonly Dictionary<string, UiNode> _byRef;

    private UiSnapshot(IReadOnlyList<UiNode> roots, bool truncated)
    {
        Roots = roots;
        Truncated = truncated;
        _byRef = Nodes.Where(n => n.Ref is not null).ToDictionary(n => n.Ref!, StringComparer.OrdinalIgnoreCase);
    }

    /// <summary>The elements the snapshot started from: one for a locator, one per top-level window for an app.</summary>
    public IReadOnlyList<UiNode> Roots { get; }

    /// <summary>True if <see cref="SnapshotOptions.MaxNodes"/> was reached, so some elements are missing.</summary>
    public bool Truncated { get; }

    /// <summary>Every element in the snapshot, depth first, in UI Automation tree order.</summary>
    public IEnumerable<UiNode> Nodes => Roots.SelectMany(r => r.DescendantsAndSelf());

    /// <summary>The element with this ref (such as <c>e5</c>), or null if there is none.</summary>
    public UiNode? Find(string reference) => _byRef.GetValueOrDefault(reference.Trim().TrimStart('[').TrimEnd(']').Replace("ref=", "", StringComparison.OrdinalIgnoreCase));

    /// <summary>The snapshot as YAML-like text, one line per element: <c>- button "OK" [ref=e3] [disabled]</c>.</summary>
    public override string ToString()
    {
        var sb = new StringBuilder();
        foreach (var root in Roots) Render(sb, root, 0);
        if (Truncated) sb.AppendLine("# Snapshot cut at its node limit: some elements are missing.");
        return sb.ToString();
    }

    internal static UiSnapshot Build(Wire.SnapshotReply reply, Func<int, Locator> rootLocator)
    {
        var next = 1;
        var roots = reply.Roots.Select(r => Node(r, null, rootLocator(r.Index), isRoot: true)).ToList();
        return new UiSnapshot(roots, reply.Truncated);

        UiNode Node(Wire.SnapshotNode wire, UiNode? parent, Locator locator, bool isRoot)
        {
            var info = ElementInfo.From(wire.Element);
            var node = new UiNode(info, parent, locator, wire.ChildrenTruncated);
            if (isRoot || !IsNoise(info, parent)) node.Ref = $"e{next++}";
            node.SetChildren([.. wire.Children.Select(c => Node(c, node, locator.ChildAt(c.Index), isRoot: false))]);
            return node;
        }
    }

    /// <summary>
    /// Elements left out of the text and given no ref: unnamed layout containers (their children move up a level)
    /// and a text element that only repeats its parent's name, such as the label inside a WPF button.
    /// </summary>
    private static bool IsNoise(ElementInfo e, UiNode? parent)
    {
        var unlabeled = e.Name.Length == 0 && e.AutomationId.Length == 0 && e.Value.Length == 0 && e.Text.Length == 0;
        if (unlabeled && e.ControlType is "Pane" or "Group" or "Custom" or "") return true;
        return e.ControlType == "Text" && parent is not null && e.Name == parent.Element.Name && e.AutomationId.Length == 0;
    }

    private static void Render(StringBuilder sb, UiNode node, int depth)
    {
        if (node.Ref is null)
        {
            foreach (var c in node.Children) Render(sb, c, depth);
            return;
        }
        var e = node.Element;
        sb.Append(' ', depth * 2).Append("- ").Append(e.ControlType.Length > 0 ? e.ControlType.ToLowerInvariant() : "element");
        if (e.Name.Length > 0) sb.Append(' ').Append(Quote(e.Name, 120));
        sb.Append(" [ref=").Append(node.Ref).Append(']');
        if (e.AutomationId.Length > 0) sb.Append(" [id=").Append(Quote(e.AutomationId, 80)).Append(']');
        // An empty rich edit control reports a lone line break: show it as empty. Other values are shown exactly,
        // since Expect(...).ToHaveValueAsync compares them exactly.
        var value = e.Value is "\r" or "\n" or "\r\n" ? "" : e.Value;
        var text = e.Text is "\r" or "\n" or "\r\n" ? "" : e.Text;
        if (value.Length > 0 && value != e.Name) sb.Append(" [value=").Append(Quote(value, 120)).Append(']');
        if (text.Length > 0 && text != e.Name && text != value) sb.Append(" [text=").Append(Quote(text, 120)).Append(']');
        switch (e.ToggleState)
        {
            case ToggleState.On: sb.Append(" [checked]"); break;
            case ToggleState.Indeterminate: sb.Append(" [mixed]"); break;
        }
        if (!e.IsEnabled) sb.Append(" [disabled]");
        if (e.HasKeyboardFocus) sb.Append(" [focused]");
        if (e.IsOffscreen) sb.Append(" [offscreen]");
        var shown = node.Children.Any(HasVisibleLine);
        if (shown || node.ChildrenTruncated) sb.Append(':');
        sb.AppendLine();
        foreach (var c in node.Children) Render(sb, c, depth + 1);
        if (node.ChildrenTruncated) sb.Append(' ', (depth + 1) * 2).AppendLine("- ...");
    }

    private static bool HasVisibleLine(UiNode n) => n.Ref is not null || n.Children.Any(HasVisibleLine) || n.ChildrenTruncated;

    private static string Quote(string s, int max)
    {
        if (s.Length > max) s = s[..max] + "…";
        var sb = new StringBuilder(s.Length + 2).Append('"');
        foreach (var ch in s)
        {
            sb.Append(ch switch
            {
                '"' => "\\\"",
                '\\' => "\\\\",
                '\n' => "\\n",
                '\r' => "\\r",
                '\t' => "\\t",
                _ => ch.ToString(),
            });
        }
        return sb.Append('"').ToString();
    }
}

/// <summary>One element in a <see cref="UiSnapshot"/>.</summary>
public sealed class UiNode
{
    internal UiNode(ElementInfo element, UiNode? parent, Locator locator, bool childrenTruncated)
    {
        Element = element;
        Parent = parent;
        Locator = locator;
        ChildrenTruncated = childrenTruncated;
    }

    /// <summary>The element's ref in <see cref="UiSnapshot.ToString"/>, such as <c>e5</c>. Null for layout containers the text leaves out.</summary>
    public string? Ref { get; internal set; }

    /// <summary>The element's properties when the snapshot was taken.</summary>
    public ElementInfo Element { get; }

    /// <summary>The parent element, or null for a root.</summary>
    public UiNode? Parent { get; }

    /// <summary>Child elements in UI Automation tree order (offscreen ones only with <see cref="SnapshotOptions.IncludeOffscreen"/>).</summary>
    public IReadOnlyList<UiNode> Children { get; private set; } = [];

    /// <summary>True if the element has children that were not walked because of <see cref="SnapshotOptions.MaxDepth"/> or <see cref="SnapshotOptions.MaxNodes"/>.</summary>
    public bool ChildrenTruncated { get; }

    /// <summary>
    /// A locator for this element by its position in the tree. Good for acting on what a snapshot shows right away;
    /// tests should prefer locators by AutomationId, role or name, which survive layout changes.
    /// </summary>
    public Locator Locator { get; }

    /// <summary>This element and everything under it, depth first.</summary>
    public IEnumerable<UiNode> DescendantsAndSelf()
    {
        yield return this;
        foreach (var c in Children)
            foreach (var d in c.DescendantsAndSelf())
                yield return d;
    }

    internal void SetChildren(IReadOnlyList<UiNode> children) => Children = children;

    /// <summary>The element as one snapshot line, without its children.</summary>
    public override string ToString() =>
        $"{Element.ControlType} \"{Element.Name}\"{(Ref is null ? "" : $" [ref={Ref}]")}";
}
