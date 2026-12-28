using RevitAgent.Contracts.Bridge.Checks;

namespace RevitAgent.Tests.Bridge.Checks;

/// <summary>
/// The rule bar_in_host in the corner of two basement walls of 365 mm. The wall along x is drawn from 6452, but the crossing wall (6270 to 6635) goes
/// through and has the concrete of the corner.
/// </summary>
public class LodCornerBarsTests
{
    private const double Mm = 1 / 304.8;

    private static readonly TriMesh Host = Block(6635, 0, -2800, 24635, 365, -200);

    private static readonly Neighbour Crossing = new(1690876L, "OST_Walls", Block(6270, -5000, -2800, 6635, 365, -200).Around!.Value, () => Block(6270, -5000, -2800, 6635, 365, -200));

    [Theory]
    [InlineData(6708, true, LodAnswer.Yes)] // in the host itself
    [InlineData(6546, true, LodAnswer.Yes)] // the corner bar
    [InlineData(6546, false, LodAnswer.No)] // the same place, and the crossing wall is masonry
    [InlineData(6546, null, LodAnswer.Unknown)] // or nobody knows what it is
    [InlineData(6200, true, LodAnswer.No)] // beside both, in the air
    public void AnUprightBar_LiesInTheConcreteOfTheCorner(double x, bool? isConcrete, LodAnswer answer)
    {
        var course = LodBars.Follow([P(x, 50, -2750), P(x, 50, -250)], Host, [Crossing]);
        Assert.Equal(answer, course.LiesIn(_ => isConcrete));
        Assert.Equal(x > 6635, course.Lies); // what the rule asked before
    }

    [Theory]
    [InlineData(9, 0, LodAnswer.Yes)]
    [InlineData(8, 1, LodAnswer.Yes)] // the sets of the house: one bar of each stands in the corner
    [InlineData(0, 9, LodAnswer.No)] // the set of the wall lies wholly in its footing
    [InlineData(0, 1, LodAnswer.Unknown)] // one bar: it may be the corner bar, or the one of another member
    [InlineData(0, 0, LodAnswer.No)]
    public void ASet_NeedsABarInItsOwnHost(int own, int corner, LodAnswer answer) => Assert.Equal(answer, LodBars.OfSet(own, corner));

    [Fact]
    public void ACornerBarThatSticksOut_IsInTheAir()
    {
        var course = LodBars.Follow([P(6546, 50, -2750), P(6546, 50, 100)], Host, [Crossing]);
        Assert.Equal(LodAnswer.No, course.LiesIn(_ => true));
        Assert.Equal(300, Math.Round(course.InAir / Mm));
    }

    [Fact]
    public void AStarterBarIntoMasonry_IsStillAnchored_ABarMostlyInMasonryIsNot()
    {
        Assert.Equal(LodAnswer.Yes, LodBars.Follow([P(6335, 50, -500), P(7000, 50, -500)], Host, [Crossing]).LiesIn(_ => false));
        Assert.Equal(LodAnswer.No, LodBars.Follow([P(6335, 50, -500), P(6675, 50, -500)], Host, [Crossing]).LiesIn(_ => false)); // 40 mm in its host
        Assert.Equal(LodAnswer.Yes, LodBars.Follow([P(6335, 50, -500), P(6675, 50, -500)], Host, [Crossing]).LiesIn(_ => true));
    }

    [Fact]
    public void ABarThatGoesFromTheCornerIntoMasonry_DoesNotLieInItsHost()
    {
        // The crossing wall stands on brickwork: 200 mm of the bar are in the concrete, 300 mm in the bricks.
        var bricks = new Neighbour(2L, "OST_Walls", Block(6270, -5000, -4000, 6635, 365, -2800).Around!.Value, () => Block(6270, -5000, -4000, 6635, 365, -2800));
        var course = LodBars.Follow([P(6546, 50, -3100), P(6546, 50, -2600)], Host, [Crossing, bricks]);
        Assert.Equal(LodAnswer.No, course.LiesIn(n => n == Crossing));
        Assert.Equal(LodAnswer.Yes, course.LiesIn(_ => true));
    }

    [Fact]
    public void ANeighbourWithoutASurface_GivesNoAnswer()
    {
        var bare = new Neighbour(9L, "OST_Walls", Crossing.Box, () => new TriMesh());
        Assert.Equal(LodAnswer.Unknown, LodBars.Follow([P(6546, 50, -2750), P(6546, 50, -250)], Host, [bare]).LiesIn(_ => true));
    }

    private static P3 P(double x, double y, double z) => new P3(x, y, z) * Mm;

    private static TriMesh Block(double x0, double y0, double z0, double x1, double y1, double z1) => CheckGeometryTests.Cube(P(x0, y0, z0), P(x1, y1, z1));
}
