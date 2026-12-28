using System.Numerics;
using RevitAgent.Contracts.Bridge;

namespace RevitAgent.Core.Ui;

/// <summary>What the walk needs to know of an element.</summary>
/// <param name="Open">A list, menu or split button that is dropped down.</param>
public readonly record struct WalkFacts(string Type, string Id, string Name, string ClassName = "", bool Offscreen = false, bool Open = false);

/// <summary>An element with everything below it, as one round trip gave it.</summary>
public sealed record WalkBranch<T>(T Item, List<WalkBranch<T>> Children);

public enum WalkState
{
    /// <summary>Its children were not asked for: offscreen, or the time was up.</summary>
    NotOpened,

    Opened,

    /// <summary>A button, a text and the like: what is in it says nothing new.</summary>
    Leaf,

    /// <summary>A docked pane, a tree or a table: it can hold thousands of elements, so it is named and not read.</summary>
    LeftOut,

    /// <summary>Below the depth that was asked for.</summary>
    TooDeep,
}

public sealed class WalkNode<T>
{
    public WalkNode(T item, WalkFacts facts, WalkNode<T>? parent, int index)
    {
        (Item, Facts, Parent) = (item, facts, parent);
        Path = parent is null ? [] : [.. parent.Path, index];
        InPanel = parent?.InPanel == true || RevitWindowWalk.IsActivePanel(facts);
        InPane = parent?.InPane == true || RevitWindowWalk.IsLeftOut(facts);
        InWhole = parent?.Parent is not null && (parent.InWhole || RevitWindowWalk.IsReadWhole(parent.Facts));
    }

    /// <summary>Can be replaced by the same element with more facts.</summary>
    public T Item { get; set; }

    public WalkFacts Facts { get; }

    public WalkNode<T>? Parent { get; }

    /// <summary>The place among the children, from the window down: compared, it is the order of the document.</summary>
    public int[] Path { get; }

    public bool InPanel { get; }

    /// <summary>In a docked pane, a tree, a list or a table.</summary>
    public bool InPane { get; }

    /// <summary>In a part that is read whole, so a list in it is read too, also when that part has to be read level by level.</summary>
    public bool InWhole { get; }

    public List<WalkNode<T>> Children { get; } = [];

    /// <summary>
    /// When its turn comes while the ribbon is looked for: the depth, and later for the ones further back in a row of brothers, so that
    /// a pane with hundreds of boxes cannot use up the time.
    /// </summary>
    public int Turn { get; internal set; }

    public WalkState State { get; set; }

    /// <summary>False when the application did not give all of its children.</summary>
    public bool Answered { get; set; } = true;

    /// <summary>The title of a docked pane, which Revit names only by the type of a class.</summary>
    public string? Title { get; set; }
}

public static class RevitWindowWalk
{
    /// <summary>Some of the tabs that Revit always has. The run of buttons they stand in is the tab strip.</summary>
    private static readonly HashSet<string> KnownTabs = new(StringComparer.Ordinal)
    {
        "Architecture", "Structure", "Steel", "Systems", "Insert", "Annotate", "Analyze", "MassingSite", "Collaborate", "View", "Manage", "Add-Ins", "Modify", "Create",
    };

    private static readonly HashSet<string> LeafTypes = new(StringComparer.Ordinal)
    {
        "Button", "SplitButton", "MenuItem", "CheckBox", "RadioButton", "Edit", "ComboBox", "Hyperlink", "Text", "Image", "Separator", "Thumb", "ScrollBar", "Slider", "Spinner", "ProgressBar",
    };

    /// <summary>The panels of the tab that is active; the id starts with that of the tab.</summary>
    public const string ActivePanelSuffix = WindowTreeWire.ActivePanelSuffix;

    public static bool IsActivePanel(WalkFacts f) => WindowTreeWire.IsActivePanel(f.Id);

    public static bool IsLeaf(WalkFacts f) => !f.Open && LeafTypes.Contains(f.Type);

    public static bool IsDockedPane(WalkFacts f) => WindowTreeWire.IsDockedPane(f.Name, f.ClassName);

    public static bool IsLeftOut(WalkFacts f) => WindowTreeWire.IsLeftOut(ControlTypes.Id(f.Type) ?? 0, f.Name, f.ClassName);

    /// <summary>Small enough, and known to be, to ask for all that is in it with one round trip.</summary>
    public static bool IsReadWhole(WalkFacts f) => WindowTreeWire.IsReadWhole(ControlTypes.Id(f.Type) ?? 0, f.Id, f.Name, f.ClassName);

    private static bool IsRibbon(WalkFacts f) => WindowTreeWire.IsRibbon(ControlTypes.Id(f.Type) ?? 0, f.Id, f.Name, f.ClassName);

    /// <summary>Where the ribbon is looked for first: 0 = it says so itself, 2 = the parts of the window that are something else.</summary>
    public static int RibbonRank(WalkFacts f) =>
        IsRibbon(f) || IsActivePanel(f) ? 0 : f.Type is "Tab" or "TabItem" or "Document" or "ToolBar" or "StatusBar" or "TitleBar" or "MenuBar" ? 2 : 1;

    /// <summary>First and last place of the tab strip among the children of one element, or null.</summary>
    public static (int First, int Last)? TabStrip(IReadOnlyList<WalkFacts> children)
    {
        var known = Enumerable.Range(0, children.Count).Where(i => children[i].Type == "Button" && KnownTabs.Contains(children[i].Id)).ToList();
        if (known.Count < 3)
        {
            return null;
        }

        // Tabs of add-ins and "Modify | Walls" stand in the same run.
        var (first, last) = (known[0], known[^1]);
        while (first > 0 && IsTab(children[first - 1]))
        {
            first--;
        }

        while (last + 1 < children.Count && IsTab(children[last + 1]))
        {
            last++;
        }

        return (first, last);

        static bool IsTab(WalkFacts f) =>
            f.Type == "Button" && f.Id.Length > 0 && !f.Id.All(char.IsDigit) &&
            !f.Id.StartsWith("ID_", StringComparison.Ordinal) && !f.Id.StartsWith("Ribbon", StringComparison.Ordinal) && !f.Id.StartsWith("SystemButton_", StringComparison.Ordinal);
    }
}

/// <summary>
/// The order in which Revit's main window is read. From outside a round trip into Revit takes 0.1 to 1 s and gives the children of one
/// element, so a walk from the first element to the last one spent its 30 s in the first docked pane and never came to the ribbon (live
/// finding 2026-12-27). So: search level by level for the tab strip, giving each branch its turn, read the active panel with one round trip, then the rest. Buttons are
/// not opened, and docked panes, trees and tables are named only. No UI Automation in here: it is tested with a tree in memory.
/// </summary>
public sealed class RevitWindowWalk<T>
{
    /// <summary>After so many the ribbon is hidden, or it looks different in this Revit: go on in the order of the window.</summary>
    private const int TripsToFindRibbon = 40;

    private readonly Func<T, WalkFacts> _facts;
    private readonly Func<T, (List<T> Children, bool Answered)> _children;
    private readonly Func<T, WalkBranch<T>?> _whole;
    private readonly Func<T, string?> _title;
    private readonly Func<TimeSpan> _clock;
    private readonly List<WalkNode<T>> _pending = [];
    private readonly List<WalkNode<T>> _leaves = [];
    private Func<WalkNode<T>, bool>? _stopAt;
    private TimeSpan? _restSince;
    private bool _found;

    /// <param name="children">One round trip.</param>
    /// <param name="whole">One round trip for all that is in an element; null when the application refuses.</param>
    /// <param name="title">One round trip for what the tab of a docked pane shows.</param>
    /// <param name="clock">Time since the start.</param>
    public RevitWindowWalk(
        T window, Func<T, WalkFacts> facts, Func<T, (List<T> Children, bool Answered)> children, Func<T, WalkBranch<T>?> whole, Func<T, string?> title, Func<TimeSpan> clock)
    {
        (_facts, _children, _whole, _title, _clock) = (facts, children, whole, title, clock);
        Window = new WalkNode<T>(window, facts(window), null, 0);
        _pending.Add(Window);
    }

    public TimeSpan Budget { get; init; } = TimeSpan.FromSeconds(30);

    /// <summary>For what is left once the ribbon is read.</summary>
    public TimeSpan RestBudget { get; init; } = TimeSpan.FromSeconds(12);

    /// <summary>
    /// The panes too, after the ribbon and in their place in the window, and at the end what is in the buttons (a search, or a snapshot of
    /// everything).
    /// </summary>
    public bool Everything { get; init; }

    public bool IncludeOffscreen { get; init; }

    public int MaxDepth { get; init; } = int.MaxValue;

    public int MaxVisited { get; init; } = 100_000;

    public WalkNode<T> Window { get; }

    /// <summary>The tab strip; empty when it was not found.</summary>
    public List<WalkNode<T>> Tabs { get; } = [];

    public WalkNode<T>? ActivePanel { get; private set; }

    public int Trips { get; private set; }

    public int Visited { get; private set; } = 1;

    /// <summary>Elements that did not say what is in them, or not all: what was looked for may be there.</summary>
    public int NotAnswered { get; private set; }

    /// <summary>The tabs and the whole active panel are there.</summary>
    public bool RibbonRead => Tabs.Count > 0 && _restSince is not null;

    /// <summary>The time was up before everything was read.</summary>
    public bool TimedOut { get; private set; }

    /// <param name="stopAt">Called for each element as it is found; true ends the walk.</param>
    public void Run(Func<WalkNode<T>, bool>? stopAt = null, CancellationToken cancellationToken = default)
    {
        _stopAt = stopAt;
        while (!_found && Visited < MaxVisited)
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (Next() is not { } next)
            {
                return;
            }

            if (_clock() > Budget || (!Everything && _restSince is { } since && _clock() - since > RestBudget))
            {
                TimedOut = true;
                return;
            }

            _pending.Remove(next);
            Open(next);
        }

        TimedOut |= Visited >= MaxVisited;
    }

    private WalkNode<T>? Next()
    {
        if (_pending.Count == 0 && Everything)
        {
            _pending.AddRange(_leaves);
            _leaves.Clear();
        }

        if (_pending.Count == 0)
        {
            _restSince ??= _clock();
            return null;
        }

        if (Tabs.Count == 0 && Trips < TripsToFindRibbon)
        {
            return _pending.MinBy(n => (n.InPane ? 3 : RevitWindowWalk.RibbonRank(n.Facts), n.Turn, n.Path), ByRank);
        }

        if (_pending.Where(n => n.InPanel).MinBy(n => n.Path, ByPath) is { } inPanel)
        {
            return inPanel;
        }

        _restSince ??= _clock();
        return _pending.MinBy(n => (RevitWindowWalk.IsReadWhole(n.Facts) ? 0 : 1, 0, n.Path), ByRank);
    }

    private void Open(WalkNode<T> node)
    {
        node.State = WalkState.Opened;
        Trips++;
        if (RevitWindowWalk.IsDockedPane(node.Facts) && !Everything)
        {
            node.State = WalkState.LeftOut;
            node.Title = _title(node.Item);
            return;
        }

        if (node.Parent is not null && RevitWindowWalk.IsReadWhole(node.Facts))
        {
            if (_whole(node.Item) is { } branch)
            {
                Attach(node, branch.Children);
                return;
            }

            Trips++;
        }

        var (children, answered) = _children(node.Item);
        node.Answered = answered;
        NotAnswered += answered ? 0 : 1;
        var queued = 0;
        foreach (var (child, facts) in Add(node, children))
        {
            child.Turn = node.Turn + 1 + BitOperations.Log2((uint)queued + 1);
            if (_found)
            {
                return;
            }

            if (facts.Offscreen && !IncludeOffscreen)
            {
                continue;
            }

            if (RevitWindowWalk.IsLeaf(facts))
            {
                child.State = WalkState.Leaf;
                _leaves.Add(child);
            }
            else if (child.Path.Length >= MaxDepth)
            {
                child.State = WalkState.TooDeep;
            }
            else if (RevitWindowWalk.IsLeftOut(facts) && !Everything && !child.InWhole)
            {
                child.State = WalkState.LeftOut;
                if (NeedsTitle(facts))
                {
                    _pending.Add(child);
                }
            }
            else
            {
                _pending.Add(child);
                queued++;
            }
        }
    }

    /// <summary>Takes over what one round trip gave: nothing in it is asked for again.</summary>
    private void Attach(WalkNode<T> node, List<WalkBranch<T>> branches)
    {
        node.State = WalkState.Opened;
        var children = Add(node, branches.ConvertAll(b => b.Item));
        for (var i = 0; i < children.Count && !_found; i++)
        {
            var (child, facts) = children[i];
            if (facts.Offscreen && !IncludeOffscreen)
            {
                continue;
            }

            if (child.Path.Length >= MaxDepth && branches[i].Children.Count > 0)
            {
                child.State = WalkState.TooDeep;
                continue;
            }

            Attach(child, branches[i].Children);
        }
    }

    private List<(WalkNode<T> Node, WalkFacts Facts)> Add(WalkNode<T> node, List<T> items)
    {
        var added = new List<(WalkNode<T> Node, WalkFacts Facts)>(items.Count);
        for (var i = 0; i < items.Count; i++)
        {
            var facts = _facts(items[i]);
            var child = new WalkNode<T>(items[i], facts, node, i);
            node.Children.Add(child);
            added.Add((child, facts));
            Visited++;
            if (RevitWindowWalk.IsActivePanel(facts) && !facts.Offscreen)
            {
                ActivePanel ??= child;
            }
        }

        if (Tabs.Count == 0 && RevitWindowWalk.TabStrip(added.ConvertAll(a => a.Facts)) is { } strip)
        {
            Tabs.AddRange(added.GetRange(strip.First, strip.Last - strip.First + 1).Select(a => a.Node).Where(n => IncludeOffscreen || !n.Facts.Offscreen));
        }

        foreach (var (child, _) in added)
        {
            if (_stopAt?.Invoke(child) == true)
            {
                _found = true;
                break;
            }
        }

        return added;
    }

    private static bool NeedsTitle(WalkFacts f) => RevitWindowWalk.IsDockedPane(f) && (f.Name.Length == 0 || f.Name.Contains("LayoutAnchorable", StringComparison.Ordinal));

    /// <summary>Sorts by place in the window; a parent comes before what is in it.</summary>
    public static readonly IComparer<int[]> ByPath = Comparer<int[]>.Create((a, b) =>
    {
        for (var i = 0; i < Math.Min(a.Length, b.Length); i++)
        {
            if (a[i] != b[i])
            {
                return a[i].CompareTo(b[i]);
            }
        }

        return a.Length.CompareTo(b.Length);
    });

    private static readonly IComparer<(int Rank, int Turn, int[] Path)> ByRank = Comparer<(int Rank, int Turn, int[] Path)>.Create((a, b) =>
        a.Rank != b.Rank ? a.Rank.CompareTo(b.Rank) : a.Turn != b.Turn ? a.Turn.CompareTo(b.Turn) : ByPath.Compare(a.Path, b.Path));
}
