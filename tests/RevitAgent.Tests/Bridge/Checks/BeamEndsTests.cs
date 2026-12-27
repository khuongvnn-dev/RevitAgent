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
