using RevitAgent.Contracts.Bridge.AlongRuns;
using RevitAgent.Contracts.Bridge.Checks;

namespace RevitAgent.Tests.Bridge.AlongRuns;

/// <summary>Where a rod can go up from a run without passing through other structure. Lengths in mm, the code works in feet; the run lies at height 0.</summary>
public class OverheadTests
{
    private const double Mm = 1 / 304.8;
    private const int Floor = 0;
    private const int Beam = 1;

    private static P3 P(double x, double y, double z) => new(x * Mm, y * Mm, z * Mm);

    private static HangerLine Line(double length, double degrees = 0, double rise = 0)
    {
        var (cos, sin) = (Math.Cos(degrees * Math.PI / 180), Math.Sin(degrees * Math.PI / 180));
        return HangerLine.Of([new HangerRun(1, 1, new RunBody(P(0, 0, 0), P(length * cos, length * sin, rise), true, 100 * Mm, 0), 100 * Mm)], (_, _) => true).Single();
    }

    private static HostFace Level(double z, bool top, params (double X, double Y)[][] loops) =>
        HostFace.Flat(P(0, 0, z), new P3(0, 0, top ? 1 : -1), loops.Select(l => (IReadOnlyList<P3>)l.Select(p => P(p.X, p.Y, z)).ToList()));

    private static (double X, double Y)[] Rectangle(double x0, double x1, double y0 = -5000, double y1 = 5000) => [(x0, y0), (x1, y0), (x1, y1), (x0, y1)];

    /// <summary>A box; its upright sides are left out, no rod meets them.</summary>
    private static List<HostFace> Block(double x0, double x1, double z0, double z1, double y0 = -5000, double y1 = 5000) => [Level(z0, false, Rectangle(x0, x1, y0, y1)), Level(z1, true, Rectangle(x0, x1, y0, y1))];

    /// <summary>A steel beam across the run: flanges 300 wide and 20 thick, web 19.</summary>
    private static List<HostFace> Steel(double x, double bottom, double top) =>
    [
        Level(bottom, false, Rectangle(x - 150, x + 150)),
        Level(bottom + 20, true, Rectangle(x - 150, x - 9.5)), Level(bottom + 20, true, Rectangle(x + 9.5, x + 150)),
        Level(top - 20, false, Rectangle(x - 150, x - 9.5)), Level(top - 20, false, Rectangle(x + 9.5, x + 150)),
        Level(top, true, Rectangle(x - 150, x + 150)),
    ];

    private static Overhead Over(HangerLine line, double rods, params (List<HostFace> Faces, bool Carries, bool Whole)[] hosts)
    {
        var overhead = new Overhead(line, rods * Mm, 3000 * Mm);
        for (var i = 0; i < hosts.Length; i++)
        {
            overhead.Add(i, hosts[i].Faces, hosts[i].Carries, hosts[i].Whole);
        }

        return overhead;
    }

    private static (double, double)[] Blocked(Overhead overhead) => overhead.Blocked.Select(b => (Math.Round(b.From / Mm, 2), Math.Round(b.To / Mm, 2))).ToArray();

    private static double[] Places(HangerLine line, Overhead overhead, double spacing, double fromEnd = 300, double fromFitting = 150)
    {
        overhead.Blocked.ForEach(b => line.Block(b.From, b.To));
        var places = line.Row(spacing * Mm, fromEnd * Mm, fromFitting * Mm).Places;
        Assert.All(places, p => Assert.Null(overhead.Obstacle(p))); // what the row takes for free is free
        return places.Select(p => Math.Round(p / Mm, 1)).ToArray();
    }

    [Theory]
    [InlineData(true)] // hangers may hang from beams too, but not inside one
    [InlineData(false)]
    public void ARunThroughTheWeb_KeepsOutOfTheWholeFlange(bool beamCarries)
    {
        var line = Line(1615.3);
        var overhead = Over(line, 85, (Block(-5000, 5000, 600, 800), true, false), (Steel(1310.1, -300, 300), beamCarries, true));
        Assert.Equal([(1135.1, 1485.1)], Blocked(overhead)); // 150 of flange and 25 beside it, not 9.5 of web
        Assert.Equal((Beam, false), overhead.Obstacle(1320.1 * Mm));
        Assert.Equal([300.0, 1135.1], Places(line, overhead, 1000)); // the rule alone wants the last one at 1315.3
    }

    [Fact]
    public void ABeamBetweenTheRunAndTheNamedSlab_IsInTheWay()
    {
        var line = Line(6000);
        var slab = Block(-5000, 9000, 1000, 1200);
        var overhead = Over(line, 85, (slab, true, false), (Steel(3000, 400, 1000), false, true));
        Assert.Equal([(2825, 3175)], Blocked(overhead));
        Assert.Equal([300.0, 2825, 5700], Places(line, overhead, 3000));

        // When beams carry, the hanger hangs from the beam. Only at its edge a rod would graze it.
        overhead = Over(line, 85, (slab, true, false), (Steel(3000, 400, 1000), true, true));
        Assert.Equal([(2825, 2850), (3150, 3175)], Blocked(overhead));
        Assert.Null(overhead.Obstacle(3000 * Mm));
    }

    [Fact]
    public void ABeamAcrossTheRunAtAnAngle_TakesTheLongerWay()
    {
        var line = Line(6000, degrees: 45);
        var overhead = Over(line, 0, (Block(-5000, 9000, 1000, 1200), true, false), (Steel(2000, 400, 1000), false, true));
        var (from, to) = Assert.Single(Blocked(overhead));
        Assert.Equal((1850 * Math.Sqrt(2)) - 25, from, 1);
        Assert.Equal((2150 * Math.Sqrt(2)) + 25, to, 1);

        // With rods beside the axis one of them meets the beam earlier, the other one later.
        overhead = Over(line, 85, (Block(-5000, 9000, 1000, 1200), true, false), (Steel(2000, 400, 1000), false, true));
        (from, to) = Assert.Single(Blocked(overhead));
        Assert.Equal((1850 * Math.Sqrt(2)) - 25 - 85, from, 1);
        Assert.Equal((2150 * Math.Sqrt(2)) + 25 + 85, to, 1);
    }

    [Fact]
    public void ABeamAlongTheRun_CountsWhenARodMeetsIt()
    {
        var line = Line(4000);
        var slab = Block(-5000, 5000, 1000, 1200);
        var beside = Block(-1000, 5000, 200, 1000, y0: 60, y1: 300);
        Assert.Empty(Blocked(Over(line, 0, (slab, true, false), (beside, false, true)))); // a ring on one rod passes it
        var overhead = Over(line, 85, (slab, true, false), (beside, false, true)); // of a bar on two rods one goes into it
        Assert.Equal([(0, 4000)], Blocked(overhead));
        Assert.Equal((Beam, false), overhead.Behind([]));
        Assert.Empty(Places(line, overhead, 2000));
    }

    [Fact]
    public void AWallTheRunPasses_AndAWallAboveIt_BlockTheirThickness()
    {
        var line = Line(6000);
        var overhead = Over(line, 85, (Block(-5000, 9000, 1000, 1200), true, false), (Block(1000, 1200, -2000, 1000), false, true), (Block(4000, 4200, 500, 1000), false, true));
        Assert.Equal([(975, 1225), (3975, 4225)], Blocked(overhead));
        Assert.Equal((1, true), overhead.Obstacle(1100 * Mm));
        Assert.Equal((2, false), overhead.Obstacle(4100 * Mm));
    }

    [Fact]
    public void AStepInTheSlabThatCarries_BlocksOnlyItsEdge()
    {
        // 1000 high up to x = 3000, behind that 300 lower: the run passes below both, and through the low part when it lies higher.
        var slab = new List<HostFace> { Level(1000, false, Rectangle(-5000, 3000)), Level(700, false, Rectangle(3000, 9000)), Level(1200, true, Rectangle(-5000, 9000)) };
        Assert.Equal([(2975, 3000)], Blocked(Over(Line(6000), 85, (slab, true, false))));

        var low = new List<HostFace> { Level(1000, false, Rectangle(-5000, 3000)), Level(-300, false, Rectangle(3000, 9000)), Level(1200, true, Rectangle(-5000, 9000)) };
        var overhead = Over(Line(6000), 85, (low, true, false));
        Assert.Equal([(3025, 6000)], Blocked(overhead)); // the way in itself is a crossing, which the caller blocks
        Assert.Equal((Floor, true), overhead.Obstacle(4000 * Mm));
    }

    [Fact]
    public void ASlopingRoof_IsNoObstacleToItsOwnHangers()
    {
        // 30 degrees up across the run: beside the axis the roof is lower, but it is still the one that carries.
        var up = Math.Tan(Math.PI / 6);
        HostFace Face(double z, int sign) => HostFace.Flat(P(0, 0, z), new P3(0, -0.5 * sign, Math.Sqrt(0.75) * sign), [new[] { P(-5000, -900, z - (900 * up)), P(5000, -900, z - (900 * up)), P(5000, 900, z + (900 * up)), P(-5000, 900, z + (900 * up)) }]);
        Assert.Empty(Blocked(Over(Line(4000), 85, ([Face(1000, -1), Face(1200, 1)], true, false))));
    }

    [Fact]
    public void AHoleInAFloorBetween_LetsTheRodThrough()
    {
        var low = new List<HostFace> { Level(500, false, Rectangle(-5000, 9000), Rectangle(2000, 3000, -500, 500)), Level(600, true, Rectangle(-5000, 9000), Rectangle(2000, 3000, -500, 500)) };
        var line = Line(6000);
        var overhead = Over(line, 85, (Block(-5000, 9000, 1000, 1200), true, false), (low, false, false));
        Assert.Equal([(0, 2025), (2975, 6000)], Blocked(overhead));
        Assert.Equal((1, false), overhead.Behind(line.Row(2000 * Mm, 300 * Mm, 150 * Mm).Places));
    }

    [Fact]
    public void ARunWithAFall_MeetsTheSameBeamAtTheSamePlace()
    {
        var line = Line(6000, rise: 600);
        var overhead = Over(line, 0, (Block(-5000, 9000, 1500, 1700), true, false), (Steel(3000, 900, 1500), false, true));
        var stretch = Math.Sqrt((6000 * 6000) + (600 * 600)) / 6000; // places are counted along the run, not in plan
        Assert.Equal([(Math.Round((2850 * stretch) - 25, 2), Math.Round((3150 * stretch) + 25, 2))], Blocked(overhead));
    }

    [Fact]
    public void NothingToHangFrom_IsNoObstacle()
    {
        Assert.Empty(Blocked(Over(Line(4000), 85, (Block(-5000, 5000, 4000, 4200), true, false), (Steel(2000, 400, 1000), false, true)))); // the slab is out of reach
        Assert.Empty(Blocked(Over(Line(4000), 85, (Block(-5000, 5000, 1000, 1200), true, false), (Block(1000, 2000, 995, 1000), false, true)))); // flush with the slab
    }

    [Fact]
    public void ARoundBeam_CountsWithItsWidth()
    {
        // The lower half of a pipe across the run, 200 thick, its axis at 500.
        var arc = Enumerable.Range(0, 13).Select(i => Math.PI + (Math.PI * i / 12)).Select(a => (X: 2000 + (100 * Math.Cos(a)), Z: 500 + (100 * Math.Sin(a)))).ToList();
        var loop = arc.Select(p => P(p.X, -1000, p.Z)).Concat(Enumerable.Reverse(arc).Select(p => P(p.X, 1000, p.Z))).ToList();
        var round = new List<HostFace> { HostFace.Curved(P(2000, 0, 500), new P3(0, 1, 0), 100 * Mm, true, [loop]) };
        Assert.Equal([(1875, 2125)], Blocked(Over(Line(4000), 85, (Block(-5000, 5000, 1000, 1200), true, false), (round, false, true))));
    }

    [Fact]
    public void TheHostInTheLongestGap_IsNamed()
    {
        var overhead = Over(Line(6000), 85, (Block(-5000, 9000, 1000, 1200), true, false), (Block(500, 700, 400, 900), false, true), (Block(2000, 5000, 400, 900), false, true));
        Assert.Equal((2, false), overhead.Behind([300 * Mm, 1900 * Mm, 5100 * Mm]));
        Assert.Null(overhead.Behind(new[] { 300.0, 1100, 1900, 2700, 3500, 4300, 5100 }.Select(p => p * Mm))); // the last 900 are free
    }

    [Theory]
    [InlineData("OST_StructuralFraming", false, null, "beam 4379207 stands between")]
    [InlineData("OST_StructuralFraming", false, "Structure", "beam 4379207 stands between (link 'Structure')")]
    [InlineData("OST_Floors", true, null, "the run is inside floor 4379207 here")]
    [InlineData("OST_GenericModel", false, null, "element 4379207 stands between")]
    public void TheHostIsNamed(string category, bool inside, string? link, string text) => Assert.Equal(text, Overhead.Text(category, 4379207, inside, link));
}
