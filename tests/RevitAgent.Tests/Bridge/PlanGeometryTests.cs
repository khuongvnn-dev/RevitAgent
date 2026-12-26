using RevitAgent.Contracts.Bridge;

namespace RevitAgent.Tests.Bridge;

/// <summary>What a call asks for in plan: areas, moved routes, the line of a wall and the parts of a pipe route.</summary>
public class PlanGeometryTests
{
    private const double Mm = 1 / 304.8;
    private static readonly double[][] Square = [[0, 0], [10, 0], [10, 10], [0, 10]];

    [Fact]
    public void Area_IsTheOutlineWithoutItsHoles()
    {
        double[][] hole = [[2, 2], [2, 4], [5, 4], [5, 2]];

        Assert.Equal(94, PlanGeometry.Area([Square, hole]), 9);
        Assert.Equal(50, PlanGeometry.Perimeter([Square, hole]), 9);
        Assert.Equal(100, PlanGeometry.SignedArea(Square), 9);
        Assert.Equal(-100, PlanGeometry.SignedArea([.. Square.Reverse()]), 9);
    }

    [Fact]
    public void Area_FarFromTheOrigin_KeepsItsPrecision() =>
        Assert.Equal(100, PlanGeometry.SignedArea([.. Square.Select(p => new[] { p[0] + 1e6, p[1] - 2e6 })]), 6);

    [Theory]
    [InlineData(1, 0, 0)]
    [InlineData(0, 1, 90)]
    [InlineData(-1, 0, 180)]
    [InlineData(0, -1, -90)]
    public void Heading_CountsFromX(double x, double y, double degrees) => Assert.Equal(degrees, PlanGeometry.Heading([5, 5], [5 + x, 5 + y])!.Value, 9);

    [Fact]
    public void Heading_OfARiser_IsUnknown() => Assert.Null(PlanGeometry.Heading([5, 5, 0], [5, 5, 10]));

    [Fact]
    public void Turned_KeepsTheHeight()
    {
        var p = PlanGeometry.Turned([2, 0, 7], [1, 0], 90);

        Assert.Equal([1, 1, 7], p.Select(v => Math.Round(v, 9)));
    }

    [Fact]
    public void Shifted_MovesALineToItsLeft() =>
        Assert.Equal([[0, 2, 3], [10, 2, 3]], PlanGeometry.Shifted([[0, 0, 3], [10, 0, 3]], 2));

    [Fact]
    public void Shifted_CutsTheCornersToFit()
    {
        var moved = PlanGeometry.Shifted([[0, 0], [10, 0], [10, 10]], 1);

        Assert.Equal([[0, 1], [9, 1], [9, 10]], moved.Select(p => p.Select(v => Math.Round(v, 9)).ToArray()));
    }

    [Fact]
    public void Shifted_KeepsAClosedRouteClosed()
    {
        var moved = PlanGeometry.Shifted([.. Square, [0.0, 0.0]], 1);

        Assert.Equal([[1, 1], [9, 1], [9, 9], [1, 9], [1, 1]], moved.Select(p => p.Select(v => Math.Round(v, 9)).ToArray()));
    }

    [Fact]
    public void Shifted_RefusesAPartShorterThanTheWallIsThick() =>
        Assert.Contains("points[1] to points[2]", Assert.Throws<FormatException>(() => PlanGeometry.Shifted([[0, 0], [10, 0], [10, 1], [0, 1]], 2)).Message);

    [Fact]
    public void Shifted_RefusesARouteThatTurnsBack() =>
        Assert.Contains("points[1]", Assert.Throws<FormatException>(() => PlanGeometry.Shifted([[0, 0], [10, 0], [1, 0]], 1)).Message);

    [Fact]
    public void Part_MayEndBeforeACorner_ButNotAtAFreeEnd()
    {
        double[][] route = [[0, 0, 9], [10, 0, 9], [10, 10, 9]];
        var check = new Comparison("ft");
        PlanGeometry.ComparePart(check, route, 0, [0, 0, 9], [9.5, 0, 9]);
        PlanGeometry.ComparePart(check, route, 1, [10, 0.5, 9], [10, 10, 9]);
        Assert.Empty(check.Differs);
        Assert.Equal(4, check.Count);

        PlanGeometry.ComparePart(check, route, 0, [0.2, 0, 9], [9.5, 0, 9]);
        Assert.Equal("start", Assert.Single(check.Differs)["what"]);
    }

    [Fact]
    public void Part_BesideItsLine_Differs()
    {
        var check = new Comparison("ft");
        PlanGeometry.ComparePart(check, [[0, 0, 9], [10, 0, 9], [10, 10, 9]], 0, [0, 0, 9], [9.5, 0, 9.1]);

        var difference = Assert.Single(check.Differs);
        Assert.Equal("end (beside its line)", difference["what"]);
        Assert.Equal(0.1, (double)difference["off_by"]!, 6);
    }

    [Fact]
    public void Part_BeyondItsCorner_Differs()
    {
        var check = new Comparison("ft");
        PlanGeometry.ComparePart(check, [[0, 0, 9], [10, 0, 9], [10, 10, 9]], 0, [0, 0, 9], [10.5, 0, 9]);

        Assert.Equal("end", Assert.Single(check.Differs)["what"]);
    }

    [Fact]
    public void Part_WithItsEndsTheOtherWayRound_IsTheSame()
    {
        var check = new Comparison("ft");
        PlanGeometry.ComparePart(check, [[0, 0, 0], [10, 0, 0]], 0, [10, 0, 0], [0, 0, 0]);

        Assert.Empty(check.Differs);
    }

    [Theory]
    [InlineData("center", 0)]
    [InlineData("core_center", 40)]
    [InlineData("exterior", -150)]
    [InlineData("interior", 150)]
    [InlineData("core_exterior", -50 - 10)]
    [InlineData("core_interior", 140)]
    public void WallLine_SaysWhereTheMiddleLies(string line, double left)
    {
        // Outside 90 mm, core 200 mm, inside 10 mm: 300 mm. The outer face is on the left of the line.
        Assert.Equal(left, WallLine.CenterToLeft(line, 90 * Mm, 200 * Mm, 10 * Mm, false) / Mm, 6);
        Assert.Equal(-left, WallLine.CenterToLeft(line, 90 * Mm, 200 * Mm, 10 * Mm, true) / Mm, 6);
    }

    [Fact]
    public void WallLine_NamesAreInTheOrderOfRevit() =>
        Assert.Equal(["center", "core_center", "exterior", "interior", "core_exterior", "core_interior"], EditVocabulary.LocationLines);
}
