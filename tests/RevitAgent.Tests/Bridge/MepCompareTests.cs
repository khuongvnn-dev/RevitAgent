using RevitAgent.Contracts.Bridge;
using RevitAgent.Contracts.Bridge.Mep;
using RevitAgent.Contracts.Bridge.Wire;

namespace RevitAgent.Tests.Bridge;

/// <summary>
/// What a joint does to a run on purpose and what is a difference: a route of pipes read back from the model beside the route that was asked.
/// </summary>
public class MepCompareTests
{
    private const double Mm = 1 / 304.8; // feet
    private const double Tolerance = 10 * Mm;
    private static readonly MepUnits Units = new("mm");

    /// <summary>4 m to the east, then 3 m to the north.</summary>
    private static readonly Vec[] Corner = [P(0, 0, 3000), P(4000, 0, 3000), P(4000, 3000, 3000)];

    [Fact]
    public void AnElbow_TakesAPieceOffBothRuns()
    {
        var asked = new MepAsked(Corner, null, 0);

        Assert.Empty(Differs(asked, 0, Run(1, P(0, 0, 3000), P(3848, 0, 3000), endJoined: true)));
        Assert.Empty(Differs(asked, 1, Run(2, P(4000, 152, 3000), P(4000, 3000, 3000), startJoined: true)));
    }

    [Fact]
    public void AnOpenEnd_StandsWhereItWasAsked()
    {
        var asked = new MepAsked(Corner, null, 0);

        var free = Assert.Single(Differs(asked, 0, Run(1, P(60, 0, 3000), P(3848, 0, 3000), endJoined: true)));
        Assert.Equal(("start", 60.0), (free["what"], free["off_by"]));

        // A corner without an elbow keeps both ends at the corner; a run that is shorter there lost something.
        Assert.Empty(Differs(asked, 0, Run(1, P(0, 0, 3000), P(4000, 0, 3000))));
        Assert.Equal("end", Assert.Single(Differs(asked, 0, Run(1, P(0, 0, 3000), P(3848, 0, 3000))))["what"]);
    }

    [Fact]
    public void ARunBesideItsLine_OrBeyondItsCorner_Differs()
    {
        var asked = new MepAsked(Corner, null, 0);

        var beside = Assert.Single(Differs(asked, 0, Run(1, P(0, 0, 3000), P(3848, 0, 3030), endJoined: true)));
        Assert.Equal(("end (beside its line)", 30.0), (beside["what"], beside["off_by"]));
        Assert.Contains("tolerance", (string)beside["because"]!);

        Assert.Equal("end", Assert.Single(Differs(asked, 0, Run(1, P(0, 0, 3000), P(4050, 0, 3000), endJoined: true)))["what"]);
    }

    [Fact]
    public void ATeeOrAValve_BreaksARun_AndThePiecesTogetherAreTheSegment()
    {
        var asked = new MepAsked([P(0, 0, 3000), P(6000, 0, 3000)], [MepProfile.Round(100 * Mm)], 0);

        // Revit may keep the back piece under the old id, and a piece with its ends the other way round.
        Assert.Empty(Differs(
            asked,
            0,
            Run(1, P(4100, 0, 3000), P(6000, 0, 3000), startJoined: true),
            Run(8, P(0, 0, 3000), P(1900, 0, 3000), endJoined: true),
            Run(9, P(3900, 0, 3000), P(2100, 0, 3000), startJoined: true, endJoined: true)));
    }

    [Fact]
    public void ABreakThatIsNotJoined_AndAPieceBesideTheLine_Differ()
    {
        var asked = new MepAsked([P(0, 0, 3000), P(6000, 0, 3000)], null, 0);

        var open = Assert.Single(Differs(asked, 0, Run(1, P(0, 0, 3000), P(1900, 0, 3000)), Run(8, P(2100, 0, 3000), P(6000, 0, 3000), startJoined: true)));
        Assert.Equal(("end, where the run was broken", "open"), (open["what"], open["got"]));

        var moved = Assert.Single(Differs(asked, 0, Run(1, P(0, 0, 3000), P(1900, 0, 3000), endJoined: true), Run(8, P(2100, 25, 3000), P(6000, 0, 3000), startJoined: true)));
        Assert.Equal(("start (beside its line)", 25.0), (moved["what"], moved["off_by"]));
    }

    [Theory]
    [InlineData(8, 0)] // longer, to the connector
    [InlineData(-120, 0)] // shorter: a transition or the fitting of the equipment stands there
    [InlineData(0, 8)] // to its side
    public void AnEndThatWentToEquipment_WithinTheTolerance_IsAsAsked(double along, double aside)
    {
        var asked = new MepAsked([P(0, 0, 3000), P(4000, 0, 3000)], null, 0);

        Assert.Empty(Differs(asked, 0, Run(1, P(0, 0, 3000), P(4000 + along, aside, 3000), endJoined: true)));
    }

    [Fact]
    public void AnEndThatWentFartherThanTheTolerance_Differs_UnlessTheCallAllowedIt()
    {
        var asked = new MepAsked([P(0, 0, 3000), P(4000, 0, 3000)], null, 0);
        var run = Run(1, P(0, 0, 3000), P(4025, 0, 3000), endJoined: true);

        Assert.Equal(("end", 25.0), (Differs(asked, 0, run)[0]["what"], Differs(asked, 0, run)[0]["off_by"]));
        Assert.Empty(Differs(asked, 0, 30 * Mm, run));
    }

    [Fact]
    public void ARunThatMovedWithItsJoinedEnd_SaysSoAtTheFreeOne()
    {
        var asked = new MepAsked([P(0, 0, 3000), P(4000, 0, 3000)], null, 0);

        var free = Assert.Single(Differs(asked, 0, Run(1, P(0, 8, 3000), P(4000, 8, 3000), endJoined: true)));
        Assert.Equal(("start", 8.0), (free["what"], free["off_by"]));
        Assert.Contains("moved with its other end", (string)free["because"]!);
    }

    [Fact]
    public void TheSize_IsComparedPerSegment()
    {
        var asked = new MepAsked(Corner, [MepProfile.Round(100 * Mm), MepProfile.Round(80 * Mm)], 0);

        Assert.Empty(Differs(asked, 1, Run(2, P(4000, 100, 3000), P(4000, 3000, 3000), startJoined: true, size: 80)));
        var wrong = Assert.Single(Differs(asked, 1, Run(2, P(4000, 100, 3000), P(4000, 3000, 3000), startJoined: true, size: 100)));
        Assert.Equal(("size", "80 mm", "100 mm"), (wrong["what"], wrong["asked"], wrong["got"]));
    }

    [Fact]
    public void ThePieceAtAnElbowOfTwoSizes_HasTheSizeOfTheElbow()
    {
        var asked = new MepAsked(Corner, [MepProfile.Round(100 * Mm), MepProfile.Round(80 * Mm)], 0);
        MepPiece Rest(double size) => Run(2, P(4000, 400, 3000), P(4000, 3000, 3000), startJoined: true, size: size);
        MepPiece AtElbow(double size) => Run(7, P(4000, 150, 3000), P(4000, 250, 3000), startJoined: true, endJoined: true, size: size);

        Assert.Empty(Differs(asked, 1, AtElbow(100), Rest(80)));
        Assert.Equal("size", Assert.Single(Differs(asked, 1, AtElbow(125), Rest(80)))["what"]); // the size of neither
        Assert.Equal(2, Differs(asked, 1, AtElbow(100), Rest(100)).Count); // then no piece has what was asked
    }

    [Fact]
    public void WidthAndHeight_AreASizeToo()
    {
        var asked = new MepAsked([P(0, 0, 3000), P(4000, 0, 3000)], [MepProfile.Rectangular(400 * Mm, 200 * Mm)], 0);
        var check = new Comparison("mm");
        MepCompare.Segment(asked, 0, [new MepPiece(1, P(0, 0, 3000), P(4000, 0, 3000), false, false, MepProfile.Rectangular(200 * Mm, 400 * Mm))], Tolerance, true, Units, _ => check);

        Assert.Equal("200 x 400 mm", Assert.Single(check.Differs)["got"]);
    }

    [Fact]
    public void ASlope_IsComparedOnEverySegmentThatIsNotARiser()
    {
        var points = MepRoute.Fall([P(0, 0, 3000), P(4000, 0, 3000), P(4000, 0, 1000), P(4000, 3000, 1000)], 1);
        var asked = new MepAsked(points, null, 1);

        Assert.Empty(Differs(asked, 0, Run(1, P(0, 0, 3000), P(3900, 0, 2961), endJoined: true)));
        Assert.Empty(Differs(asked, 1, Run(2, P(4000, 0, 2860), P(4000, 0, 1060), startJoined: true, endJoined: true)));
        Assert.Empty(Differs(asked, 2, Run(3, P(4000, 3000, 930), P(4000, 100, 959), endJoined: true)));

        // Within the tolerance of its place, but the fall is another one now.
        var flat = Assert.Single(Differs(asked, 2, Run(3, P(4000, 100, 959), P(4000, 3000, 938), startJoined: true, endJoined: true)));
        Assert.Equal(("slope", 1.0, "%"), (flat["what"], flat["asked"], flat["unit"]));
        Assert.Equal(21 / 2900.0 * 100, (double)flat["got"]!, 5);
        Assert.Contains("connected to", (string)flat["because"]!);
    }

    [Fact]
    public void ARouteThatClosesARing_HasJointsAtItsFirstPointToo()
    {
        Vec[] ring = [P(0, 0, 0), P(4000, 0, 0), P(4000, 3000, 0), P(0, 0, 0)];
        var asked = new MepAsked(ring, [MepProfile.Round(100 * Mm), MepProfile.Round(100 * Mm), MepProfile.Round(80 * Mm)], 0);

        // The first segment meets the last one, which is smaller: here Revit gave the piece at that corner the smaller size.
        Assert.Empty(Differs(asked, 0, Run(1, P(150, 0, 0), P(400, 0, 0), true, true, 80), Run(5, P(500, 0, 0), P(3900, 0, 0), true, true, 100)));
    }

    [Fact]
    public void ARunWithItsHeightInSet_IsComparedInPlan()
    {
        var asked = new MepAsked(Corner, [MepProfile.Round(100 * Mm), MepProfile.Round(100 * Mm)], 1);

        // Lower than the points and with another fall: 'set' said so.
        Assert.Empty(DiffersInPlan(asked, 0, Run(1, P(0, 0, 2500), P(3848, 0, 2400), endJoined: true)));
        Assert.Equal("size", Assert.Single(DiffersInPlan(asked, 0, Run(1, P(0, 0, 2500), P(4000, 0, 2500), size: 80)))["what"]);

        var free = Assert.Single(DiffersInPlan(asked, 0, Run(1, P(60, 0, 2500), P(3848, 0, 2500), endJoined: true)));
        Assert.Equal(("start", 60.0), (free["what"], free["off_by"]));
        Assert.Equal([0.0, 0.0], (List<object?>)free["asked"]!); // no height: nobody asked for the one of the points

        var beside = Assert.Single(DiffersInPlan(asked, 1, Run(2, P(4030, 152, 2500), P(4000, 3000, 2500), startJoined: true)));
        Assert.Equal(("start (beside its line)", 30.0), (beside["what"], beside["off_by"]));
    }

    [Fact]
    public void ARiserWithItsHeightInSet_IsAPointInPlan()
    {
        var asked = new MepAsked([P(0, 0, 0), P(0, 0, 3000)], null, 0);

        Assert.Empty(DiffersInPlan(asked, 0, Run(8, P(0, 0, 3500), P(0, 0, 2200), endJoined: true), Run(1, P(0, 0, 500), P(0, 0, 2000), endJoined: true)));
        Assert.Equal(2, DiffersInPlan(asked, 0, Run(1, P(40, 0, 500), P(40, 0, 3500), endJoined: true)).Count);
    }

    private static Vec P(double x, double y, double z) => new(x * Mm, y * Mm, z * Mm);

    private static MepPiece Run(long id, Vec start, Vec end, bool startJoined = false, bool endJoined = false, double size = 100) =>
        new(id, start, end, startJoined, endJoined, MepProfile.Round(size * Mm));

    private static List<WireObject> Differs(MepAsked asked, int segment, params MepPiece[] pieces) => Differs(asked, segment, Tolerance, pieces);

    private static List<WireObject> Differs(MepAsked asked, int segment, double tolerance, params MepPiece[] pieces) => Differs(asked, segment, tolerance, true, pieces);

    private static List<WireObject> DiffersInPlan(MepAsked asked, int segment, params MepPiece[] pieces) => Differs(asked, segment, Tolerance, false, pieces);

    private static List<WireObject> Differs(MepAsked asked, int segment, double tolerance, bool heights, MepPiece[] pieces)
    {
        var checks = pieces.ToDictionary(p => p.Id, _ => new Comparison("mm"));
        MepCompare.Segment(asked, segment, pieces, tolerance, heights, Units, id => checks[id]);
        Assert.All(checks.Values, c => Assert.True(c.Count > 0));
        return checks.Values.SelectMany(c => c.Differs).ToList();
    }
}
