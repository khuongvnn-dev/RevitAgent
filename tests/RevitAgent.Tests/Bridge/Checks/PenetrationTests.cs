using RevitAgent.Contracts.Bridge.Checks;

namespace RevitAgent.Tests.Bridge.Checks;

/// <summary>model_check penetrations: runs through walls and floors, holes, sleeves. Lengths in the tests are mm, the code works in feet.</summary>
public class PenetrationTests
{
    private const double Mm = 1 / 304.8;

    private static P3 P(double x, double y, double z) => new(x * Mm, y * Mm, z * Mm);

    private static RunBody Pipe(P3 from, P3 to, double diameter = 100, double insulation = 0) => new(from, to, true, diameter * Mm, 0, insulation: insulation * Mm);

    /// <summary>A wall along y, 200 thick from x = 0 to 200, 4000 long, 3000 high; the hole is a list of (y, z).</summary>
    private static List<HostFace> Wall((double Y, double Z)[]? hole = null, (double Y, double Z)[]? holeBehind = null)
    {
        List<IReadOnlyList<P3>> Side(double x, (double Y, double Z)[]? h)
        {
            var loops = new List<IReadOnlyList<P3>> { new[] { P(x, 0, 0), P(x, 4000, 0), P(x, 4000, 3000), P(x, 0, 3000) } };
            if (h != null)
            {
                loops.Insert(0, h.Select(c => P(x, c.Y, c.Z)).ToArray()); // Revit gives the loops in any order
            }

            return loops;
        }

        return
        [
            HostFace.Flat(P(0, 0, 0), new P3(-1, 0, 0), Side(0, hole)),
            HostFace.Flat(P(200, 0, 0), new P3(1, 0, 0), Side(200, holeBehind ?? hole)),
            HostFace.Flat(P(0, 0, 3000), new P3(0, 0, 1), [new[] { P(0, 0, 3000), P(200, 0, 3000), P(200, 4000, 3000), P(0, 4000, 3000) }]),
        ];
    }

    private static (double, double)[] Circle(double y, double z, double diameter, int sides = 32) =>
        Enumerable.Range(0, sides).Select(i => (y + (diameter / 2 * Math.Cos(2 * Math.PI * i / sides)), z + (diameter / 2 * Math.Sin(2 * Math.PI * i / sides)))).ToArray();

    /// <summary>A tube (or a full cylinder when <paramref name="inner"/> is 0) along x around y, z.</summary>
    private static TriMesh Tube(double fromX, double toX, double y, double z, double inner, double outer, int sides = 32)
    {
        var mesh = new TriMesh();
        foreach (var d in new[] { inner, outer }.Where(d => d > 0))
        {
            var ring = Circle(y, z, d, sides);
            mesh.Add(ring.Select(c => P(fromX, c.Item1, c.Item2)).Concat(ring.Select(c => P(toX, c.Item1, c.Item2))),
                Enumerable.Range(0, sides).SelectMany(i => new[] { (i, (i + 1) % sides, sides + i), ((i + 1) % sides, sides + ((i + 1) % sides), sides + i) }));
        }

        return mesh;
    }

    private static TriMesh BoxSleeve(double fromX, double toX, double y0, double y1, double z0, double z1)
    {
        var mesh = new TriMesh();
        var ring = new[] { (y0, z0), (y1, z0), (y1, z1), (y0, z1) };
        mesh.Add(ring.Select(c => P(fromX, c.Item1, c.Item2)).Concat(ring.Select(c => P(toX, c.Item1, c.Item2))),
            Enumerable.Range(0, 4).SelectMany(i => new[] { (i, (i + 1) % 4, 4 + i), ((i + 1) % 4, 4 + ((i + 1) % 4), 4 + i) }));
        return mesh;
    }

    private static Crossing One(RunBody run, List<HostFace> faces)
    {
        var c = Assert.Single(Penetrations.Find(run, faces, out var unclear));
        Assert.False(unclear);
        return c;
    }

    [Fact]
    public void SquareThroughAWall_GivesPlaceAngleAndThickness()
    {
        var run = Pipe(P(-1000, 2000, 1500), P(1000, 2000, 1500));
        var c = One(run, Wall());

        Assert.Equal(200, c.Thickness / Mm, 3);
        Assert.Equal(0, c.Angle, 3);
        Assert.Equal(100, c.Middle.X / Mm, 3);
        Assert.Equal(1000, c.From / Mm, 3);
        Assert.True(c.IsThrough(run));
        Assert.Empty(c.Holes);
        Assert.Null(Penetrations.HoleAround(run, c));
    }

    [Fact]
    public void Slanting_ThicknessIsOfTheWall_NotOfTheWayThrough()
    {
        var c = One(Pipe(P(-1000, 900, 1500), P(1200, 3100, 1500)), Wall());
        Assert.Equal(45, c.Angle, 3);
        Assert.Equal(200, c.Thickness / Mm, 3);
        Assert.Equal(200 * Math.Sqrt(2), (c.To - c.From) / Mm, 3);
    }

    [Theory]
    [InlineData(-1000, 0)] // ends at the face
    [InlineData(-1000, -500)] // ends before it
    [InlineData(200, 1000)] // starts at the far face
    public void ARunThatOnlyReachesTheFace_DoesNotGoThrough(double from, double to) =>
        Assert.Empty(Penetrations.Find(Pipe(P(from, 2000, 1500), P(to, 2000, 1500)), Wall(), out _));

    [Fact]
    public void ARunBesideOrAlongTheWall_DoesNotGoThrough()
    {
        Assert.Empty(Penetrations.Find(Pipe(P(-1000, 4100, 1500), P(1000, 4100, 1500)), Wall(), out _));
        Assert.Empty(Penetrations.Find(Pipe(P(100, 500, 1500), P(100, 3500, 1500)), Wall(), out _)); // inside the wall, along it
    }

    [Fact]
    public void ARunThatEndsInsideTheWall_IsNotThrough_AndStillKnowsTheThickness()
    {
        var run = Pipe(P(-1000, 2000, 1500), P(80, 2000, 1500));
        var c = One(run, Wall());
        Assert.False(c.IsThrough(run));
        Assert.Equal(200, c.Thickness / Mm, 3);
    }

    [Fact]
    public void ThroughARoundHole_TheClearanceIsMeasuredFromTheInsulation()
    {
        var run = Pipe(P(-1000, 2000, 1500), P(1000, 2000, 1500), diameter: 100, insulation: 20);
        var c = One(run, Wall(Circle(2000, 1500, 200)));
        Assert.Equal(2, c.Holes.Count);
        var hole = Penetrations.HoleAround(run, c)!;
        Assert.True(hole.Round);
        Assert.Equal(200, hole.Width / Mm, 1);
        Assert.Equal((200 - 140) / 2.0, hole.Clearance(run)!.Value / Mm, 1);
    }

    [Fact]
    public void ThroughARectangularHole_OffCentre_TheNearestSideCounts()
    {
        var run = Pipe(P(-1000, 2050, 1500), P(1000, 2050, 1500));
        var hole = Penetrations.HoleAround(run, One(run, Wall([(1900, 1300), (2150, 1300), (2150, 1700), (1900, 1700)])))!;
        Assert.False(hole.Round);
        Assert.Equal(250, hole.Width / Mm, 1);
        Assert.Equal(400, hole.Height / Mm, 1);
        Assert.Equal(50, hole.Clearance(run)!.Value / Mm, 1);
    }

    [Fact]
    public void ARunTooBigForItsHole_HasANegativeClearance()
    {
        var run = Pipe(P(-1000, 2000, 1500), P(1000, 2000, 1500), diameter: 220);
        Assert.Equal(-10, Penetrations.HoleAround(run, One(run, Wall(Circle(2000, 1500, 200))))!.Clearance(run)!.Value / Mm, 1);
    }

    [Theory]
    [InlineData(200, 100, 300, 200, 50)] // 50 left on every side
    [InlineData(280, 100, 300, 200, 10)]
    [InlineData(320, 100, 300, 200, -10)]
    public void ARectangularDuct_InARectangularHole(double w, double h, double holeW, double holeH, double clearance)
    {
        var run = new RunBody(P(-1000, 2000, 1500), P(1000, 2000, 1500), false, w * Mm, h * Mm, new P3(0, 1, 0));
        var hole = Wall([(2000 - (holeW / 2), 1500 - (holeH / 2)), (2000 + (holeW / 2), 1500 - (holeH / 2)), (2000 + (holeW / 2), 1500 + (holeH / 2)), (2000 - (holeW / 2), 1500 + (holeH / 2))]);
        Assert.Equal(clearance, Penetrations.HoleAround(run, One(run, hole))!.Clearance(run)!.Value / Mm, 1);
    }

    [Fact]
    public void ARectangularDuct_InARoundHole_ItsCornersCount()
    {
        var run = new RunBody(P(-1000, 2000, 1500), P(1000, 2000, 1500), false, 300 * Mm, 400 * Mm, new P3(0, 1, 0));
        Assert.Equal(50, Penetrations.HoleAround(run, One(run, Wall(Circle(2000, 1500, 600, 64))))!.Clearance(run)!.Value / Mm, 1);
    }

    [Fact]
    public void AHoleOnOneSideOnly_IsNoOpening()
    {
        var faces = Wall(Circle(2000, 1500, 200), []);
        // Behind the niche: its back at x = 120.
        faces.Add(HostFace.Flat(P(120, 0, 0), new P3(-1, 0, 0), [Circle(2000, 1500, 200).Select(c => P(120, c.Item1, c.Item2)).ToArray()]));
        var c = One(Pipe(P(-1000, 2000, 1500), P(1000, 2000, 1500)), faces);
        Assert.Empty(c.Holes);
        Assert.Equal(80, c.Thickness / Mm, 3);
    }

    [Fact]
    public void ThroughADoorOpening_WhichReachesTheFloor_IsNotAPenetration()
    {
        // A door cuts the outer edge of the wall: the face has one loop that goes around the opening.
        P3[] Side(double x) => [P(x, 0, 0), P(x, 1500, 0), P(x, 1500, 2100), P(x, 2500, 2100), P(x, 2500, 0), P(x, 4000, 0), P(x, 4000, 3000), P(x, 0, 3000)];
        List<HostFace> faces = [HostFace.Flat(P(0, 0, 0), new P3(-1, 0, 0), [Side(0)]), HostFace.Flat(P(200, 0, 0), new P3(1, 0, 0), [Side(200)])];
        Assert.Empty(Penetrations.Find(Pipe(P(-1000, 2000, 1500), P(1000, 2000, 1500)), faces, out _));
        Assert.Single(Penetrations.Find(Pipe(P(-1000, 2000, 2500), P(1000, 2000, 2500)), faces, out _));
    }

    [Fact]
    public void AFaceThatIsMissing_IsReportedAsUnclear()
    {
        var found = Penetrations.Find(Pipe(P(-1000, 2000, 1500), P(1000, 2000, 1500)), Wall().Take(1), out var unclear);
        Assert.Empty(found);
        Assert.True(unclear);
    }

    [Fact]
    public void TwoSolidsFaceToFace_AreOneHost()
    {
        var faces = Wall();
        faces.AddRange([
            HostFace.Flat(P(200, 0, 0), new P3(-1, 0, 0), [new[] { P(200, 0, 0), P(200, 4000, 0), P(200, 4000, 3000), P(200, 0, 3000) }]),
            HostFace.Flat(P(300, 0, 0), new P3(1, 0, 0), [new[] { P(300, 0, 0), P(300, 4000, 0), P(300, 4000, 3000), P(300, 0, 3000) }]),
        ]);
        Assert.Equal(300, One(Pipe(P(-1000, 2000, 1500), P(1000, 2000, 1500)), faces).Thickness / Mm, 3);
    }

    [Theory]
    [InlineData(1500, true)]
    [InlineData(3200, false)] // above the wall
    public void ACurvedWall_IsReadFromItsRoundFaces(double z, bool goesThrough)
    {
        // A quarter of a ring around the origin, radius 5000 outside and 4800 inside, 3000 high.
        IReadOnlyList<P3> Loop(double r) => Enumerable.Range(0, 19).Select(i => (A: i * 5 * Math.PI / 180, Z: 0.0)).Concat(Enumerable.Range(0, 19).Reverse().Select(i => (A: i * 5 * Math.PI / 180, Z: 3000.0)))
            .Select(p => P(r * Math.Cos(p.A), r * Math.Sin(p.A), p.Z)).ToArray();
        List<HostFace> faces = [HostFace.Curved(P(0, 0, 0), new P3(0, 0, 1), 5000 * Mm, true, [Loop(5000)]), HostFace.Curved(P(0, 0, 0), new P3(0, 0, 1), 4800 * Mm, false, [Loop(4800)])];
        var k = Math.Sqrt(0.5);
        var found = Penetrations.Find(Pipe(P(4000 * k, 4000 * k, z), P(6000 * k, 6000 * k, z)), faces, out var unclear);
        Assert.False(unclear);
        Assert.Equal(goesThrough ? 1 : 0, found.Count);
        Assert.All(found, c => Assert.Equal(200, c.Thickness / Mm, 2));
        Assert.All(found, c => Assert.Equal(0, c.Angle, 2));
    }

    [Theory]
    [InlineData(150, 160, 25)] // a tube: its inside counts
    [InlineData(0, 150, 25)] // a full cylinder stands for the opening
    [InlineData(90, 100, -5)] // too small
    public void ARoundSleeve_IsFoundByItsShape_AndMeasuredFromTheRun(double inner, double outer, double clearance)
    {
        var run = Pipe(P(-1000, 2000, 1500), P(1000, 2000, 1500));
        var fit = Penetrations.Fit(run, One(run, Wall()), Tube(-10, 210, 2000, 1500, inner, outer))!;
        Assert.True(fit.Encloses);
        Assert.True(fit.Round);
        Assert.Equal(clearance, fit.Clearance!.Value / Mm, 1);
        Assert.Equal(0, fit.Missing, 6);
    }

    [Fact]
    public void ASleeveOffCentre_TheNearestSideCounts()
    {
        var run = Pipe(P(-1000, 2000, 1500), P(1000, 2000, 1500));
        Assert.Equal(15, Penetrations.Fit(run, One(run, Wall()), Tube(0, 200, 2010, 1500, 150, 160))!.Clearance!.Value / Mm, 1);
    }

    [Fact]
    public void ASleeveShorterThanTheWall_SaysHowMuchIsMissing()
    {
        var run = Pipe(P(-1000, 2000, 1500), P(1000, 2000, 1500));
        Assert.Equal(50, Penetrations.Fit(run, One(run, Wall()), Tube(-20, 150, 2000, 1500, 150, 160))!.Missing / Mm, 1);
    }

    [Fact]
    public void ARectangularSleeve_AroundADuct()
    {
        var run = new RunBody(P(-1000, 2000, 1500), P(1000, 2000, 1500), false, 200 * Mm, 100 * Mm, new P3(0, 1, 0), insulation: 25 * Mm);
        var fit = Penetrations.Fit(run, One(run, Wall()), BoxSleeve(0, 200, 1850, 2150, 1400, 1600))!;
        Assert.False(fit.Round);
        Assert.Equal(300, fit.Width / Mm, 1);
        Assert.Equal(200, fit.Height / Mm, 1);
        Assert.Equal(25, fit.Clearance!.Value / Mm, 1);
    }

    [Fact]
    public void WhatStandsElsewhere_IsNoSleeve()
    {
        var run = Pipe(P(-1000, 2000, 1500), P(1000, 2000, 1500));
        var c = One(run, Wall());
        Assert.Null(Penetrations.Fit(run, c, Tube(0, 200, 2500, 1500, 150, 160))); // of another run
        Assert.Null(Penetrations.Fit(run, c, Tube(400, 600, 2000, 1500, 150, 160))); // around the run, but behind the wall
        Assert.Null(Penetrations.Fit(run, c, new TriMesh()));
    }

    [Fact]
    public void ASmallBodyOnTheAxisInsideTheWall_IsASleeveWithoutAClearance()
    {
        // A placeholder that does not enclose the run: half a tube.
        var run = Pipe(P(-1000, 2000, 1500), P(1000, 2000, 1500));
        var half = new TriMesh();
        half.Add([P(20, 2010, 1450), P(180, 2010, 1450), P(180, 2010, 1550), P(20, 2010, 1550)], [(0, 1, 2), (0, 2, 3)]);
        var fit = Penetrations.Fit(run, One(run, Wall()), half)!;
        Assert.False(fit.Encloses);
        Assert.Null(fit.Clearance);
    }

    [Fact]
    public void TheBetterSleeve_IsTheOneTheRunFitsInto()
    {
        var run = Pipe(P(-1000, 2000, 1500), P(1000, 2000, 1500));
        var c = One(run, Wall());
        var (big, right, small) = (Penetrations.Fit(run, c, Tube(0, 200, 2000, 1500, 300, 310))!, Penetrations.Fit(run, c, Tube(0, 200, 2000, 1500, 150, 160))!, Penetrations.Fit(run, c, Tube(0, 200, 2000, 1500, 80, 90))!);
        Assert.True(Penetrations.IsBetter(right, big));
        Assert.True(Penetrations.IsBetter(big, small));
        Assert.True(Penetrations.IsBetter(small, null));
        Assert.False(Penetrations.IsBetter(small, right));
    }

    [Fact]
    public void ARunCutInTwoInsideTheWall_IsOneCrossing()
    {
        var (a, b) = (Pipe(P(-1000, 2000, 1500), P(80, 2000, 1500)), Pipe(P(1000, 2000, 1500), P(140, 2000, 1500))); // the second one runs the other way
        RunCrossing Of(long id, RunBody run, long chain) => new(id, chain, "w", run, One(run, Wall()));

        var joined = Assert.Single(Penetrations.Joined([Of(1, a, 1), Of(2, b, 1)]));
        Assert.True(joined.Through);
        Assert.Equal(new long[] { 1, 2 }, joined.Runs);

        var apart = Penetrations.Joined([Of(1, a, 1), Of(2, b, 2)]);
        Assert.Equal(2, apart.Count);
        Assert.All(apart, c => Assert.False(c.Through));
    }

    [Fact]
    public void ThroughAFloor_FromBelow()
    {
        List<HostFace> floor =
        [
            HostFace.Flat(P(0, 0, 3000), new P3(0, 0, 1), [new[] { P(0, 0, 3000), P(5000, 0, 3000), P(5000, 5000, 3000), P(0, 5000, 3000) }]),
            HostFace.Flat(P(0, 0, 2850), new P3(0, 0, -1), [new[] { P(0, 0, 2850), P(5000, 0, 2850), P(5000, 5000, 2850), P(0, 5000, 2850) }]),
        ];
        var c = One(Pipe(P(2000, 2000, 0), P(2000, 2000, 6000)), floor);
        Assert.Equal(150, c.Thickness / Mm, 3);
        Assert.Equal(2925, c.Middle.Z / Mm, 3);
    }
}
