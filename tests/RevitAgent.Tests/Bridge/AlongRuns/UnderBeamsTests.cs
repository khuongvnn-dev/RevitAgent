using RevitAgent.Contracts.Bridge.AlongRuns;
using RevitAgent.Contracts.Bridge.Checks;

namespace RevitAgent.Tests.Bridge.AlongRuns;

/// <summary>
/// Hangers under single joists and rafters instead of a slab: they stand where one is above. Lengths in mm, the code works in feet; the run lies at
/// height 0 along x.
/// </summary>
public class UnderBeamsTests
{
    private const double Mm = 1 / 304.8;

    private static readonly CheckUnit Unit = CheckUnit.Of("mm")!;

    private static P3 P(double x, double y, double z) => new(x * Mm, y * Mm, z * Mm);

    private static RunBody Body(double length) => new(P(0, 0, 0), P(length, 0, 0), true, 100 * Mm, 0);

    private static HangerLine Line(double length) => HangerLine.Of([new HangerRun(1, 1, Body(length), 100 * Mm)], (_, _) => true).Single();

    /// <summary>The underside and the top of a beam across the run, which rises across it (degrees) and is 200 deep.</summary>
    private static List<HostFace> Across(double x, double wide, double under = 1000, double degrees = 0)
    {
        var (sin, cos) = (Math.Sin(degrees * Math.PI / 180), Math.Cos(degrees * Math.PI / 180));
        HostFace Face(double z, int sign) => HostFace.Flat(P(x, 0, z), new P3(0, -sin * sign, cos * sign), [new[]
        {
            P(x - (wide / 2), -900, z - (900 * sin / cos)), P(x + (wide / 2), -900, z - (900 * sin / cos)), P(x + (wide / 2), 900, z + (900 * sin / cos)), P(x - (wide / 2), 900, z + (900 * sin / cos)),
        }]);
        return [Face(under, -1), Face(under + (200 / cos), 1)];
    }

    /// <summary>A rafter along the run and over it, which rises with it.</summary>
    private static List<HostFace> Along(double length, double wide, double under, double degrees)
    {
        var (sin, cos) = (Math.Sin(degrees * Math.PI / 180), Math.Cos(degrees * Math.PI / 180));
        HostFace Face(double z, int sign) => HostFace.Flat(P(0, 0, z), new P3(-sin * sign, 0, cos * sign), [new[]
        {
            P(0, -wide / 2, z), P(length, -wide / 2, z + (length * sin / cos)), P(length, wide / 2, z + (length * sin / cos)), P(0, wide / 2, z),
        }]);
        return [Face(under, -1), Face(under + (200 / cos), 1)];
    }

    private static IEnumerable<List<HostFace>> Every(double distance, double wide, double length, double first = 0, double degrees = 0) =>
        Enumerable.Range(0, (int)((length - first) / distance) + 1).Select(i => Across(first + (i * distance), wide, degrees: degrees));

    private static Overhead Over(HangerLine line, IEnumerable<List<HostFace>> carry, double reach = 2500, double rods = 85)
    {
        var overhead = new Overhead(line, rods * Mm, reach * Mm);
        var i = 0;
        foreach (var faces in carry)
        {
            overhead.Add(i++, faces, true, true);
        }

        overhead.Blocked.ForEach(b => line.Block(b.From, b.To));
        overhead.Bare.ForEach(b => line.NothingAbove(b.From, b.To));
        return overhead;
    }

    private static HangerRow Row(HangerLine line, double spacing, double fromEnd = 300, double fromFitting = 150) => line.Row(spacing * Mm, fromEnd * Mm, fromFitting * Mm);

    private static double[] In(IEnumerable<double> feet) => feet.Select(p => Math.Round(p / Mm, 1)).ToArray();

    private static double[] Shifts(HangerRow row) => In(row.Places.Select(row.Shift));

    // ---- where they stand ----

    [Fact] // 20 m of duct in an attic, 2000 asked: without the shift none of the places has a rafter above it
    public void UnderRaftersEvery800_EachHangerStandsUnderOne_AndTheSpacingIsKept()
    {
        var line = Line(20000);
        var rafters = Every(800, 80, 20000, first: 500, degrees: 40).ToList();
        var plain = Row(Line(20000), 2000);
        Assert.Contains(plain.Places, p => StructureAbove.Underside(line.Point(p), rafters, 2500 * Mm, out _) == null);

        Over(line, rafters);
        var row = Row(line, 2000);
        Assert.Null(row.Why);
        Assert.True(row.IsWithin);
        Assert.InRange(row.Places.Count, 11, 13); // 1600 from one to the next is as far as they reach
        Assert.All(In(row.Places), p => Assert.Equal(0, (p - 500) % 800, 1)); // the middle of a rafter
        Assert.All(row.Places, p => Assert.Equal(1000, StructureAbove.Underside(line.Point(p), rafters, 2500 * Mm, out _)!.Value.Z / Mm, 3));
    }

    [Fact]
    public void UnderJoistsEvery600_TheShiftOfEachPlaceIsTold()
    {
        var line = Line(6000);
        Over(line, Every(600, 80, 6000));
        var row = Row(line, 2000);
        Assert.Equal([600, 2400, 3600, 5400], In(row.Places));
        Assert.Equal([300, 200, -200, -300], Shifts(row)); // from 300 and 5700, and the even places between the first and the last one
        Assert.Null(row.Why);
    }

    [Fact]
    public void BendsKeepTheirDistance_AlsoWhenABeamIsNearer()
    {
        var line = Line(3000);
        Over(line, [Across(100, 80), Across(900, 80), Across(2000, 80), Across(2920, 80)]);
        var row = Row(line, 2000);
        Assert.Equal([900, 2000], In(row.Places)); // 100 and 2920 are nearer to the ends than from_fitting
        Assert.Null(row.Why);
    }

    [Fact]
    public void BeamsFartherApartThanTheSpacing_AreAllUsed_AndTheGapIsTold()
    {
        var line = Line(9000);
        var overhead = Over(line, Every(3000, 200, 9000, first: 1500));
        var row = Row(line, 2000);
        Assert.All(In(row.Places), p => Assert.InRange((p - 1450) % 3000, 0, 100)); // each 50 inside the sides of a beam
        Assert.Equal(3, row.Places.Select(p => (int)(p / Mm / 3000)).Distinct().Count());
        Assert.False(row.IsWithin);
        Assert.Equal("fittings or hosts leave no free place within the spacing", row.Why);
        Assert.InRange(overhead.BareBehind(row.Places)!.Value / Mm, 2799, 2801); // from side to side of two beams
    }

    [Theory]
    [InlineData(80, new[] { 1000.0, 1000 })] // a rafter: its middle
    [InlineData(200, new[] { 950.0, 1050 })] // a wide one: 50 from its sides
    public void ARodGoesWellIntoTheBeam(double wide, double[] free)
    {
        var line = Line(2000);
        var bare = Over(line, [Across(1000, wide)]).Bare;
        Assert.Equal([0, free[0], free[1], 2000], In(bare.SelectMany(b => new[] { b.From, b.To })));
        Assert.Equal(1000, line.UnderStructure(1000 * Mm) / Mm, 6);
        Assert.Equal(free[0], line.UnderStructure(200 * Mm) / Mm, 6);
    }

    [Fact]
    public void ASlab_ChangesNothing()
    {
        var line = Line(6000);
        var overhead = Over(line, [Across(3000, 8000)]);
        Assert.Empty(overhead.Bare);
        Assert.False(line.HasBare);
        Assert.Equal([300, 2100, 3900, 5700], In(Row(line, 2000).Places));
        Assert.Null(overhead.BareBehind([]));
    }

    [Fact] // no other place is better, so the places stay and each says that nothing is above it
    public void WithNothingAboveTheWholeRun_ThePlacesOfTheRuleStay()
    {
        var line = Line(6000);
        var overhead = Over(line, [Across(3000, 80, under: 2600)]);
        Assert.Empty(overhead.Bare);
        Assert.Equal([300, 2100, 3900, 5700], In(Row(line, 2000).Places));
        Assert.Equal(6000, overhead.BareBehind([])!.Value / Mm, 3);
    }

    [Fact]
    public void ASlabOverHalfOfTheRun_LeavesTheOtherHalfOpen_AndSaysSo()
    {
        var line = Line(10000);
        var overhead = Over(line, [Across(2500, 5000)]);
        var row = Row(line, 2000);
        Assert.Equal(4950, In(row.Places)[^1]); // the last one stands 50 inside the edge
        Assert.Equal("from an end of the line to its next hanger is more than the spacing", row.Why);
        Assert.Equal(5000, overhead.BareBehind(row.Places)!.Value / Mm, 3);
    }

    [Fact]
    public void ARafterAlongTheRun_CarriesAsFarAsTheRodsReach_AndGivesEachItsLength()
    {
        // 30 degrees up from 1000: 2500 is reached after 1500 / tan 30.
        var line = Line(6000);
        var rafter = Along(6000, 300, 1000, 30);
        var overhead = Over(line, [rafter]);
        var end = 1500 / Math.Tan(Math.PI / 6);
        Assert.Equal([(0, Math.Round(end, 1))], overhead.Carried.Select(c => (Math.Round(c.From / Mm, 1), Math.Round(c.To / Mm, 1))));
        var row = Row(line, 2000);
        Assert.Equal(Math.Round(end - 50, 1), In(row.Places)[^1]);
        Assert.All(row.Places, p => Assert.Equal(1000 + (p / Mm * Math.Tan(Math.PI / 6)), StructureAbove.Underside(line.Point(p), [rafter], 2500 * Mm, out _)!.Value.Z / Mm, 3));
    }

    [Fact]
    public void ALineWithBeamsOnlyAtItsEnds_SaysWhy_AndAChainTakesTheBeam()
    {
        var line = Line(1800);
        Over(line, [Across(100, 80)]);
        var row = Row(line, 2000);
        Assert.Empty(row.Places);
        Assert.Equal("nothing to hang from is above the part where the rule allows a hanger", row.Why);
        var chain = Assert.Single(HangerChain.Of([line], (_, _) => false));
        Assert.True(chain.NeedsHanger(2000 * Mm, 300 * Mm));
        Assert.Same(line, chain.Holder);
        Assert.Equal(100, chain.At / Mm, 3); // the middle of the piece has nothing above it
    }

    [Fact]
    public void BesideSharedHangers_TheOwnOnesStandUnderBeamsToo()
    {
        var line = Line(8000);
        Over(line, Every(800, 80, 8000));
        line.Block(-50 * Mm, 2450 * Mm);
        var row = line.RowBeside([800 * Mm, 2400 * Mm], 2000 * Mm, 300 * Mm, 150 * Mm);
        Assert.NotEmpty(row.Places);
        Assert.All(In(row.Places), p => Assert.Equal(0, p % 800, 1));
        Assert.Null(row.Why);
        Assert.Contains(Shifts(row), s => s != 0);
    }

    [Fact]
    public void AHangerInTheWayOfSomething_GoesToTheNextJoist_AndEachIsTriedOnce()
    {
        var line = Line(6000);
        Over(line, Every(600, 80, 6000));
        var tried = new List<double>();
        var place = HangerMove.Nearest(line, 1800 * Mm, new[] { 600.0, 3000, 4800 }.Select(p => p * Mm), 2000 * Mm, 150 * Mm, x =>
        {
            tried.Add(Math.Round(x / Mm, 1));
            return x > 2000 * Mm;
        });
        Assert.Equal(2400, place!.Value / Mm, 3);
        Assert.Equal([1200, 2400], tried);
    }

    /// <summary>A roof between rafters: from below their underside up to their upper side, open on nothing.</summary>
    private static List<HostFace> Roof(double from, double to, double degrees = 0) => Across(3000, 8000, from, degrees)[..1].Concat(Across(3000, 8000, to, degrees)[1..]).ToList();

    [Theory] // boards on laths under the rafters, in the same roof as the insulation between them
    [InlineData(39, 0, true)]
    [InlineData(39, 40, true)] // the lower one of the two rods meets it 71 lower than the axis does
    [InlineData(150, 0, false)] // that is a floor of its own
    public void ALiningUnderTheRafters_LetsTheRodsThrough(double cover, double degrees, bool through)
    {
        var line = Line(6000);
        var overhead = new Overhead(line, 85 * Mm, 2500 * Mm);
        var rafters = Every(800, 80, 6000, degrees: degrees).ToList();
        for (var i = 0; i < rafters.Count; i++)
        {
            overhead.Add(i, rafters[i], true, true);
        }

        overhead.Add(99, Roof(1000 - cover, 1100, degrees), false, false);
        Assert.Equal(through ? null : (99, false), overhead.Obstacle(800 * Mm));
        Assert.Null(overhead.Obstacle(1200 * Mm)); // between two rafters there is nothing to hang from
        Assert.Equal(through ? [(99, cover)] : [], overhead.Linings(800 * Mm).Select(l => (l.Host, Math.Round(l.Cover / Mm, 3))));
        overhead.Blocked.ForEach(b => line.Block(b.From, b.To));
        overhead.Bare.ForEach(b => line.NothingAbove(b.From, b.To));
        Assert.Equal(through ? [800, 2400, 4000, 5600] : [], In(Row(line, 2000).Places));
    }

    // ---- the rods ----

    [Fact]
    public void UnderASlopeAcrossTheRun_EachRodOfAStandInHasItsOwnLength()
    {
        var up = 85 * Math.Tan(40 * Math.PI / 180);
        var body = HangerBody.Bar(Body(2000), 40 * Mm, 5 * Mm, 5 * Mm, 1000 * Mm, slope: (up * Mm, -up * Mm));
        var ends = body.RodEnds().OrderBy(r => r.Across).ToList();
        Assert.Equal([-85, 85], In(ends.Select(r => r.Across)));
        Assert.Equal([Math.Round(1000 - up, 1), Math.Round(1000 + up, 1)], In(ends.Select(r => r.Top)));
        Assert.NotNull(body.Slack(Body(2000))); // both are still known as rods
    }

    [Fact]
    public void ABodyWithOneRodOnly_HasNoSecondOne()
    {
        var bracket = new HangerBody([(P(-20, -100, -60), P(20, 100, -50)), (P(-5, 80, -60), P(5, 90, 500)), (P(-20, -90, -50), P(20, -70, -30))], new P3(1, 0, 0));
        Assert.Equal([85], In(bracket.RodEnds().Select(r => r.Across))); // the low block on the other side is no rod
    }

    [Fact] // the bar and both rods in one body: only its corners show where the rods end
    public void AFamilyOfOneSolid_ShowsItsRodsAtItsHighestCorners()
    {
        IEnumerable<P3> Corners(double y0, double y1, double z0, double z1) => new Box(P(-20, y0, z0), P(20, y1, z1)).Corners();
        var body = HangerBody.Of([Corners(-150, 150, -60, -50).Concat(Corners(-140, -130, -50, 900)).Concat(Corners(130, 140, -50, 900)).ToList()], P(0, 0, 0), new P3(1, 0, 0))!;
        Assert.Equal([(-135, 900), (135, 900)], body.RodEnds().Select(r => (Math.Round(r.Across / Mm, 1), Math.Round(r.Top / Mm, 1))));

        var clevis = HangerBody.Of([Corners(-60, 60, -60, 60).Concat(Corners(-5, 5, 60, 900)).ToList()], P(0, 0, 0), new P3(1, 0, 0))!;
        Assert.Equal([(0, 900)], clevis.RodEnds().Select(r => (Math.Round(r.Across / Mm, 1), Math.Round(r.Top / Mm, 1))));
    }

    [Theory]
    [InlineData(null, 0.0, 0.0)]
    [InlineData(null, 40.0, 40.0)] // both end 40 too low: to_structure tells it
    [InlineData("the structure slopes across the run: one rod ends 117 mm below it and one goes 117 mm into it, because the rods of this family have one length", 117.0, -117.0)]
    [InlineData("the structure slopes across the run: one rod ends 60 mm below it, because the rods of this family have one length", 0.0, 60.0)]
    [InlineData("1 of its 2 rods have nothing above them: the beam is narrower than the hanger or lies along the run, so they need a piece across under it", 0.0, null)]
    public void TheEndsOfTheRods_AreTold(string? expected, double one, double? other)
    {
        double?[] gaps = [one * Mm, other * Mm];
        Assert.Equal(expected, HangerRods.Told(gaps, Unit));
        Assert.Equal(other == null, HangerRods.AnyInAir(gaps));
    }

    // ---- the top of the answer ----

    private static HangerSpan Span(long run, double length, double gap, int stands, string? why = null, double? spacing = 2000) => new([run], length * Mm, gap * Mm, spacing * Mm, stands, why);

    [Fact]
    public void ALineWithoutAHanger_AndAGapOverTheSpacing_AreToldFirst()
    {
        var note = HangerGaps.Note([Span(1, 6000, 2000, 4), Span(2, 5000, 5000, 0, "no slab above"), Span(3, 900, 900, 0, "no slab above"), Span(4, 9000, 3200, 3, "wall 7 stands between")], Unit)!;
        Assert.StartsWith("NOT HUNG AS ASKED: no hanger at all on 2 of 4 straight line(s), 5900 mm of runs, ids 2, 3 (no slab above); ", note);
        Assert.Contains("on 1 of 4, up to 3200 mm where 2000 mm is asked, ids 4 (wall 7 stands between)", note);
    }

    [Fact]
    public void LinesThatHang_NeedNoNote()
    {
        Assert.Null(HangerGaps.Note([Span(1, 6000, 2000, 4), Span(2, 6000, 2000.4, 4)], Unit));
        Assert.Null(HangerGaps.Note([], Unit));
        Assert.NotNull(HangerGaps.Note([Span(1, 6000, 6000, 0, "its size is beyond the last row", spacing: null)], Unit));
    }

    [Fact]
    public void TheReadBack_DoesNotSayAsAsked_WhenRunsDoNotHang()
    {
        Assert.Equal("6 of 6 as asked; NOT hung as asked: items[2] 1 of 5 straight line(s), see 'notes'", HangerGaps.Line("6 of 6 as asked", [(2, 1, 5), (3, 0, 4)]));
        Assert.Equal("NOT hung as asked: items[0] 5 of 5 straight line(s), see 'notes'", HangerGaps.Line(null, [(0, 5, 5)])); // nothing was made, so nothing was compared
        Assert.Equal("1 of 1 as asked", HangerGaps.Line("1 of 1 as asked", [(0, 0, 3)]));
        Assert.Null(HangerGaps.Line(null, []));
    }
}
