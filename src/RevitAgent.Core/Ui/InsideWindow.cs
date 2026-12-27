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

    /// <summary>The window, or the element that was asked for.</summary>
    public UiNode Root { get; private init; } = null!;

    /// <summary>What is directly in it.</summary>
    public List<UiNode> Children => _inside[Root].Children;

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
    /// <param name="find">Finds an element by the runtime ids from the first level below <see cref="Root"/> down to it, and its place on the screen.</param>
    public static InsideWindow Parse(JsonElement answer, int processId, UiRect box, Func<IReadOnlyList<int[]>, UiRect?, IUIAutomationElement> find)
    {
        var scale = Scale(answer.GetProperty(WindowTreeWire.Box), box);
        var told = answer.GetProperty(WindowTreeWire.Nodes);
        var count = told.GetArrayLength();
        var parents = new int[count];
        var runtimes = new int[]?[count];
        var lists = new List<UiNode>[count]; // of a node that is not in the control view: the list of the one around it
        var shown = new UiNode[count]; // the same for the node itself
        InsideWindow? tree = null;
        var i = -1;
        foreach (var t in told.EnumerateArray())
        {
            i++;
            var parent = parents[i] = i == 0 ? 0 : t.GetProperty(WindowTreeWire.Parent).GetInt32();
            var flags = (WindowTreeFlags)t.GetProperty(WindowTreeWire.Flags).GetInt32();
            var bounds = t.TryGetProperty(WindowTreeWire.Bounds, out var b) ? scale(Rect(b)) : (UiRect?)null;
            var index = i;
            var node = new UiNode(t, processId, bounds, () => find(PathTo(index), bounds));
            runtimes[i] = node.RuntimeId;
            tree ??= new InsideWindow { Root = node };
            var hosted = t.TryGetProperty(WindowTreeWire.Hosted, out var h) ? h.GetInt64() : 0;
            var read = hosted == 0 && (flags & WindowTreeFlags.NotRead) == 0;
            if ((flags & WindowTreeFlags.NotControl) != 0)
            {
                (lists[i], shown[i]) = (lists[parent], shown[parent]);
                if (!read)
                {
                    tree._inside[shown[i]] = tree._inside[shown[i]] with { Read = false }; // UI Automation is asked for all that is in it
                }

                continue;
            }

            (lists[i], shown[i]) = ([], node);
            if (i > 0)
            {
                lists[parent].Add(node);
            }

            tree._inside[node] = (lists[i], read, hosted);
        }

        return tree ?? throw new JsonException("The Bridge told no element.");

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

    /// <summary>Only the elements of WPF have a number by which the Bridge finds them.</summary>
    public static int? NumberOf(UiNode node, int processId) =>
        node.RuntimeId is [WindowTreeWire.WpfRuntimeId, var process, var number] && process == processId ? number : null;

    /// <summary>What is below an element is read whole, panes and lists too: somebody asked for it. In a root that is offscreen everything is.</summary>
    public static WindowTreeRequest ForSnapshot(UiNode root, bool isWindow, bool interactive, bool includeOffscreen, bool raw) =>
        new() { Everything = !isWindow || raw || !interactive, IncludeOffscreen = includeOffscreen || root.Offscreen, Raw = raw };

    /// <summary>Null when there is no Bridge, it is older than this tool, the element is not known to it, or Revit is busy.</summary>
    /// <param name="below">Only this element and what is in it; null: the window.</param>
    public InsideWindow? Read(UiaCore core, TopLevelWindow window, WindowTreeRequest request, UiNode? below, CancellationToken cancellationToken)
    {
        try
        {
            var from = below is null ? null : NumberOf(below, window.ProcessId);
            if (below is not null && from is null)
            {
                return null;
            }

            var args = new Dictionary<string, object>
            {
                [WindowTreeWire.Window] = window.Hwnd,
                [WindowTreeWire.Everything] = request.Everything,
                [WindowTreeWire.IncludeOffscreen] = request.IncludeOffscreen,
                [WindowTreeWire.Raw] = request.Raw,
                [WindowTreeWire.WaitMs] = WaitMs,
            };
            if (from is { } number)
            {
                args[WindowTreeWire.From] = number;
            }

            if (_ask(window.ProcessId, JsonSerializer.SerializeToElement(args), cancellationToken)?.GetAwaiter().GetResult() is not { } told)
            {
                return null;
            }

            var tree = InsideWindow.Parse(told, window.ProcessId, Box(window.Hwnd), (path, bounds) => Find(core, window.Hwnd, below, path, bounds));
            return below is null || IsSame(tree.Root, below) ? tree : null; // a Bridge that does not know the argument tells the whole window
        }
        catch (GatewayException)
        {
            cancellationToken.ThrowIfCancellationRequested();
            return null;
        }
    }

    private static bool IsSame(UiNode told, UiNode asked) =>
        told.RuntimeId is { } id && id.AsSpan().SequenceEqual(asked.RuntimeId) && told.ControlTypeId == asked.ControlTypeId && told.AutomationId == asked.AutomationId;

    private static UiRect Box(long hwnd) =>
        NativeMethods.GetWindowRect(new IntPtr(hwnd), out var r) ? new UiRect(r.Left, r.Top, r.Right - r.Left, r.Bottom - r.Top) : default;

    /// <summary>
    /// The element in UI Automation: by its place on the screen, which costs three questions to Revit, else level by level, which costs some
    /// hundred. Both compare the runtime id, so it is this element or none.
    /// </summary>
    private static IUIAutomationElement Find(UiaCore core, long hwnd, UiNode? below, IReadOnlyList<int[]> path, UiRect? bounds)
    {
        var top = below?.Element ?? core.FromHandle(hwnd);
        return path.Count == 0 ? top : LateAnswers.Shared.Ask(() => Find(core, hwnd, top, path, bounds), () => null, _ => null);
    }

    private static IUIAutomationElement Find(UiaCore core, long hwnd, IUIAutomationElement element, IReadOnlyList<int[]> path, UiRect? bounds)
    {
        if (bounds is { } b && AtPoint(core, hwnd, path[^1], b) is { } hit)
        {
            return hit;
        }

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
        catch (COMException ex) when (ex.HResult != UiaCore.UiaTimeout) // no answer is not "gone"
        {
            // Then level by level.
        }

        return null;
    }
}

/// <summary>Where a walk through a window, or through a part of it, gets its elements: from the Bridge what it told, the rest from UI Automation.</summary>
internal sealed class WindowSource
{
    private readonly UiaCore _core;
    private readonly IUIAutomationTreeWalker _walker;
    private readonly IUIAutomationCacheRequest _cr;
    private readonly Func<IUIAutomationElement, UiNode> _read;
    private readonly UiNode _root;
    private readonly InsideWindow? _inside;
    private readonly Func<bool> _mayWait;
    private readonly bool _skipOffscreen;

    /// <param name="mayWait">Waits a little for a window that gave nothing; false when there is no time left.</param>
    /// <param name="inParts">UI Automation is asked only for <see cref="UiaCore.WalkProperties"/> first, and <see cref="Complete"/> gets the rest.</param>
    public WindowSource(UiaCore core, UiNode root, InsideWindow? inside, Func<bool> mayWait, bool skipOffscreen, bool raw = false, bool inParts = true)
    {
        _skipOffscreen = skipOffscreen;
        (_core, _walker, _root, _inside, _mayWait) = (core, core.Walker(raw), root, inside, mayWait);
        _cr = core.NewCacheRequest(inParts ? UiaCore.WalkProperties : UiaCore.NodeProperties);
        _read = inParts ? UiaCore.ReadPart : UiaCore.ReadCached;
    }

    /// <summary>Questions to UI Automation.</summary>
    public int RoundTrips { get; private set; }

    public static WalkFacts Facts(UiNode n) => new(n.Type, n.AutomationId, n.Name, n.ClassName, n.Offscreen, n.Expand is 1 or 2);

    public (List<UiNode> Children, bool Answered) Children(UiNode n)
    {
        long hosted = 0;
        if (_inside?.ChildrenOf(ReferenceEquals(n, _root) ? _inside.Root : n, out hosted) is { } known)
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
                try
                {
                    return (ElementSearch.Children(_walker, n.Element, _cr, out var complete), complete);
                }
                catch (COMException) // the Bridge told of it, and now it is not to be found
                {
                    return ([], false);
                }
            },
            mustHaveSome: ReferenceEquals(n, _root) && n.Type == "Window", // an element further down may well have nothing
            _mayWait,
            out var answered));
        return (children, answered);
    }

    /// <summary>Null when a part of it could not be read: then the walk goes on level by level, and tells what is missing.</summary>
    public WalkBranch<UiNode>? Whole(UiNode n)
    {
        return _inside?.ChildrenOf(n, out _) is not null ? Inside(n) : Outside(() => n.Element);

        WalkBranch<UiNode>? Inside(UiNode node)
        {
            if (_inside!.ChildrenOf(node, out var hosted) is not { } children)
            {
                return hosted != 0 ? Outside(() => _core.FromHandle(hosted)) is { } window ? new(node, [window]) : null
                    : node.Offscreen && _skipOffscreen ? new(node, []) : null;
            }

            var branches = new List<WalkBranch<UiNode>>(children.Count);
            foreach (var child in children)
            {
                if (Inside(child) is not { } branch)
                {
                    return null;
                }

                branches.Add(branch);
            }

            return new(node, branches);
        }

        WalkBranch<UiNode>? Outside(Func<IUIAutomationElement> top)
        {
            RoundTrips++;
            try
            {
                return ElementSearch.Whole(_walker, top(), _cr) is { } branch ? Read(branch) : null;
            }
            catch (COMException)
            {
                return null;
            }
        }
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

    private List<UiNode> Read(List<IUIAutomationElement> elements)
    {
        var nodes = new List<UiNode>(elements.Count);
        foreach (var e in elements)
        {
            try
            {
                nodes.Add(_read(e));
            }
            catch (COMException)
            {
                // gone meanwhile
            }
        }

        return nodes;
    }

    private WalkBranch<UiNode> Read(WalkBranch<IUIAutomationElement> branch) => new(_read(branch.Item), branch.Children.ConvertAll(Read));
}
