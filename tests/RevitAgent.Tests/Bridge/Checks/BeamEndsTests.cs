using RevitAgent.Contracts.Bridge;
using RevitAgent.Contracts.Bridge.Checks;

namespace RevitAgent.Tests.Bridge.Checks;

/// <summary>A beam between two walls of 365 mm: what Revit's automatic join does to its line and to its body, and what the read-back says.</summary>
public class BeamEndsTests
{
    private const double Mm = 1 / 304.8;

    private static readonly P3 From = P(0, 350);
    private static readonly P3 To = P(0, 5650);

    private static P3 P(double x, double y, double z = 5000) => new(x * Mm, y * Mm, z * Mm);

    private static P3[] Body(double from, double to) => [P(-87.5, from, 4900), P(87.5, from, 5100), P(-87.5, to, 4900), P(87.5, to, 5100)];

    private static string Text(double feet) => CheckUnit.Of("mm")!.Text(feet);

    [Fact]
    public void ABodyLongerThanItsLine_IsADifference_ThoughTheLineIsAsAsked()
    {
        var past = BeamEnds.Past(From, To, Body(0, 5650), out var slack)!.Value;
        Assert.Equal(350, past.Start / Mm, 6);
        Assert.Equal(0, past.End / Mm, 6);
        Assert.Equal(0, slack);

        var check = new Comparison("mm");
        check.Point("start", [0, 1], [0, 1]);
        Assert.False(BeamEnds.Body(check, "start", past.Start, slack, isJoined: false));
        Assert.True(BeamEnds.Body(check, "end", past.End, slack, isJoined: false));
        var differs = Assert.Single(check.Differs);
        Assert.Equal("body past the asked start", differs["what"]);
        Assert.Equal(350.0, differs["got"]);
    }

    [Fact]
    public void ABodyThatEndsAtTheFaceOfAColumn_IsNoDifference_ButAFreeEndIs()
    {
        var check = new Comparison("mm");
        Assert.True(BeamEnds.Body(check, "end", -200 * Mm, 0, isJoined: true));
        Assert.False(BeamEnds.Body(check, "end", -200 * Mm, 0, isJoined: false));
        Assert.Equal("body short of the asked end", Assert.Single(check.Differs)["what"]);
    }

    /// <summary>A beam 240 wide along x whose axis goes through the end of the beam of this class: a corner without a column.</summary>
    private static P3[] Crossing(double y) => [P(-120, y - 120, 4600), P(6000, y - 120, 5000), P(-120, y + 120, 4600), P(6000, y + 120, 5000)];

    [Fact]
    public void ACornerOfTwoBeams_MayBeAsLongAsTheOtherIsWide()
    {
        var wide = BeamEnds.Across(To - From, P(6000, 0) - P(0, 0), Crossing(5650));
        Assert.Equal(240, wide / Mm, 6);

        var check = new Comparison("mm");
        Assert.True(BeamEnds.Body(check, "end", 120 * Mm, 0, isJoined: true, corner: wide));
        Assert.Empty(check.Differs);
        Assert.False(BeamEnds.Body(check, "end", 350 * Mm, 0, isJoined: true, corner: wide)); // more than the other beam: a wall drew it out
        Assert.False(BeamEnds.Body(check, "end", 120 * Mm, 0, isJoined: true)); // a wall or a column is joined too
        Assert.Equal(
            "its end runs 120 mm past the asked point, over the width of structural framing 7, which it meets in a corner: no difference.",
            BeamEnds.AtCorner("end", 120 * Mm, ["structural framing 7"], Text));
    }

    [Theory]
    [InlineData(0, 6000, null, null, 240)] // an L corner
    [InlineData(6000, 0, null, null, 240)] // the other way round
    [InlineData(-120, 6000, null, null, 240)] // the line of the other one was drawn to the outer face
    [InlineData(-3000, 3000, null, null, 0)] // a T joint: the other one passes
    [InlineData(300, 6000, null, null, 0)] // it ends too far away
    [InlineData(0, 6000, 0, -6000, 0)] // a T joint: the girder is two pieces that meet there
    [InlineData(0, 6000, 0, 4000, 240)] // both go the same way
    public void OnlyWhereTheOtherBeamEndsToo_IsACorner(double from, double to, int? from2, int? to2, double corner)
    {
        static (P3, P3, IReadOnlyCollection<P3>) Beam(double a, double b) =>
            (P(a, 5650), P(b, 5650), [P(a, 5530), P(a, 5770), P(b, 5530), P(b, 5770)]);
        List<(P3 From, P3 To, IReadOnlyCollection<P3> Corners)> others = [Beam(from, to)];
        if (from2 is { } a && to2 is { } b)
        {
            others.Add(Beam(a, b));
        }

        Assert.Equal(corner, BeamEnds.Corner(To, To - From, others) / Mm, 6);
    }

    [Fact]
    public void ABeamThatGoesOnInTheSameLine_IsNoCorner() =>
        Assert.Equal(0, BeamEnds.Corner(To, To - From, [(To, P(0, 9000), Body(5650, 9000)), (P(0, 5650), P(6000, 5650), Crossing(5650))]));

    [Fact]
    public void AnotherBeam_IsWiderAtAnAngle_AndHasNoWidthInTheSameLine()
    {
        var way = new P3(1, 1, 0).Unit();
        var side = new P3(-1, 1, 0).Unit();
        P3[] body = [side * (100 * Mm), side * (-100 * Mm), (way * 10) + (side * (100 * Mm)), (way * 10) + (side * (-100 * Mm))];
        Assert.Equal(200 * Math.Sqrt(2), BeamEnds.Across(To - From, way, body) / Mm, 6);
        Assert.Equal(0, BeamEnds.Across(To - From, From - To, Body(5650, 9000)));
        Assert.Equal(0, BeamEnds.Across(To - From, way, []));
    }

    [Fact]
    public void ASteelBeamCutBackAtTheFlangeOfAColumn_IsNoDifference_ButAShorterOneIs()
    {
        P3[] column = [P(-150, 5500, 0), P(150, 5500, 5000), P(-150, 5800, 0), P(150, 5800, 5000)]; // 300 x 300, its axis at the end of the beam
        var held = BeamEnds.HeldByColumn(To, To - From, column);
        Assert.Equal(150 + 25.4, held / Mm, 6);
        Assert.Equal(0, BeamEnds.HeldByColumn(To, To - From, []));
        Assert.Equal(0, BeamEnds.HeldByColumn(From, To - From, column)); // it stands past the end and holds nothing back

        var check = new Comparison("mm");
        Assert.True(BeamEnds.Body(check, "end", -162.7 * Mm, 0, isJoined: false, held: held));
        Assert.Empty(check.Differs);
        Assert.False(BeamEnds.Body(check, "end", -400 * Mm, 0, isJoined: false, held: held));
    }

    [Fact]
    public void ABeamHoldsAnEnd_OnlyWhenTheEndLiesInIt()
    {
        var (beam, girder) = (To - From, P(6000, 0) - P(0, 0));
        Assert.Equal(240 + 25.4, BeamEnds.HeldByBeam(To, beam, girder, Crossing(5650)) / Mm, 6);
        Assert.Equal(0, BeamEnds.HeldByBeam(To, beam, girder, Crossing(5900))); // beside it
        Assert.Equal(0, BeamEnds.HeldByBeam(P(7000, 5650), beam, girder, Crossing(5650))); // past its end
    }

    [Fact]
    public void TheUprightCutOfASlopingBeam_IsNoDifference()
    {
        // 45 degrees, 200 mm deep: cut upright at both ends the upper edge starts 100 mm before the line and the lower one ends 100 mm past it.
        var (from, to) = (new P3(0, 0, 0), new P3(1000 * Mm, 0, 1000 * Mm));
        var half = 100 * Math.Sqrt(2);
        P3[] body = [new(0, 0, half * Mm), new(0, 0, -half * Mm), new(1000 * Mm, 0, (1000 + half) * Mm), new(1000 * Mm, 0, (1000 - half) * Mm)];
        var past = BeamEnds.Past(from, to, body, out var slack)!.Value;
        Assert.Equal(100, past.Start / Mm, 6);
        Assert.Equal(200, slack / Mm, 6);
        Assert.True(BeamEnds.Body(new Comparison("mm"), "start", past.Start, slack, isJoined: false));
    }

    [Fact]
    public void WithoutABody_NothingIsMeasured() => Assert.Null(BeamEnds.Past(From, To, [], out _));

    [Fact]
    public void Longer_IsTheWayOutward()
    {
        Assert.Equal(167.5, BeamEnds.Longer(From, To, P(0, 182.5)) / Mm, 6);
        Assert.Equal(167.5, BeamEnds.Longer(To, From, P(0, 5817.5)) / Mm, 6);
        Assert.Equal(-50, BeamEnds.Longer(From, To, P(0, 400)) / Mm, 6);
    }

    [Fact]
    public void Why_NamesTheWallTheWayAndTheWayOut()
    {
        Assert.Equal(
            "Revit joined this end to wall 12; the end of its line moved by 167.5 mm outward; its body reaches 350 mm past the asked end. \"join\": false keeps the asked ends.",
            BeamEnds.Why(167.5 * Mm, 350 * Mm, ["wall 12"], null, false, Text));
        Assert.Equal(
            "this end lies in wall 12, and Revit joined it to that; its body reaches 350 mm past the asked end. \"join\": false keeps the asked ends.",
            BeamEnds.Why(0, 350 * Mm, [], "wall 12", false, Text));
        Assert.Equal("this end lies in wall 12; its body reaches 350 mm past the asked end, although its join is off.", BeamEnds.Why(0, 350 * Mm, [], "wall 12", true, Text));
        Assert.Null(BeamEnds.Why(0, 350 * Mm, [], null, false, Text)); // nothing known: nothing claimed
    }
}
