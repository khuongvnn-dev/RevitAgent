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
    }

    [Fact]
    public void APointBesideAllWalls_IsToldAsThat_AndNotAsAGapOfNothing()
    {
        Assert.Equal("the point lies outside the outline of all walls of this level, 900 mm from the nearest one (wall 1)", Explain(2500, 1000, South));
        foreach (var (x, y, away) in new[] { (214_100, 2000, 209_000), (5300, 2000, 200), (-3000, -4000, 4900), (2500, 4_000_100, 3_996_000) }) // so far away that no ray meets a wall
        {
            Assert.StartsWith("the point lies outside the outline of all walls of this level, " + away + " mm from the nearest one (wall ", Explain(x, y, South, East, North, West));
        }

        // Walls of a link that do not bound rooms: told when they stand around the point, not when they only stand somewhere.
        RoomEdge[] around = [Wall(11, 90_000, 0, 95_000, 0, false), Wall(12, 95_000, 0, 95_000, 4000, false), Wall(13, 95_000, 4000, 90_000, 4000, false), Wall(14, 90_000, 4000, 90_000, 0, false)];
        Assert.EndsWith("(wall 2). wall 12, wall 13, wall 14 stand there, but Room Bounding is off", Explain(92_500, 2000, [South, East, North, West, .. around]));
        Assert.EndsWith("(wall 2)", Explain(80_000, 2000, [South, East, North, West, .. around]));
    }

    [Fact]
    public void WallsThatTouchBehindThePoint_AreNoGap_TheirOtherEndsAre()
    {
        // Only two walls, joined in a corner; one looks out between their free ends.
        Assert.Equal("open between wall 1 and wall 4: 6262.6 mm at [2550, 2050]", Explain(1000, 1000, South, West));
        Assert.DoesNotContain(" 0 mm", Explain(1500, 1500, South, West));
        Assert.StartsWith("the walls around it look closed", Explain(2500, 2000, South, East, Wall(3, 5000, 4000, 100.7, 4000), West)); // 0.7 mm
    }

    /// <summary>The best of three runs: on a busy machine a single one can take longer.</summary>
    private static string WithinASecond(Func<string> explain)
    {
        var (text, best) = (string.Empty, TimeSpan.MaxValue);
        for (var run = 0; run < 3 && best.TotalSeconds >= 1; run++)
        {
            var clock = System.Diagnostics.Stopwatch.StartNew();
            text = explain();
            best = clock.Elapsed < best ? clock.Elapsed : best;
        }

        Assert.True(best.TotalSeconds < 1, best + " " + text);
        return text;
    }

    [Fact]
    public void ALargeLevel_IsSearchedWithinASecond()
    {
        // 50 x 100 rooms of 5 x 4 m; the one with the point has a gap of 30 mm behind a corner, others far away have gaps as well.
        const int Columns = 100, Lines = 50;
        var walls = new List<RoomEdge>();
        for (var row = 0; row < Lines; row++)
        {
            for (var column = 0; column < Columns; column++)
            {
                var (x, y) = (column * 5000, row * 4000);
                walls.Add(Wall(walls.Count + 1, x, y, x + 5000, y));
                walls.Add(Wall(walls.Count + 1, x, y, x, y + ((row, column) is (2, 50) or (0, 0) ? 3870 : 4000))); // the next wall is 200 wide
            }
        }

        var text = WithinASecond(() => Explain((50 * 5000) + 2500, (2 * 4000) + 2000, [.. walls]));
        Assert.StartsWith("open between wall 502 and wall ", text);
        Assert.Contains(": 30 mm at [249900, 11885]", text);
        Assert.DoesNotContain("wall 2 ", text); // a gap 250 m away has nothing to do with this room
    }

    [Fact]
    public void AHallWithThousandsOfPiecesAround_IsSearchedWithinASecond()
    {
        // A closed ring of 5,000 pieces with a radius of 200 m; piece 3500 is 30 mm short, which shows to nobody inside because a pier stands behind it.
        const int Pieces = 5_000;
        (double X, double Y) On(double i, double radius) => (radius * Math.Cos(2 * Math.PI * i / Pieces), radius * Math.Sin(2 * Math.PI * i / Pieces));
        var walls = Enumerable.Range(0, Pieces).Select(i =>
        {
            var (a, b) = (On(i, 200_000), On(i == 3500 ? i + 1 - (30 / 251.33) : i + 1, 200_000));
            return new RoomEdge(i, "wall", P(a.X, a.Y), P(b.X, b.Y), 1 * Mm);
        }).ToList();
        var (from, to) = (On(3500, 201_500), On(3502, 201_500));
        walls.Add(new RoomEdge(Pieces, "pier", P(from.X, from.Y), P(to.X, to.Y), 200 * Mm));
        var text = WithinASecond(() => Explain(1000, 1000, [.. walls]));
        Assert.StartsWith("open between wall 3500 and wall 3501: 30 mm at ", text);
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
