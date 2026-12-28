using RevitAgent.Contracts.Bridge;
using RevitAgent.Contracts.Bridge.Checks;

namespace RevitAgent.Tests.Bridge.Checks;

/// <summary>
/// A gable of 6 m between two strips of 175 mm. Revit joined its ends to them, drew the ends to the middle lines of the strips and moved the whole outline
/// 87.5 mm along: a gap under one slope of the roof, the wall in the roof under the other. All heights were right, and the ends looked like a corner.
/// </summary>
public class OutlineMatchTests
{
    private const double Mm = 1 / 304.8;
    private const double Strip = 175;
    private const double Base = 5600;
    private const double Eaves = 5730.8;
    private const double Top = 8248.1;

    private static readonly double[] Way = [0, 1];

    /// <summary>The corners as a caller gives them: the wall runs along +y at x = 182.5.</summary>
    private static readonly double[][] Points =
        [.. new[] { (0, Base), (6000, Base), (6000, Eaves), (3000, Top), (0, Eaves) }.Select(p => new[] { 182.5 * Mm, p.Item1 * Mm, p.Item2 * Mm })];

    private static double[][] Asked => [.. Points.Select(p => new[] { p[1], p[2] })];

    private static double Roof(double along) => Eaves + ((Top - Eaves) / 3000 * Math.Min(along, 6000 - along));

    /// <summary>The body from one place along the wall to another, under an outline that was moved.</summary>
    private static List<(double[] From, double[] To)> Body(double from, double to, double moved = 0) =>
        Edges((from, Base), (to, Base), (to, Roof(to - moved)), (3000 + moved, Top), (from, Roof(from - moved)));

    private static List<(double[] From, double[] To)> Edges(params (double Along, double Z)[] corners) =>
        [.. corners.Select((c, i) => (At(c), At(corners[(i + 1) % corners.Length])))];

    private static double[] At((double Along, double Z) p) => [p.Along * Mm, p.Z * Mm];

    private static OutlineMatch Match(double[][] asked, List<(double[] From, double[] To)> body, double low = 0, double high = 0) =>
        OutlineMatch.Of(asked, body, low * Mm, high * Mm, Comparison.LengthTolerance);

    private static (bool Right, Comparison Check, List<string> Notes) Tell(OutlineMatch match, string? because = null, params OutlineCut[] cuts)
    {
        var (check, notes) = (new Comparison("mm"), new List<string>());
        return (match.Tell(check, Points, Way, because, cuts, notes.Add, feet => CheckUnit.Of("mm")!.Text(feet)), check, notes);
    }

    /// <summary>Something in the wall or joined with it, by the lowest and the highest place that it takes up.</summary>
    private static OutlineCut Cut(string name, double low, double bottom, double high, double top) => new(name, [At((low, bottom)), At((high, top))]);

    [Fact]
    public void ABodyWithTheAskedCorners_IsThere()
    {
        var match = Match(Asked, Body(0, 6000));
        Assert.True(match.IsThere);
        Assert.Empty(match.Gaps);

        var (right, check, notes) = Tell(match);
        Assert.True(right);
        Assert.Empty(check.Differs);
        Assert.Empty(notes);
        Assert.True(check.Count > 0);
    }

    [Fact]
    public void AnOutlineThatAJoinDraggedAlong_IsADifference_ThoughItsEndsAreACorner()
    {
        var match = Match(Asked, Body(175, 5825, moved: -87.5), Strip, Strip);
        Assert.False(match.IsThere);
        Assert.Equal(-87.5, match.Moved!.Value / Mm, 3);

        var (right, check, _) = Tell(match, because: "Revit joined its ends to 12, 13");
        Assert.False(right);
        var differs = Assert.Single(check.Differs);
        Assert.Equal("outline at points[3]", differs["what"]);
        Assert.Equal([182.5, 3000.0, Top], (List<object?>)differs["asked"]!);
        Assert.Equal([182.5, 2912.5, Top], (List<object?>)differs["got"]!);
        Assert.Equal(87.5, differs["off_by"]);
        Assert.Equal("the whole outline is 87.5 mm off along the wall: Revit joined its ends to 12, 13", differs["because"]);
    }

    [Fact]
    public void AnOutlineBetweenTheStrips_IsDraggedTheOtherWay()
    {
        double[][] asked = [At((175, Base)), At((5825, Base)), At((5825, Roof(5825))), At((3000, Top)), At((175, Roof(175)))];
        Assert.True(Match(asked, Body(175, 5825)).IsThere);
        Assert.Equal(87.5, Match(asked, Body(262.5, 5825, moved: 87.5), Strip, Strip).Moved!.Value / Mm, 3);
    }

    [Theory]
    [InlineData(175, 5825)] // the strips run through
    [InlineData(-87.5, 6087.5)] // the gable runs through
    [InlineData(0, 6000)]
    public void WhatAJoinTakesOrAddsAtTheEnds_IsACorner_WhileTheOutlineStays(double from, double to)
    {
        var body = from < 0 ? Edges((from, Base), (to, Base), (to, Eaves), (6000, Eaves), (3000, Top), (0, Eaves), (from, Eaves)) : Body(from, to);
        var match = Match(Asked, body, Strip, Strip);
        Assert.True(match.IsThere);
        Assert.True(Tell(match).Right);
        Assert.Equal(from == 0, Match(Asked, body).IsThere); // nothing is joined there: the ends count
    }

    [Fact]
    public void AWallUnderOneSlope_ThatOnlyBecameLower_IsSeen_ThoughItStaysInsideItsOutline()
    {
        double[][] asked = [At((0, 0)), At((4000, 0)), At((4000, 4000)), At((0, 2000))];
        var body = Edges((175, 0), (3825, 0), (3825, 3912.5 - 43.75), (175, 2087.5 - 43.75)); // the slope 1:2 moved 87.5 mm up the hill
        var match = Match(asked, body, Strip, Strip);
        Assert.Equal(0, match.Past);
        Assert.False(match.IsThere);
        Assert.Equal(87.5, match.Moved!.Value / Mm, 3);
    }

    [Fact]
    public void AWallWithoutASlope_IsMeasuredByItsEnds()
    {
        double[][] asked = [At((0, 0)), At((4000, 0)), At((4000, 3000)), At((0, 3000))];
        var match = Match(asked, Edges((100, 0), (4100, 0), (4100, 3000), (100, 3000)));
        Assert.Equal(100, match.Past / Mm, 3);
        Assert.Null(match.Moved); // it could as well be cut at one end and longer at the other

        var (right, check, _) = Tell(match);
        Assert.False(right);
        Assert.Equal(["body past the asked outline", "missing at the edge points[0] to points[1]", "missing at the edge points[1] to points[2]", "missing at the edge points[2] to points[3]", "missing at the edge points[3] to points[0]"], check.Differs.Select(d => d["what"]));
    }

    [Fact]
    public void WhatABeamAtTheRidgeCutsOff_IsANote_ButWithoutAReasonADifference()
    {
        var match = Match(Asked, Edges((0, Base), (6000, Base), (6000, Eaves), (3100, Roof(3100)), (3100, 8000), (2900, 8000), (2900, Roof(2900)), (0, Eaves)));
        Assert.True(match.IsThere);
        Assert.Equal([(2, 3), (3, 4)], match.Gaps.Select(g => (g.From, g.To)));

        var (right, check, notes) = Tell(match, cuts: Cut("the joined element 77", 2900, 8000, 3100, 8300));
        Assert.True(right);
        Assert.Empty(check.Differs);
        Assert.Equal(2, notes.Count);
        Assert.Equal("the outline is as asked, but over 130.5 mm of the edge points[2] to points[3] the body is cut away by the joined element 77.", notes[0]);

        Assert.True(Tell(match, cuts: new OutlineCut("the joined element 77", [])).Right); // without a box nobody knows how far it reaches

        (right, check, _) = Tell(match);
        Assert.False(right);
        Assert.Equal(2, check.Differs.Count);
    }

    [Fact]
    public void AnEdgeOfWhichNothingIsLeft_IsADifference_WhateverCutIt()
    {
        var match = Match(Asked, Edges((0, Base), (6000, Base), (6000, Eaves), (0, Eaves)));
        Assert.False(match.IsThere);
        Assert.Null(match.Moved);

        var (right, check, notes) = Tell(match, cuts: Cut("the joined element 77", -500, 5700, 6500, 9000));
        Assert.False(right);
        Assert.Equal(2, check.Differs.Count);
        Assert.All(check.Differs, d => Assert.Equal("cut away by the joined element 77", d["because"]));
        Assert.Empty(notes);
    }

    [Fact]
    public void AMissingPieceOfASlope_IsADifference_ThoughTheWallHasAWindowElsewhere()
    {
        // 400 mm along the wall are gone from the slope that goes down to points[4]; the window stands low in the middle.
        var match = Match(Asked, Edges((0, Base), (6000, Base), (6000, Eaves), (3000, Top), (1400, Roof(1400)), (1400, Roof(1000) - 300), (1000, Roof(1000) - 300), (1000, Roof(1000)), (0, Eaves)));
        Assert.True(match.IsThere);
        var window = Cut("the opening 5", 2600, 5800, 3400, 6900);

        var (right, check, notes) = Tell(match, cuts: window);
        Assert.False(right);
        Assert.Empty(notes);
        var differs = Assert.Single(check.Differs);
        Assert.Equal("missing at the edge points[3] to points[4]", differs["what"]);
        Assert.Equal(522.2, (double)differs["got"]!, 1);
        Assert.Equal("no opening and no joined element of this wall reaches there", differs["because"]);

        (right, check, notes) = Tell(match, cuts: [window, Cut("the opening 6", 1000, 6200, 1400, 7000)]);
        Assert.True(right);
        Assert.Empty(check.Differs);
        Assert.Contains("is cut away by the opening 6.", Assert.Single(notes));
    }

    [Fact]
    public void AnOpeningThatReachesAPartOfWhatIsMissing_ExplainsOnlyThat()
    {
        var match = Match(Asked, Edges((0, Base), (1000, Base), (1000, 5700), (3000, 5700), (3000, Base), (6000, Base), (6000, Eaves), (3000, Top), (0, Eaves)));
        var (right, check, _) = Tell(match, cuts: Cut("the opening 5", 1000, Base, 1900, 5700));
        Assert.False(right);
        Assert.Equal(1100 - 30.48, (double)Assert.Single(check.Differs)["got"]!, 0.06); // it may be 30 mm wider than its box
        Assert.True(Tell(match, cuts: [Cut("the opening 5", 1000, Base, 1900, 5700), Cut("the opening 6", 1900, Base, 3000, 5700)]).Right);
    }
}
