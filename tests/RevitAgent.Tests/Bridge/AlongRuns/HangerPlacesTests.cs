using RevitAgent.Contracts.Bridge.AlongRuns;
using RevitAgent.Contracts.Bridge.Checks;

namespace RevitAgent.Tests.Bridge.AlongRuns;

/// <summary>
/// What a hanger may not do: hang on a run in the ground or in a floor, stand in a wall or in the next run. And which hangers count as there already.
/// Lengths in mm, the code works in feet.
/// </summary>
public class HangerPlacesTests
{
    private const double Mm = 1 / 304.8;

    private static readonly CheckUnit Unit = CheckUnit.Of("mm")!;

    private static P3 P(double x, double y, double z) => new(x * Mm, y * Mm, z * Mm);

    private static RunBody Pipe(P3 from, P3 to, double size = 100) => new(from, to, true, size * Mm, 0);

    private static RunBody Duct(P3 from, P3 to, double width, double height) => new(from, to, false, width * Mm, height * Mm, (to - from).Cross(new P3(0, 0, 1)));

    private static HangerLine Line(params RunBody[] pieces) => HangerLine.Of(pieces.Select((b, i) => new HangerRun(i + 1, 1, b, b.Width)), (_, _) => true).Single();

    private static TriMesh Boxes(params (double X0, double X1, double Y0, double Y1, double Z0, double Z1)[] boxes)
    {
        var mesh = new TriMesh();
        foreach (var b in boxes)
        {
            var corners = new Box(P(b.X0, b.Y0, b.Z0), P(b.X1, b.Y1, b.Z1)).Corners().ToList();
            mesh.Add(corners, [(0, 1, 3), (0, 3, 2), (4, 5, 7), (4, 7, 6), (0, 1, 5), (0, 5, 4), (2, 3, 7), (2, 7, 6), (0, 2, 6), (0, 6, 4), (1, 3, 7), (1, 7, 5)]);
        }

        return mesh;
    }

    /// <summary>The six faces of a box.</summary>
    private static List<HostFace> Faces(double x0, double x1, double y0, double y1, double z0, double z1)
    {
        HostFace Flat(P3 normal, params P3[] corners) => HostFace.Flat(corners[0], normal, [corners]);
        return
        [
            Flat(new P3(-1, 0, 0), P(x0, y0, z0), P(x0, y1, z0), P(x0, y1, z1), P(x0, y0, z1)), Flat(new P3(1, 0, 0), P(x1, y0, z0), P(x1, y1, z0), P(x1, y1, z1), P(x1, y0, z1)),
            Flat(new P3(0, -1, 0), P(x0, y0, z0), P(x1, y0, z0), P(x1, y0, z1), P(x0, y0, z1)), Flat(new P3(0, 1, 0), P(x0, y1, z0), P(x1, y1, z0), P(x1, y1, z1), P(x0, y1, z1)),
            Flat(new P3(0, 0, -1), P(x0, y0, z0), P(x1, y0, z0), P(x1, y1, z0), P(x0, y1, z0)), Flat(new P3(0, 0, 1), P(x0, y0, z1), P(x1, y0, z1), P(x1, y1, z1), P(x0, y1, z1)),
        ];
    }

    // ---- in the ground ----

    /// <summary>A lawn around a house of 10 x 10 m and around a path of 2 m in front of it; both are left free.</summary>
    private static readonly GroundSurface Lawn = new("77", Boxes((-20000, -2000, -20000, 30000, -450, -150), (0, 10000, -20000, -2000, -450, -150), (12000, 30000, -20000, 30000, -450, -150)));

    [Fact] // a sewer goes out of the basement: inside there is a floor below it, outside only the paving above it
    public void ASewerThatLeavesTheHouse_HangsOnlyInside()
    {
        var line = Line(Pipe(P(5000, 1000, -1000), P(5000, -3000, -1040), 110));
        var parts = Buried.Along(line, 55 * Mm, p => p.Y > 0, [Lawn], Unit);
        Assert.Equal(2, parts.Count); // under the path, then under the lawn
        Assert.InRange(parts.Min(p => p.From) / Mm, 900, 1100);
        Assert.InRange(parts.Max(p => p.To) / Mm, 3999, 4002);
        Assert.All(parts, p => Assert.True(p.Ground));
        Assert.StartsWith("in the ground: no floor is below it and the ground 77 beside it ends", parts[0].Why);

        parts.ForEach(p => line.LeaveOut(p.From, p.To));
        var row = line.Row(2500 * Mm, 300 * Mm, 150 * Mm);
        Assert.All(row.Places, p => Assert.InRange(p / Mm, 150, 1100));
        Assert.NotEmpty(row.Places);
        Assert.Null(row.Why);
        Assert.InRange(line.LargestGap(row.Places) / Mm, 300, 1000); // what lies in the ground is no gap
    }

    [Theory]
    [InlineData(5000, -5000, -1000, false, true)] // under the lawn
    [InlineData(5000, -1000, -1000, false, true)] // under the path that the lawn leaves free
    [InlineData(5000, -5000, -300, false, true)] // inside the lawn itself
    [InlineData(5000, -5000, -1000, true, false)] // a cellar under it
    [InlineData(5000, -5000, 2500, false, false)] // under a balcony, over the lawn
    [InlineData(5000, -1000, 2500, false, false)] // under a canopy, over the path
    [InlineData(5000, -5000, -190, false, false)] // it comes out of the ground
    [InlineData(60000, 0, -1000, false, false)] // far from any ground: nobody knows
    public void InTheGround_IsWhatHasGroundAboveAndNoFloorBelow(double x, double y, double z, bool floorBelow, bool buried) =>
        Assert.Equal(buried, Buried.At(P(x, y, z), 50 * Mm, floorBelow, [Lawn]) != null);

    [Fact]
    public void WithoutAGround_NothingIsBuried()
    {
        Assert.Null(Buried.At(P(0, 0, -1000), 50 * Mm, false, []));
        Assert.Empty(Buried.Along(Line(Pipe(P(0, 0, 0), P(3000, 0, 0))), 50 * Mm, _ => false, [], Unit));
    }

    // ---- parts of a line that need none ----

    [Fact]
    public void WhatIsLeftOut_SplitsTheLine_AndEachPartHasItsOwnEnds()
    {
        var line = Line(Pipe(P(0, 0, 0), P(10000, 0, 0)));
        line.LeaveOut(4000 * Mm, 6000 * Mm);
        Assert.Equal([(0, 4000), (6000, 10000)], line.Hanging.Select(h => (Math.Round(h.From / Mm, 3), Math.Round(h.To / Mm, 3))));
        var row = line.Row(2000 * Mm, 300 * Mm, 100 * Mm);
        Assert.Equal([300, 2000, 3700, 6300, 8000, 9700], row.Places.Select(p => Math.Round(p / Mm, 3)));
        Assert.Null(row.Why);
        Assert.True(row.IsWithin);
        Assert.Equal(1700, line.LargestGap(row.Places) / Mm, 3);
        Assert.False(line.CanStand(5000 * Mm, 100 * Mm));
        Assert.True(line.CanStand(3000 * Mm, 100 * Mm));
        Assert.False(line.CanStand(50 * Mm, 100 * Mm));
    }

    [Fact]
    public void ALineThatIsLeftOutWhole_HasNothingToHang()
    {
        var line = Line(Pipe(P(0, 0, 0), P(5000, 0, 0)));
        line.LeaveOut(-10, 5100 * Mm);
        Assert.Empty(line.Hanging);
        Assert.Empty(line.Row(2000 * Mm, 300 * Mm, 100 * Mm).Places);
        Assert.Equal(0, line.LargestGap([]));
        Assert.Equal(0, line.LongestFree()?.Length ?? 0);
    }

    [Fact]
    public void ARunInAFloor_IsTold_WithTheFloor()
    {
        var line = Line(Pipe(P(0, 0, 0), P(6000, 0, 0), 20));
        var overhead = new Overhead(line, 85 * Mm, 3000 * Mm);
        overhead.Add(4, Faces(-1000, 4000, -3000, 3000, -80, 80), true, false); // the build-up ends at 4000
        overhead.Add(5, Faces(-1000, 9000, -3000, 3000, 2500, 2700), true, false);
        var (from, to, host) = Assert.Single(overhead.InsideParts);
        Assert.Equal((0, 4, true), (from, host, to / Mm is > 3999 and < 4026));
    }

    // ---- the body ----

    /// <summary>A channel of 300 mm on two rods under a run whose axis is 100 over it, up to 200 over the axis.</summary>
    private static HangerBody Channel(P3 along) => new(
        [(P(-20, -150, -141), P(20, 150, -100)), (P(-5, -135, -141), P(5, -125, 200)), (P(-5, 125, -141), P(5, 135, 200))], along);

    [Theory]
    [InlineData(455, 365, 60.0)] // 150 wide on the side of the wall, which is 90 away
    [InlineData(455, 306.5, null)] // the bar ends 1.5 before the wall: contact
    [InlineData(520, 365, null)]
    public void ABarThatReachesIntoAWallAlongTheRun_IsMeasured(double y, double wall, double? into)
    {
        var found = Channel(new P3(1, 0, 0)).IntoHost(P(9000, y, 2576), Faces(0, 25000, 0, wall, 0, 3000));
        Assert.Equal(into, found == null ? null : Math.Round(found.Value / Mm, 1));
    }

    [Fact] // the wall is turned with the run, and the numbers stay
    public void TheDirectionOfTheRun_DoesNotMatter()
    {
        var (cos, sin) = (Math.Cos(0.5), Math.Sin(0.5));
        P3 Turned(P3 p) => new((p.X * cos) - (p.Y * sin), (p.X * sin) + (p.Y * cos), p.Z);
        var side = new[] { P(0, 365, 0), P(25000, 365, 0), P(25000, 365, 3000), P(0, 365, 3000) }.Select(Turned).ToList();
        var back = new[] { P(0, 0, 0), P(25000, 0, 0), P(25000, 0, 3000), P(0, 0, 3000) }.Select(Turned).ToList();
        var wall = new List<HostFace> { HostFace.Flat(side[0], Turned(new P3(0, 1, 0)), [side]), HostFace.Flat(back[0], Turned(new P3(0, -1, 0)), [back]) };
        Assert.Equal(60, Channel(Turned(new P3(1, 0, 0))).IntoHost(Turned(P(9000, 455, 2576)), wall)!.Value / Mm, 1);
    }

    [Fact]
    public void ARodInABeamAcrossTheRun_IsFound_ThoughTheBarIsClear()
    {
        var beam = Faces(980, 1220, -3000, 3000, 80, 400);
        Assert.Equal(25, Channel(new P3(1, 0, 0)).IntoHost(P(1000, 0, 0), beam)!.Value / Mm, 1); // 20 to the face and 5 of the rod
        Assert.Null(Channel(new P3(1, 0, 0)).IntoHost(P(970, 0, 0), beam));
    }

    [Fact]
    public void TheNextDuct_IsHit_AndAPipeBetweenTheRodsIsNot()
    {
        var body = Channel(new P3(1, 0, 0));
        Assert.Equal(15, body.IntoRun(P(1000, 0, 0), Duct(P(0, 200, 0), P(5000, 200, 0), 160, 200))!.Value / Mm, 1); // the rod ends at 135, the duct starts at 120; the bar only touches its underside
        Assert.Null(body.IntoRun(P(1000, 0, 0), Pipe(P(0, 0, 150), P(5000, 0, 150), 50)));
        Assert.Null(body.IntoRun(P(1000, 0, 0), Pipe(P(0, 220, 0), P(5000, 220, 0), 100)));
        Assert.NotNull(body.IntoRun(P(1000, 0, 0), Pipe(P(1000, -3000, 150), P(1000, 3000, 150), 50))); // crosses both rods
        Assert.Null(body.IntoRun(P(1000, 0, 0), Pipe(P(1100, -3000, 150), P(1100, 3000, 150), 50)));
    }

    [Fact]
    public void TwoHangersOfPipesSideBySide_HitEachOther()
    {
        var body = Channel(new P3(1, 0, 0));
        Assert.Equal(40, body.Into(P(1000, 0, 0), body, P(1000, 200, 0))!.Value / Mm, 1);
        Assert.Null(body.Into(P(1000, 0, 0), body, P(1100, 200, 0)));
        Assert.Null(body.Into(P(1000, 0, 0), body, P(1000, 299, 0)));
    }

    [Fact]
    public void TheStandIn_HasTheSizeItIsDrawnWith_AndItsRodsGrow()
    {
        var pipe = Pipe(P(0, 0, 0), P(5000, 0, 0));
        var body = HangerBody.Bar(pipe, 40 * Mm, 5 * Mm, 5 * Mm, 300 * Mm);
        var box = body.BoxAt(P(1000, 0, 0));
        Assert.Equal((980, 1020, -100, 100, -55, 300), (Round(box.Min.X), Round(box.Max.X), Round(box.Min.Y), Round(box.Max.Y), Round(box.Min.Z), Round(box.Max.Z)));
        Assert.Null(body.IntoRun(P(1000, 0, 0), pipe)); // the pipe lies on it
        var longer = body.Longer(100 * Mm);
        Assert.Equal(400, Round(longer.BoxAt(P(0, 0, 0)).Max.Z));
        Assert.Equal(-50, Round(longer.Parts[0].Max.Z)); // the bar stays

        static double Round(double feet) => Math.Round(feet / Mm, 3);
    }

    [Fact] // the slab beside the one it hangs from is 5 lower, or it is there twice (architecture and structure) and an anchor goes into both
    public void StructureThatIsOnlyEnteredFromBelow_IsNoObstacle()
    {
        var body = Channel(new P3(1, 0, 0)); // its rods end 200 over the axis
        List<HostFace> Slab(double under) => Faces(-3000, 3000, 0, 3000, under, under + 200);
        Assert.NotNull(body.IntoHost(P(0, 0, 0), Slab(195)));
        Assert.Null(body.IntoHost(P(0, 0, 0), Slab(195), 200 * Mm));
        Assert.Null(body.IntoHost(P(0, 0, 0), Slab(150), 150 * Mm)); // 50 of anchor
        Assert.NotNull(body.IntoHost(P(0, 0, 0), Slab(150), 200 * Mm)); // 50 lower: the rod goes into it
        Assert.NotNull(body.IntoHost(P(0, 0, 0), Faces(-3000, 3000, 100, 300, -500, 200), 200 * Mm)); // a wall up to the slab
    }

    [Fact]
    public void TheGrid_FindsWhatALookAtEveryBoxFinds()
    {
        var random = new Random(7);
        P3 Place(double most) => P((random.NextDouble() - 0.5) * most, (random.NextDouble() - 0.5) * most, random.NextDouble() * 6000);
        Box At(double most, double size) => Place(most) is var p ? new Box(p, p + P(random.NextDouble() * size, random.NextDouble() * size, random.NextDouble() * 3000)) : default;
        var boxes = Enumerable.Range(0, 400).Select(i => At(60000, i % 50 == 0 ? 200000 : 5000)).ToList(); // some are slabs larger than the grid looks at in squares
        var grid = new BoxGrid(boxes);
        foreach (var box in Enumerable.Range(0, 100).Select(i => At(70000, i % 25 == 0 ? 300000 : 800)))
        {
            Assert.Equal(Enumerable.Range(0, boxes.Count).Where(i => boxes[i].Overlaps(box)), grid.Near(box));
        }

        Assert.Empty(new BoxGrid().Near(boxes[0]));
    }

    [Fact]
    public void AMovedSurface_IsTheSameAtAnotherPlace()
    {
        var mesh = Boxes((0, 100, 0, 100, 0, 100));
        var moved = mesh.Moved(P(500, 0, 0));
        Assert.Equal((12, 500.0, 600.0), (moved.Count, Math.Round(moved.Around!.Value.Min.X / Mm, 3), Math.Round(moved.Around!.Value.Max.X / Mm, 3)));
        Assert.Equal(0, mesh.Around!.Value.Min.X);
    }

    [Theory]
    [InlineData(false, true, false, false, "no other place on the run is clear")]
    [InlineData(false, false, true, false, "not moved: another hanger of this run")]
    [InlineData(false, false, false, true, "not moved: it is the one hanger of a chain")]
    [InlineData(true, false, false, false, "it was moved along the run")]
    [InlineData(false, false, false, false, "not moved: no other place was looked for")]
    public void OnlyASearchThatFailed_SaysThatThereIsNoOtherPlace(bool moved, bool searched, bool besideSame, bool chain, string text) =>
        Assert.StartsWith(text, HangerNames.WhyStill(moved, searched, besideSame, chain));

    [Theory]
    [InlineData(true, false, false, false, false, null)]
    [InlineData(false, false, false, false, false, "its name does not say that it is a hanger")]
    [InlineData(true, true, false, false, false, "it is pinned")]
    [InlineData(true, false, true, false, false, "it is part of a group")]
    [InlineData(true, false, false, true, false, "it is part of an assembly")]
    [InlineData(true, false, false, false, true, "it belongs to a design option")]
    public void AHangerThatSomebodyMadePartOfSomething_IsNotReplaced(bool certain, bool pinned, bool inGroup, bool inAssembly, bool inOption, string? why) =>
        Assert.Equal(why, HangerNames.Keeps(certain, pinned, inGroup, inAssembly, inOption));

    [Fact] // a pipe on the lower bar, and something on the upper one that the shape of a hanger with one shelf does not know
    public void ARunOnTheSecondTier_LiesInTheHanger()
    {
        var body = new HangerBody(
            [(P(-20, -150, -91), P(20, 150, -50)), (P(-20, -150, 250), P(20, 150, 290)), (P(-5, -145, -91), P(5, -135, 800)), (P(-5, 135, -91), P(5, 145, 800))], new P3(1, 0, 0));
        Assert.True(body.Spans(P(1000, 0, 0), Pipe(P(0, 0, 345), P(5000, 0, 345), 110)));
        Assert.True(body.Spans(P(1000, 0, 0), Duct(P(0, 50, 440), P(5000, 50, 440), 160, 300)));
        Assert.True(body.Spans(P(1000, 0, 0), Pipe(P(0, 0, 0), P(5000, 0, 0))));
        Assert.False(body.Spans(P(1000, 0, 0), Pipe(P(0, 260, 345), P(5000, 260, 345), 110))); // beside it
        Assert.False(body.Spans(P(1000, 0, 0), Pipe(P(0, 0, -150), P(5000, 0, -150), 110))); // below it
        Assert.False(body.Spans(P(1000, 0, 0), Pipe(P(1200, 0, 345), P(5000, 0, 345), 110))); // begins behind it
    }

    [Fact]
    public void TheParameterThatWasTried_KeepsItsId()
    {
        var (before, after) = (Bar(0, -150, 150, 0, 400), Bar(0, -150, 150, 0, 500));
        ParameterTry Try(string name, long id, bool moves) => new(name, false, 400 * Mm, 500 * Mm, Shape(400), Shape(moves ? 500 : 400), id);
        var problems = new List<string>();
        var (rod, _, _) = HangerShape.Find(Shape(400), [Try("Length", 11, false), Try("Length", 77, true)], new Dictionary<string, string>(), problems);
        Assert.Empty(problems);
        Assert.Equal(("Length", 77L), (rod!.Name, rod.Id));
        Assert.True(after.Height > before.Height);

        static FamilyShape Shape(double rods) => FamilyShape.Of([], new[] { new Box(P(-20, -150, -41), P(20, 150, 0)), new Box(P(-5, -135, -41), P(5, 135, rods)) }.SelectMany(b => b.Corners()).ToList(), [new Shelf(0, 1)], true)!;
    }

    // ---- another place ----

    [Fact]
    public void AHangerInTheWay_GoesToTheNearestFreePlace_ThatKeepsTheSpacing()
    {
        var line = Line(Pipe(P(0, 0, 0), P(6000, 0, 0)));
        double? Move(double at, Func<double, bool> free, params double[] others) => HangerMove.Nearest(line, at * Mm, others.Select(o => o * Mm), 2000 * Mm, 100 * Mm, x => free(x / Mm)) is { } x ? Math.Round(x / Mm, 1) : null;
        Assert.Equal(1950, Move(2100, x => x is < 1960 or > 2300, 300, 3900));
        Assert.Equal(2150, Move(2100, x => x > 2110, 300, 3900));
        Assert.Null(Move(2100, x => x is < 1800 or > 2400, 300, 3900)); // free, but too far from the next one
        Assert.Null(Move(2100, _ => false, 300, 3900)); // a wall along the run: no place helps
    }

    [Fact]
    public void AMove_StaysOutOfWhatIsBlockedOrLeftOut()
    {
        var line = Line(Pipe(P(0, 0, 0), P(6000, 0, 0)));
        line.Block(2000 * Mm, 2090 * Mm);
        line.LeaveOut(2200 * Mm, 6000 * Mm);
        Assert.Equal(2000, HangerMove.Nearest(line, 2100 * Mm, [300 * Mm], 2000 * Mm, 100 * Mm, x => Math.Abs(x - (2100 * Mm)) > 1e-6 && x < 2120 * Mm)!.Value / Mm, 1);
    }

    [Fact] // the same item sent again: the rule asks for 2100, but the first call moved that one to 1950
    public void AMovedHanger_StandsForThePlaceItComesFrom()
    {
        var line = Line(Pipe(P(0, 0, 0), P(6000, 0, 0)));
        Dictionary<int, int> Stood(double[] places, int[] taken, params double[] stands) => HangerMove.Stood(line, places.Select(p => p * Mm).ToList(), taken, stands.Select(s => s * Mm).ToList(), 2000 * Mm);
        Assert.Equal(new Dictionary<int, int> { [1] = 0 }, Stood([300, 2100, 3900, 5700], [0, 2, 3], 1950));
        Assert.Equal(new Dictionary<int, int> { [1] = 0, [2] = 1 }, Stood([300, 2100, 3900, 5700], [0, 3], 2250, 4100)); // both were moved
        Assert.Empty(Stood([300, 2100, 3900, 5700], [0, 2, 3], 1500)); // 2400 to the next one: another rule made it, this place still needs its own
        Assert.Empty(Stood([300, 2100, 3900, 5700], [0, 1, 2, 3], 1950)); // one too many, no place is open
        Assert.Empty(Stood([], [], 1950));
    }

    [Fact]
    public void AReplacedHanger_NeedsANewOneNearItsPlace_ABarePlaceDoesNot()
    {
        List<int> Lost(double[] old, params double[] stand) => HangerMove.Lost(old.Select(o => o * Mm).ToList(), stand.Select(s => s * Mm).ToList(), 2000 * Mm, 300 * Mm);
        Assert.Empty(Lost([300, 2100], 300, 2100)); // the rule wants 3900 too, but none stood there and none comes
        Assert.Empty(Lost([300, 1300, 2300], 300, 2300)); // closer together before
        Assert.Equal([1], Lost([300, 2100, 3900], 300, 3900)); // nothing carries the run where the second one stood
        Assert.Equal([0, 1], Lost([300, 2100]));
        Assert.Empty(Lost([]));
    }

    // ---- shared hangers ----

    [Fact]
    public void RunsSideBySide_AreOneGroup_WithTheWidthTheyNeed()
    {
        HangerRun Run(long id, RunBody body) => new(id, id, body, body.Width);
        var (a, b, c) = (Run(1, Duct(P(0, 0, 0), P(5000, 0, 0), 110, 54)), Run(2, Duct(P(5000, 195, 5), P(0, 195, 5), 110, 54)), Run(3, Pipe(P(0, 400, 0), P(5000, 400, 0))));
        var crossing = Run(4, Pipe(P(100, -500, 100), P(100, 500, 100)));
        var group = Assert.Single(SharedHangers.Of([(a, b), (b, a), (b, c), (a, crossing)]));
        Assert.Equal([1, 2, 3], group.Runs);
        Assert.Equal(605, group.Width / Mm, 3); // from -55 to 450, and 50 on each side
        Assert.Equal(85, group.Clear / Mm, 3);
        Assert.Equal(28, group.Step / Mm, 3); // undersides at -27, -22 and -50
        Assert.StartsWith("the runs 1, 2, 3 lie side by side with only 85 mm between them", group.Text(Unit, "Why."));
        Assert.Contains("at least 605 mm wide", group.Text(Unit, "Why."));
        Assert.EndsWith(". Why.", group.Text(Unit, "Why."));
        Assert.Empty(SharedHangers.Of([(a, crossing)]));
        Assert.Empty(SharedHangers.Of([(a, Run(5, Duct(P(0, 40, 300), P(5000, 40, 300), 400, 100)))])); // one above the other
    }

    // ---- which hanger is there already ----

    /// <summary>A bar under a run at y = 0, with its rods, as its geometry shows it.</summary>
    private static HangerShape Bar(double x, double y0, double y1, double top, double rods)
    {
        var points = new[] { new Box(P(x - 20, y0, top - 41), P(x + 20, y1, top)), new Box(P(x - 5, y0 + 15, top - 41), P(x + 5, y1 - 15, top + rods)) }.SelectMany(b => b.Corners()).ToList();
        return HangerShape.Of(FamilyShape.Of([], points, [new Shelf(top * Mm, 1)], true))!;
    }

    [Fact]
    public void AnyHangerThatHoldsTheRun_IsFound_AlsoAWideOneForTwoRuns()
    {
        var line = Line(Pipe(P(0, 0, 0), P(6000, 0, 0)));
        Assert.Equal(2000, Bar(2000, -150, 150, -50, 400).PlaceOn(line)!.Value / Mm, 3);
        Assert.Equal(2000, Bar(2000, -100, 400, -50, 400).PlaceOn(line)!.Value / Mm, 3); // shared with the next pipe
        Assert.Equal(2000, Bar(2000, -150, 150, -60, 400).PlaceOn(line)!.Value / Mm, 3); // of another family, not as exact
        Assert.Null(Bar(2000, 60, 400, -50, 400).PlaceOn(line)); // holds only the next pipe
        Assert.Null(Bar(2000, -150, 150, -200, 400).PlaceOn(line)); // holds a run below
        Assert.Null(Bar(2000, -150, 150, -50, 10).PlaceOn(line)); // no rods go up: a support
        Assert.Null(Bar(7000, -150, 150, -50, 400).PlaceOn(line));
        Assert.True(HangerShape.IsAt(2030 * Mm, 2000 * Mm));
        Assert.False(HangerShape.IsAt(2100 * Mm, 2000 * Mm));
        Assert.False(HangerShape.IsAt(null, 0));
    }

    [Theory]
    [InlineData("Clevis Hanger", "Standard", true)]
    [InlineData("M_Pipe-Support", "DN100", true)]
    [InlineData("Giá treo máng U41", "300 ty M10", true)]
    [InlineData("Kanalhalter", "200", true)]
    [InlineData("Family", "Trapeze 400", true)]
    [InlineData("Ball Valve", "DN 25", false)]
    [InlineData("Pump support frame", null, false)]
    [InlineData(null, null, false)]
    public void HangerFamilies_AreKnownByTheirName(string? family, string? type, bool hanger)
    {
        Assert.Equal(hanger, HangerNames.IsHanger(family, type));
        Assert.Equal(hanger, HangerNames.IsHanger(family?.Normalize(System.Text.NormalizationForm.FormD), type)); // accents as marks of their own
    }

    [Theory]
    [InlineData("スリーブ", "スリーブ")]
    [InlineData("Pipe Sleeve", "150")]
    [InlineData("Pipe Support Sleeve", "150")]
    [InlineData("Rohrhülse", null)]
    [InlineData("Ống lót thép", "DN100")]
    [InlineData("Family", "sleeve 200")]
    public void ASleeve_IsNoHanger(string family, string? type)
    {
        Assert.True(HangerNames.IsSleeve(family, type));
        Assert.False(HangerNames.IsHanger(family, type));
        Assert.False(HangerNames.IsSleeve("Clevis Hanger", "DN 50", "Pipe Accessories", null));
    }

    [Theory]
    [InlineData("Clevis Hanger with Insulation Sleeve", "DN 50")]
    [InlineData("Trapeze", "with sleeve")]
    [InlineData("Giá treo có ống lót", null)]
    public void AHangerWithASleeve_IsAHanger(string family, string? type) => Assert.True(HangerNames.IsHanger(family, type));

    [Fact]
    public void AHangerThatStays_SaysThatTheRunMayOnlyPass()
    {
        Assert.Equal("it also holds 12, 13 (Link), or that only passes between its rods; this item gives it no hanger (add it to 'element' if it is in this model)", HangerNames.AlsoHolds(["12", "13 (Link)"]));
        Assert.Contains("1, 2, 3, 4, 5 (+2 more), or that", HangerNames.AlsoHolds(["1", "2", "3", "4", "5", "6", "7"]));
    }

    [Fact] // both hold the run in a ring; only one of them has a rod
    public void ATubeAroundTheRun_IsNoHanger_WhateverItsName()
    {
        HangerShape Ring(double top) => HangerShape.Of(FamilyShape.Of(
            new[] { 75.0, 80.0 }.Select(r => new RoundFace(P(-150, 0, 0), new P3(1, 0, 0), r * Mm,
                Enumerable.Range(0, 16).Select(i => i * Math.PI / 8).SelectMany(a => new[] { P(-150, r * Math.Cos(a), r * Math.Sin(a)), P(150, r * Math.Cos(a), r * Math.Sin(a)) }).ToList())).ToList(),
            new Box(P(-150, -80, -80), P(150, 80, top)).Corners().ToList(), [], true))!;
        Assert.True(Ring(80).HasRing);
        Assert.True(Ring(80).IsTube);
        Assert.False(Ring(400).IsTube);
        Assert.False(Bar(0, -150, 150, 0, 400).IsTube);
    }

    [Fact]
    public void PlacesOfAnotherType_AreNamedInOneNote()
    {
        var others = Enumerable.Range(1, 12).Select(i => ("STAND-IN hanger", (long)i)).Concat([("Clevis: DN 50", 40L), ("Clevis: DN 50", 40L)]).ToList();
        Assert.Equal(
            "14 place(s) left out, because a hanger of another type stands there: 'STAND-IN hanger' at 12, ids 1, 2, 3, 4, 5, 6, 7, 8, 9, 10 (+2 more); 'Clevis: DN 50' at 2, ids 40. rule.replace true deletes these hangers and puts the new type there.",
            HangerNames.LeftOutFor(others, true));
        Assert.EndsWith("ids 40.", HangerNames.LeftOutFor(others, false));
        Assert.Null(HangerNames.LeftOutFor([], true));
        Assert.Equal("has the hanger 40 of another type already, 'Clevis: DN 50': rule.replace true puts this one there", HangerShape.TakenByOther(40, "Clevis: DN 50", true, null));
        Assert.Equal("has the hanger 40 of another type already, 'Clevis: DN 50', but it is short", HangerShape.TakenByOther(40, "Clevis: DN 50", false, "it is short"));
    }

    [Fact]
    public void AStandIn_KeepsItsLevel()
    {
        var narrow = HangerNames.Mark("level-1", "run-1", "type-1"); // for a type that is too narrow for the runs side by side
        Assert.Equal(("level-1", "type-1"), (HangerNames.LevelIn(HangerNames.Application, narrow), HangerNames.TypeIn(HangerNames.Application, narrow)));
        Assert.Null(HangerNames.TypeIn(HangerNames.Application, HangerNames.Mark("level-1", "run-1")));
        Assert.Null(HangerNames.TypeIn("Another add-in", narrow));
        Assert.Equal("a-1", HangerNames.LevelIn(HangerNames.Application, HangerNames.Mark("a-1", "b-2")));
        Assert.Null(HangerNames.LevelIn("Other", HangerNames.Mark("a-1", "b-2")));
        Assert.Null(HangerNames.LevelIn(HangerNames.Application, "solid|level=a-1"));
        Assert.Null(HangerNames.LevelIn(null, null));
        Assert.Null(HangerNames.LevelIn(HangerNames.Application, string.Empty));
    }

    [Fact]
    public void TheMaterialOfAStandIn_IsASteelOfTheModel_AndNoReinforcedConcrete()
    {
        Assert.Equal("Steel, Galvanized", HangerNames.Steel(["Concrete, Steel fibre", "Steel", "Steel, Galvanized", "Oak"]));
        Assert.Equal("Steel", HangerNames.Steel(["Steel Beam 1", "Steel", "Reinforcement Steel"]));
        Assert.Equal("Thép mạ kẽm", HangerNames.Steel(["Bê tông cốt thép", "Thép mạ kẽm", "Thép"]));
        Assert.Null(HangerNames.Steel(["Oak", "Bê tông cốt thép"]));
    }

    [Fact]
    public void Replace_IsPartOfTheRule()
    {
        Assert.Empty(HangerRule.Problems("""{"spacing":2000,"replace":true}""", "mm"));
        Assert.Equal("rule.replace must be true or false", Assert.Single(HangerRule.Problems("""{"spacing":2000,"replace":"yes"}""", "mm")));
        var problems = new List<string>();
        Assert.True(HangerRule.Read(RevitAgent.Contracts.Bridge.Wire.WireJson.Parse("""{"spacing":2000,"replace":true}"""), 1, problems)!.Replace);
        Assert.False(HangerRule.Read(RevitAgent.Contracts.Bridge.Wire.WireJson.Parse("""{"spacing":2000}"""), 1, problems)!.Replace);
    }
}
