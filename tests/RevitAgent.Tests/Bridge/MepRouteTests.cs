using RevitAgent.Contracts.Bridge.Mep;
using RevitAgent.Contracts.Bridge.Wire;

namespace RevitAgent.Tests.Bridge;

/// <summary>What Revit is told about a pipe or duct route, an in-line part, a size and a type, worked out without Revit.</summary>
public class MepRouteTests
{
    private const double Mm = 1 / 304.8; // feet
    private static readonly MepUnits Units = new("mm");

    // ---- slope ----

    [Theory]
    [InlineData("1", 1.0)]
    [InlineData("-2.5", -2.5)]
    [InlineData("\"1%\"", 1.0)]
    [InlineData("\"0.5 %\"", 0.5)]
    [InlineData("\"1:50\"", 2.0)]
    [InlineData("\"1/100\"", 1.0)]
    [InlineData("\"-1:100\"", -1.0)]
    [InlineData("0", 0.0)]
    [InlineData("null", null)]
    public void ASlope_IsAPercentage_OrARatio(string json, double? percent) => Assert.Equal(percent, MepRoute.Percent(WireJson.Parse(json)));

    [Theory]
    [InlineData("0.01", "For a fall of 1 in 100 pass 1")] // a ratio given as a plain number
    [InlineData("150", "steeper than 100 %")]
    [InlineData("\"1:0\"", "steeper than 100 %")]
    [InlineData("\"steep\"", "its fall in percent")]
    public void AnImpossibleSlope_IsRefused(string json, string expected) =>
        Assert.Contains(expected, Assert.Throws<FormatException>(() => MepRoute.Percent(WireJson.Parse(json))).Message);

    [Fact]
    public void ASlope_LowersEveryPointByItsWayInPlan_AndRisersKeepTheirHeight()
    {
        var points = new[] { P(0, 0, 3000), P(10000, 0, 3000), P(10000, 0, 1000), P(10000, 5000, 1000) };
        AssertHeights([3000, 2900, 900, 850], MepRoute.Fall(points, 1));
        AssertHeights([3000, 3100, 1100, 1150], MepRoute.Fall(points, -1)); // the last point is the high one
        AssertHeights([3000, 3000, 1000, 1000], MepRoute.Fall(points, 0));
    }

    [Fact]
    public void ASlope_OnPointsThatSlopeAlready_IsRefused() =>
        Assert.Contains("points[0] and points[1] have different z", Assert.Throws<FormatException>(() => MepRoute.Fall([P(0, 0, 3000), P(10000, 0, 2900)], 1)).Message);

    // ---- sizes and corners ----

    [Fact]
    public void Sizes_AreDiametersOrWidthsAndHeights_OnePerSegment()
    {
        var round = MepRoute.Sizes(WireJson.Parse("[100, [80], \"65\"]"), 3, Mm);
        Assert.Equal(["100 mm", "80 mm", "65 mm"], round.Select(s => s.Text(Units)));
        Assert.All(round, s => Assert.Equal(MepProfile.RoundShape, s.Shape));
        Assert.Equal(["400 x 200 mm", "300 x 200 mm"], MepRoute.Sizes(WireJson.Parse("[[400,200],[300,200]]"), 2, Mm).Select(s => s.Text(Units)));
    }

    [Theory]
    [InlineData("[100]", "3 points make 2 segment(s), got 1 entries")]
    [InlineData("100", "3 points make 2 segment(s), got 1 entries")]
    [InlineData("[100, [300, 200]]", "one route has one shape")]
    [InlineData("[100, [1, 2, 3]]", "sizes[1] must be a diameter or [width, height]")]
    [InlineData("[100, 0]", "numbers above 0")]
    [InlineData("[100, \"DN80\"]", "sizes[1] must be a diameter")]
    [InlineData("[100, null]", "sizes[1] must be a diameter")]
    public void WrongSizes_AreRefused(string json, string expected) =>
        Assert.Contains(expected, Assert.Throws<FormatException>(() => MepRoute.Sizes(WireJson.Parse(json), 2, Mm)).Message);

    [Fact]
    public void APointOnAStraightRun_IsNoCorner_UnlessTheSizeChangesThere()
    {
        var points = new[] { P(0, 0, 0), P(1000, 0, 0), P(2000, 0.5, 0), P(3000, 0, 0), P(3000, 2000, 0) };
        Assert.Equal([0, 3, 4], MepRoute.Corners(points, null));
        MepProfile S(double d) => MepProfile.Round(d * Mm);
        Assert.Equal([0, 3, 4], MepRoute.Corners(points, [S(100), S(100), S(100), S(80)]));
        Assert.Equal([0, 2, 3, 4], MepRoute.Corners(points, [S(100), S(100), S(80), S(80)]));
        Assert.Equal([0, 1], MepRoute.Corners([P(0, 0, 0), P(0, 0, 2000)], null));
    }

    // ---- in-line parts ----

    [Fact]
    public void TheTwoConnectorsInLine_AreFound_AlsoOfAThreeWayValve()
    {
        var pair = MepInline.Pair([End(0, 80, 0, 0, 1, 0), End(-90, 0, 0, -1, 0, 0), End(90, 0, 0, 1, 0, 0)]);
        Assert.Equal((-90.0, 90.0), (Math.Round(pair!.Value.First.At.X / Mm), Math.Round(pair.Value.Second.At.X / Mm)));
        Assert.Null(MepInline.Pair([End(0, 80, 0, 0, 1, 0), End(90, 0, 0, 1, 0, 0)])); // an angle valve
        Assert.Null(MepInline.Pair([End(-90, 0, 0, -1, 0, 0), End(90, 25, 0, 1, 0, 0)])); // parallel, but not one line
        Assert.Null(MepInline.Pair([]));
    }

    [Theory]
    [InlineData(1, 0, 0, 0, 1, 0, 90, 0, 0, 1)]
    [InlineData(1, 0, 0, 1, 0, 0, 0, 0, 0, 1)]
    [InlineData(1, 0, 0, -1, 0, 0, 180, 0, 0, 1)] // turned around the vertical, so the handle stays on top
    [InlineData(1, 0, 0, 0, 0, 1, 90, 0, -1, 0)] // into a riser
    [InlineData(0, 0, 1, 0, 0, -1, 180, 1, 0, 0)]
    public void APart_IsTurnedAlongTheRun(double ax, double ay, double az, double bx, double by, double bz, double degrees, double x, double y, double z)
    {
        var (axis, angle) = MepInline.Turn(new Vec(ax, ay, az), new Vec(bx, by, bz));
        Assert.Equal(degrees, angle * 180 / Math.PI, 6);
        AssertVec(x, y, z, axis);
        AssertVec(bx, by, bz, Rotate(new Vec(ax, ay, az), axis, angle));
    }

    [Fact]
    public void ATurn_BringsAnyDirectionOntoAnyOther()
    {
        var directions = new[] { new Vec(1, 0, 0), new Vec(-0.6, 0.8, 0), new Vec(0.5, 0.5, 0.01), new Vec(0, 0, -1), new Vec(1, 2, -3) };
        foreach (var from in directions)
        {
            foreach (var to in directions)
            {
                var (axis, angle) = MepInline.Turn(from, to);
                Assert.True(Rotate(from.Unit, axis, angle).To(to.Unit) < 1e-9);
            }
        }
    }

    [Theory]
    [InlineData(0, 1, 90)]
    [InlineData(1, 0, 0)]
    [InlineData(-1, 0, 0)] // the same rectangle
    [InlineData(1, -1, -45)]
    [InlineData(-1, 1, -45)]
    public void ARectangularPart_TurnsItsWidthOntoTheWidthOfTheDuct(double x, double y, double degrees) =>
        Assert.Equal(degrees, MepInline.Twist(new Vec(1, 0, 0), new Vec(x, y, 0), new Vec(0, 0, 1)) * 180 / Math.PI, 6);

    [Fact]
    public void APointBesideARun_IsProjectedOntoIt()
    {
        var (along, beside) = MepInline.Project(P(0, 0, 3000), P(6000, 0, 3000), P(2000, 40, 3030), true)!.Value;
        Assert.Equal((2000.0, 50.0), (Math.Round(along / Mm, 3), Math.Round(beside / Mm, 3)));
        (along, beside) = MepInline.Project(P(0, 0, 3000), P(6000, 0, 3000), P(2000, 40, 0), false)!.Value; // no height given
        Assert.Equal((2000.0, 40.0), (Math.Round(along / Mm, 3), Math.Round(beside / Mm, 3)));
        (along, beside) = MepInline.Project(P(0, 0, 3000), P(6000, 0, 3000), P(6500, 0, 3000), true)!.Value; // beyond the end
        Assert.Equal((6000.0, 500.0), (Math.Round(along / Mm, 3), Math.Round(beside / Mm, 3)));
        (along, _) = MepInline.Project(P(0, 0, 0), P(3000, 0, 3000), P(1500, 0, 0), false)!.Value; // a sloped run in plan
        Assert.Equal(1500 * Math.Sqrt(2), along / Mm, 3);
        Assert.Null(MepInline.Project(P(0, 0, 0), P(0, 0, 3000), P(0, 0, 0), false)); // a riser needs a height
    }

    [Fact]
    public void APartThatDoesNotFit_IsToldWhereItWould()
    {
        Assert.Null(MepInline.NoRoom("Valve", 2000 * Mm, 1000 * Mm, 100 * Mm, 130 * Mm, Units));
        Assert.Contains("must be 105 mm to 1865 mm from the start of the run; it is at 60 mm", MepInline.NoRoom("Valve", 2000 * Mm, 60 * Mm, 100 * Mm, 130 * Mm, Units));
        Assert.Contains("Valve is 230 mm long, the run only 200 mm", MepInline.NoRoom("Valve", 200 * Mm, 100 * Mm, 100 * Mm, 130 * Mm, Units));
    }

    // ---- sizes of a catalogue ----

    [Fact]
    public void ASizeThatNoCatalogueHas_IsRefused_WithTheNearestOnes()
    {
        var valid = new[] { 50, 15, 20, 25, 32, 40 }.Select(d => d * Mm).ToList();
        Assert.Equal(
            "pipe size 37 mm is not in segment 'Copper'. Nearest: 32 mm and 40 mm. All: 15, 20, 25, 32, 40, 50. To use it all the same pass any_size true.",
            MepSizes.Problem("pipe size", 37 * Mm, "segment 'Copper'", valid, Units));
        Assert.Null(MepSizes.Problem("pipe size", 40 * Mm, "segment 'Copper'", valid, Units));
        Assert.Null(MepSizes.Problem("pipe size", 40.04 * Mm, "segment 'Copper'", valid, Units));
        Assert.Contains("Nearest: 50 mm.", MepSizes.Problem("pipe size", 900 * Mm, "segment 'Copper'", valid, Units));
        Assert.Contains("Nearest: 15 mm.", MepSizes.Problem("pipe size", 6 * Mm, "segment 'Copper'", valid, Units));
        Assert.Null(MepSizes.Problem("pipe size", 37 * Mm, "segment 'Copper'", [], Units)); // nothing to compare with
    }

    [Fact]
    public void AMetricSizeInAnInchCatalogue_IsAnsweredWithTheInchSizes() =>
        Assert.Contains("Nearest: 38.1 mm and 50.8 mm", MepSizes.Problem("pipe size", 40 * Mm, "segment 'Steel'", [1.25 / 12, 1.5 / 12, 2.0 / 12], Units));

    [Fact]
    public void ALongCatalogue_IsCut() =>
        Assert.Contains("(+20 more)", MepSizes.Problem("duct width", 101 * Mm, "the duct sizes", Enumerable.Range(1, 50).Select(i => i * 50 * Mm), Units));

    // ---- routing preferences ----

    [Fact]
    public void TheWordsOfRouting_AreChecked()
    {
        Assert.Null(MepRouting.Problem(["segment", "Tee", "takeoff", "cap"]));
        Assert.Contains("unknown bend, valve; it is {part: type name or id} with the parts segment, elbow, tee, takeoff, cross, transition, union, cap", MepRouting.Problem(["elbow", "bend", "valve"]));
        Assert.Contains("is empty", MepRouting.Problem([]));
        Assert.Contains("Wye", MepRouting.Find("tee")!.PartTypes);
        Assert.Equal(MepRouting.Find("tee")!.Group, MepRouting.Find("takeoff")!.Group); // one list of junctions, told apart by their part type
    }

    [Fact]
    public void AMissingFitting_IsAnsweredWithWhatToLoadOrSet()
    {
        var nothing = MepRouting.Advice("tee", 90, "Standard", [], [], "failed to insert tee.");
        Assert.StartsWith("failed to insert tee. Type 'Standard' has no tee in its routing preferences, and the model has no family for one", nothing);
        Assert.Contains("family_search", nothing);

        var loaded = MepRouting.Advice("tee", 90, "Standard", [], ["Tee - Generic: Standard", "Tee - PVC: DWV"], "failed to insert tee.");
        Assert.Contains("kind mep_type with type 'Standard', a name and routing {\"tee\": \"Tee - Generic: Standard\"} (loaded: 'Tee - Generic: Standard', 'Tee - PVC: DWV')", loaded);
        Assert.DoesNotContain("family_search", loaded);
    }

    [Fact]
    public void AFittingThatDoesNotTakeTheAngle_IsAnsweredWithTheAngle()
    {
        var text = MepRouting.Advice("tee", 45, "Standard", ["Tee - Generic: Standard"], ["Tee - Generic: Standard", "Wye - PVC: DWV"], "failed to insert tee");
        Assert.Contains("the angle here is 45 degrees, and many families take only 90", text);
        Assert.Contains("Also loaded: 'Wye - PVC: DWV'", text);
        Assert.DoesNotContain("the angle here", MepRouting.Advice("tee", 90, "Standard", ["Tee"], ["Tee"], "x"));
        Assert.Contains("sharper than most elbows go", MepRouting.Advice("elbow", 120, "Standard", ["Elbow"], ["Elbow"], "x"));
        Assert.DoesNotContain("the angle here", MepRouting.Advice("elbow", 45, "Standard", ["Elbow"], ["Elbow"], "x"));
        Assert.Equal("x.", MepRouting.Advice("connection", 0, "Standard", [], [], "x"));
    }

    // ---- report ----

    [Fact]
    public void TheReport_HasARowPerItem_InTheUnitsOfTheCall()
    {
        var report = new MepReport();
        report.Fittings.Add(new MepMade(12, "Tee: Standard", "Tee") { Joins = { 1, 2, 3 } });
        report.Direct.Add((3, 9));
        report.Open.Add(End(6000, 0, 3000, 1, 0, 0));
        Assert.Equal(
            """[{"item":2,"fittings":[{"id":12,"type":"Tee: Standard","part":"Tee","joins":[1,2,3]}],"joined_without_fitting":[[3,9]],"open_ends":[{"element":1,"at":[6000,0,3000],"direction":[1,0,0],"size":"100 mm"}]}]""",
            WireJson.Serialize(MepReport.Wire([(1, new MepReport()), (2, report)], Units)));
    }

    [Fact]
    public void ALongReport_IsCut_AndSaysSo()
    {
        var report = new MepReport();
        report.Open.AddRange(Enumerable.Range(0, 500).Select(i => End(i, 0, 0, 1, 0, 0)));
        var row = (WireObject)MepReport.Wire([(0, report)], Units).Single()!;
        Assert.Equal(MepReport.MaxRows, ((List<object?>)row["open_ends"]!).Count);
        Assert.Equal(500, row["open_ends_in_all"]);
    }

    [Fact]
    public void Lengths_AreRoundedToATenthOfAMillimetre()
    {
        Assert.Equal("[2500, 0, -12.3]", Units.Point(P(2499.99999, -0.0001, -12.345)));
        Assert.Equal("3.2808 ft", new MepUnits(null).Num(1000 * Mm));
        Assert.Equal("1 m", new MepUnits("m").Num(1000 * Mm));
    }

    // ---- helpers ----

    private static Vec P(double x, double y, double z) => new(x * Mm, y * Mm, z * Mm);

    private static MepEnd End(double x, double y, double z, double dx, double dy, double dz) => new(1, P(x, y, z), new Vec(dx, dy, dz), MepProfile.Round(100 * Mm), false);

    // ---- risers ----

    /// <summary>r is a vertical segment, h one that is not; two r side by side are a riser that changes its size on the way.</summary>
    [Theory]
    [InlineData("hrh", 1, 0)] // the bend before it
    [InlineData("rh", 0, 1)] // a riser at the start has only one after it
    [InlineData("hrrh", 1, 0)]
    [InlineData("hrrh", 2, 0)] // not the riser below it, which has no bend
    [InlineData("rrh", 0, 2)]
    [InlineData("rrh", 1, 2)]
    [InlineData("hrhr", 3, 2)]
    [InlineData("rr", 0, -1)]
    [InlineData("rr", 1, -1)]
    public void EveryPieceOfARiser_TurnsByTheBendAtItsEnd(string route, int riser, int bend) =>
        Assert.Equal(bend, MepRoute.BendOf(route.Select(s => s == 'r').ToList(), riser));

    /// <summary>Rodrigues' formula: what Revit's RotateElement does to a direction.</summary>
    private static Vec Rotate(Vec v, Vec axis, double angle) =>
        (v * Math.Cos(angle)) + (axis.Cross(v) * Math.Sin(angle)) + (axis * (axis.Dot(v) * (1 - Math.Cos(angle))));

    private static void AssertHeights(double[] expected, List<Vec> points) => Assert.Equal(expected, points.Select(p => Math.Round(p.Z / Mm, 6)));

    private static void AssertVec(double x, double y, double z, Vec v) => Assert.True(v.To(new Vec(x, y, z)) < 1e-9, MepJoints.Direction(v));
}
