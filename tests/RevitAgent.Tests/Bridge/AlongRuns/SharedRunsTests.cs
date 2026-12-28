using RevitAgent.Contracts.Bridge.AlongRuns;
using RevitAgent.Contracts.Bridge.Checks;
using RevitAgent.Contracts.Bridge.Wire;

namespace RevitAgent.Tests.Bridge.AlongRuns;

/// <summary>One hanger for runs that lie side by side: which stretches, how wide, what each run lies on, and what is left to the runs. Lengths in mm, the code works in feet.</summary>
public class SharedRunsTests
{
    private const double Mm = 1 / 304.8;

    private static readonly CheckUnit Unit = CheckUnit.Of("mm")!;

    private static P3 P(double x, double y, double z) => new(x * Mm, y * Mm, z * Mm);

    private static RunBody Pipe(P3 from, P3 to, double size = 50) => new(from, to, true, size * Mm, 0);

    private static RunBody Duct(P3 from, P3 to, double width = 100, double height = 50) => new(from, to, false, width * Mm, height * Mm, (to - from).Cross(new P3(0, 0, 1)));

    /// <summary>A line of pieces with the ids first, first + 1, ...</summary>
    private static HangerLine Line(long first, params RunBody[] pieces) => HangerLine.Of(pieces.Select((b, i) => new HangerRun(first + i, first, b, 50 * Mm)), (_, _) => true).Single();

    private static List<SharedRuns> Shared(bool tiers = true, double? asked = null, double? wide = null, params (HangerLine Line, double Spacing)[] lines) =>
        SharedRuns.Of(lines.Select(l => (l.Line, l.Spacing * Mm)).ToList(), (a, b, gap) => SharedRuns.AreClose(a, b, gap, asked, wide * Mm), tiers, 300 * Mm);

    private static double Round(double feet) => Math.Round(feet / Mm, 1);

    /// <summary>The two ducts along the outer wall of a house: 85 between them, 40 from the first one to the wall at y = 365.</summary>
    private static (HangerLine Long, HangerLine Short) Ducts() => (Line(1, Duct(P(8700, 455, 2600), P(21700, 455, 2600))), Line(5, Duct(P(14305, 640, 2600), P(9000, 640, 2600)), Duct(P(9000, 640, 2600), P(7300, 640, 2600))));

    // ---- which runs, and where ----

    [Fact]
    public void RunsWithoutRoomForHangersOfTheirOwn_ShareThemWhereBothAre()
    {
        var (a, b) = Ducts();
        var shared = Assert.Single(Shared(lines: [(a, 2000), (b, 1500)]));
        Assert.Equal(285, Round(shared.Width));
        Assert.Equal(1500, Round(shared.Spacing)); // the strictest
        Assert.Equal((0, 5605), (Round(shared.On(a).From), Round(shared.On(a).To)));
        Assert.Equal((0, 5605), (Round(shared.On(b).From), Round(shared.On(b).To))); // it is drawn the other way round
        var middle = shared.Geometry.Point(shared.Geometry.Length / 2);
        Assert.Equal((547.5, 2600), (Round(middle.Y), Round(middle.Z)));
        Assert.Equal([1, 5, 6], shared.Runs.Order());
        Assert.Equal([1, 5], shared.At(shared.Geometry.At(P(10000, 0, 2600))).Select(r => r.Run.Id).Order());
        Assert.Equal([1, 6], shared.At(shared.Geometry.At(P(8800, 0, 2600))).Select(r => r.Run.Id).Order());
    }

    [Fact]
    public void WhatHasRoom_Crosses_OrLiesElsewhere_SharesNothing()
    {
        var a = Line(1, Pipe(P(0, 0, 0), P(6000, 0, 0)));
        HangerLine Other(P3 from, P3 to) => Line(2, Pipe(from, to));
        Assert.Empty(Shared(lines: [(a, 2000), (Other(P(0, 160, 0), P(6000, 160, 0)), 2000)])); // 110 free: a bar of its own reaches 50 beside each
        Assert.Single(Shared(asked: 300 * Mm, lines: [(a, 2000), (Other(P(0, 160, 0), P(6000, 160, 0)), 2000)])); // rule.shared
        Assert.Empty(Shared(asked: 0, lines: [(a, 2000), (Other(P(0, 60, 0), P(6000, 60, 0)), 2000)]));
        Assert.Empty(Shared(lines: [(a, 2000), (Other(P(100, -500, 100), P(100, 500, 100)), 2000)]));
        Assert.Empty(Shared(lines: [(a, 2000), (Other(P(5900, 100, 0), P(9000, 100, 0)), 2000)])); // beside each other for 100 only
        Assert.Empty(Shared(lines: [(a, 2000), (Other(P(0, 100, 900), P(6000, 100, 900)), 2000)])); // too high
        Assert.Empty(Shared(lines: [(a, 2000), (Other(P(0, 100, -30), P(6000, 100, 60)), 2000)])); // it falls and the other one does not: now this, now that one is the lower
        Assert.Empty(Shared(tiers: false, lines: [(a, 2000), (Other(P(0, 100, 0), P(6000, 100, 180)), 2000)])); // at its upper end no packer is high enough
        Assert.Single(Shared(lines: [(a, 2000), (Other(P(0, 100, 0), P(6000, 100, 60)), 2000)])); // packers of growing height
        Assert.Single(Shared(lines: [(Line(3, Pipe(P(0, 0, 60), P(6000, 0, 0))), 2000), (Other(P(0, 100, 60), P(6000, 100, 0)), 2000)])); // both fall
    }

    [Theory] // a family that is always 300 wide
    [InlineData(100, 85, true)] // too narrow for both, but its rods are in the next duct
    [InlineData(45, 100, true)]
    [InlineData(45, 170, false)] // its bar ends before the next pipe: the hangers go aside
    [InlineData(45, 260, false)]
    public void AFixedWidth_DecidesWhoShares(double size, double gap, bool close)
    {
        HangerRun Run(double y) => new(1, 1, Pipe(P(0, y, 0), P(1000, y, 0), size), 0);
        Assert.Equal(close, SharedRuns.AreClose(Run(0), Run(size + gap), gap * Mm, null, 300 * Mm));
    }

    [Fact] // one ends where the next one starts, on the other side a longer one goes on
    public void WhereOtherRunsLieBesideIt_AnotherStretchStarts()
    {
        var (a, b, c) = (Line(1, Pipe(P(0, 0, 0), P(9000, 0, 0))), Line(2, Pipe(P(500, 100, 0), P(4000, 100, 0))), Line(3, Pipe(P(4100, 100, 0), P(8000, 100, 0))));
        Assert.Equal([(500, 4000), (4100, 8000)], Shared(lines: [(a, 2000), (b, 2000), (c, 2000)]).Select(s => (Round(s.On(a).From), Round(s.On(a).To))).Order());
        a.LeaveOut(2000 * Mm, 9000 * Mm); // in the ground: nothing hangs there
        Assert.Equal((500, 2000), Shared(lines: [(a, 2000), (b, 2000), (c, 2000)]).Select(s => (Round(s.On(a).From), Round(s.On(a).To))).Single());
    }

    // ---- what a run lies on ----

    [Fact]
    public void AHigherRun_LiesOnAnUpperBar_OrOnAPacker()
    {
        var (low, high) = (Line(1, Pipe(P(0, 0, 0), P(6000, 0, 0), 60)), Line(2, Pipe(P(0, 120, 90), P(6000, 120, 90), 46)));
        CarriedRun Upper(bool tiers) => Shared(tiers, lines: [(low, 1500), (high, 1500)]).Single().At(1000 * Mm).Single(r => r.Run.Id == 2);
        Assert.Equal((CarriedRun.Tier, 97), (Upper(true).On, Round(Upper(true).Under)));
        Assert.Equal((CarriedRun.Packer, 97), (Upper(false).On, Round(Upper(false).Under)));

        // 40 higher an upper bar would cut the lower pipe.
        var near = Line(3, Pipe(P(0, 120, 40), P(6000, 120, 40), 60));
        Assert.Equal(CarriedRun.Packer, Shared(lines: [(low, 1500), (near, 1500)]).Single().At(1000 * Mm).Single(r => r.Run.Id == 3).On);

        // One above the other: only a second bar helps.
        var above = Line(4, Pipe(P(0, 20, 120), P(6000, 20, 120), 60));
        Assert.Equal(CarriedRun.Tier, Shared(lines: [(low, 1500), (above, 1500)]).Single().At(1000 * Mm).Single(r => r.Run.Id == 4).On);
        Assert.Empty(Shared(tiers: false, lines: [(low, 1500), (above, 1500)]));
    }

    [Fact]
    public void Insulation_OnOnePiece_LowersTheBarThereOnly()
    {
        var a = Line(1, Pipe(P(0, 0, 0), P(3000, 0, 0)), new RunBody(P(3000, 0, 0), P(6000, 0, 0), true, 50 * Mm, 0, default, 20 * Mm));
        var shared = Assert.Single(Shared(lines: [(a, 2000), (Line(5, Pipe(P(0, 100, 0), P(6000, 100, 0))), 2000)]));
        double Bar(double x) => Round(-HangerShape.Below(shared.Geometry.PieceAt(x * Mm).Body));
        Assert.Equal((-25, -45), (Bar(1000), Bar(5000)));
        Assert.Equal(CarriedRun.Packer, shared.At(5000 * Mm).Single(r => r.Run.Id == 5).On);
        Assert.Equal(CarriedRun.Bar, shared.At(1000 * Mm).Single(r => r.Run.Id == 5).On);
        Assert.Equal(170, Round(shared.Width)); // from -45 to 125
        Assert.Empty(shared.Geometry.Fittings);
    }

    [Fact] // nothing the stand-in is drawn with goes through a run, whatever lies on it
    public void TheHangerForAll_HoldsEachRun_AndCutsNone()
    {
        var lines = new[]
        {
            (Line(1, Duct(P(0, 0, 0), P(6000, 0, 0))), 2000.0), (Line(2, Duct(P(0, 185, 0), P(6000, 185, 0))), 2000), (Line(3, Pipe(P(0, 300, 30), P(6000, 300, 30))), 2000), (Line(4, Pipe(P(0, 380, 200), P(6000, 380, 200))), 2000),
        };
        var shared = Assert.Single(Shared(lines: lines));
        var (at, run) = (shared.Geometry.Point(3000 * Mm), shared.Geometry.PieceAt(3000 * Mm).Body);
        var carried = shared.At(3000 * Mm);
        Assert.Equal([(1, "bar"), (2, "bar"), (3, "packer"), (4, "tier")], carried.Select(r => (r.Run.Id, r.On)).Order());
        var body = HangerBody.Bar(run, 40 * Mm, 5 * Mm, 5 * Mm, 500 * Mm, SharedRuns.Over(carried, HangerShape.RodsFor(run), 40 * Mm));
        Assert.Equal(5, body.Parts.Count);
        Assert.All(carried, r => Assert.Null(body.IntoRun(at, r.Run.Body)));
        Assert.All(carried, r => Assert.Null(body.RodInto(at, r.Run.Body)));
        Assert.NotNull(body.Sideways(60 * Mm).RodInto(at, carried[0].Run.Body));

        var shape = Shape(body, at);
        Assert.All(carried, r => Assert.True(SharedRuns.Holds(shape, r.Run)));
        Assert.False(SharedRuns.Holds(shape, new HangerRun(9, 9, Pipe(P(0, 900, 0), P(6000, 900, 0)), 0)));
        Assert.Equal(3000, Round(shape.PlaceOn(shared.Geometry)!.Value)); // the same item sent again finds it
        Assert.False(shared.IsAlone(shape));
        var one = HangerBody.Bar(lines[1].Item1.Pieces[0].Body, 40 * Mm, 5 * Mm, 5 * Mm, 500 * Mm);
        Assert.True(shared.IsAlone(Shape(one, P(3000, 185, 0))));
        Assert.False(shared.IsAlone(Shape(one, P(3000, 1185, 0))));
    }

    /// <summary>What Revit would measure on a body along x.</summary>
    private static HangerShape Shape(HangerBody body, P3 at)
    {
        P3 Out(P3 p) => at + new P3(p.X, 0, p.Z) + (body.Across * p.Y);
        var boxes = body.Parts.Select(p => Box.Around(new[] { Out(p.Min), Out(p.Max) })!.Value).ToList();
        return HangerShape.Of(FamilyShape.Of([], boxes.SelectMany(b => b.Corners()).ToList(), boxes.Select(b => new Shelf(b.Max.Z, (b.Max.X - b.Min.X) * (b.Max.Y - b.Min.Y))).ToList(), true))!;
    }

    [Theory] // the family that is always 300 wide, on two pipes 175 over all: under the first pipe alone its rod is 16 deep in the second one
    [InlineData(58, true)]
    [InlineData(-58, true)]
    [InlineData(0, false)]
    [InlineData(30, false)] // it went aside
    public void ABarUnderOneRun_WithARodInTheNext_IsNotShared(double beside, bool alone)
    {
        var shared = Assert.Single(Shared(tiers: false, wide: 300, lines: [(Line(1, Pipe(P(0, 0, 0), P(6000, 0, 0), 60)), 1500), (Line(2, Pipe(P(0, 120, 90), P(6000, 120, 90), 50)), 1500)]));
        Assert.Equal(175, Round(shared.Width));
        var run = shared.Geometry.PieceAt(3000 * Mm).Body;
        var body = new HangerBody([(P(-20, -150, -51), P(20, 150, -30)), (P(-5, -140, -51), P(5, -130, 200)), (P(-5, 130, -51), P(5, 140, 200))], run.Along);
        var at = shared.Geometry.Point(3000 * Mm) + new P3(0, beside * Mm, 0);
        var shape = Shape(body, at);
        Assert.Equal(alone, shared.PlaceOn(shape) == null);
        Assert.Equal(alone, shared.IsAlone(shape));
        Assert.Equal(alone, shared.At(3000 * Mm).Any(r => body.RodInto(at, r.Run.Body) != null));
    }

    [Fact] // two pipes 160 over all: under the axis of the first one the same bar holds the second one too, its rod only touches the insulation
    public void ABarUnderOneRun_ThatHoldsTheNextOneToo_IsShared()
    {
        var shared = Assert.Single(Shared(tiers: false, wide: 300, lines: [(Line(1, Pipe(P(0, 0, 0), P(6000, 0, 0), 59)), 1500), (Line(2, Pipe(P(0, 105, 90), P(6000, 105, 90), 51.4)), 1500)]));
        Assert.Equal(160.2, Round(shared.Width));
        var body = new HangerBody([(P(-20, -150, -50.5), P(20, 150, -29.5)), (P(-5, -140, -50.5), P(5, -130, 200)), (P(-5, 130, -50.5), P(5, 140, 200))], new P3(1, 0, 0));
        var at = P(3000, 0, 0);
        var shape = Shape(body, at);
        Assert.NotNull(shared.PlaceOn(shape));
        Assert.False(shared.IsAlone(shape));
        Assert.All(shared.At(3000 * Mm), r => Assert.True(SharedRuns.Holds(shape, r.Run) && body.RodInto(at, r.Run.Body) == null));
    }

    // ---- beside a wall ----

    private static readonly List<HostFace> Wall =
    [
        HostFace.Flat(P(0, 365, 0), new P3(0, 1, 0), [[P(0, 365, 0), P(30000, 365, 0), P(30000, 365, 3000), P(0, 365, 3000)]]),
        HostFace.Flat(P(0, 0, 0), new P3(0, -1, 0), [[P(0, 0, 0), P(30000, 0, 0), P(30000, 0, 3000), P(0, 0, 3000)]]),
    ];

    [Fact] // the three hangers that stood in the outer wall of the house: for both ducts, a stand-in for one, and the family that is 300 wide for one
    public void AHangerInAWallAlongTheRun_GoesAside_WithTheRunBetweenItsRods()
    {
        var (a, b) = Ducts();
        var shared = Assert.Single(Shared(lines: [(a, 2000), (b, 2000)]));
        var family = new HangerBody([(P(-20, -150, -46), P(20, 150, -25)), (P(-5, -140, -46), P(5, -130, 200)), (P(-5, 130, -46), P(5, 140, 200))], new P3(1, 0, 0));
        foreach (var (run, at, body, by) in new[]
        {
            (shared.Geometry.Pieces[0].Body, shared.Geometry.Point(2000 * Mm), HangerBody.Bar(shared.Geometry.Pieces[0].Body, 40 * Mm, 5 * Mm, 5 * Mm, 200 * Mm), 10.0),
            (a.Pieces[0].Body, P(18000, 455, 2600), HangerBody.Bar(a.Pieces[0].Body, 40 * Mm, 5 * Mm, 5 * Mm, 200 * Mm), 10),
            (a.Pieces[0].Body, P(18000, 455, 2600), family, 60),
        })
        {
            Assert.NotNull(body.IntoHost(at, Wall));
            var side = HangerMove.Aside(body.Slack(run), x => body.Sideways(x).IntoHost(at, Wall) == null)!.Value;
            Assert.Equal(by, Math.Abs(Round(side)));
            Assert.True((body.Across * side).Y > 0); // away from the wall
            Assert.Null(body.Sideways(side).RodInto(at, run));
        }
    }

    [Fact]
    public void AHangerGoesNoFartherAside_ThanItsRodsAllow()
    {
        var pipe = Pipe(P(0, 0, 0), P(1000, 0, 0));
        var body = HangerBody.Bar(pipe, 40 * Mm, 5 * Mm, 5 * Mm, 200 * Mm);
        Assert.Equal((-20, 20), (Round(body.Slack(pipe)!.Value.From), Round(body.Slack(pipe)!.Value.To)));
        Assert.Null(HangerMove.Aside(body.Slack(pipe), x => Math.Abs(x) > 21 * Mm));
        Assert.Null(HangerMove.Aside(null, _ => true));
        var solid = new HangerBody([(P(-20, -150, -25), P(20, 150, 200))], new P3(1, 0, 0)); // one solid: nobody sees its rods
        Assert.Equal((-90, 90), (Round(solid.Slack(pipe)!.Value.From), Round(solid.Slack(pipe)!.Value.To)));
        Assert.Null(solid.RodInto(P(500, 0, 0), pipe));
        Assert.Null(new HangerBody([(P(-20, -40, -25), P(20, 40, 200))], new P3(1, 0, 0)).Slack(pipe));
    }

    // ---- what is left to the runs ----

    [Theory]
    [InlineData(6000, 0, 6000, new[] { 300.0, 2100, 3900, 5700 }, new double[0])] // side by side all along
    [InlineData(6000, 700, 6000, new[] { 1000.0, 2600, 4200, 5700 }, new[] { 300.0 })]
    [InlineData(6000, 200, 6000, new[] { 500.0, 2300, 4100, 5700 }, new double[0])] // the first shared one is near enough to the end
    [InlineData(9000, 2000, 5000, new[] { 2300.0, 3500, 4700 }, new[] { 300.0, 6700, 8700 })]
    [InlineData(9000, 4000, 9000, new[] { 4300.0, 6300, 8300 }, new[] { 300.0, 2300 })]
    public void OutsideTheStretch_ARunKeepsHangersOfItsOwn(double length, double from, double to, double[] shared, double[] own)
    {
        var line = Line(1, Pipe(P(0, 0, 0), P(length, 0, 0)));
        line.Block((from - 50) * Mm, (to + 50) * Mm);
        var row = line.RowBeside(shared.Select(s => s * Mm), 2000 * Mm, 300 * Mm, 100 * Mm);
        Assert.Equal(own.Except(shared), row.Places.Select(Round));
        Assert.Null(row.Why);
        Assert.True(row.IsWithin);
    }

    [Fact] // a tee just behind the end of the stretch took away its last 1.5 m, so old hangers there had no new one near them
    public void AFittingBehindTheStretch_BlocksNothingInIt()
    {
        var (a, b) = Ducts();
        var shared = Assert.Single(Shared(lines: [(a, 2000), (b, 2000)]));
        shared.Geometry.Block(5700 * Mm, 6000 * Mm);
        shared.Geometry.Block(-400 * Mm, -100 * Mm);
        Assert.Equal([300, 1968.3, 3636.7, 5305], shared.Geometry.Row(2000 * Mm, 300 * Mm, 150 * Mm).Places.Select(Round));
    }

    [Fact] // the search for a place between a hanger of the run and a shared one went round and round
    public void WithoutAFreePlaceBetweenThem_TheGapIsTold()
    {
        var line = Line(1, Pipe(P(0, 0, 0), P(9000, 0, 0)));
        line.Block(700 * Mm, 9000 * Mm);
        var row = line.RowBeside([5300 * Mm, 7000 * Mm, 8700 * Mm], 2000 * Mm, 300 * Mm, 100 * Mm);
        Assert.False(row.IsWithin);
        Assert.NotNull(row.Why);
        Assert.Equal([300, 700], row.Places.Select(Round));
    }

    [Fact]
    public void WithFittingsAnywhere_EachPlaceIsFree_AndTheSearchEnds()
    {
        var random = new Random(12);
        for (var i = 0; i < 2000; i++)
        {
            var (length, spacing) = (random.Next(1500, 15000), random.Next(100, 3000));
            var from = random.Next(0, length - 1000);
            var to = random.Next(from + 700, length + 1);
            var line = Line(1, Pipe(P(0, 0, 0), P(length, 0, 0)));
            var fittings = Enumerable.Range(0, random.Next(0, 6)).Select(_ => random.Next(-500, length + 500)).Select(f => (From: f * Mm, To: (f + random.Next(50, 2500)) * Mm)).ToList();
            var shared = HangerRow.Along((to - from) * Mm, fittings.Select(f => (f.From - (from * Mm), f.To - (from * Mm))), spacing * Mm, 300 * Mm, 100 * Mm).Places.Select(p => p + (from * Mm)).ToList();
            fittings.ForEach(f => line.Block(f.From, f.To));
            line.Block((from - 50) * Mm, (to + 50) * Mm);
            var row = line.RowBeside(shared, spacing * Mm, 300 * Mm, 100 * Mm);
            Assert.All(row.Places, p => Assert.True(line.CanStand(p, 100 * Mm), $"case {i}: {p / Mm}"));
            Assert.All(shared, p => Assert.DoesNotContain(fittings, f => p > f.From + 1e-6 && p < f.To - 1e-6));
            Assert.True(row.Why != null || line.LargestGap(row.Places.Concat(shared)) <= (spacing + 0.51) * Mm, $"case {i}");
        }
    }

    [Fact]
    public void WithItsOwnAndTheSharedOnes_ARunKeepsTheSpacing_WhateverTheNumbers()
    {
        var random = new Random(11);
        for (var i = 0; i < 1000; i++)
        {
            var (length, spacing) = (random.Next(1500, 15000), random.Next(900, 3000));
            var from = random.Next(0, length - 1000);
            var to = random.Next(from + 700, length + 1);
            var line = Line(1, Pipe(P(0, 0, 0), P(length, 0, 0)));
            var shared = HangerRow.Along((to - from) * Mm, [], spacing * Mm, 300 * Mm, 100 * Mm).Places.Select(p => p + (from * Mm)).ToList();
            line.Block((from - 50) * Mm, (to + 50) * Mm);
            var row = line.RowBeside(shared, spacing * Mm, 300 * Mm, 100 * Mm);
            Assert.True(row.Why == null && line.LargestGap(row.Places.Concat(shared)) <= (spacing + 0.51) * Mm, $"case {i}: {length}, {from}-{to}, {spacing}: {row.Why}");
            Assert.All(row.Places, p => Assert.False(p / Mm > from - 49.9 && p / Mm < to + 49.9));
            Assert.Equal(row.Places.Order(), row.Places);
        }
    }

    // ---- the rule ----

    [Theory]
    [InlineData("""{"spacing":2000}""", null)]
    [InlineData("""{"spacing":2000,"shared":false}""", 0.0)]
    [InlineData("""{"spacing":2000,"shared":true}""", 300.0)]
    [InlineData("""{"spacing":2000,"shared":120}""", 120.0)]
    public void Shared_IsPartOfTheRule(string json, double? expected)
    {
        var problems = new List<string>();
        var rule = HangerRule.Read(WireJson.Parse(json), Mm, problems);
        Assert.Empty(problems);
        Assert.Equal(expected, rule!.Shared is { } feet ? Round(feet) : null);
    }

    [Theory]
    [InlineData("""{"spacing":2000,"shared":"yes"}""", "rule.shared must be true or false")]
    [InlineData("""{"spacing":2000,"shared":-5}""", "rule.shared must be a number above 0")]
    public void AWrongShared_IsTold(string json, string expected) => Assert.Contains(expected, string.Join("; ", HangerRule.Problems(json, "mm")));
}
