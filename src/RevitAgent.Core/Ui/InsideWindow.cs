using System.Runtime.InteropServices;
using System.Text.Json;
using Interop.UIAutomationClient;
using RevitAgent.Contracts.Bridge;
using RevitAgent.Contracts.Protocol;
using RevitAgent.Core.Bridge;
using RevitAgent.Core.Tools;
using RevitAgent.Core.Ui.Native;

namespace RevitAgent.Core.Ui;

/// <summary>
/// The elements of Revit's main window as the Bridge read them, on Revit's own thread (<see cref="WindowTreeWire"/>): a fraction of a second
/// instead of 15 s and more. UI Automation is asked only for an element that is used, and for windows that are not WPF.
/// </summary>
public sealed class InsideWindow
{
    private readonly Dictionary<UiNode, (List<UiNode> Children, bool Read, long Hosted)> _inside = new(ReferenceEqualityComparer.Instance);

    private InsideWindow()
    {
    }

    /// <summary>What is directly in the window.</summary>
    public List<UiNode> Children { get; private init; } = [];

    /// <summary>The children, or null when the Bridge did not read them.</summary>
    /// <param name="hosted">A window that is not WPF and stands in this element, or 0.</param>
    public List<UiNode>? ChildrenOf(UiNode node, out long hosted)
    {
        hosted = 0;
        if (!_inside.TryGetValue(node, out var known))
        {
            return null;
        }

        hosted = known.Hosted;
        return known.Read ? known.Children : null;
    }

    /// <param name="box">The window as Windows tells it to this process: Revit may see its screen in another scale.</param>
    /// <param name="find">Finds an element by the runtime ids from the first level of the window down to it, and its place on the screen.</param>
    public static InsideWindow Parse(JsonElement answer, int processId, UiRect box, Func<IReadOnlyList<int[]>, UiRect?, IUIAutomationElement> find)
    {
        var scale = Scale(answer.GetProperty(WindowTreeWire.Box), box);
        var told = answer.GetProperty(WindowTreeWire.Nodes);
        var count = told.GetArrayLength();
        var parents = new int[count];
        var runtimes = new int[]?[count];
        var lists = new List<UiNode>[count]; // of a node that is not in the control view: the list of the one around it
        var tree = new InsideWindow();
        lists[0] = tree.Children;
        var i = -1;
        foreach (var t in told.EnumerateArray())
        {
            if (++i == 0)
            {
                continue; // the window
            }

            var parent = parents[i] = t.GetProperty(WindowTreeWire.Parent).GetInt32();
            var flags = (WindowTreeFlags)t.GetProperty(WindowTreeWire.Flags).GetInt32();
            var bounds = t.TryGetProperty(WindowTreeWire.Bounds, out var b) ? scale(Rect(b)) : (UiRect?)null;
            var index = i;
            var node = new UiNode(t, processId, bounds, () => find(PathTo(index), bounds));
            runtimes[i] = node.RuntimeId;
            if ((flags & WindowTreeFlags.NotControl) != 0)
            {
                lists[i] = lists[parent];
                continue;
            }

            lists[i] = [];
            lists[parent].Add(node);
            var hosted = t.TryGetProperty(WindowTreeWire.Hosted, out var h) ? h.GetInt64() : 0;
            tree._inside[node] = (lists[i], hosted == 0 && (flags & WindowTreeFlags.NotRead) == 0, hosted);
        }

        return tree;

        List<int[]> PathTo(int at)
        {
            var path = new List<int[]>();
            for (; at > 0; at = parents[at])
            {
                path.Insert(0, runtimes[at] ?? throw Gone());
            }

            return path;
        }
    }

    private static UiRect Rect(JsonElement b) => new(b[0].GetInt32(), b[1].GetInt32(), b[2].GetInt32(), b[3].GetInt32());

    private static Func<UiRect, UiRect> Scale(JsonElement inside, UiRect outside)
    {
        var from = Rect(inside);
        if (from == outside || from.Width <= 0 || from.Height <= 0 || outside.Width <= 0 || outside.Height <= 0)
        {
            return r => r;
        }

        var (sx, sy) = ((double)outside.Width / from.Width, (double)outside.Height / from.Height);
        return r => new UiRect(
            outside.X + (int)Math.Round((r.X - from.X) * sx), outside.Y + (int)Math.Round((r.Y - from.Y) * sy), (int)Math.Round(r.Width * sx), (int)Math.Round(r.Height * sy));
    }

    internal static COMException Gone() => new("The element is no longer in the window.", UiaCore.UiaElementNotAvailable);
}

/// <summary>Asks the Bridge for the elements of Revit's main window; without its answer UI Automation is walked as before.</summary>
public sealed class InsideWindowReader
{
    /// <summary>For Revit's thread to come to it. A Revit that is busy for longer keeps UI Automation waiting too.</summary>
    private const int WaitMs = 2000;

    private static readonly TimeSpan Budget = TimeSpan.FromSeconds(6);

    /// <summary>From a picture in a button up to the button, or to the panel around it.</summary>
    private const int LevelsAbovePoint = 6;

    private readonly Func<int, JsonElement, CancellationToken, Task<JsonElement>?> _ask;

    public InsideWindowReader(BridgeClient bridge)
        : this((pid, args, ct) => bridge.IsPipePresent(pid) ? bridge.CallAsync(pid, BridgeToolNames.WindowTree, args, Budget, ct) : null)
    {
    }

    /// <summary>Test seam: how the Bridge is asked; null = there is none.</summary>
    public InsideWindowReader(Func<int, JsonElement, CancellationToken, Task<JsonElement>?> ask) => _ask = ask;

    /// <summary>Null when there is no Bridge, it is older than this tool, or Revit is busy.</summary>
    public InsideWindow? Read(UiaCore core, TopLevelWindow window, bool everything, bool includeOffscreen, CancellationToken cancellationToken)
    {
        try
        {
            var args = JsonSerializer.SerializeToElement(new Dictionary<string, object>
            {
                [WindowTreeWire.Window] = window.Hwnd,
                [WindowTreeWire.Everything] = everything,
                [WindowTreeWire.IncludeOffscreen] = includeOffscreen,
                [WindowTreeWire.WaitMs] = WaitMs,
            });
            var answer = _ask(window.ProcessId, args, cancellationToken)?.GetAwaiter().GetResult();
            return answer is { } told
                ? InsideWindow.Parse(told, window.ProcessId, Box(window.Hwnd), (path, bounds) => Find(core, window.Hwnd, path, bounds))
                : null;
        }
        catch (GatewayException)
        {
            cancellationToken.ThrowIfCancellationRequested();
            return null;
        }
    }

    private static UiRect Box(long hwnd) =>
        NativeMethods.GetWindowRect(new IntPtr(hwnd), out var r) ? new UiRect(r.Left, r.Top, r.Right - r.Left, r.Bottom - r.Top) : default;

    /// <summary>
    /// The element in UI Automation: by its place on the screen, which costs three questions to Revit, else level by level, which costs some
    /// hundred. Both compare the runtime id, so it is this element or none.
    /// </summary>
    private static IUIAutomationElement Find(UiaCore core, long hwnd, IReadOnlyList<int[]> path, UiRect? bounds)
    {
        if (bounds is { } b && AtPoint(core, hwnd, path[^1], b) is { } hit)
        {
            return hit;
        }

        var element = core.FromHandle(hwnd);
        foreach (var runtime in path)
        {
            element = element.FindFirst(TreeScope.TreeScope_Children, core.Native.CreatePropertyCondition(UIA_PropertyIds.UIA_RuntimeIdPropertyId, runtime)) ?? throw InsideWindow.Gone();
        }

        return element;
    }

    private static IUIAutomationElement? AtPoint(UiaCore core, long hwnd, int[] runtime, UiRect b)
    {
        var top = NativeMethods.WindowFromPoint(new NativeMethods.Point { X = b.CenterX, Y = b.CenterY });
        if (top == IntPtr.Zero || NativeMethods.GetAncestor(top, NativeMethods.GaRoot) != new IntPtr(hwnd))
        {
            return null; // something else is in front of it there
        }

        try
        {
            var cr = core.NewCacheRequest([UIA_PropertyIds.UIA_RuntimeIdPropertyId]);
            var element = core.Native.ElementFromPointBuildCache(new tagPOINT { x = b.CenterX, y = b.CenterY }, cr);
            for (var i = 0; element is not null && i <= LevelsAbovePoint; i++)
            {
                if (element.GetCachedPropertyValue(UIA_PropertyIds.UIA_RuntimeIdPropertyId) is int[] id && id.AsSpan().SequenceEqual(runtime))
                {
                    return element;
                }

                element = core.Native.RawViewWalker.GetParentElementBuildCache(element, cr);
            }
        }
        catch (COMException)
        {
            // Then level by level.
        }

        return null;
    }
}

/// <summary>Where the walk through Revit's main window (<see cref="RevitWindowWalk{T}"/>) gets its elements: from the Bridge what it told, the rest from UI Automation.</summary>
internal sealed class RevitWindowSource
{
    private readonly UiaCore _core;
    private readonly IUIAutomationTreeWalker _walker;
    private readonly IUIAutomationCacheRequest _cr;
    private readonly UiNode _window;
    private readonly InsideWindow? _inside;
    private readonly Func<bool> _mayWait;

    /// <param name="mayWait">Waits a little for a window that gave nothing; false when there is no time left.</param>
    public RevitWindowSource(UiaCore core, UiNode window, InsideWindow? inside, Func<bool> mayWait)
    {
        (_core, _walker, _cr, _window, _inside, _mayWait) = (core, core.Walker(raw: false), core.NewCacheRequest(UiaCore.WalkProperties), window, inside, mayWait);
    }

    /// <summary>Questions to UI Automation.</summary>
    public int RoundTrips { get; private set; }

    public static WalkFacts Facts(UiNode n) => new(n.Type, n.AutomationId, n.Name, n.ClassName, n.Offscreen, n.Expand is 1 or 2);

    public (List<UiNode> Children, bool Answered) Children(UiNode n)
    {
        var known = ReferenceEquals(n, _window) ? _inside?.Children : null;
        long hosted = 0;
        known ??= _inside?.ChildrenOf(n, out hosted);
        if (known is not null)
        {
            return (known, true);
        }

        if (hosted != 0)
        {
            RoundTrips++;
            try
            {
                return ([_core.ReadLive(_core.FromHandle(hosted))], true);
            }
            catch (COMException)
            {
                return ([], false);
            }
        }

        var children = Read(TreeSnapshot.UntilAnswered(
            () =>
            {
                RoundTrips++;
                return (ElementSearch.Children(_walker, n.Element, _cr, out var complete), complete);
            },
            mustHaveSome: ReferenceEquals(n, _window),
            _mayWait,
            out var answered));
        return (children, answered);
    }

    public WalkBranch<UiNode>? Whole(UiNode n)
    {
        if (_inside?.ChildrenOf(n, out _) is not null)
        {
            return Inside(n);
        }

        RoundTrips++;
        return ElementSearch.Whole(_walker, n.Element, _cr) is { } branch ? Read(branch) : null;

        WalkBranch<UiNode> Inside(UiNode node) => new(node, (_inside!.ChildrenOf(node, out var hosted) ?? (hosted != 0 ? Children(node).Children : [])).ConvertAll(Inside));
    }

    /// <summary>The element with all that a line of a snapshot tells.</summary>
    public UiNode Complete(UiNode n)
    {
        if (!UiaCore.NeedsRest(n))
        {
            return n;
        }

        RoundTrips++;
        try
        {
            return _core.ReadLive(n.Element);
        }
        catch (COMException)
        {
            return n;
        }
    }

    public string? Title(UiNode n)
    {
        if (n.IsInside)
        {
            return n.Label;
        }

        RoundTrips++;
        return TreeSnapshot.TabTitle(_core, n.Element);
    }

    private static List<UiNode> Read(List<IUIAutomationElement> elements)
    {
        var nodes = new List<UiNode>(elements.Count);
        foreach (var e in elements)
        {
            try
            {
                nodes.Add(UiaCore.ReadPart(e));
            }
            catch (COMException)
            {
                // gone meanwhile
            }
        }

        return nodes;
    }

    private static WalkBranch<UiNode> Read(WalkBranch<IUIAutomationElement> branch) => new(UiaCore.ReadPart(branch.Item), branch.Children.ConvertAll(Read));
}
