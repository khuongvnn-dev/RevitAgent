using RevitAgent.Core.Ui;

namespace RevitAgent.Tests.Ui;

/// <summary>
/// Revit's main window while Revit is busy: 360 ms for each round trip, and the first branch is the docked pane of an add-in. The walk from
/// top to bottom was cut after 30 s in that pane, before it had seen the ribbon (live 2026-12-27).
/// </summary>
public class RevitWindowWalkTests
{
    private const int MsPerTrip = 360;

    private sealed record Element(string Type, string Id = "", string Name = "", string Class = "", bool Offscreen = false, bool Open = false, string? Title = null)
    {
        public Element[] In { get; init; } = [];

        public WalkFacts Facts => new(Type, Id, Name, Class, Offscreen, Open);

        public override string ToString() => $"{Type} {(Id.Length > 0 ? Id : Name)}";
    }

    /// <summary>Counts the round trips and lets each take its time.</summary>
    private sealed class Application(bool refusesBranches = false, int msPerTrip = MsPerTrip)
    {
        public List<Element> Asked { get; } = [];

        public List<Element> AskedWhole { get; } = [];

        public int Trips { get; private set; }

        public TimeSpan Clock => TimeSpan.FromMilliseconds(Trips * msPerTrip);

        public RevitWindowWalk<Element> Walk(Element window, bool everything = false, int maxDepth = 25, bool offscreen = false) => new(
            window,
            e => e.Facts,
            e =>
            {
                Trips++;
                Asked.Add(e);
                return (e.In.ToList(), true);
            },
            e =>
            {
                Trips++;
                AskedWhole.Add(e);
                return refusesBranches ? null : Branch(e);
            },
            e =>
            {
                Trips++;
                return e.Title;
            },
            () => Clock)
        {
            Everything = everything,
            MaxDepth = maxDepth,
            IncludeOffscreen = offscreen,
        };

        private static WalkBranch<Element> Branch(Element e) => new(e, e.In.Select(Branch).ToList());
    }

    private static Element Tab(string id, string? name = null) => new("Button", id, name ?? id) { In = [new Element("Text", "mContent", name ?? id)] };

    private static Element Command(string id) => new("Button", id, id) { In = [new Element("Image", "mImage")] };

    /// <summary>A pane with a list of many rows, each with parts of its own.</summary>
    private static Element Pane(string title, int rows) => new("TabItem", Name: "Xceed.Wpf.AvalonDock.Layout.LayoutAnchorable", Title: title)
    {
        In = [new Element("Custom") { In = [new Element("Tree", "rows") { In = Enumerable.Range(0, rows).Select(i => new Element("TreeItem", Name: $"row {i}") { In = [new Element("Custom")] }).ToArray() }] }],
    };

    private static Element Ribbon() => new("Custom")
    {
        In =
        [
            new Element("Custom", "Architecture_PanelBarScrollViewer", "Architecture")
            {
                In = Enumerable.Range(0, 60).Select(i => (Element)new("Custom", $"panel{i}") { In = [Command($"command{i}")] }).ToArray(),
            },
            Command("ID_ApplicationMenuButton"),
            Command("RibbonMiniToggleButton_ContextMenu"),
            Tab("Architecture"), Tab("Structure"), Tab("thePrecastTab", "Precast"), Tab("Insert"), Tab("View"), Tab("Manage"), Tab("Some Add-In"), Tab("Modify"),
        ],
    };

    /// <param name="hosts">Panes of an add-in that do not say what they are: containers with containers in them.</param>
    private static Element Window(int hosts = 0) => new("Window", Name: "Autodesk Revit")
    {
        In =
        [
            new Element("Tab") { In = [Pane("Add-in", 4000), Pane("Project Browser", 9000)] },
            .. Enumerable.Range(0, hosts).Select(_ => new Element("Pane") { In = [new Element("Pane") { In = Enumerable.Range(0, 200).Select(_ => new Element("Custom") { In = [new Element("Edit", "box")] }).ToArray() }] }),
            new Element("Pane") { In = [new Element("Pane") { In = [Ribbon()] }] },
            new Element("Tab") { In = [new Element("TabItem", Name: "Xceed.Wpf.AvalonDock.Layout.LayoutDocument", Title: "Level 1") { In = [new Element("Pane") { In = [Command("viewScale")] }] }] },
            new Element("StatusBar") { In = [new Element("Text", Name: "Ready"), Command("selectLinks")] },
        ],
    };

    private static List<Element> All(WalkNode<Element> node) => [node.Item, .. node.Children.SelectMany(All)];

    [Fact]
    public void TheRibbon_IsReadFirst_AndTheWindowInSeconds()
    {
        var app = new Application();
        var walk = app.Walk(Window());
        walk.Run();

        Assert.Equal(["Architecture", "Structure", "thePrecastTab", "Insert", "View", "Manage", "Some Add-In", "Modify"], walk.Tabs.Select(t => t.Item.Id));
        Assert.Equal("Architecture", walk.ActivePanel!.Item.Name);
        Assert.False(walk.TimedOut);
        Assert.True(app.Clock < TimeSpan.FromSeconds(6), $"{app.Trips} round trips, {app.Clock}");
        var read = All(walk.Window);
        Assert.Contains(read, e => e.Id == "command59"); // the whole active panel
        Assert.Contains(read, e => e.Id == "viewScale");
        Assert.Contains(read, e => e.Name == "Ready");
        Assert.Contains(app.AskedWhole, e => e.Id == "Architecture_PanelBarScrollViewer"); // 60 panels, one round trip
        Assert.DoesNotContain(app.Asked, e => e.Type is "Button" or "Text" or "Image"); // the old walk spent most of its trips here
    }

    [Fact]
    public void DockedPanes_AreNamed_AndNotRead()
    {
        var app = new Application();
        var walk = app.Walk(Window());
        walk.Run();

        var panes = walk.Window.Children[0].Children;
        Assert.All(panes, p => Assert.Equal(WalkState.LeftOut, p.State));
        Assert.Equal(["Add-in", "Project Browser"], panes.Select(p => p.Title));
        Assert.All(panes, p => Assert.Empty(p.Children));
        Assert.True(walk.Visited < 300, $"{walk.Visited}");
    }

    [Fact]
    public void APaneThatDoesNotSayWhatItIs_ComesAfterTheRibbon_AndOnlyTheRestIsCut()
    {
        var app = new Application();
        var walk = app.Walk(Window(hosts: 5));
        walk.Run();

        Assert.Contains(walk.Tabs, t => t.Item.Id == "Manage");
        Assert.Contains(All(walk.Window), e => e.Id == "command59");
        Assert.True(walk.TimedOut);
        Assert.True(app.Clock < TimeSpan.FromSeconds(27), $"{app.Clock}"); // not the whole 30 s
    }

    [Fact]
    public void ARevitThatRefusesWholeBranches_IsReadStepByStep_RibbonStillFirst()
    {
        var app = new Application(refusesBranches: true);
        var walk = app.Walk(Window(hosts: 1));
        walk.Run();

        Assert.Contains(walk.Tabs, t => t.Item.Id == "Manage");
        var panels = walk.ActivePanel!.Children;
        Assert.All(panels, p => Assert.Equal(WalkState.Opened, p.State)); // before the pane of the add-in, which stands above it
        Assert.Equal(60, panels.Count);
    }

    [Theory]
    [InlineData("Manage", 0, 5)]
    [InlineData("Manage", 1, 12)]
    [InlineData("Manage", 5, 35)] // below the 41 round trips of a search, with five big panes that do not say what they are
    [InlineData("command59", 1, 13)]
    public void AFindById_ReachesTheRibbon_InSeconds(string id, int hosts, int trips)
    {
        var app = new Application();
        var walk = app.Walk(Window(hosts), everything: true);
        WalkNode<Element>? hit = null;
        walk.Run(n => (hit = n.Item.Id == id ? n : hit) is not null);

        Assert.NotNull(hit);
        Assert.False(walk.TimedOut);
        Assert.InRange(app.Trips, 1, trips);
    }

    [Fact]
    public void ASearchInADockedPane_WaitsOnlyForTheRibbon()
    {
        var app = new Application();
        WalkNode<Element>? hit = null;
        app.Walk(Window(), everything: true).Run(n => (hit = n.Item.Name == "row 3" ? n : hit) is not null);

        Assert.NotNull(hit);
        Assert.InRange(app.Trips, 1, 12);
    }

    [Fact]
    public void ASearch_ReachesThePanes_AndWhatIsInAButton_AtTheEnd()
    {
        var found = new List<WalkNode<Element>>();
        var app = new Application(msPerTrip: 1);
        app.Walk(Window(), everything: true).Run(n =>
        {
            if (n.Item.Name == "row 8999" || n.Item.Id == "mImage")
            {
                found.Add(n);
            }

            return false;
        });

        Assert.Contains(found, n => n.Item.Name == "row 8999");
        Assert.Equal(64, found.Count(n => n.Item.Id == "mImage")); // 60 commands, 2 beside the tabs, view scale, status bar
        // The order of the window, whatever the order they were found in.
        var paths = found.OrderBy(n => n.Path, RevitWindowWalk<Element>.ByPath).Select(n => n.Item.Name).ToList();
        Assert.Equal("row 8999", paths[0]);
    }

    [Fact]
    public void AWindowWithoutARibbon_IsReadInItsOrder()
    {
        var app = new Application();
        var window = new Element("Window") { In = [new Element("Custom") { In = [Command("a")] }, new Element("Custom") { In = [Command("b")] }] };
        var walk = app.Walk(window);
        walk.Run();

        Assert.Empty(walk.Tabs);
        Assert.Null(walk.ActivePanel);
        Assert.Equal(["Window ", "Custom ", "Button a", "Custom ", "Button b"], All(walk.Window).Select(e => e.ToString()));
        Assert.False(walk.TimedOut);
    }

    [Fact]
    public void Depth_Offscreen_AndOpenLists_AreRespected()
    {
        var hidden = new Element("Custom", "hidden", Offscreen: true) { In = [Command("x")] };
        var list = new Element("ComboBox", "types", Open: true) { In = [new Element("ListItem", Name: "Wall")] };
        var deep = new Element("Custom", "deep") { In = [new Element("Custom", "deeper") { In = [Command("y")] }] };
        var window = new Element("Window") { In = [hidden, list, new Element("ComboBox", "closed") { In = [new Element("Edit")] }, deep] };

        var walk = new Application().Walk(window, maxDepth: 2);
        walk.Run();
        Assert.Equal(WalkState.NotOpened, walk.Window.Children[0].State);
        Assert.Equal("Wall", Assert.Single(walk.Window.Children[1].Children).Item.Name); // it is dropped down
        Assert.Equal(WalkState.Leaf, walk.Window.Children[2].State);
        Assert.Equal(WalkState.TooDeep, Assert.Single(walk.Window.Children[3].Children).State);

        var all = new Application().Walk(window, everything: true, offscreen: true);
        all.Run();
        Assert.Contains(All(all.Window), e => e.Id == "x");
        Assert.Contains(All(all.Window), e => e.Id == "y");
    }

    [Fact]
    public void TheTabStrip_IsTheRunOfButtonsAroundKnownTabs()
    {
        static WalkFacts B(string id) => new("Button", id, id);
        Assert.Equal((2, 6), RevitWindowWalk.TabStrip([B("ID_MinimizeButton"), B("RibbonMiniToggleButton_ContextMenu"), B("My Tab"), B("Insert"), B("View"), B("Manage"), B("Modify | Walls"), B("SystemButton_Close")]));
        Assert.Null(RevitWindowWalk.TabStrip([B("View"), B("Insert"), B("other")])); // an add-in has such buttons too
        Assert.Null(RevitWindowWalk.TabStrip([]));
    }
}
