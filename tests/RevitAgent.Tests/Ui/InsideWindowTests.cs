using System.IO.Pipes;
using System.Runtime.InteropServices;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Automation.Peers;
using System.Windows.Controls;
using System.Windows.Interop;
using System.Windows.Threading;
using Microsoft.Extensions.DependencyInjection;
using RevitAgent.Bridge.Runtime;
using RevitAgent.Contracts.Bridge;
using RevitAgent.Contracts.Bridge.Wire;
using RevitAgent.Contracts.Protocol;
using RevitAgent.Core;
using RevitAgent.Core.Bridge;
using RevitAgent.Core.Revit;
using RevitAgent.Core.Tools;
using RevitAgent.Core.Ui;
using RevitAgent.Tests.Bridge;

namespace RevitAgent.Tests.Ui;

/// <summary>
/// The Bridge reads Revit's main window on Revit's own thread, because each question of UI Automation costs Revit one round of idle work.
/// Both ways must tell the same: compared here on a hidden WPF window that is built like that of Revit.
/// </summary>
public sealed class InsideWindowTests : IClassFixture<InsideWindowTests.RevitLikeWindow>
{
    private readonly RevitLikeWindow _window;

    public InsideWindowTests(RevitLikeWindow window) => _window = window;

    public sealed class Part(string id, string name, params UIElement[] children) : StackPanel
    {
        public Part Fill()
        {
            foreach (var c in children)
            {
                Children.Add(c);
            }

            AutomationProperties.SetAutomationId(this, id);
            AutomationProperties.SetName(this, name);
            return this;
        }

        protected override AutomationPeer OnCreateAutomationPeer() => new Peer(this);

        private sealed class Peer(FrameworkElement owner) : FrameworkElementAutomationPeer(owner);
    }

    private sealed class NativeButton : HwndHost
    {
        protected override HandleRef BuildWindowCore(HandleRef parent) =>
            new(this, CreateWindowExW(0, "BUTTON", "Select Links", 0x50000000, 0, 0, 80, 20, parent.Handle, 42, 0, 0));

        protected override void DestroyWindowCore(HandleRef hwnd) => DestroyWindow(hwnd.Handle);

        [DllImport("user32.dll", CharSet = CharSet.Unicode)]
        private static extern IntPtr CreateWindowExW(uint ex, string cls, string name, uint style, int x, int y, int w, int h, IntPtr parent, nint menu, IntPtr instance, IntPtr param);

        [DllImport("user32.dll")]
        private static extern bool DestroyWindow(IntPtr hwnd);
    }

    /// <summary>A window on a thread of its own, never shown.</summary>
    public sealed class RevitLikeWindow : IDisposable
    {
        private readonly Thread _thread;

        public RevitLikeWindow()
        {
            var ready = new TaskCompletionSource<(Dispatcher, IntPtr)>();
            _thread = new Thread(() =>
            {
                try
                {
                    var source = new HwndSource(new HwndSourceParameters("Revit-like", 900, 600) { WindowStyle = unchecked((int)0x80000000) }) { RootVisual = Build() };
                    Dispatcher.CurrentDispatcher.Invoke(() => { }, DispatcherPriority.Loaded);
                    ready.SetResult((Dispatcher.CurrentDispatcher, source.Handle));
                }
                catch (Exception ex)
                {
                    ready.SetException(ex);
                    return;
                }

                Dispatcher.Run();
            }) { IsBackground = true };
            _thread.SetApartmentState(ApartmentState.STA);
            _thread.Start();
            (Ui, Handle) = ready.Task.GetAwaiter().GetResult();
        }

        public Dispatcher Ui { get; }

        /// <summary>On the thread of the window.</summary>
        public static FrameworkElement ById(DependencyObject top, string id) =>
            LogicalTreeHelper.GetChildren(top).OfType<DependencyObject>().Select(c => AutomationProperties.GetAutomationId(c) == id ? (FrameworkElement)c : ById(c, id)).FirstOrDefault(f => f is not null)!;

        public UIElement Root => (UIElement)HwndSource.FromHwnd(Handle)!.RootVisual;

        public IntPtr Handle { get; }

        public void Dispose()
        {
            Ui.InvokeShutdown();
            _thread.Join(5000);
        }

        private static Button Command(string id, object? content = null, bool enabled = true)
        {
            var b = new Button { Content = content ?? id, IsEnabled = enabled };
            AutomationProperties.SetAutomationId(b, id);
            return b;
        }

        private static StackPanel Pictures(string text)
        {
            var s = new StackPanel();
            s.Children.Add(new Image());
            s.Children.Add(new TextBlock { Text = text });
            return s;
        }

        private static UIElement Build()
        {
            var toggle = new System.Windows.Controls.Primitives.ToggleButton { Content = "Thin Lines", IsChecked = true };
            AutomationProperties.SetAutomationId(toggle, "ID_THIN_LINES");
            var types = new ComboBox { ItemsSource = new[] { "Wall 100", "Wall 200" }, SelectedIndex = 1 };
            AutomationProperties.SetAutomationId(types, "types");
            var gallery = new ListBox { ItemsSource = new[] { "tile 1", "tile 2" } };
            AutomationProperties.SetAutomationId(gallery, "gallery"); // a list in the ribbon is read, not only named
            var pane = new TabItem { Header = "Properties", Content = new Part("inPane", "in the pane", Command("apply")).Fill() };
            AutomationProperties.SetName(pane, "Xceed.Wpf.AvalonDock.Layout.LayoutAnchorable");
            var rows = new ListBox { ItemsSource = Enumerable.Range(0, 5).Select(i => $"row {i}").ToArray() };
            AutomationProperties.SetAutomationId(rows, "rows");
            var hidden = new Part("Structure_PanelBarScrollViewer", "Structure", Command("ID_BEAM")).Fill();
            AutomationProperties.SetIsOffscreenBehavior(hidden, IsOffscreenBehavior.Offscreen); // a collapsed one is not in the tree at all
            return new Part(
                "root",
                "Autodesk Revit",
                new Part("Architecture_PanelBarScrollViewer", "Architecture",
                    new Part("build_rac", "Build", Command("ID_OBJECTS_WALL", Pictures("Wall")), Command("ID_OBJECTS_DOOR", enabled: false), toggle).Fill(),
                    new Part("circulation_shr", "Circulation", types, new CheckBox { Content = "Chain", IsChecked = null }, gallery).Fill()).Fill(),
                hidden,
                new Part("tabs", string.Empty, Command("Architecture"), Command("Structure"), Command("Insert"), Command("View"), Command("Manage"), Command("Modify")).Fill(),
                new TabControl { Items = { pane, new TabItem { Header = "Level 1", Content = new TextBox { Text = "1 : 100" } } }, SelectedIndex = 0 },
                rows,
                new PasswordBox { Password = "not to be told" },
                new Expander { Header = "More", IsExpanded = false, Content = "nothing" },
                new Slider { Minimum = 0, Maximum = 10, Value = 3 },
                new Part("native", "Links", new NativeButton { Width = 80, Height = 20 }).Fill()).Fill();
        }
    }

    private InsideWindow? Told(UiaCore core, bool everything = false, bool offscreen = false) =>
        Reader().Read(core, Top(), new WindowTreeRequest { Everything = everything, IncludeOffscreen = offscreen }, null, CancellationToken.None);

    private InsideWindowReader Reader() => new((_, args, _) => Task.FromResult(Answer(args)));

    /// <summary>As the Bridge answers it: over its own JSON.</summary>
    private JsonElement Answer(JsonElement args) => JsonDocument.Parse(WireJson.Serialize(WindowTreeReader.Read(
        _window.Ui,
        new IntPtr(args.GetProperty(WindowTreeWire.Window).GetInt64()),
        new WindowTreeRequest
        {
            Everything = args.GetProperty(WindowTreeWire.Everything).GetBoolean(),
            IncludeOffscreen = args.GetProperty(WindowTreeWire.IncludeOffscreen).GetBoolean(),
            Raw = args.GetProperty(WindowTreeWire.Raw).GetBoolean(),
            From = args.TryGetProperty(WindowTreeWire.From, out var from) ? from.GetInt32() : null,
        },
        TimeSpan.FromSeconds(10)))).RootElement;

    private TopLevelWindow Top() => TopLevelWindows.Describe(_window.Handle)!;

    private SnapshotResult Snapshot(UiaCore core, bool inside, bool interactive = true, bool offscreen = false, bool bounds = false)
    {
        var n = 0;
        return TreeSnapshot.Take(
            core,
            core.FromHandle(_window.Handle),
            new SnapshotOptions
            {
                RibbonFirst = true,
                InteractiveOnly = interactive,
                IncludeOffscreen = offscreen,
                Bounds = bounds,
                ReadInside = inside ? () => Told(core, !interactive, offscreen) : null,
            },
            _ => $"e{++n}",
            CancellationToken.None);
    }

    [Theory]
    [InlineData(true, false, false)]
    [InlineData(true, false, true)]
    [InlineData(false, false, false)]
    [InlineData(false, true, true)]
    public void TheSnapshot_IsTheSame_FromInsideAndFromOutside(bool interactive, bool offscreen, bool bounds)
    {
        using var core = new UiaCore();
        var outside = Snapshot(core, false, interactive, offscreen, bounds);
        var inside = Snapshot(core, true, interactive, offscreen, bounds);

        Assert.Equal(outside.Lines, inside.Lines);
        Assert.Equal(outside.Ribbon, inside.Ribbon);
        Assert.Equal(6, inside.Ribbon!.Value.Tabs);
        Assert.Equal(outside.LeftOut, inside.LeftOut);
        Assert.True(inside.Inside);
        Assert.False(outside.Inside);
        Assert.InRange(inside.RoundTrips, 1, 4); // the window itself and the button that is not WPF
        Assert.True(outside.RoundTrips > inside.RoundTrips);
        Assert.DoesNotContain(inside.Lines, l => l.Contains("not to be told", StringComparison.Ordinal));
    }

    /// <summary>ui_snapshot with a ref or a selector: the element is found in UI Automation, what is in it is told by the Bridge.</summary>
    private SnapshotResult SnapshotBelow(UiaCore core, UiNode root, bool inside, bool interactive = true, bool offscreen = false, bool raw = false, bool isWindow = false)
    {
        var n = 0;
        return TreeSnapshot.Take(
            core,
            root.Element,
            new SnapshotOptions
            {
                InteractiveOnly = interactive,
                IncludeOffscreen = offscreen,
                Raw = raw,
                Bounds = true,
                ReadInside = inside
                    ? () => Reader().Read(core, Top(), InsideWindowReader.ForSnapshot(root, isWindow, interactive, offscreen, raw), isWindow ? null : root, CancellationToken.None)
                    : null,
            },
            _ => $"e{++n}",
            CancellationToken.None);
    }

    private UiNode ById(UiaCore core, string id) =>
        core.ReadLive(ElementSearch.Find(core, core.FromHandle(_window.Handle), Selector.Parse("id=" + id), 1, TimeSpan.FromSeconds(20), CancellationToken.None, includeOffscreen: true).Matches[0]);

    [Theory]
    [InlineData("Architecture_PanelBarScrollViewer", true, false, false)]
    [InlineData("Architecture_PanelBarScrollViewer", false, true, false)]
    [InlineData("Architecture_PanelBarScrollViewer", false, false, true)]
    [InlineData("build_rac", true, false, true)]
    [InlineData("ID_OBJECTS_WALL", true, false, false)] // the picture in a button, which the snapshot of the window leaves away
    [InlineData("rows", true, false, false)] // a list, which the snapshot of the window only names
    [InlineData("inPane", true, false, false)]
    [InlineData("types", true, false, false)]
    [InlineData("Structure_PanelBarScrollViewer", true, false, false)] // offscreen itself
    [InlineData("native", true, false, false)] // not WPF
    public void ASnapshotBelowAnElement_IsTheSame_FromInsideAndFromOutside(string id, bool interactive, bool offscreen, bool raw)
    {
        using var core = new UiaCore();
        var root = ById(core, id);
        var outside = SnapshotBelow(core, root, false, interactive, offscreen, raw);
        var inside = SnapshotBelow(core, root, true, interactive, offscreen, raw);

        Assert.Equal(outside.Lines.Select(WithoutTabLabel), inside.Lines.Select(WithoutTabLabel));
        Assert.Equal(outside.Visited, inside.Visited);
        Assert.True(inside.Inside);
        Assert.False(outside.Inside);
        Assert.InRange(inside.RoundTrips, 1, id == "native" ? 3 : 1); // the element itself; the button that is not WPF, and what is in it
        Assert.All(outside.RefNodes.Zip(inside.RefNodes), n => Assert.True(core.SameElement(n.First.Element, n.Second.Element), n.Second.Describe()));
    }

    /// <summary>From outside the label of a tab is the text of its whole page, from inside only what the tab shows.</summary>
    private static string WithoutTabLabel(string line) => line.Contains("- TabItem", StringComparison.Ordinal) ? System.Text.RegularExpressions.Regex.Replace(line, " label=\"[^\"]*\"", string.Empty) : line;

    [Fact]
    public void TheRawViewOfTheWindow_IsTheSame_FromInsideAndFromOutside()
    {
        using var core = new UiaCore();
        var window = core.ReadLive(core.FromHandle(_window.Handle));
        var outside = SnapshotBelow(core, window, false, interactive: false, raw: true, isWindow: true);
        var inside = SnapshotBelow(core, window, true, interactive: false, raw: true, isWindow: true);

        Assert.Equal(outside.Lines.Select(WithoutTabLabel), inside.Lines.Select(WithoutTabLabel));
        Assert.True(inside.Inside);
        Assert.Contains(inside.Lines, l => l.Contains("- Text \"Wall\"", StringComparison.Ordinal)); // in the button
    }

    [Fact]
    public void ADockedPane_ByItsRef_HasTheLabelOfItsTab()
    {
        using var core = new UiaCore();
        var pane = Snapshot(core, true).RefNodes.Single(n => n.Label == "Properties");

        var below = SnapshotBelow(core, core.ReadLive(pane.Element), true);

        Assert.Contains("label=\"Properties\"", below.Lines[0], StringComparison.Ordinal);
        Assert.Contains(below.Lines, l => l.Contains("id=apply", StringComparison.Ordinal));
        Assert.Equal(1, below.RoundTrips);
        Assert.Equal(0, below.LabelLookups);
    }

    /// <summary>As if the Bridge had reached its limit at this element: it is told, and what is in it is not.</summary>
    /// <param name="gone">UI Automation does not find it either.</param>
    private Func<InsideWindow?> ToldWithout(UiaCore core, string id, bool everything, bool gone = false)
    {
        var answer = JsonNode.Parse(Answer(JsonSerializer.SerializeToElement(new { window = (long)_window.Handle, everything, include_offscreen = false, raw = false })).GetRawText())!;
        var kept = new List<JsonNode>();
        var place = new Dictionary<int, int>(); // of the nodes that stay
        var (all, cut) = (answer[WindowTreeWire.Nodes]!.AsArray().Select(n => n!.DeepClone()).ToList(), -1);
        for (var i = 0; i < all.Count; i++)
        {
            var parent = (int?)all[i][WindowTreeWire.Parent];
            if (parent is { } p && (p == cut || !place.ContainsKey(p)))
            {
                continue;
            }

            if ((string?)all[i][WindowTreeWire.Id] == id)
            {
                cut = i;
                all[i][WindowTreeWire.Flags] = (int)all[i][WindowTreeWire.Flags]! | (int)WindowTreeFlags.NotRead;
                all[i][WindowTreeWire.Runtime] = gone ? -1 : (int)all[i][WindowTreeWire.Runtime]!;
            }

            place[i] = kept.Count;
            if (parent is { } at)
            {
                all[i][WindowTreeWire.Parent] = place[at];
            }

            kept.Add(all[i]);
        }

        Assert.True(cut > 0 && kept.Count < all.Count, id);
        answer[WindowTreeWire.Nodes] = new JsonArray([.. kept]);
        var told = JsonSerializer.SerializeToElement(answer);
        return () => new InsideWindowReader((_, _, _) => Task.FromResult(told)).Read(core, Top(), new WindowTreeRequest(), null, CancellationToken.None);
    }

    private SnapshotResult SnapshotOf(UiaCore core, Func<InsideWindow?> told)
    {
        var n = 0;
        return TreeSnapshot.Take(core, core.FromHandle(_window.Handle), new SnapshotOptions { RibbonFirst = true, ReadInside = told }, _ => $"e{++n}", CancellationToken.None);
    }

    private SearchResult Search(UiaCore core, string selector, Func<InsideWindow?>? told) => ElementSearch.Find(
        core, core.FromHandle(_window.Handle), Selector.Parse(selector), int.MaxValue, TimeSpan.FromSeconds(20), CancellationToken.None, ribbonFirst: true, readInside: told);

    [Theory]
    [InlineData("build_rac")] // in the panel that is read whole
    [InlineData("Architecture_PanelBarScrollViewer")]
    [InlineData("tabs")]
    public void WhatTheBridgeDidNotRead_IsAskedFromUiAutomation(string id)
    {
        using var core = new UiaCore();
        Assert.Equal(Snapshot(core, false).Lines, SnapshotOf(core, ToldWithout(core, id, everything: false)).Lines);
        Assert.True(Search(core, "id=ID_OBJECTS_WALL", ToldWithout(core, id, everything: true)).IsUnique);
        Assert.True(Search(core, "id=Manage", ToldWithout(core, id, everything: true)).IsUnique);
    }

    [Fact]
    public void WhatNobodyCouldRead_IsSaid_AndAMatchElsewhereIsNotTheOnlyOne()
    {
        using var core = new UiaCore();

        var snapshot = SnapshotOf(core, ToldWithout(core, "build_rac", everything: false, gone: true));
        Assert.Equal(1, snapshot.NotAnswered);
        Assert.Contains(snapshot.Lines, l => l.Contains("gave nothing of what is in it", StringComparison.Ordinal));
        Assert.Contains(snapshot.Lines, l => l.Contains("id=types", StringComparison.Ordinal)); // the rest of the panel is there

        var told = ToldWithout(core, "build_rac", everything: true, gone: true);
        var (none, one) = (Search(core, "id=ID_OBJECTS_WALL", told), Search(core, "id=circulation_shr", told));
        Assert.Empty(none.Matches);
        Assert.NotNull(none.Stopped);
        Assert.Single(one.Matches);
        Assert.False(one.IsUnique);
    }

    [Theory]
    [InlineData(UiaCore.UiaElementNotAvailable, int.MaxValue, true)] // it is gone, so the other one is the only one
    [InlineData(UiaCore.UiaElementNotAvailable, 2, false)] // the search had ended with it: there may be one more behind it
    [InlineData(UiaCore.UiaTimeout, int.MaxValue, false)]
    public void AMatchThatDoesNotAnswer_LeavesTheOtherOneNotUnique(int error, int need, bool unique)
    {
        using var core = new UiaCore();
        var answer = Answer(JsonSerializer.SerializeToElement(new { window = (long)_window.Handle, everything = true, include_offscreen = false, raw = false }));
        var asked = 0;
        var tree = InsideWindow.Parse(answer, Environment.ProcessId, default, (_, _) => ++asked == 1 ? throw new COMException("no answer", error) : core.FromHandle(_window.Handle));

        var found = ElementSearch.Find(
            core, core.FromHandle(_window.Handle), Selector.Parse("type=ListItem;name~=tile"), need, TimeSpan.FromSeconds(20), CancellationToken.None, ribbonFirst: true, readInside: () => tree);

        Assert.Equal(2, asked);
        Assert.Single(found.Matches);
        Assert.Equal(unique, found.IsUnique);
    }

    [Fact]
    public void AWindowOfWpf_IsNotReadByTheNativeLabelInIt()
    {
        var native = DialogInspector.NativeMessages(_window.Handle); // of the class HwndWrapper, with one native control
        var content = DialogContent.Unread.With(["Links"], [], !native.DrawsOwnTexts); // UI Automation gave nothing

        Assert.False(content.Complete);
        Assert.Contains("could not be read", Assert.Throws<GatewayException>(() => UiSafety.EnsureAllowed("Warning", content, true)).Message, StringComparison.Ordinal);
    }

    [Fact]
    public void ABridgeThatTellsTheWholeWindow_IsNotBelievedForAnElement()
    {
        using var core = new UiaCore();
        var root = ById(core, "build_rac");
        var whole = Answer(JsonSerializer.SerializeToElement(new { window = (long)_window.Handle, everything = true, include_offscreen = false, raw = false }));
        Assert.Null(new InsideWindowReader((_, _, _) => Task.FromResult(whole)).Read(core, Top(), new WindowTreeRequest { Everything = true }, root, CancellationToken.None));
    }

    [Fact]
    public void AnElementThatIsNotWpf_IsNotAskedFromTheBridge()
    {
        using var core = new UiaCore();
        var native = core.ReadLive(ElementSearch.Find(core, core.FromHandle(_window.Handle), Selector.Parse("name=\"Select Links\""), 1, TimeSpan.FromSeconds(20), CancellationToken.None).Matches[0]);
        Assert.Null(new InsideWindowReader((_, _, _) => throw new InvalidOperationException("asked")).Read(core, Top(), new WindowTreeRequest(), native, CancellationToken.None));
    }

    [Fact]
    public void AnElementThatIsGone_IsNotFoundInside()
    {
        var ex = Assert.Throws<BridgeToolException>(() => WindowTreeReader.Read(_window.Ui, _window.Handle, new WindowTreeRequest { From = -1 }, TimeSpan.FromSeconds(10)));
        Assert.Equal(GatewayErrorCodes.NotFound, ex.Code);
    }

    /// <summary>What ui_click and the other actions do first with a ref: what the Bridge told only leads to the element, and everything else is read again.</summary>
    private async Task<UiTarget> ResolveForClick(string id, Action<FrameworkElement> meanwhile)
    {
        using var sp = TestGateway.BuildProvider(out _);
        var ui = sp.GetRequiredService<UiAutomationService>();
        return await ui.RunAsync("click", TimeSpan.FromSeconds(30), input: true, CancellationToken.None, op =>
        {
            var set = ui.Refs.Replace(op.Session, Top());
            var told = Snapshot(op.Core, true).RefNodes.Single(n => n.AutomationId == id);
            Assert.True(told.IsInside);
            set.Add("e7", told);
            _window.Ui.Invoke(() => meanwhile(RevitLikeWindow.ById(_window.Root, id)), DispatcherPriority.Send);
            return ui.ResolveActionable(op, new WindowSpec { Hwnd = Top().Hwnd }, "e7", null, needEnabled: true, TimeSpan.FromMilliseconds(300));
        });
    }

    [Fact]
    public async Task AClickOnARefOfTheBridge_ReadsTheElementAgain()
    {
        var target = await ResolveForClick("Insert", _ => { });
        Assert.False(target.Node.IsInside);
        Assert.Equal("Insert", target.Node.AutomationId);

        try
        {
            var ex = await Assert.ThrowsAsync<GatewayException>(() => ResolveForClick("Insert", b => b.IsEnabled = false)); // it was enabled when the Bridge told it
            Assert.Equal(GatewayErrorCodes.TargetNotReady, ex.Code);
            ex = await Assert.ThrowsAsync<GatewayException>(() => ResolveForClick("View", b => AutomationProperties.SetName(b, "Dynamo"))); // level Safe
            Assert.Equal(GatewayErrorCodes.PermissionDenied, ex.Code);
        }
        finally
        {
            _window.Ui.Invoke(() =>
            {
                RevitLikeWindow.ById(_window.Root, "Insert").IsEnabled = true;
                RevitLikeWindow.ById(_window.Root, "View").ClearValue(AutomationProperties.NameProperty);
            });
        }
    }

    [Fact]
    public async Task AClickOnARefOfTheBridge_WhoseElementIsGone_FindsItsOnlyLikenessOrNothing()
    {
        Panel tabs = null!;
        UIElement old = null!;
        var at = 0;
        void Replace(FrameworkElement b, Button? by)
        {
            (tabs, old) = ((Panel)b.Parent, b);
            at = tabs.Children.IndexOf(b);
            tabs.Children.Remove(b);
            if (by is not null)
            {
                AutomationProperties.SetAutomationId(by, "Structure");
                tabs.Children.Insert(at, by);
            }

            tabs.UpdateLayout();
        }

        void PutBack() => _window.Ui.Invoke(() =>
        {
            tabs.Children.Remove(tabs.Children.OfType<FrameworkElement>().FirstOrDefault(c => AutomationProperties.GetAutomationId(c) == "Structure"));
            tabs.Children.Insert(at, old);
            tabs.UpdateLayout();
        });

        var target = await ResolveForClick("Structure", b => Replace(b, new Button { Content = "Structure" }));
        PutBack();
        Assert.Equal("Structure", target.Node.AutomationId);

        var ex = await Assert.ThrowsAsync<GatewayException>(() => ResolveForClick("Structure", b => Replace(b, null)));
        PutBack();
        Assert.Equal(GatewayErrorCodes.NotFound, ex.Code);
        Assert.Contains("stale", ex.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void ARef_FromInside_IsTheElementOfUiAutomation()
    {
        using var core = new UiaCore();
        var outside = Snapshot(core, false).RefNodes;
        var inside = Snapshot(core, true).RefNodes;

        Assert.Equal(outside.Count, inside.Count);
        foreach (var (o, i) in outside.Zip(inside))
        {
            Assert.Equal(o.RuntimeId, i.RuntimeId);
            Assert.True(core.SameElement(o.Element, i.Element), i.Describe()); // found by its runtime id only now
            Assert.Equal(o.Describe(), i.Describe());
        }
    }

    [Theory]
    [InlineData("id=Manage", 1)]
    [InlineData("id=ID_OBJECTS_WALL", 1)]
    [InlineData("name=\"row 3\"", 2)] // the row and its text, in a list that the snapshot only names
    [InlineData("id=apply", 1)] // in a docked pane
    [InlineData("name=\"Select Links\"", 1)] // not WPF
    [InlineData("type=TabItem", 2)]
    [InlineData("id=nowhere", 0)]
    public void ASearch_FindsTheSame_FromInsideAndFromOutside(string selector, int matches)
    {
        using var core = new UiaCore();
        SearchResult Find(bool inside) => ElementSearch.Find(
            core, core.FromHandle(_window.Handle), Selector.Parse(selector), int.MaxValue, TimeSpan.FromSeconds(20), CancellationToken.None,
            ribbonFirst: true, readInside: inside ? () => Told(core, everything: true) : null);

        var (outside, inside) = (Find(false), Find(true));

        Assert.Equal(matches, outside.Matches.Count);
        Assert.Equal(matches, inside.Matches.Count);
        Assert.All(outside.Matches.Zip(inside.Matches), m => Assert.True(core.SameElement(m.First, m.Second)));
        Assert.Null(inside.Stopped);
    }

    /// <summary>Without <see cref="LateAnswers"/> "Manage" is told to be "rows" here, and the next one to be "Manage".</summary>
    [Fact]
    public void AfterATimeLimit_EachElementGetsItsOwnAnswer()
    {
        using var core = new UiaCore();
        var nodes = Snapshot(core, false).RefNodes.Where(n => n.AutomationId is "rows" or "Manage").ToList();
        core.Automation.TransactionTimeout = TimeSpan.FromSeconds(1);
        _window.Ui.BeginInvoke(() => Thread.Sleep(2500), DispatcherPriority.Send);

        Assert.Equal(UiaCore.UiaTimeout, Assert.ThrowsAny<Exception>(() => core.ReadLive(nodes[0].Element)).HResult);
        for (var i = 0; i < 6; i++)
        {
            Assert.Equal(nodes[i % 2].AutomationId, core.ReadLive(nodes[i % 2].Element).AutomationId);
        }
    }

    [Fact]
    public void AnElementThatIsGone_IsNotAnother()
    {
        using var core = new UiaCore();
        var answer = Answer(JsonSerializer.SerializeToElement(new { window = (long)_window.Handle, everything = false, include_offscreen = false, raw = false }));
        var other = JsonDocument.Parse(answer.GetRawText().Replace("\"r\":", "\"r\":1", StringComparison.Ordinal)).RootElement; // no element has these ids
        var tree = new InsideWindowReader((_, _, _) => Task.FromResult(other)).Read(core, Top(), new WindowTreeRequest(), null, CancellationToken.None)!;

        var gone = Assert.Throws<COMException>(() => tree.Children[0].Element);
        Assert.Equal(GatewayErrorCodes.NotFound, UiaCore.Translate(gone)!.Code);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void WithoutAnAnswerOfTheBridge_UiAutomationIsAsked(bool thereIsABridge)
    {
        using var core = new UiaCore();
        var reader = new InsideWindowReader((_, _, _) => thereIsABridge ? Task.FromException<JsonElement>(GatewayException.NotFound("Unknown Bridge tool 'window_tree'.")) : null);
        Assert.Null(reader.Read(core, Top(), new WindowTreeRequest(), null, CancellationToken.None));

        var n = 0;
        var snap = TreeSnapshot.Take(
            core, core.FromHandle(_window.Handle), new SnapshotOptions { RibbonFirst = true, ReadInside = () => reader.Read(core, Top(), new WindowTreeRequest(), null, CancellationToken.None) }, _ => $"e{++n}", CancellationToken.None);
        Assert.False(snap.Inside);
        Assert.Contains(snap.Lines, l => l.Contains("id=Manage", StringComparison.Ordinal));
    }

    /// <summary>The Bridge as it runs in Revit: a real pipe, and one tool at a time on Revit's thread.</summary>
    private sealed class BridgeOfTheWindow : IBridgeExecutor, IDisposable
    {
        private readonly BridgeServerCore _server;

        public BridgeOfTheWindow(RevitLikeWindow window, int pid, bool old)
        {
            var pipe = BridgeClientProtocolTests.NewPipeName();
            (Window, Old) = (window, old);
            _server = new BridgeServerCore(pipe, () => new NamedPipeServerStream(pipe, PipeDirection.InOut, 8, PipeTransmissionMode.Byte, PipeOptions.Asynchronous | PipeOptions.CurrentUserOnly), this, new NullBridgeLog());
            _server.Start();
            Client = new BridgeClient(new GatewayEvents(), new FakeRevitProbe().Add(pid), new BridgeClientOptions { PipeNameForPid = _ => pipe, ConnectTimeout = TimeSpan.FromSeconds(5) });
            SpinWait.SpinUntil(() => Client.IsPipePresent(pid), 5000);
        }

        public BridgeClient Client { get; }

        public ManualResetEventSlim Started { get; } = new();

        public ManualResetEventSlim End { get; } = new();

        public IReadOnlyCollection<string> ToolNames => [BridgeToolNames.WindowTree, BridgeToolNames.DocOpen];

        private RevitLikeWindow Window { get; }

        private bool Old { get; }

        public BridgeToolKind GetKind(string tool) => tool switch
        {
            BridgeToolNames.WindowTree when !Old => BridgeToolKind.Immediate,
            BridgeToolNames.DocOpen => BridgeToolKind.Revit,
            _ => BridgeToolKind.Unknown,
        };

        public object? RunImmediate(string tool, WireObject args, BridgeServerCore server) => WindowTreeReader.Read(
            Window.Ui, new IntPtr(Convert.ToInt64(args[WindowTreeWire.Window])), new WindowTreeRequest { Everything = (bool)args[WindowTreeWire.Everything]! }, TimeSpan.FromSeconds(10));

        public IBridgeWork Schedule(string tool, WireObject args, TimeSpan timeout)
        {
            var work = new FakeWork(() =>
            {
                Started.Set();
                End.Wait(TimeSpan.FromSeconds(30));
                return new WireObject();
            });
            _ = Task.Run(work.Run);
            return work;
        }

        public BridgeToolException MapException(string tool, Exception exception) => new(GatewayErrorCodes.Internal, exception.Message);

        public void Dispose()
        {
            End.Set();
            _server.Stop();
        }
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)] // RevitAgent was updated while Revit runs
    public async Task OverThePipe_TheWindowIsTold_AlsoWhileAnotherToolRuns(bool oldBridge)
    {
        using var core = new UiaCore();
        using var bridge = new BridgeOfTheWindow(_window, Environment.ProcessId, oldBridge);
        var running = bridge.Client.CallAsync(Environment.ProcessId, BridgeToolNames.DocOpen, null, TimeSpan.FromSeconds(60), CancellationToken.None);
        Assert.True(bridge.Started.Wait(TimeSpan.FromSeconds(10)));

        var told = await Task.Run(() => new InsideWindowReader(bridge.Client).Read(core, Top(), new WindowTreeRequest(), null, CancellationToken.None)).WaitAsync(TimeSpan.FromSeconds(20));

        Assert.False(running.IsCompleted);
        bridge.End.Set();
        await running;
        if (oldBridge)
        {
            Assert.Null(told);
        }
        else
        {
            Assert.Equal(Told(core)!.Children.Select(c => (c.Describe(), c.RuntimeId![2])), told!.Children.Select(c => (c.Describe(), c.RuntimeId![2])));
        }
    }

    [Fact]
    public void AWindowThatIsBusy_IsNotWaitedForLong()
    {
        using var busy = new ManualResetEventSlim();
        _window.Ui.BeginInvoke(busy.Wait, DispatcherPriority.Send);
        try
        {
            var ex = Assert.Throws<BridgeToolException>(() => WindowTreeReader.Read(_window.Ui, _window.Handle, new WindowTreeRequest(), TimeSpan.FromMilliseconds(200)));
            Assert.Equal(GatewayErrorCodes.TargetNotReady, ex.Code);
        }
        finally
        {
            busy.Set();
        }
    }

    [Fact]
    public void AnotherScaleOfTheScreen_IsTakenIntoAccount()
    {
        var answer = JsonDocument.Parse("""
            {"box":[100,50,1000,500],"nodes":[{"t":50032,"f":0,"r":1},{"p":0,"t":50000,"f":32,"r":2,"i":"a","b":[200,100,50,20]},{"p":0,"t":50000,"f":32,"r":3,"i":"b"}]}
            """).RootElement;

        var tree = InsideWindow.Parse(answer, 7, new UiRect(150, 75, 1500, 750), (_, _) => throw new InvalidOperationException());

        Assert.Equal(new UiRect(300, 150, 75, 30), tree.Children[0].Bounds);
        Assert.Null(tree.Children[1].Bounds);
        Assert.Equal([7, 7, 2], tree.Children[0].RuntimeId!);
    }

    [Theory]
    [InlineData("\"f\":98304")] // the limit was reached at it
    [InlineData("\"f\":32768,\"h\":77")] // it holds a window that is not WPF
    public void WhatWasNotReadOutsideTheControlView_CountsForTheElementAroundIt(string flags)
    {
        var answer = JsonDocument.Parse($$"""
            {"box":[0,0,9,9],"nodes":[{"t":50032,"f":0,"r":1},{"p":0,"t":50025,"f":0,"r":2,"i":"pane"},{"p":1,"t":50000,"f":32,"r":3,"i":"button"},{"p":1,"t":50025,"f":32768,"r":4},{"p":3,"t":50025,{{flags}},"r":5},{"p":0,"t":50025,"f":0,"r":6,"i":"other"}]}
            """).RootElement;
        var tree = InsideWindow.Parse(answer, 7, new UiRect(0, 0, 9, 9), (_, _) => throw new InvalidOperationException());

        Assert.Equal(["pane", "other"], tree.Children.Select(c => c.AutomationId));
        Assert.Null(tree.ChildrenOf(tree.Children[0], out _)); // so UI Automation is asked for all of it
        Assert.Empty(tree.ChildrenOf(tree.Children[1], out _)!);
    }

    [Fact]
    public void WhatIsNotInTheControlView_IsSteppedOver_ButStandsInThePath()
    {
        IReadOnlyList<int[]>? asked = null;
        var answer = JsonDocument.Parse("""
            {"box":[0,0,9,9],"nodes":[{"t":50032,"f":0,"r":1},{"p":0,"t":50025,"f":0,"r":2,"i":"first"},{"p":0,"t":50025,"f":32768,"r":3},{"p":2,"t":50000,"f":32,"r":4,"i":"button"},{"p":0,"t":50023,"f":65536,"r":5,"i":"tree"}]}
            """).RootElement;
        var tree = InsideWindow.Parse(answer, 7, new UiRect(0, 0, 9, 9), (path, _) => { asked = path; throw new COMException("gone", UiaCore.UiaElementNotAvailable); });

        Assert.Equal(["first", "button", "tree"], tree.Children.Select(c => c.AutomationId));
        Assert.Throws<COMException>(() => tree.Children[1].Element);
        Assert.Equal([3, 4], asked!.Select(p => p[2]));
        Assert.Empty(tree.ChildrenOf(tree.Children[0], out _)!);
        Assert.Null(tree.ChildrenOf(tree.Children[2], out _)); // not read: UI Automation is asked when somebody wants it
    }
}
