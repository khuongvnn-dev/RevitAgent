using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Text;
using System.Text.RegularExpressions;
using Interop.UIAutomationClient;

namespace RevitAgent.Core.Ui;

/// <summary>Options of <see cref="TreeSnapshot"/>.</summary>
public sealed class SnapshotOptions
{
    public bool InteractiveOnly { get; init; } = true;

    public int MaxDepth { get; init; } = 25;

    public int MaxNodes { get; init; } = 400;

    /// <summary>Append window-relative bounds (box=x,y,w,h in window pixels) to every line.</summary>
    public bool Bounds { get; init; }

    /// <summary>Include offscreen elements and their subtrees.</summary>
    public bool IncludeOffscreen { get; init; }

    public bool Raw { get; init; }

    /// <summary>Window origin for relative bounds.</summary>
    public int OriginX { get; init; }

    public int OriginY { get; init; }

    public TimeSpan Budget { get; init; } = TimeSpan.FromSeconds(20);

    /// <summary>The root is Revit's main window: ribbon first, docked panes only by name (<see cref="RevitWindowWalk{T}"/>). Not with <see cref="Raw"/>.</summary>
    public bool RibbonFirst { get; init; }
}

/// <summary>Result of a snapshot walk: printable lines plus the nodes that received refs (in ref order).</summary>
public sealed class SnapshotResult
{
    public List<string> Lines { get; } = new();

    public List<UiNode> RefNodes { get; } = new();

    public string LastRef { get; set; } = string.Empty;

    public int Visited { get; set; }

    public bool Truncated { get; set; }

    public bool DepthLimited { get; set; }

    public bool TimedOut { get; set; }

    /// <summary>Elements whose children the application did not give; what is in them is missing from <see cref="Lines"/>.</summary>
    public int NotAnswered { get; set; }

    public long ElapsedMs { get; set; }

    /// <summary>Cross-process UIA calls made (one per visited element for its children, plus label lookups).</summary>
    public int RoundTrips { get; set; }

    /// <summary>Raw-view label lookups for buttons/items with an empty or type-like name, and the time they took.</summary>
    public int LabelLookups { get; set; }

    public long LabelMs { get; set; }

    /// <summary>Elements left without a label because label lookups had used their share of the budget.</summary>
    public int LabelsSkipped { get; set; }

    /// <summary>With <see cref="SnapshotOptions.RibbonFirst"/>: how many tabs the ribbon has (0 = it was not found) and which one is active.</summary>
    public (int Tabs, string? Active, bool Complete)? Ribbon { get; set; }

    /// <summary>What was named and not read, each with the ref that reads it.</summary>
    public List<string> LeftOut { get; } = new();
}

/// <summary>
/// Accessibility-tree snapshot in its text format: <c>- Type "Name" [ref=eN] id=... value="..." checked (invoke,toggle)</c>.
/// Interactive mode keeps only actionable/labelled nodes; uninteresting containers are transparent.
/// </summary>
public static class TreeSnapshot
{
    private static readonly HashSet<string> InterestingTypes = new(StringComparer.Ordinal)
    {
        "Edit", "Document", "Text", "Window", "Hyperlink", "CheckBox", "RadioButton", "ComboBox", "Button", "MenuItem", "TabItem",
        "ListItem", "TreeItem", "DataItem", "SplitButton", "Slider", "Spinner", "HeaderItem", "Image",
    };

    private static readonly HashSet<string> LabelTypes = new(StringComparer.Ordinal)
    {
        "Button", "ListItem", "TabItem", "MenuItem", "TreeItem", "DataItem", "SplitButton", "HeaderItem",
    };

    private static readonly Regex TypeLikeName = new("^[A-Za-z_][\\w`]*(\\.[A-Za-z_][\\w`+]*){2,}$", RegexOptions.Compiled);

    private const int EmptyWindowTries = 4;
    private const int EmptyWindowPauseMs = 700;

    /// <summary>
    /// The children of an element. A busy Revit hands out its window without anything in it, after two seconds and without an
    /// error (live 2026-12-27); an agent took that for the whole window. So an empty window is asked again a few times.
    /// </summary>
    /// <param name="answered">False when the children are missing or may be more.</param>
    public static List<T> UntilAnswered<T>(Func<(List<T> Children, bool Complete)> ask, bool mustHaveSome, Func<bool> mayWait, out bool answered)
    {
        for (var tries = 1; ; tries++)
        {
            var (children, complete) = ask();
            answered = complete && (children.Count > 0 || !mustHaveSome);
            if (answered || children.Count > 0 || !mustHaveSome || tries >= EmptyWindowTries || !mayWait())
            {
                return children;
            }
        }
    }

    public static SnapshotResult Take(UiaCore core, IUIAutomationElement start, SnapshotOptions options, Func<int, string> refName, CancellationToken cancellationToken)
    {
        var result = new SnapshotResult();
        var sw = Stopwatch.StartNew();
        var walker = core.Walker(options.Raw);
        var cr = core.NewCacheRequest(UiaCore.NodeProperties);
        var root = start.BuildUpdatedCache(cr);
        result.RoundTrips++;
        var rootNode = UiaCore.ReadCached(root);
        var skipOffscreen = !options.IncludeOffscreen && !rootNode.Offscreen;
        var w = new Walker(core, walker, cr, options, result, refName, skipOffscreen, sw, cancellationToken);
        if (options is { RibbonFirst: true, Raw: false })
        {
            w.WalkRevit(rootNode);
        }
        else
        {
            w.Walk(root, rootNode, 0, 0);
        }

        result.ElapsedMs = sw.ElapsedMilliseconds;
        return result;
    }

    /// <summary>actionable, focusable+named, or a meaningful type with a name or id.</summary>
    public static bool IsInteresting(UiNode n) =>
        n.CanInvoke || n.CanToggle || n.CanExpand || n.CanSelect || (n.HasValue && !n.ReadOnly) || n.HasRange ||
        (n.Focusable && n.Name.Length > 0) ||
        (InterestingTypes.Contains(n.Type) && (n.Name.Length > 0 || n.AutomationId.Length > 0)) ||
        IsDataContainer(n.Type, n.CanScroll, n.AutomationId, n.Name);

    /// <summary>
    /// A tree, grid, table or list worth a ref of its own (ui_scroll, ui_select, ui_read_table): it scrolls, or has an id
    /// or name. Anonymous static ones stay transparent, so a big window gains few lines.
    /// </summary>
    public static bool IsDataContainer(string type, bool canScroll, string automationId, string name) =>
        type is "Tree" or "DataGrid" or "Table" or "List" && (canScroll || automationId.Length > 0 || name.Length > 0);

    public static bool NeedsLabel(UiNode n) =>
        LabelTypes.Contains(n.Type) && (n.Name.Length == 0 || TypeLikeName.IsMatch(n.Name));

    /// <summary>
    /// Types whose raw subtree is small (border, image, TextBlock): their label is read in ONE round trip (subtree cache).
    /// Not TabItem/ListItem/TreeItem/DataItem: their peers can expose the whole tab page or nested rows as children.
    /// </summary>
    private static readonly HashSet<string> SmallSubtreeTypes = new(StringComparer.Ordinal) { "Button", "SplitButton", "MenuItem", "HeaderItem" };

    /// <summary>Visible text of a WPF button/item from the raw view (TextBlocks hidden from the control view).</summary>
    public static string RawLabel(UiaCore core, IUIAutomationElement element) => RawLabel(core, element, null, out _);

    /// <summary>
    /// <see cref="RawLabel(UiaCore, IUIAutomationElement)"/> for an element of control type <paramref name="type"/>, counting the
    /// cross-process <paramref name="roundTrips"/> (each costs ~30-200 ms on a busy Revit). Small-subtree types read their raw
    /// subtree in one call; others (or a provider that refuses a subtree cache) are walked level by level, at most 60 elements.
    /// </summary>
    public static string RawLabel(UiaCore core, IUIAutomationElement element, string? type, out int roundTrips)
    {
        var cr = core.NewCacheRequest(new[] { UIA_PropertyIds.UIA_NamePropertyId, UIA_PropertyIds.UIA_ControlTypePropertyId, UIA_PropertyIds.UIA_IsOffscreenPropertyId });
        roundTrips = 0;
        if (type is not null && SmallSubtreeTypes.Contains(type))
        {
            try
            {
                var subtree = cr.Clone();
                subtree.TreeScope = Interop.UIAutomationClient.TreeScope.TreeScope_Subtree; // tree filter stays the raw view
                roundTrips++;
                var cached = element.BuildUpdatedCache(subtree);
                return CollectLabel(cached, CachedChildren);
            }
            catch (COMException)
            {
                // Fall back to the level-by-level walk.
            }
        }

        var raw = core.Native.RawViewWalker;
        var trips = 0;
        var label = CollectLabel(element, e =>
        {
            trips++;
            return ElementSearch.Children(raw, e, cr);
        });
        roundTrips += trips;
        return label;
    }

    /// <summary>The text that a tab shows, with one round trip: the first one directly below its item, in the raw view.</summary>
    internal static string? TabTitle(UiaCore core, IUIAutomationElement tab)
    {
        var cr = core.NewCacheRequest([UIA_PropertyIds.UIA_NamePropertyId, UIA_PropertyIds.UIA_ControlTypePropertyId]);
        foreach (var child in ElementSearch.Children(core.Native.RawViewWalker, tab, cr))
        {
            if (child.GetCachedPropertyValue(UIA_PropertyIds.UIA_ControlTypePropertyId) is ControlTypes.Text &&
                child.GetCachedPropertyValue(UIA_PropertyIds.UIA_NamePropertyId) is string { Length: > 0 } title)
            {
                return title.Trim();
            }
        }

        return null;
    }

    internal static List<IUIAutomationElement> CachedChildren(IUIAutomationElement e)
    {
        var list = new List<IUIAutomationElement>();
        try
        {
            var arr = e.GetCachedChildren();
            for (int i = 0; arr is not null && i < arr.Length; i++)
            {
                list.Add(arr.GetElement(i));
            }
        }
        catch (COMException)
        {
        }

        return list;
    }

    private static string CollectLabel(IUIAutomationElement element, Func<IUIAutomationElement, List<IUIAutomationElement>> children)
    {
        var parts = new List<string>();
        var stack = new Stack<(IUIAutomationElement El, int Level)>();
        stack.Push((element, 0));
        int seen = 0;
        while (stack.Count > 0 && seen < 60 && parts.Count < 6)
        {
            var (cur, lv) = stack.Pop();
            seen++;
            if (lv > 0)
            {
                try
                {
                    if (cur.GetCachedPropertyValue(UIA_PropertyIds.UIA_ControlTypePropertyId) is int ct && ct == ControlTypes.Text &&
                        cur.GetCachedPropertyValue(UIA_PropertyIds.UIA_IsOffscreenPropertyId) is not true &&
                        cur.GetCachedPropertyValue(UIA_PropertyIds.UIA_NamePropertyId) is string { Length: > 0 } nm)
                    {
                        parts.Add(nm.Trim());
                    }
                }
                catch (COMException)
                {
                }
            }

            if (lv >= 4)
            {
                continue;
            }

            var kids = children(cur);
            for (int k = kids.Count - 1; k >= 0; k--)
            {
                stack.Push((kids[k], lv + 1));
            }
        }

        return string.Join(" · ", parts.Where(p => p.Length > 0));
    }

    public static string FormatNode(UiNode n, string? reference, int indent, UiRect? relativeBounds)
    {
        var sb = new StringBuilder();
        sb.Append(' ', indent * 2).Append("- ").Append(n.Type);
        if (n.Name.Length > 0)
        {
            sb.Append(" \"").Append(UiText.Clip(n.Name, 100)).Append('"');
        }

        if (reference is not null)
        {
            sb.Append(" [ref=").Append(reference).Append(']');
        }

        var attrs = new List<string>();
        if (!string.IsNullOrEmpty(n.Label))
        {
            attrs.Add("label=\"" + UiText.Clip(n.Label, 120) + "\"");
        }

        if (n.AutomationId.Length > 0)
        {
            attrs.Add("id=" + UiText.Clip(n.AutomationId, 60));
        }

        if (n.IsPassword)
        {
            attrs.Add("password");
        }
        else if (n.HasValue && !string.IsNullOrEmpty(n.Value) && n.Value != n.Name)
        {
            attrs.Add("value=\"" + UiText.Clip(n.Value, 80) + "\"");
        }

        if (!n.Enabled)
        {
            attrs.Add("disabled");
        }

        if (n.Focused)
        {
            attrs.Add("focused");
        }

        switch (n.Toggle)
        {
            case 0: attrs.Add("unchecked"); break;
            case 1: attrs.Add("checked"); break;
            case 2: attrs.Add("mixed"); break;
        }

        switch (n.Expand)
        {
            case 0: attrs.Add("collapsed"); break;
            case 1 or 2: attrs.Add("expanded"); break;
        }

        if (n.Selected)
        {
            attrs.Add("selected");
        }

        if (n.Offscreen)
        {
            attrs.Add("offscreen");
        }

        if (relativeBounds is { } b)
        {
            attrs.Add("box=" + b);
        }

        var acts = Actions(n);
        if (attrs.Count > 0)
        {
            sb.Append(' ').Append(string.Join(' ', attrs));
        }

        if (acts.Count > 0)
        {
            sb.Append(" (").Append(string.Join(',', acts)).Append(')');
        }

        return sb.ToString();
    }

    public static List<string> Actions(UiNode n)
    {
        var acts = new List<string>();
        if (n.CanInvoke)
        {
            acts.Add("invoke");
        }

        if (n.CanToggle)
        {
            acts.Add("toggle");
        }

        if (n.CanExpand && n.Expand != 3)
        {
            acts.Add("expand");
        }

        if (n.CanSelect)
        {
            acts.Add("select");
        }

        if (n.HasValue && !n.ReadOnly)
        {
            acts.Add("type");
        }

        if (n.HasRange)
        {
            acts.Add("range");
        }

        if (n.CanScroll)
        {
            acts.Add("scroll");
        }

        if (n.HasText)
        {
            acts.Add("text");
        }

        return acts;
    }

    private sealed class Walker
    {
        private readonly UiaCore _core;
        private readonly IUIAutomationTreeWalker _walker;
        private readonly IUIAutomationCacheRequest _cr;
        private readonly SnapshotOptions _o;
        private readonly SnapshotResult _r;
        private readonly Func<int, string> _refName;
        private readonly bool _skipOffscreen;
        private readonly Stopwatch _sw;
        private readonly CancellationToken _ct;

        public Walker(UiaCore core, IUIAutomationTreeWalker walker, IUIAutomationCacheRequest cr, SnapshotOptions o, SnapshotResult r, Func<int, string> refName, bool skipOffscreen, Stopwatch sw, CancellationToken ct)
        {
            _core = core;
            _walker = walker;
            _cr = cr;
            _o = o;
            _r = r;
            _refName = refName;
            _skipOffscreen = skipOffscreen;
            _sw = sw;
            _ct = ct;
        }

        public void Walk(IUIAutomationElement el, UiNode node, int level, int indent)
        {
            _ct.ThrowIfCancellationRequested();
            if (_r.RefNodes.Count >= _o.MaxNodes || _r.Visited >= _o.MaxNodes * 20)
            {
                _r.Truncated = true;
                return;
            }

            if (_sw.Elapsed > _o.Budget)
            {
                _r.Truncated = true;
                _r.TimedOut = true;
                return;
            }

            _r.Visited++;
            if (level > 0 && _skipOffscreen && node.Offscreen)
            {
                return;
            }

            var childIndent = !_o.InteractiveOnly || level == 0 || IsInteresting(node) ? Emit(el, node, indent) : indent;

            // The window itself always has something in it; an element further down may well have nothing.
            var kids = UntilAnswered(
                () =>
                {
                    _r.RoundTrips++;
                    return (ElementSearch.Children(_walker, el, _cr, out var complete), complete);
                },
                mustHaveSome: level == 0 && node.Type == "Window",
                mayWait: () => _sw.Elapsed < _o.Budget && !_ct.WaitHandle.WaitOne(EmptyWindowPauseMs),
                out var answered);
            _ct.ThrowIfCancellationRequested();
            if (!answered)
            {
                _r.NotAnswered++;
                NoAnswer(kids.Count, childIndent);
            }

            if (kids.Count == 0)
            {
                return;
            }

            if (level >= _o.MaxDepth)
            {
                _r.DepthLimited = true;
                _r.Lines.Add(new string(' ', childIndent * 2) + TooDeep);
                return;
            }

            foreach (var k in kids)
            {
                UiNode kn;
                try
                {
                    kn = UiaCore.ReadCached(k);
                }
                catch (COMException)
                {
                    continue;
                }

                Walk(k, kn, level + 1, childIndent);
                if (_r.Truncated)
                {
                    return;
                }
            }
        }

        /// <summary>Writes the line of an element and gives it a ref. Returns the indent of what is in it.</summary>
        private int Emit(IUIAutomationElement el, UiNode node, int indent, bool leftOut = false)
        {
            if (NeedsLabel(node) && node.Label is null && !leftOut)
            {
                // Labels are a nicety: they may use at most a third of the budget, the rest is for the tree itself.
                if (_r.LabelMs < _o.Budget.TotalMilliseconds / (_o.RibbonFirst ? 6 : 3))
                {
                    var t0 = _sw.ElapsedMilliseconds;
                    try
                    {
                        // The item of a view has the whole view in it, so only the first level is looked at there.
                        var trips = 1;
                        var label = _o.RibbonFirst && node.Type == "TabItem" ? TabTitle(_core, el) ?? string.Empty : RawLabel(_core, el, node.Type, out trips);
                        _r.RoundTrips += trips;
                        if (label.Length > 0)
                        {
                            node.Label = label;
                        }
                    }
                    catch (COMException)
                    {
                    }

                    _r.LabelLookups++;
                    _r.LabelMs += _sw.ElapsedMilliseconds - t0;
                }
                else
                {
                    _r.LabelsSkipped++;
                }
            }

            var reference = _refName(_r.RefNodes.Count + 1);
            _r.RefNodes.Add(node);
            _r.LastRef = reference;
            var rel = _o.Bounds && node.Bounds is { } b ? b.RelativeTo(_o.OriginX, _o.OriginY) : (UiRect?)null;
            _r.Lines.Add(FormatNode(node, reference, indent, rel) + (leftOut ? " - not read" : string.Empty));
            return indent + 1;
        }

        /// <summary>Revit's main window: reads it in the order of <see cref="RevitWindowWalk{T}"/>, then writes the ribbon before the rest.</summary>
        public void WalkRevit(UiNode window)
        {
            var walk = new RevitWindowWalk<UiNode>(
                window,
                n => new WalkFacts(n.Type, n.AutomationId, n.Name, n.ClassName, n.Offscreen, n.Expand is 1 or 2),
                n => (Read(UntilAnswered(
                    () => (ElementSearch.Children(_walker, n.Element, _cr, out var complete), complete),
                    mustHaveSome: ReferenceEquals(n, window),
                    mayWait: () => _sw.Elapsed < _o.Budget && !_ct.WaitHandle.WaitOne(EmptyWindowPauseMs),
                    out var answered)), answered),
                n => ElementSearch.Whole(_walker, n.Element, _cr) is { } branch ? Read(branch) : null,
                n => TabTitle(_core, n.Element),
                () => _sw.Elapsed)
            {
                Budget = _o.Budget,
                Everything = !_o.InteractiveOnly,
                IncludeOffscreen = !_skipOffscreen,
                MaxDepth = _o.MaxDepth,
                MaxVisited = _o.MaxNodes * 20,
            };
            walk.Run(cancellationToken: _ct);
            _r.Visited = walk.Visited;
            _r.RoundTrips += walk.Trips;
            _r.Ribbon = (walk.Tabs.Count, walk.ActivePanel is { } panel ? ActiveTab(panel.Facts) : null, walk.RibbonRead);

            var inside = Emit(window.Element, window, 0);
            var written = new HashSet<WalkNode<UiNode>>();
            foreach (var part in walk.ActivePanel is null ? walk.Tabs : walk.Tabs.Append(walk.ActivePanel))
            {
                Write(part, inside, written);
            }

            Below(walk.Window, inside, written);
            (_r.TimedOut, _r.Truncated) = (walk.TimedOut, _r.Truncated || walk.TimedOut);
        }

        private static string ActiveTab(WalkFacts panel) => panel.Name.Length > 0 ? panel.Name : panel.Id[..^RevitWindowWalk.ActivePanelSuffix.Length];

        private static List<UiNode> Read(List<IUIAutomationElement> elements)
        {
            var nodes = new List<UiNode>(elements.Count);
            foreach (var e in elements)
            {
                try
                {
                    nodes.Add(UiaCore.ReadCached(e));
                }
                catch (COMException)
                {
                    // gone meanwhile
                }
            }

            return nodes;
        }

        private static WalkBranch<UiNode> Read(WalkBranch<IUIAutomationElement> branch) => new(UiaCore.ReadCached(branch.Item), branch.Children.ConvertAll(Read));

        private void Write(WalkNode<UiNode> node, int indent, HashSet<WalkNode<UiNode>> written)
        {
            _ct.ThrowIfCancellationRequested();
            if (_r.Truncated || (_skipOffscreen && node.Facts.Offscreen) || !written.Add(node))
            {
                return;
            }

            if (_r.RefNodes.Count >= _o.MaxNodes)
            {
                _r.Truncated = true;
                return;
            }

            // The picture and the text of a button say what its line says already.
            if (_o.InteractiveOnly && node.Facts.Type is "Image" or "Text" && node.Parent is { } parent && RevitWindowWalk.IsLeaf(parent.Facts))
            {
                return;
            }

            var leftOut = node.State == WalkState.LeftOut;
            if (leftOut && !string.IsNullOrEmpty(node.Title))
            {
                node.Item.Label = node.Title;
            }

            if (leftOut || !_o.InteractiveOnly || IsInteresting(node.Item))
            {
                indent = Emit(node.Item.Element, node.Item, indent, leftOut);
                if (leftOut)
                {
                    var name = node.Title is { Length: > 0 } title ? title : node.Item.Name.Length > 0 ? node.Item.Name : node.Item.AutomationId;
                    _r.LeftOut.Add($"{_r.LastRef} {node.Item.Type}{(name.Length > 0 ? $" \"{UiText.Clip(name, 60)}\"" : string.Empty)}");
                }
            }

            Below(node, indent, written);
        }

        private void Below(WalkNode<UiNode> node, int indent, HashSet<WalkNode<UiNode>> written)
        {
            if (!node.Answered)
            {
                _r.NotAnswered++;
                NoAnswer(node.Children.Count, indent);
            }

            if (node.State == WalkState.TooDeep)
            {
                _r.DepthLimited = true;
                _r.Lines.Add(new string(' ', indent * 2) + TooDeep);
            }

            foreach (var child in node.Children)
            {
                Write(child, indent, written);
            }
        }

        private void NoAnswer(int children, int indent) => _r.Lines.Add(new string(' ', indent * 2) + (children == 0
            ? "- ... (gave nothing of what is in it: busy, or it draws itself; repeat, or ui_screenshot)"
            : "- ... (stopped answering: more may follow; repeat)"));

        private const string TooDeep = "- ... (children hidden; snapshot this ref or raise max_depth)";
    }
}
