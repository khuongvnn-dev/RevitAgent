using RevitAgent.Contracts.Bridge.AlongRuns;
using RevitAgent.Contracts.Bridge.Checks;
using RevitAgent.Contracts.Bridge.ShopDrawing;
using RevitAgent.Contracts.Bridge.Wire;

namespace RevitAgent.Tests.Bridge.ShopDrawing;

/// <summary>
/// Openings of model_create_elements without Revit: how large the hole around a run is, which holes become one, and how a finished hole is
/// measured on the faces of its host. Lengths in the tests are mm, the code works in feet.
/// </summary>
public class OpeningPlanTests
{
    private const double Mm = 1 / 304.8;

    private static readonly CheckUnit Unit = CheckUnit.Of("mm")!;

    private static P3 P(double x, double y, double z) => new(x * Mm, y * Mm, z * Mm);

    private static RunBody Pipe(double diameter, P3? from = null, P3? to = null) => new(from ?? P(-1000, 0, 0), to ?? P(1000, 0, 0), true, diameter * Mm, 0);

    private static RunBody Duct(double width, double height, P3? from = null, P3? to = null, P3? across = null) =>
        new(from ?? P(-1000, 0, 0), to ?? P(1000, 0, 0), false, width * Mm, height * Mm, across ?? new P3(0, 1, 0));

    /// <summary>A plate square to <paramref name="normal"/> with its middle at 0,0,0 and the given holes: middle and size along u and v.</summary>
    private static List<HostFace> Plate(P3 normal, P3 u, double thickness, params (double X, double Y, double W, double H, bool Round)[] holes)
    {
        var frame = new HostFrame(normal, u);
        HostFace Face(double side)
        {
            P3 At(double x, double y) => (frame.U * (x * Mm)) + (frame.V * (y * Mm)) + (frame.Cut * (side * thickness * Mm / 2));
            var loops = new List<IReadOnlyList<P3>> { new[] { At(-5000, -3000), At(5000, -3000), At(5000, 3000), At(-5000, 3000) } };
            foreach (var h in holes)
            {
                loops.Add(h.Round
                    ? Enumerable.Range(0, 48).Select(i => At(h.X + (h.W / 2 * Math.Cos(i * Math.PI / 24)), h.Y + (h.W / 2 * Math.Sin(i * Math.PI / 24)))).ToList()
                    : [At(h.X - (h.W / 2), h.Y - (h.H / 2)), At(h.X + (h.W / 2), h.Y - (h.H / 2)), At(h.X + (h.W / 2), h.Y + (h.H / 2)), At(h.X - (h.W / 2), h.Y + (h.H / 2))]);
            }

            return HostFace.Flat(At(0, 0), frame.Cut * side, loops);
        }

        return [Face(-1), Face(1)];
    }

    private static List<HostFace> Wall(double thickness = 300, params (double X, double Y, double W, double H, bool Round)[] holes) => Plate(new P3(1, 0, 0), new P3(0, 1, 0), thickness, holes);

    private static SleeveRule Rule(string json)
    {
        var problems = new List<string>();
        var rule = SleeveRule.Read(WireJson.Parse(json), Mm, problems, opening: true);
        Assert.Empty(problems);
        return rule!;
    }

    private static Hole Around(RunBody run, List<HostFace> host, HostFrame? frame, string rule = """{"clearance":50,"step":50}""", bool round = false, long id = 1) =>
        OpeningPlan.Around(new RunCrossing(id, id, "1", run, Assert.Single(Penetrations.Find(run, host, out _))), frame, Rule(rule), round, Unit);

    private static string Size(Hole hole) => hole.Why ?? Unit.Size(hole.Round, hole.Width, hole.Height);

    private static readonly HostFrame WallFrame = HostFrame.Wall(new P3(1, 0, 0));

    // ---- size ----

    [Theory]
    [InlineData("""{"clearance":50,"step":50}""", false, "200 x 200 mm")]
    [InlineData("""{"clearance":50,"step":50}""", true, "200 mm")]
    [InlineData("""{"clearance":30,"step":50}""", false, "200 x 200 mm")]
    [InlineData("""{"clearance":30}""", false, "160 x 160 mm")] // without a step exactly what is needed
    [InlineData("""{"clearance":30,"sizes":[150,250,400]}""", true, "250 mm")]
    public void TheHole_HasTheClearanceOnEachSide_AndTheNextSizeOfTheRule(string rule, bool round, string expected) =>
        Assert.Equal(expected, Size(Around(Pipe(100), Wall(), WallFrame, rule, round)));

    [Fact]
    public void ADuct_GetsItsOwnWidthAndHeight_AndARoundHoleGoesAroundItsCorners()
    {
        Assert.Equal("500 x 300 mm", Size(Around(Duct(400, 200), Wall(), WallFrame)));
        Assert.Equal("300 x 500 mm", Size(Around(Duct(400, 200, across: new P3(0, 0, 1)), Wall(), WallFrame)));
        Assert.Equal("600 mm", Size(Around(Duct(400, 300), Wall(), WallFrame, round: true))); // diagonal 500
    }

    [Fact]
    public void ASlantingRun_NeedsTheWayItMovesSideways()
    {
        // 30 degrees, with the clearance square to the run: (100 + 2 * 50) / cos + 300 * tan = 230.9 + 173.2
        var run = Pipe(100, P(-866.0254, -500, 0), P(866.0254, 500, 0));
        var hole = Around(run, Wall(), WallFrame, """{"clearance":50}""");
        Assert.Equal((404.145, 200.0), (Math.Round(hole.Width / Mm, 3), Math.Round(hole.Height / Mm, 3)));
        Assert.Contains("slants at 30 degrees", Assert.Single(hole.Notes));
        Assert.Equal(404.145, Around(run, Wall(), WallFrame, """{"clearance":50}""", round: true).Width / Mm, 0.01);

        // Measured in the finished wall the clearance is what was asked, on both faces.
        var cut = Wall(300, (0, 0, 404.145, 200, false));
        Assert.Equal(50, HoleMeasure.ClearanceOf(cut, Assert.Single(hole.Crossings))!.Value / Mm, 2);
        var duct = Duct(400, 200, P(-866.0254, -500, 0), P(866.0254, 500, 0));
        hole = Around(duct, Wall(), WallFrame, """{"clearance":50}""");
        Assert.Equal(50, HoleMeasure.ClearanceOf(Wall(300, (0, 0, hole.Width / Mm, hole.Height / Mm, false)), hole.Crossings[0])!.Value / Mm, 2);
        hole = Around(duct, Wall(), WallFrame, """{"clearance":50}""", round: true);
        Assert.InRange(HoleMeasure.ClearanceOf(Wall(300, (0, 0, hole.Width / Mm, 0, true)), hole.Crossings[0])!.Value / Mm, 49.5, 75);
    }

    [Fact]
    public void AFallOfADrain_IsNoSlant()
    {
        var hole = Around(Pipe(100, P(-1000, 0, 10), P(1000, 0, -10)), Wall(), WallFrame);
        Assert.Equal(("200 x 200 mm", 0), (Size(hole), hole.Notes.Count)); // 3 mm lower on the other side
        Assert.Equal(48.5, HoleMeasure.ClearanceOf(Wall(300, (0, 0, 200, 200, false)), hole.Crossings[0])!.Value / Mm, 1); // this is what the row tells
    }

    [Fact]
    public void ARunThatGetsNoHole_SaysWhy()
    {
        Assert.Contains("ends inside the host", Around(Pipe(100, P(-1000, 0, 0), P(0, 0, 0)), Wall(), WallFrame).Why);
        Assert.Contains("lies along the host", Around(Pipe(100), Wall(), null).Why);
        Assert.Contains("slants through the host at 70 degrees", Around(Pipe(100, P(-342, -939.7, 0), P(342, 939.7, 0)), Wall(), WallFrame).Why);
        Assert.Contains("the largest of rule.sizes is 150 mm", Around(Pipe(100), Wall(), WallFrame, """{"clearance":50,"sizes":[150]}""").Why);
        Assert.Contains("at an edge of the host", Around(Pipe(100, P(0, -6000, 0), P(0, 6000, 0)), [.. Ends()], WallFrame).Why);

        static IEnumerable<HostFace> Ends()
        {
            foreach (var side in new[] { -1, 1 })
            {
                yield return HostFace.Flat(P(0, side * 500, 0), new P3(0, side, 0), [new[] { P(-150, side * 500, -3000), P(150, side * 500, -3000), P(150, side * 500, 3000), P(-150, side * 500, 3000) }]);
            }
        }
    }

    // ---- directions ----

    [Fact]
    public void InAWall_TheWidthIsLevel_AndTheHeightIsUpright()
    {
        var frame = HostFrame.Wall(new P3(0.6, 0.8, 0));
        Assert.Equal(0, frame.U.Z, 9);
        Assert.Equal((0.0, 0.0, 1.0), (Math.Round(frame.V.X, 9), Math.Round(frame.V.Y, 9), Math.Round(frame.V.Z, 9)));
    }

    [Fact]
    public void InASlab_TheHoleIsTurnedLikeTheDuct()
    {
        var turned = new P3(Math.Cos(Math.PI / 6), Math.Sin(Math.PI / 6), 0);
        var duct = Duct(400, 200, P(0, 0, -1000), P(0, 0, 1000), turned);
        var hole = Around(duct, Plate(new P3(0, 0, 1), new P3(1, 0, 0), 200), HostFrame.Slab(new P3(0, 0, 1), duct));
        Assert.Equal("500 x 300 mm", Size(hole));
        Assert.Equal(0, hole.Frame.U.DegreesTo(turned), 6);
    }

    [Fact]
    public void ARiser_GoesPlumbThroughASlopingRoof_AndASquareRunSquareToIt()
    {
        var slope = new P3(0.5, 0, Math.Sqrt(0.75));
        var roof = Plate(slope, new P3(0, 1, 0), 200);
        var riser = Pipe(100, P(0, 0, -1000), P(0, 0, 1000));
        var hole = Around(riser, roof, HostFrame.Slab(slope, riser));
        Assert.Equal((1.0, "200 x 200 mm"), (Math.Round(Math.Abs(hole.Frame.Cut.Z), 9), Size(hole)));

        var square = Pipe(100, slope * -3, slope * 3);
        hole = Around(square, roof, HostFrame.Slab(slope, square));
        Assert.Equal(("200 x 200 mm", 0.0), (Size(hole), Math.Round(hole.Frame.Cut.Cross(slope).Length, 9)));
    }

    [Fact]
    public void ThroughABeam_TheHoleGoesFromSideToSide_OrUpright()
    {
        var (along, side) = (new P3(1, 0, 0), new P3(0, 1, 0));
        Assert.Equal(1, Math.Abs(HostFrame.Member(along, side, Pipe(50, P(0, -500, 0), P(0, 500, 0)))!.Value.Cut.Y), 9);
        Assert.Equal(1, Math.Abs(HostFrame.Member(along, side, Pipe(50, P(0, 0, -500), P(0, 0, 500)))!.Value.Cut.Z), 9);
        Assert.Null(HostFrame.Member(along, side, Pipe(50)));
        Assert.Equal(1, Math.Abs(HostFrame.Member(along, side)!.Value.Cut.Y), 9);
    }

    // ---- several runs ----

    [Fact]
    public void HolesWithTooLittleBetweenThem_BecomeOne_RoundedUpAgain()
    {
        Hole At(double y, double z, long id) => Around(Pipe(100, P(-1000, y, z), P(1000, y, z)), Wall(), WallFrame, id: id);
        var merged = OpeningPlan.Merged([At(0, 0, 1), At(230, 0, 2), At(1000, 0, 3)], 100 * Mm, Rule("""{"clearance":50,"step":50}"""));
        Assert.Equal(2, merged.Count);
        Assert.Equal([1L, 2L], merged[0].Runs);
        Assert.Equal("450 x 200 mm", Size(merged[0])); // 430 needed
        Assert.Equal((115.0, 0.0), (Math.Round(merged[0].Center.Y / Mm, 6), Math.Round(merged[0].Center.Z / Mm, 6)));

        const string sizes = """{"clearance":50,"sizes":[200,300]}""";
        Hole Sized(double y, long id) => Around(Pipe(100, P(-1000, y, 0), P(1000, y, 0)), Wall(), WallFrame, sizes, id: id);
        var large = Assert.Single(OpeningPlan.Merged([Sized(0, 1), Sized(180, 2)], 0, Rule(sizes)));
        Assert.Equal("380 x 200 mm", Size(large));
        Assert.Contains("rule.sizes has none", Assert.Single(large.Notes));

        Assert.Equal(3, OpeningPlan.Merged([At(0, 0, 1), At(230, 0, 2), At(1000, 0, 3)], 0, Rule("""{"clearance":50}""")).Count); // 30 mm apart is enough when no gap is asked
        Assert.Single(OpeningPlan.Merged([At(0, 0, 1), At(150, 0, 2)], 0, Rule("""{"clearance":50}"""))); // they overlap
    }

    [Fact]
    public void ThreeHoles_AreJoinedThroughTheMiddleOne_AndOnesInOtherHostsStay()
    {
        Hole At(double y, string host, long id)
        {
            var run = Pipe(100, P(-1000, y, 0), P(1000, y, 0));
            return OpeningPlan.Around(new RunCrossing(id, id, host, run, Penetrations.Find(run, Wall(), out _).Single()), WallFrame, Rule("""{"clearance":50}"""), true, Unit);
        }

        var merged = OpeningPlan.Merged([At(0, "a", 1), At(400, "a", 2), At(200, "a", 3), At(200, "b", 4)], 0, Rule("""{"clearance":50}"""));
        Assert.Equal(2, merged.Count);
        Assert.Equal((false, 600.0, 200.0), (merged[0].Round, Math.Round(merged[0].Width / Mm, 6), Math.Round(merged[0].Height / Mm, 6)));
        Assert.True(merged[1].Round);
    }

    // ---- the finished hole ----

    private static Hole Asked(double width, double height, bool round = false) => new("1", WallFrame, P(0, 100, 50), round, width * Mm, height * Mm);

    private static string? Check(Hole asked, params (double X, double Y, double W, double H, bool Round)[] holes) => HoleMeasure.Wrong(Wall(300, holes), asked, Unit);

    [Fact]
    public void AHoleAsAsked_HasNoProblem()
    {
        Assert.Null(Check(Asked(400, 200), (100, 50, 400, 200, false)));
        Assert.Null(Check(Asked(400, 200), (100.6, 50, 400.5, 200, false)));
        Assert.Null(Check(Asked(200, 200, true), (100, 50, 200, 200, true), (1000, 50, 200, 200, true)));
        var measured = HoleMeasure.Of(Wall(300, (100, 50, 400, 200, false)), WallFrame, P(0, 100, 50));
        Assert.Equal((HoleState.Through, 300.0), (measured.State, Math.Round(measured.Depth / Mm, 6)));
    }

    [Fact]
    public void WhatIsWrongWithAHole_IsToldInNumbers()
    {
        Assert.Equal("the host is still solid there, 300 mm deep", Check(Asked(400, 200)));
        Assert.Equal("the hole measures 380 x 200 mm, asked 400 x 200 mm", Check(Asked(400, 200), (100, 50, 380, 200, false)));
        Assert.Equal("its middle is 25 mm beside the place", Check(Asked(400, 200), (125, 50, 400, 200, false)));
        Assert.Equal("the hole measures 200 x 200 mm, asked diameter 200 mm", Check(Asked(200, 200, true), (100, 50, 200, 200, false)));
    }

    // ---- round holes of every size ----

    /// <summary>
    /// A plate whose hole has two bent edges, as Revit makes a circle: <paramref name="pieces"/> of them drawn per half, and the true curve behind them.
    /// Cut along <paramref name="cut"/>, so in a slope the edge is an ellipse.
    /// </summary>
    private static List<HostFace> Bent(P3 normal, HostFrame cut, P3 center, double width, double height, int pieces)
    {
        HostFace Face(double side)
        {
            var (u, v) = (normal.AnySquare(), normal.Cross(normal.AnySquare()));
            var middle = normal * (side * 100 * Mm);
            P3 OnFace(P3 p) => p + (cut.Cut * ((middle - p).Dot(normal) / cut.Cut.Dot(normal)));
            P3 At(double angle) => OnFace(center + (cut.U * (width * Mm / 2 * Math.Cos(angle))) + (cut.V * (height * Mm / 2 * Math.Sin(angle))));
            IEnumerable<P3> Half(double from) =>
                EdgePoints.Of([.. Enumerable.Range(0, pieces + 1).Select(i => At(from + (Math.PI * i / pieces)))], Math.PI, part => At(from + (Math.PI * part)));
            P3 Corner(double x, double y) => middle + (u * (x * Mm)) + (v * (y * Mm));
            return HostFace.Flat(middle, normal * side, [new[] { Corner(-5000, -4000), Corner(5000, -4000), Corner(5000, 4000), Corner(-5000, 4000) }, [.. Half(0), .. Half(Math.PI)]]);
        }

        return [Face(-1), Face(1)];
    }

    /// <summary>Few pieces, and those that keep a chord within 1.6 mm of the arc, about what Revit does.</summary>
    private static IEnumerable<int> PiecesOfHalf(double diameter) => [2, 3, 4, (int)Math.Ceiling(Math.PI / (2 * Math.Acos(1 - (1.6 / (diameter / 2)))))];

    /// <summary>A wall, a floor or ceiling, and a roof of 40 degrees cut plumb and square to it.</summary>
    private static IEnumerable<(P3 Normal, HostFrame Cut)> CutHosts()
    {
        var slope = new P3(0, -Math.Sin(40 * Math.PI / 180), Math.Cos(40 * Math.PI / 180));
        return [(new P3(1, 0, 0), WallFrame), (new P3(0, 0, 1), HostFrame.Slab(new P3(0, 0, 1))), (slope, HostFrame.Slab(new P3(0, 0, 1))), (slope, HostFrame.Slab(slope))];
    }

    [Theory]
    [InlineData(10)]
    [InlineData(30)]
    [InlineData(50)]
    [InlineData(176)]
    [InlineData(3000)]
    public void ARoundHole_IsRound_HoweverFewPointsRevitDrawsItWith(double diameter)
    {
        foreach (var (normal, cut) in CutHosts())
        {
            foreach (var pieces in PiecesOfHalf(diameter))
            {
                var asked = new Hole("1", cut, default, true, diameter * Mm, diameter * Mm);
                Assert.Null(HoleMeasure.Wrong(Bent(normal, cut, default, diameter, diameter, pieces), asked, Unit));
                var seen = HoleMeasure.Of(Bent(normal, cut, cut.U * (0.3 * Mm), diameter, diameter, pieces), cut, default);
                Assert.Equal((true, diameter, 0.3), (seen.Round, Math.Round(seen.Width / Mm, 4), Math.Round(seen.Off / Mm, 4)));
            }
        }
    }

    [Theory]
    [InlineData(10, 10.6)]
    [InlineData(10, 11)]
    [InlineData(10, 9)]
    [InlineData(30, 31.2)]
    [InlineData(30, 28)]
    [InlineData(50, 48)]
    [InlineData(176, 178)]
    [InlineData(3000, 2998)]
    public void ARoundHoleOfAnotherSize_OrShape_IsTold(double asked, double made)
    {
        foreach (var (normal, cut) in CutHosts())
        {
            foreach (var pieces in PiecesOfHalf(made))
            {
                string? Told(bool round, double width, double height, P3 center = default) =>
                    HoleMeasure.Wrong(Bent(normal, cut, center, width, height, pieces), new Hole("1", cut, default, round, asked * Mm, asked * Mm), Unit);
                Assert.StartsWith("the hole measures diameter ", Told(true, made, made));
                Assert.StartsWith("the hole measures ", Told(true, asked, made + (made - asked))); // an oval
                Assert.StartsWith("the hole measures diameter ", Told(false, asked, asked)); // a square was asked
                Assert.StartsWith("its middle is 2 mm beside", Told(true, asked, asked, cut.V * (2 * Mm)));
            }
        }
    }

    [Fact]
    public void ASmallOval_IsNoCircle() => // half a millimetre is much for a hole of 10 mm
        Assert.Equal("the hole measures 10 x 11 mm, asked diameter 10 mm", HoleMeasure.Wrong(Bent(new P3(1, 0, 0), WallFrame, default, 10, 11, 2), new Hole("1", WallFrame, default, true, 10 * Mm, 10 * Mm), Unit));

    [Theory]
    [InlineData(10)]
    [InlineData(30)]
    [InlineData(50)]
    [InlineData(176)]
    [InlineData(3000)]
    public void ASquareOrAPolygon_IsNoRoundHole_AtAnySize(double size)
    {
        var asked = new Hole("1", WallFrame, default, true, size * Mm, size * Mm);
        Assert.Equal($"the hole measures {size} x {size} mm, asked diameter {size} mm", HoleMeasure.Wrong(Wall(300, (0, 0, size, size, false)), asked, Unit));
        Assert.Null(HoleMeasure.Wrong(Wall(300, (0, 0, size, size, false)), new Hole("1", WallFrame, default, false, size * Mm, size * Mm), Unit));
        foreach (var corners in new[] { 4, 6, 8 }) // on the circle, but with straight edges between them
        {
            HostFace Face(double side)
            {
                P3 At(int i) => P(side * 150, size / 2 * Math.Cos(2 * Math.PI * i / corners), size / 2 * Math.Sin(2 * Math.PI * i / corners));
                return HostFace.Flat(P(side * 150, 0, 0), new P3(side, 0, 0), [
                    new[] { P(side * 150, -5000, -3000), P(side * 150, 5000, -3000), P(side * 150, 5000, 3000), P(side * 150, -5000, 3000) },
                    [.. Enumerable.Range(0, corners).SelectMany(i => EdgePoints.Of([At(i), At(i + 1)], 0, part => At(i) + ((At(i + 1) - At(i)) * part)))]]);
            }

            Assert.StartsWith("the hole measures ", HoleMeasure.Wrong([Face(-1), Face(1)], asked, Unit));
        }
    }

    [Fact]
    public void ABentEdge_GetsPiecesByItsTurn_AndKeepsWhatIsFineAlready()
    {
        static P3 At(double angle) => P(5 * Math.Cos(angle), 5 * Math.Sin(angle), 0);
        List<P3> Of(int pieces, double turn, double? told) => [.. EdgePoints.Of([.. Enumerable.Range(0, pieces + 1).Select(i => At(turn * i / pieces))], told, part => At(turn * part))];
        Assert.Equal(12, Of(2, Math.PI, Math.PI).Count);
        Assert.Equal(6, Of(1, Math.PI / 2, Math.PI / 2).Count);
        Assert.Equal(24, Of(4, 2 * Math.PI, 2 * Math.PI).Count);
        Assert.Equal(24, Of(4, Math.PI, null).Count);
        Assert.Equal(40, Of(40, Math.PI, Math.PI).Count);
        Assert.Equal([P(0, 0, 0)], EdgePoints.Of([P(0, 0, 0), P(100, 0, 0)], 0, _ => throw new InvalidOperationException("a straight edge has no points between")));
        Assert.Equal(0, Of(2, Math.PI, Math.PI)[0].DistanceTo(At(0)), 12); // the start stays, the end is left to the next edge
        Assert.Equal(0, Of(2, Math.PI, Math.PI)[11].DistanceTo(At(Math.PI * 11 / 12)), 12);
    }

    [Fact]
    public void AnOpeningOverTheEdgeOfItsHost_IsLookedAtInItsCorners()
    {
        HostFace Face(double x, double side) => HostFace.Flat(P(x, 0, 0), new P3(side, 0, 0), [new[] { P(x, -5000, 0), P(x, 5000, 0), P(x, 5000, 3000), P(x, 2100, 3000), P(x, 2100, 2800), P(x, 1900, 2800), P(x, 1900, 3000), P(x, -5000, 3000) }]);
        List<HostFace> notched = [Face(-150, -1), Face(150, 1)];
        Assert.Null(HoleMeasure.Wrong(notched, new Hole("1", WallFrame, P(0, 2000, 3000), false, 200 * Mm, 400 * Mm), Unit));
        Assert.Equal("the host is still solid in a part of it", HoleMeasure.Wrong(notched, new Hole("1", WallFrame, P(0, 2000, 3000), false, 260 * Mm, 400 * Mm), Unit));
        Assert.Equal(HoleState.Beside, HoleMeasure.Of(notched, WallFrame, P(0, 9000, 0)).State);
    }

    [Fact]
    public void AnOpeningOfAnyOutline_IsProbedAlongItsEdges()
    {
        List<HostFace> Slab(params (double X, double Y, double W, double H, bool Round)[] holes) => Plate(new P3(0, 0, 1), new P3(1, 0, 0), 200, holes);
        P3[] outline = [P(-500, -300, 0), P(500, -300, 0), P(500, 300, 0), P(-500, 300, 0)];
        foreach (var probe in new[] { new OutlineProbe(outline, 1), new OutlineProbe([.. outline.Reverse()], HoleMeasure.Anywhere) })
        {
            var before = probe.SolidAround(Slab());
            Assert.Equal((12, true), (before, probe.Meets(Slab())));
            Assert.Null(probe.Wrong(Slab((0, 0, 1000, 600, false)), before));
            Assert.Equal("the host is still solid in a part of the outline", probe.Wrong(Slab((0, 0, 1000, 590, false)), before));
            Assert.Equal("more of the host is gone than the outline", probe.Wrong(Slab((0, 0, 1010, 600, false)), before));
        }
    }

    /// <summary>
    /// A gable roof of 20 x 6 m, both slopes 40 degrees, the ridge along x at y = <paramref name="ridge"/>; an opening across the ridge is a notch in all
    /// four faces. <paramref name="noise"/>: Revit's corners are never exact.
    /// </summary>
    private static List<HostFace> Gable(double thickness, double ridge, double noise, (double X0, double X1, double Y0, double Y1)? cut = null)
    {
        var slope = Math.Tan(40 * Math.PI / 180);
        var faces = new List<HostFace>();
        foreach (var (drop, up) in new[] { (0.0, 1), (thickness / Math.Cos(40 * Math.PI / 180), -1) })
        {
            foreach (var side in new[] { -1, 1 })
            {
                P3 At(double x, double y) => P(x, y, 8000 - (Math.Abs(y - ridge) * slope) - drop + (noise * side));
                var (eaves, top) = (ridge + (side * 3000), ridge + (noise * side));
                var loop = new List<P3> { At(0, eaves), At(20_000, eaves), At(20_000, top) };
                if (cut is { } c)
                {
                    var edge = side < 0 ? c.Y0 : c.Y1;
                    loop.AddRange([At(c.X1, top), At(c.X1, edge), At(c.X0, edge), At(c.X0, top)]);
                }

                loop.Add(At(0, top));
                faces.Add(HostFace.Flat(At(0, eaves), new P3(0, side * slope, 1) * up, [loop]));
            }
        }

        return faces;
    }

    [Theory]
    [InlineData(230)]
    [InlineData(165)]
    public void AnOpeningAcrossTheRidge_IsMeasured_ThoughAPlaceOnTheRidgeBelongsToNoFace(double thickness)
    {
        P3[] outline = [P(18_700, 2700, 0), P(19_300, 2700, 0), P(19_300, 3300, 0), P(18_700, 3300, 0)];
        var probe = new OutlineProbe(outline, HoleMeasure.Anywhere);
        foreach (var noise in new[] { 0, 1e-9, -1e-9, 1e-7, -1e-7 })
        {
            var before = probe.SolidAround(Gable(thickness, 3000, noise));
            Assert.Equal(12, before);
            foreach (var after in new[] { 0, 1e-9, -1e-9, 1e-7, -1e-7 })
            {
                Assert.Null(probe.Wrong(Gable(thickness, 3000, after, (18_700, 19_300, 2700, 3300)), before));
                Assert.Equal("more of the host is gone than the outline", probe.Wrong(Gable(thickness, 3000, after, (18_700, 19_300, 2650, 3300)), before));
                Assert.Equal("the host is still solid in a part of the outline", probe.Wrong(Gable(thickness, 3000, after, (18_700, 19_290, 2700, 3300)), before));
            }

            // By its middle, too: that one lies on the ridge.
            Assert.Equal(HoleState.Solid, HoleMeasure.Of(Gable(thickness, 3000, noise), HostFrame.Slab(new P3(0, 0, 1)), P(19_000, 3000, 0), HoleMeasure.Anywhere).State);
        }
    }

    [Fact]
    public void ASlabInAShaft_IsCut_OrSaysWhyNot()
    {
        // From a live test: 1200 x 800 at 67000,1000 through three slabs of 152.4 mm.
        List<HostFace> Slab(double top, bool cut)
        {
            List<HostFace> faces = [];
            foreach (var (z, side) in new[] { (top - 152.4, -1), (top, 1) })
            {
                var loops = new List<IReadOnlyList<P3>> { new[] { P(60_000, -8000, z), P(80_000, -8000, z), P(80_000, 9000, z), P(60_000, 9000, z) } };
                if (cut)
                {
                    loops.Add([P(66_400, 600, z), P(67_600, 600, z), P(67_600, 1400, z), P(66_400, 1400, z)]);
                }

                faces.Add(HostFace.Flat(P(0, 0, z), new P3(0, 0, side), loops));
            }

            return faces;
        }

        var shaft = new Hole(string.Empty, HostFrame.Slab(new P3(0, 0, 1)), P(67_000, 1000, 5740.4), false, 1200 * Mm, 800 * Mm);
        var probe = new OutlineProbe([.. shaft.Corners.Select(c => new P3(c.X, c.Y, 0))], HoleMeasure.Anywhere);
        foreach (var top in new[] { 5740.4, 9804.4, 13_868.4 })
        {
            Assert.Null(probe.WhyNotCut(Slab(top, true), 5240.4 * Mm, 13_968.4 * Mm, Unit));
            Assert.Equal("Revit left it solid", probe.WhyNotCut(Slab(top, false), 5240.4 * Mm, 13_968.4 * Mm, Unit));
        }

        Assert.StartsWith("it lies below the shaft", probe.WhyNotCut(Slab(5740.4, false), 5740.4 * Mm, 13_968.4 * Mm, Unit));
        Assert.StartsWith("it lies above the shaft", probe.WhyNotCut(Slab(13_868.4, false), 5740.4 * Mm, 13_800 * Mm, Unit));
    }

    [Fact]
    public void AHoleThatIsThereAlready_IsToldWhenItIsCloserThanTheGap()
    {
        // The new hole is 200 x 200 around 0,0. Old ones, middle and size: 60 mm beside it; 200 mm beside it; over its corner; inside it.
        string Notes(double gap, bool round, params (double X, double Y, double W, double H, bool Round)[] old)
        {
            var hole = new Hole("1", WallFrame, P(0, 0, 0), round, 200 * Mm, 200 * Mm);
            var told = OpeningPlan.NoteHoleBeside(hole, Wall(300, old), gap * Mm, Unit);
            Assert.Equal(told ? 1 : 0, hole.Notes.Count);
            return string.Join("|", hole.Notes);
        }

        Assert.Equal("only 60 mm from a hole that is in the host already, with its middle at [0, 260, 0]; rule.gap is 100 mm", Notes(100, false, (260, 0, 200, 400, false), (-300, 0, 200, 200, false)));
        Assert.Equal("only 60 mm from a hole that is in the host already, with its middle at [0, 260, 0]; rule.gap is 100 mm", Notes(100, true, (260, 0, 200, 200, true)));
        Assert.Equal(string.Empty, Notes(50, false, (260, 0, 200, 400, false)));
        Assert.Equal(string.Empty, Notes(0, false, (260, 0, 200, 400, false)));
        Assert.Equal("overlaps a hole that is in the host already, with its middle at [0, 150, 150]", Notes(0, false, (150, 150, 200, 200, false)));
        Assert.StartsWith("overlaps", Notes(100, false, (20, 0, 50, 50, true)));
        Assert.StartsWith("overlaps", Notes(100, true, (0, 0, 900, 900, false)));
        Assert.Equal(string.Empty, Notes(100, false));
    }

    [Fact]
    public void TheHeightOfAHost_CanBeUnknown()
    {
        var slab = Plate(new P3(0, 0, 1), new P3(1, 0, 0), 200);
        var frame = HostFrame.Slab(new P3(0, 0, 1));
        Assert.Equal(HoleState.Beside, HoleMeasure.Of(slab, frame, P(0, 0, 9000)).State);
        var seen = HoleMeasure.Of(slab, frame, P(0, 0, 9000), HoleMeasure.Anywhere);
        Assert.Equal((HoleState.Solid, 0.0), (seen.State, Math.Round(seen.Middle.Z, 9)));
    }

    [Fact]
    public void EverySlabOfATower_IsSeen_AlsoFarFromTheOrigin()
    {
        P3[] outline = [P(-600, -400, 0), P(600, -400, 0), P(600, 400, 0), P(-600, 400, 0)];
        var probe = new OutlineProbe(outline, HoleMeasure.Anywhere);
        for (var z = -150_000; z <= 600_000; z += 3000)
        {
            HostFace Side(double at, double normal) => HostFace.Flat(P(0, 0, at), new P3(0, 0, normal), [new[] { P(-5000, -3000, at), P(5000, -3000, at), P(5000, 3000, at), P(-5000, 3000, at) }]);
            List<HostFace> slab = [Side(z - 200, -1), Side(z, 1)];
            Assert.True(probe.Meets(slab), "slab at " + z);
            Assert.Equal(12, probe.SolidAround(slab));
            var seen = HoleMeasure.Of(slab, HostFrame.Slab(new P3(0, 0, 1)), P(0, 0, 0), HoleMeasure.Anywhere);
            Assert.Equal((HoleState.Solid, z - 100.0), (seen.State, Math.Round(seen.Middle.Z / Mm, 3)));
        }
    }

    [Theory]
    [InlineData("""{"step":50}""", "rule needs clearance")]
    [InlineData("""{"clearance":50,"shape":"oval"}""", "rule.shape must be one of rect, round")]
    [InlineData("""{"clearance":50,"extend":50}""", "rule has unknown extend; allowed: clearance, step, sizes, gap, shape")]
    public void AWrongRule_IsToldWithTheFix(string json, string expected) => Assert.Contains(expected, string.Join("; ", SleeveRule.Problems(json, "mm", opening: true)));
}
