using RevitAgent.Contracts.Bridge.Checks;
using RevitAgent.Contracts.Bridge.ShopDrawing;

namespace RevitAgent.Tests.Bridge.ShopDrawing;

/// <summary>What a refused room says about the walls around its point, and which level a wall without a height goes up to.</summary>
public class RoomGapsTests
{
    private const double Mm = 1 / 304.8;

    private static P3 P(double x, double y) => new(x * Mm, y * Mm, 0);

    private static RoomEdge Wall(long id, double x1, double y1, double x2, double y2, bool bounding = true) => new(id, "wall", P(x1, y1), P(x2, y2), 200 * Mm, bounding);

    private static string Explain(double x, double y, params RoomEdge[] walls) => RoomGaps.Explain(P(x, y), walls, CheckUnit.Of("mm")!);

    private static readonly RoomEdge South = Wall(1, 0, 0, 5000, 0);
    private static readonly RoomEdge East = Wall(2, 5000, 0, 5000, 4000);
    private static readonly RoomEdge North = Wall(3, 5000, 4000, 0, 4000);
    private static readonly RoomEdge West = Wall(4, 0, 4000, 0, 0);

    [Fact]
    public void AMissingPiece_IsNamedWithTheWallsBesideIt_ItsWidthAndPlace()
    {
        var text = Explain(2500, 2000, South, Wall(2, 5000, 0, 5000, 3000), North, West);
        Assert.StartsWith("open between wall ", text);
        Assert.Contains("wall 2", text);
        Assert.Contains("wall 3", text);
        Assert.Contains(": 900 mm at [", text); // the wall across is 200 wide
    }

    [Fact]
    public void ANarrowGap_IsFoundAlthoughOneCannotLookOut()
    {
        var text = Explain(2500, 2000, South, East, Wall(3, 5000, 4000, 130, 4000), West);
        Assert.Contains("between wall 3 and wall 4: 30 mm at [115, ", text);
    }

    [Fact]
    public void AWallThatDoesNotBoundRooms_IsNamed()
    {
        Assert.Contains("wall 2 stands there, but Room Bounding is off", Explain(2500, 2000, South, Wall(2, 5000, 0, 5000, 4000, bounding: false), North, West));
    }

    [Fact]
    public void OtherPoints_AreExplainedToo()
    {
        Assert.Equal("no wall and no room separation line stands around the point on this level", Explain(0, 0));
        Assert.Equal("the point lies inside wall 1: take a point in the free space beside it", Explain(2500, 50, South, East, North, West));
        Assert.StartsWith("the walls around it look closed in the plan", Explain(2500, 2000, South, East, North, West));
        Assert.Contains("past the ends of wall 1", Explain(2500, 1000, South));
    }

    [Theory]
    [InlineData(0, 0, 3, "1,2")] // slab level and mezzanine are passed over
    [InlineData(1676, 1676, 3, "2")] // from the mezzanine: 1,924 up to 3,600 is no storey
    [InlineData(0, 2700, 3, "")] // a parapet or lintel that starts high ends at the next storey of its own level
    [InlineData(3600, 3600, 4, "")]
    [InlineData(7200, 7200, -1, "")]
    public void AWallWithoutAHeight_GoesUpToTheNextStorey(double own, double z, int expected, string skipped)
    {
        double[] levels = [0, 1000, 1676, 3600, 7200];
        levels = expected == 3 && own == 1676 ? [0, 1000, 1676, 3700, 7200] : levels;
        Assert.Equal(expected, Placing.NextStorey([.. levels.Select(l => l * Mm)], own * Mm, z * Mm, out var passed));
        if (own == 0)
        {
            Assert.Equal(skipped, string.Join(",", passed));
        }
    }

    [Fact]
    public void ExactlyTwoMetres_IsAStorey() => Assert.Equal(1, Placing.NextStorey([0, 2000 * Mm], 0, 0, out _));
}
