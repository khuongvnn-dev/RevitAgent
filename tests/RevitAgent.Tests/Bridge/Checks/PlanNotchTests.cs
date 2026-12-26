using RevitAgent.Contracts.Bridge;
using RevitAgent.Contracts.Bridge.Checks;

namespace RevitAgent.Tests.Bridge.Checks;

/// <summary>Holes that touch the outline of a slab of 10 x 8 m. Points are written in metres.</summary>
public class PlanNotchTests
{
    private const double M = 1 / 0.3048;
    private const string Slab = "0,0 10,0 10,8 0,8";

    [Theory]
    [InlineData(Slab, "4,0 6,0 6,2 4,2", 76, 8, "0,0 10,8")] // one side on the edge
    [InlineData(Slab, "4,2 6,2 6,0 4,0", 76, 8, "0,0 10,8")] // the same clockwise
    [InlineData("0,8 10,8 10,0 0,0", "4,0 6,0 6,2 4,2", 76, 8, "0,0 10,8")]
    [InlineData(Slab, "8,0 10,0 10,2 8,2", 76, 6, "0,0 10,8")] // in the corner
    [InlineData(Slab, "0,0 10,0 10,2 0,2", 60, 4, "0,2 10,8")] // the whole side: the box is smaller
    [InlineData(Slab, "4,0.0005 6,0.0005 6,2 4,2", 76, 8, "0,0 10,8")] // half a millimetre away is on the edge
    [InlineData("0,0 4,0 4,3 10,3 10,8 0,8", "4,3 6,3 6,5 4,5", 58, 8, "0,0 10,8")] // at an inward corner
    public void ANotch_IsTheOutlineWithoutTheHole(string outline, string hole, double area, int corners, string box)
    {
        var loop = Assert.Single(PlanNotch.Cut(Points(outline), Points(hole))!);
        Assert.Equal(area, PlanGeometry.SignedArea(loop) / M / M, 0.01);
        Assert.Equal(corners, loop.Count);
        var (low, high) = PlanGeometry.Extents(loop);
        Assert.Equal(Points(box).SelectMany(p => p).Select(v => Math.Round(v / M, 2)), low.Concat(high).Select(v => Math.Round(v / M, 2)));
    }

    [Fact]
    public void AHoleThatTouchesWithOneCorner_TakesItsArea()
    {
        var loops = PlanNotch.Cut(Points(Slab), Points("5,0 6,1 4,1"))!;
        Assert.Equal(79, loops.Sum(l => PlanGeometry.SignedArea(l)) / M / M, 0.01);
    }

    [Fact]
    public void AHoleFromSideToSide_LeavesTwoOutlines()
    {
        var loops = PlanNotch.Cut(Points(Slab), Points("4,0 6,0 6,8 4,8"))!;
        Assert.Equal([32, 32], loops.Select(l => Math.Round(PlanGeometry.SignedArea(l) / M / M, 3)));
        Assert.Empty(PlanNotch.Cut(Points(Slab), Points(Slab))!);
    }

    [Theory]
    [InlineData("4,-1 6,-1 6,2 4,2")] // through the edge
    [InlineData("4,-1 6,-1 6,0 4,0")] // on the other side of it
    [InlineData("20,0 21,0 21,1 20,1")]
    public void AHoleThatLiesOutside_IsNoNotch(string hole) => Assert.Null(PlanNotch.Cut(Points(Slab), Points(hole)));

    private static List<double[]> Points(string text) =>
        [.. text.Split(' ').Select(p => p.Split(',').Select(v => double.Parse(v, System.Globalization.CultureInfo.InvariantCulture) * M).ToArray())];
}
