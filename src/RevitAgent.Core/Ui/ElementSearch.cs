using System.Diagnostics;
using System.Runtime.InteropServices;
using Interop.UIAutomationClient;

namespace RevitAgent.Core.Ui;

/// <summary>Outcome of a selector search.</summary>
public sealed class SearchResult
{
    public List<IUIAutomationElement> Matches { get; } = new();

    public int Visited { get; set; }

    public long ElapsedMs { get; set; }

    /// <summary>Why the search stopped early (time/element budget), or null when it completed.</summary>
    public string? Stopped { get; set; }

    /// <summary>True when there is one match and nowhere left where a second one could be: a search that stopped early proves nothing.</summary>
    public bool IsUnique => Matches.Count == 1 && Stopped is null;
}

/// <summary>
/// Selector search over a subtree : cached depth-first walk in document order instead of
/// one unbounded FindAll, so it can stop at a time budget, skip offscreen subtrees, defer slow subtrees and return
/// as soon as enough onscreen matches are found. Results: onscreen matches first, then offscreen, each in document order.
/// With ribbonFirst (Revit's main window) the walk begins with the ribbon and leaves the docked panes to the end.
/// </summary>
public static class ElementSearch
{
    private const int MaxVisited = 100_000;
    private const int SlowChildrenMs = 500;

    public static SearchResult Find(
        UiaCore core,
        IUIAutomationElement root,
        Selector selector,
        int need,
        TimeSpan budget,
        CancellationToken cancellationToken,
        bool includeOffscreen = false,
        bool raw = false,
        bool ribbonFirst = false,
        Func<InsideWindow?>? readInside = null)
    {
        if (ribbonFirst && !raw && !selector.FromEnd)
        {
            var clock = Stopwatch.StartNew();
            return readInside?.Invoke() is { } inside
                ? FindInside(core, root, inside, clock, selector, need, budget, includeOffscreen, cancellationToken)
                : FindInRevit(core, root, selector, need, budget, includeOffscreen, cancellationToken);
        }

        var result = new SearchResult();
        var walker = core.Walker(raw);
        var cr = core.NewCacheRequest(UiaCore.SearchProperties);
        var sw = Stopwatch.StartNew();
        var todo = new LinkedList<IUIAutomationElement>();
        var deferred = new List<List<IUIAutomationElement>>();
        var on = new List<IUIAutomationElement>();
        var off = new List<IUIAutomationElement>();
        bool fromEnd = selector.FromEnd;

        foreach (var child in Children(walker, root, cr))
        {
            if (fromEnd)
            {
                todo.AddFirst(child);
            }
            else
            {
                todo.AddLast(child);
            }
        }

        while (todo.Count > 0 || deferred.Count > 0)
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (todo.Count == 0)
            {
                var group = deferred[0];
                deferred.RemoveAt(0);
                PushChildren(todo, group, fromEnd);
            }

            if (result.Visited >= MaxVisited)
            {
                result.Stopped = $"{MaxVisited}-element budget";
                break;
            }

            if (sw.Elapsed > budget)
            {
                result.Stopped = $"{budget.TotalSeconds:0.#}s time budget";
                break;
            }

            var e = todo.First!.Value;
            todo.RemoveFirst();
            result.Visited++;
            try
            {
                var name = e.GetCachedPropertyValue(UIA_PropertyIds.UIA_NamePropertyId) as string;
                var aid = e.GetCachedPropertyValue(UIA_PropertyIds.UIA_AutomationIdPropertyId) as string;
                var cls = e.GetCachedPropertyValue(UIA_PropertyIds.UIA_ClassNamePropertyId) as string;
                var ct = e.GetCachedPropertyValue(UIA_PropertyIds.UIA_ControlTypePropertyId) is int i ? i : 0;
                var offscreen = e.GetCachedPropertyValue(UIA_PropertyIds.UIA_IsOffscreenPropertyId) is true;
                if (selector.Matches(aid, name, cls, ct))
                {
                    (offscreen ? off : on).Add(e);
                    if (on.Count >= need)
                    {
                        break;
                    }
                }

                // Never descend into offscreen containers unless asked (scrolled-away history, collapsed ribbon tabs).
                if (offscreen && !includeOffscreen)
                {
                    continue;
                }

                var t0 = sw.ElapsedMilliseconds;
                var kids = Children(walker, e, cr);
                var cost = sw.ElapsedMilliseconds - t0;
                if (cost > SlowChildrenMs && kids.Count > 0)
                {
                    deferred.Add(kids);
                }
                else
                {
                    PushChildren(todo, kids, fromEnd);
                }
            }
            catch (COMException)
            {
                // Element vanished mid-walk: skip it.
            }
        }

        result.ElapsedMs = sw.ElapsedMilliseconds;
        result.Matches.AddRange(on);
        result.Matches.AddRange(off);
        return result;
    }

    /// <summary>
    /// The search in Revit's main window when the Bridge told what is in it: only the matches, and windows that are not WPF, are asked for
    /// in UI Automation. The same walk as <see cref="FindInRevit"/>, so the same first match.
    /// </summary>
    private static SearchResult FindInside(
        UiaCore core, IUIAutomationElement root, InsideWindow inside, Stopwatch sw, Selector selector, int need, TimeSpan budget, bool includeOffscreen, CancellationToken cancellationToken)
    {
        var window = core.ReadLive(root);
        var source = new WindowSource(core, window, inside, () => false, skipOffscreen: !includeOffscreen);
        var found = new List<WalkNode<UiNode>>();
        var enough = false;
        var walk = new RevitWindowWalk<UiNode>(window, WindowSource.Facts, source.Children, source.Whole, source.Title, () => sw.Elapsed)
        {
            Budget = budget,
            Everything = true,
            IncludeOffscreen = includeOffscreen,
            MaxVisited = MaxVisited,
        };
        walk.Run(
            n =>
            {
                if (selector.Matches(n.Facts.Id, n.Facts.Name, n.Facts.ClassName, n.Item.ControlTypeId))
                {
                    found.Add(n);
                }

                return enough = found.Count(f => !f.Facts.Offscreen) >= need;
            },
            cancellationToken);

        var result = new SearchResult { Visited = walk.Visited, Stopped = WhyStopped(walk, budget) };
        foreach (var match in found.OrderBy(n => n.Facts.Offscreen).ThenBy(n => n.Path, RevitWindowWalk<UiNode>.ByPath))
        {
            if (sw.Elapsed > budget)
            {
                result.Stopped = $"{budget.TotalSeconds:0.#}s time budget";
                break;
            }

            try
            {
                result.Matches.Add(match.Item.Element);
            }
            catch (COMException ex) when (ex.HResult == UiaCore.UiaElementNotAvailable)
            {
                // gone meanwhile
            }
            catch (COMException)
            {
                result.Stopped ??= "a match did not answer"; // so the others are not the only ones
            }
        }

        if (enough && result.Matches.Count < need)
        {
            result.Stopped ??= "a match is gone, and nothing was looked for behind it";
        }

        result.ElapsedMs = sw.ElapsedMilliseconds;
        return result;
    }

    private static string? WhyStopped<T>(RevitWindowWalk<T> walk, TimeSpan budget) =>
        walk.TimedOut ? walk.Visited >= MaxVisited ? $"{MaxVisited}-element budget" : $"{budget.TotalSeconds:0.#}s time budget"
        : walk.NotAnswered > 0 ? $"{walk.NotAnswered} element(s) did not say what is in them"
        : null;

    /// <summary>
    /// The search in Revit's main window (<see cref="RevitWindowWalk{T}"/>). The first match it returns when it stops early is the first
    /// that was found, not always the first of the window: a selector with an index is for the other search.
    /// </summary>
    private static SearchResult FindInRevit(UiaCore core, IUIAutomationElement root, Selector selector, int need, TimeSpan budget, bool includeOffscreen, CancellationToken cancellationToken)
    {
        var walker = core.Walker(raw: false);
        var cr = core.NewCacheRequest(UiaCore.SearchProperties.Append(UIA_PropertyIds.UIA_ExpandCollapseExpandCollapseStatePropertyId));
        var sw = Stopwatch.StartNew();
        var on = new List<WalkNode<IUIAutomationElement>>();
        var off = new List<WalkNode<IUIAutomationElement>>();
        var walk = new RevitWindowWalk<IUIAutomationElement>(
            root.BuildUpdatedCache(cr), Facts, e => (Children(walker, e, cr, out var complete), complete), e => Whole(walker, e, cr), _ => null, () => sw.Elapsed)
        {
            Budget = budget,
            Everything = true,
            IncludeOffscreen = includeOffscreen,
            MaxVisited = MaxVisited,
        };
        walk.Run(
            n =>
            {
                var f = n.Facts;
                if (selector.Matches(f.Id, f.Name, f.ClassName, ControlTypes.Id(f.Type) ?? 0))
                {
                    (f.Offscreen ? off : on).Add(n);
                }

                return on.Count >= need;
            },
            cancellationToken);

        var result = new SearchResult { Visited = walk.Visited, ElapsedMs = sw.ElapsedMilliseconds, Stopped = WhyStopped(walk, budget) };
        result.Matches.AddRange(on.Concat(off).OrderBy(n => n.Facts.Offscreen).ThenBy(n => n.Path, RevitWindowWalk<IUIAutomationElement>.ByPath).Select(n => n.Item));
        return result;

        static WalkFacts Facts(IUIAutomationElement e)
        {
            try
            {
                string S(int id) => e.GetCachedPropertyValue(id) as string ?? string.Empty;
                return new WalkFacts(
                    ControlTypes.Name(e.GetCachedPropertyValue(UIA_PropertyIds.UIA_ControlTypePropertyId) is int type ? type : 0),
                    S(UIA_PropertyIds.UIA_AutomationIdPropertyId), S(UIA_PropertyIds.UIA_NamePropertyId), S(UIA_PropertyIds.UIA_ClassNamePropertyId),
                    e.GetCachedPropertyValue(UIA_PropertyIds.UIA_IsOffscreenPropertyId) is true,
                    e.GetCachedPropertyValue(UIA_PropertyIds.UIA_ExpandCollapseExpandCollapseStatePropertyId) is 1 or 2);
            }
            catch (COMException)
            {
                return new WalkFacts("Unknown", string.Empty, string.Empty, Offscreen: true); // gone meanwhile
            }
        }
    }

    /// <summary>
    /// <paramref name="top"/> with all that is in it, in one cross-process round trip. Only for branches that are known to be small: Revit
    /// answers nothing else meanwhile. Null when the application refuses, or takes longer than the time limit of one call.
    /// </summary>
    internal static WalkBranch<IUIAutomationElement>? Whole(IUIAutomationTreeWalker walker, IUIAutomationElement top, IUIAutomationCacheRequest cr)
    {
        try
        {
            var all = cr.Clone();
            all.TreeScope = TreeScope.TreeScope_Subtree;
            all.TreeFilter = walker.condition;
            return Branch(LateAnswers.Shared.Ask(top, all));
        }
        catch (COMException)
        {
            return null;
        }

        static WalkBranch<IUIAutomationElement> Branch(IUIAutomationElement e) => new(e, TreeSnapshot.CachedChildren(e).ConvertAll(Branch));
    }

    internal static List<IUIAutomationElement> Children(IUIAutomationTreeWalker walker, IUIAutomationElement parent, IUIAutomationCacheRequest cr) =>
        Children(walker, parent, cr, out _);

    /// <param name="complete">False when the application stopped answering: there may be more children.</param>
    internal static List<IUIAutomationElement> Children(IUIAutomationTreeWalker walker, IUIAutomationElement parent, IUIAutomationCacheRequest cr, out bool complete)
    {
        complete = true;
        // One cross-process round trip for ALL children: a cache request with TreeScope Element|Children and the walker's
        // view as tree filter (same view semantics as the walker, incl. promoted descendants of non-control nodes).
        // The sibling-by-sibling walk below costs one round trip per child — on Revit with a large model open each
        // round trip took ~200 ms (live finding 2026-11-25: 16 elements in 5 s). The walk stays as the fallback.
        try
        {
            var batch = cr.Clone();
            batch.TreeScope = TreeScope.TreeScope_Element | TreeScope.TreeScope_Children;
            batch.TreeFilter = walker.condition;
            var cached = LateAnswers.Shared.Ask(parent, batch).GetCachedChildren();
            var list = new List<IUIAutomationElement>();
            if (cached is not null)
            {
                int n = Math.Min(cached.Length, 20_000);
                for (int i = 0; i < n; i++)
                {
                    list.Add(cached.GetElement(i));
                }
            }

            return list;
        }
        catch (COMException)
        {
            // Provider does not support cached children: fall back to the walker.
        }

        return WalkChildren(walker, parent, cr, out complete);
    }

    private static List<IUIAutomationElement> WalkChildren(IUIAutomationTreeWalker walker, IUIAutomationElement parent, IUIAutomationCacheRequest cr, out bool complete)
    {
        complete = true;
        var kids = new List<IUIAutomationElement>();
        IUIAutomationElement? c;
        try
        {
            c = walker.GetFirstChildElementBuildCache(parent, cr);
        }
        catch (COMException)
        {
            complete = false;
            return kids;
        }

        while (c is not null && kids.Count < 20_000)
        {
            kids.Add(c);
            try
            {
                c = walker.GetNextSiblingElementBuildCache(c, cr);
            }
            catch (COMException)
            {
                complete = false;
                break;
            }
        }

        return kids;
    }

    private static void PushChildren(LinkedList<IUIAutomationElement> todo, List<IUIAutomationElement> kids, bool fromEnd)
    {
        if (fromEnd)
        {
            // Last child visited first.
            foreach (var k in kids)
            {
                todo.AddFirst(k);
            }
        }
        else
        {
            for (int j = kids.Count - 1; j >= 0; j--)
            {
                todo.AddFirst(kids[j]);
            }
        }
    }
}
