using System.IO.Pipes;
using System.Runtime.InteropServices;
using System.Text.Json;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Automation.Peers;
using System.Windows.Controls;
using System.Windows.Interop;
using System.Windows.Threading;
using RevitAgent.Bridge.Runtime;
using RevitAgent.Contracts.Bridge;
using RevitAgent.Contracts.Bridge.Wire;
using RevitAgent.Contracts.Protocol;
using RevitAgent.Core;
using RevitAgent.Core.Bridge;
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
            var pane = new TabItem { Header = "Properties", Content = new Part("inPane", "in the pane", Command("apply")).Fill() };
            AutomationProperties.SetName(pane, "Xceed.Wpf.AvalonDock.Layout.LayoutAnchorable");
            var rows = new ListBox { ItemsSource = Enumerable.Range(0, 5).Select(i => $"row {i}").ToArray() };
            AutomationProperties.SetAutomationId(rows, "rows");
            var hidden = new Part("Structure_PanelBarScrollViewer", "Structure", Command("ID_BEAM")).Fill();
            hidden.Visibility = Visibility.Collapsed;
            return new Part(
                "root",
                "Autodesk Revit",
                new Part("Architecture_PanelBarScrollViewer", "Architecture",
                    new Part("build_rac", "Build", Command("ID_OBJECTS_WALL", Pictures("Wall")), Command("ID_OBJECTS_DOOR", enabled: false), toggle).Fill(),
                    new Part("circulation_shr", "Circulation", types, new CheckBox { Content = "Chain", IsChecked = null }).Fill()).Fill(),
                hidden,
                new Part("tabs", string.Empty, Command("Architecture"), Command("Structure"), Command("Insert"), Command("View"), Command("Manage"), Command("Modify")).Fill(),
                new TabControl { Items = { pane, new TabItem { Header = "Level 1", Content = new TextBox { Text = "1 : 100" } } }, SelectedIndex = 0 },
                rows,
                new PasswordBox { Password = "not to be told" },
                new Expander { Header = "More", IsExpanded = false, Content = "nothing" },
                new Slider { Minimum = 0, Maximum = 10, Value = 3 },
                new NativeButton { Width = 80, Height = 20 }).Fill();
        }
    }

    private InsideWindow? Told(UiaCore core, bool everything = false, bool offscreen = false) => Reader().Read(core, Top(), everything, offscreen, CancellationToken.None);

    private InsideWindowReader Reader() => new((_, args, _) => Task.FromResult(Answer(args)));

    /// <summary>As the Bridge answers it: over its own JSON.</summary>
    private JsonElement Answer(JsonElement args) => JsonDocument.Parse(WireJson.Serialize(WindowTreeReader.Read(
        _window.Ui,
        new IntPtr(args.GetProperty(WindowTreeWire.Window).GetInt64()),
        args.GetProperty(WindowTreeWire.Everything).GetBoolean(),
        args.GetProperty(WindowTreeWire.IncludeOffscreen).GetBoolean(),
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
        var answer = Answer(JsonSerializer.SerializeToElement(new { window = (long)_window.Handle, everything = false, include_offscreen = false }));
        var other = JsonDocument.Parse(answer.GetRawText().Replace("\"r\":", "\"r\":1", StringComparison.Ordinal)).RootElement; // no element has these ids
        var tree = new InsideWindowReader((_, _, _) => Task.FromResult(other)).Read(core, Top(), false, false, CancellationToken.None)!;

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
        Assert.Null(reader.Read(core, Top(), false, false, CancellationToken.None));

        var n = 0;
        var snap = TreeSnapshot.Take(
            core, core.FromHandle(_window.Handle), new SnapshotOptions { RibbonFirst = true, ReadInside = () => reader.Read(core, Top(), false, false, CancellationToken.None) }, _ => $"e{++n}", CancellationToken.None);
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
            Window.Ui, new IntPtr(Convert.ToInt64(args[WindowTreeWire.Window])), (bool)args[WindowTreeWire.Everything]!, (bool)args[WindowTreeWire.IncludeOffscreen]!, TimeSpan.FromSeconds(10));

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

        var told = await Task.Run(() => new InsideWindowReader(bridge.Client).Read(core, Top(), false, false, CancellationToken.None)).WaitAsync(TimeSpan.FromSeconds(20));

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
            var ex = Assert.Throws<BridgeToolException>(() => WindowTreeReader.Read(_window.Ui, _window.Handle, false, false, TimeSpan.FromMilliseconds(200)));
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
