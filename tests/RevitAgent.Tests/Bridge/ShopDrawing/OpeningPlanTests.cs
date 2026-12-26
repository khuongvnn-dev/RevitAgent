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
        // 30 degrees: 100 / cos + 300 * tan = 115.5 + 173.2
        var run = Pipe(100, P(-866.0254, -500, 0), P(866.0254, 500, 0));
        var hole = Around(run, Wall(), WallFrame, """{"clearance":50}""");
        Assert.Equal((388.675, 200.0), (Math.Round(hole.Width / Mm, 3), Math.Round(hole.Height / Mm, 3)));
        Assert.Contains("slants at 30 degrees", Assert.Single(hole.Notes));
        Assert.Equal(388.675, Around(run, Wall(), WallFrame, """{"clearance":50}""", round: true).Width / Mm, 2);

        // The run stays inside the hole on both faces, with the clearance.
        foreach (var x in new[] { -150.0, 150 })
        {
            var y = x * Math.Tan(Math.PI / 6);
            Assert.Equal(50, (hole.Width / Mm / 2) - Math.Abs(y) - (50 / Math.Cos(Math.PI / 6)), 3);
        }
    }

    [Fact]
    public void AFallOfADrain_IsNoSlant()
    {
        var hole = Around(Pipe(100, P(-1000, 0, 10), P(1000, 0, -10)), Wall(), WallFrame);
        Assert.Equal(("200 x 250 mm", 0), (Size(hole), hole.Notes.Count)); // 3 mm lower on the other side: 203 mm needed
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

    private static List<string> Check(Hole asked, params (double X, double Y, double W, double H, bool Round)[] holes) =>
        HoleMeasure.Of(Wall(300, holes), asked.Frame, asked.Center).Problems(asked, Unit);

    [Fact]
    public void AHoleAsAsked_HasNoProblem()
    {
        Assert.Empty(Check(Asked(400, 200), (100, 50, 400, 200, false)));
        Assert.Empty(Check(Asked(400, 200), (100.6, 50, 400.5, 200, false)));
        Assert.Empty(Check(Asked(200, 200, true), (100, 50, 200, 200, true), (1000, 50, 200, 200, true)));
        var measured = HoleMeasure.Of(Wall(300, (100, 50, 400, 200, false)), WallFrame, P(0, 100, 50));
        Assert.Equal((HoleState.Through, 300.0), (measured.State, Math.Round(measured.Depth / Mm, 6)));
    }

    [Fact]
    public void WhatIsWrongWithAHole_IsToldInNumbers()
    {
        Assert.Equal(["the host is still solid there, 300 mm deep"], Check(Asked(400, 200)));
        Assert.Equal(["the hole measures 380 x 200 mm, asked 400 x 200 mm"], Check(Asked(400, 200), (100, 50, 380, 200, false)));
        Assert.Equal(["its middle is 25 mm beside the place"], Check(Asked(400, 200), (125, 50, 400, 200, false)));
        Assert.Equal(["the hole measures 200 x 200 mm, asked diameter 200 mm"], Check(Asked(200, 200, true), (100, 50, 200, 200, false)));
    }

    [Fact]
    public void AnOpeningOfAnyOutline_IsProbedAtPoints()
    {
        var host = Wall(300, (0, 0, 400, 400, false));
        Assert.True(HoleMeasure.IsFree(host, new P3(1, 0, 0), [P(0, -190, -190), P(0, 190, 190)]));
        Assert.False(HoleMeasure.IsFree(host, new P3(1, 0, 0), [P(0, 0, 0), P(0, 210, 0)]));
        Assert.Equal(HoleState.Beside, HoleMeasure.Of(host, WallFrame, P(0, 9000, 0)).State);
    }

    [Theory]
    [InlineData("""{"step":50}""", "rule needs clearance")]
    [InlineData("""{"clearance":50,"shape":"oval"}""", "rule.shape must be one of rect, round")]
    [InlineData("""{"clearance":50,"extend":50}""", "rule has unknown extend; allowed: clearance, step, sizes, gap, shape")]
    public void AWrongRule_IsToldWithTheFix(string json, string expected) => Assert.Contains(expected, string.Join("; ", SleeveRule.Problems(json, "mm", opening: true)));
}
