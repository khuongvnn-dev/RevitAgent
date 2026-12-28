using RevitAgent.Contracts.Bridge.Views;

namespace RevitAgent.Tests.Bridge.Views;

/// <summary>Which rectangle of a view a box, or a set of points, in model coordinates is, and where lines of levels and grids end there.</summary>
public class ViewPlaneTests
{
    private const double Near = 1e-9;

    private static readonly ViewPlane Plan = new([10, 20, 0], [1, 0, 0], [0, 1, 0]);

    [Fact]
    public void APlan_TakesModelXAndY_WhereverItsOwnOriginIs()
    {
        var frame = Plan.FrameOf([12, 30], [2, 25], out var problem)!;

        Assert.Null(problem);
        AssertFrame([-8, 5, 2, 10], frame);
        Assert.Equal([2, 25], Plan.Shown(frame).Min);
        Assert.Equal([12, 30], Plan.Shown(frame).Max);
        AssertFrame([-8, 5, 2, 10], Plan.FrameOf([2, 25, -100], [12, 30, 500], out _)!); // a plan does not show z
    }

    [Fact]
    public void APlanTurnedBy90Degrees_IsStillAskedInModelCoordinates()
    {
        var turned = new ViewPlane([0, 0, 0], [0, 1, 0], [-1, 0, 0]);
        var frame = turned.FrameOf([1, 2], [5, 12], out _)!;

        AssertFrame([2, -5, 12, -1], frame);
        Assert.Equal([1, 2], turned.Shown(frame).Min);
        Assert.Equal([5, 12], turned.Shown(frame).Max);
    }

    [Fact]
    public void APlanTurnedAtAnAngle_TakesTheRectangleAroundTheBox()
    {
        var c = Math.Sqrt(0.5);
        var turned = new ViewPlane([0, 0, 0], [c, c, 0], [-c, c, 0]);
        var frame = turned.FrameOf([0, 0], [10, 10], out _)!;

        Assert.Equal(20 * c, frame.Width, 9);
        Assert.Equal(20 * c, frame.Height, 9);
    }

    [Theory]
    [InlineData(1, 0, 0)] // looks north: x grows to the right
    [InlineData(-1, 0, 0)] // looks south: x grows to the left, the caller need not know
    public void ASectionAlongX_TakesXAndZ(double rightX, double rightY, double rightZ)
    {
        var section = new ViewPlane([100, 7, 3], [rightX, rightY, rightZ], [0, 0, 1]);
        var frame = section.FrameOf([0, -2], [60, 30], out var problem)!;

        Assert.Null(problem);
        Assert.Equal(60, frame.Width, 9);
        Assert.Equal(32, frame.Height, 9);
        Assert.Equal([0, -2], section.Shown(frame).Min.Select(v => Math.Round(v, 9)));
        Assert.Equal([60, 30], section.Shown(frame).Max.Select(v => Math.Round(v, 9)));
    }

    [Fact]
    public void ASectionAlongY_TakesYAndZ_OrModelPoints()
    {
        var section = new ViewPlane([4, 0, 0], [0, 1, 0], [0, 0, 1]);

        AssertFrame([-5, 0, 50, 20], section.FrameOf([-5, 0], [50, 20], out _)!);
        AssertFrame([-5, 0, 50, 20], section.FrameOf([-999, -5, 0], [999, 50, 20], out _)!);
    }

    [Fact]
    public void ASectionAtAnAngle_AsksForModelPoints_InsteadOfGuessing()
    {
        var c = Math.Sqrt(0.5);
        var section = new ViewPlane([0, 0, 0], [c, c, 0], [0, 0, 1]);

        Assert.Null(section.FrameOf([0, 0], [10, 10], out var problem));
        Assert.Contains("[x, y, z]", problem);
        Assert.NotNull(section.FrameOf([0, 0, 0], [10, 10, 10], out problem));
        Assert.Null(problem);
    }

    [Fact]
    public void ABoxWithoutAnArea_IsNamed()
    {
        Assert.Null(Plan.FrameOf([5, 5], [5, 90], out var problem));
        Assert.Contains("no area", problem);
        Assert.Contains("x and y", problem);
    }

    [Fact]
    public void ALineOfALevel_EndsAtTheCrop_InItsOwnDirection()
    {
        var section = new ViewPlane([0, 0, 0], [1, 0, 0], [0, 0, 1]);
        var crop = new ViewFrame(0, -5, 60, 40);

        var line = section.Cut([500, 3, 10], [-500, 3, 10], crop, 0)!; // drawn from right to left
        AssertPoint([60, 3, 10], line[0]);
        AssertPoint([0, 3, 10], line[1]); // it stays at its depth: Revit takes only a curve on the datum itself

        line = section.Cut([500, 3, 10], [-500, 3, 10], crop, 2)!;
        AssertPoint([62, 3, 10], line[0]);
        AssertPoint([-2, 3, 10], line[1]);
    }

    [Fact]
    public void AShortGrid_IsMadeLonger_AndASlantedOneIsCutOnBothSides()
    {
        var crop = new ViewFrame(-10, -10, 10, 10); // around the origin of the plan
        var line = Plan.Cut([10, 18, 0], [10, 19, 0], crop, 0)!;
        AssertPoint([10, 10, 0], line[0]);
        AssertPoint([10, 30, 0], line[1]);

        line = Plan.Cut([10, 20, 0], [11, 21, 0], crop, 0)!;
        AssertPoint([0, 10, 0], line[0]);
        AssertPoint([20, 30, 0], line[1]);
    }

    [Fact]
    public void ALineOutsideTheCrop_AndOneSeenAsAPoint_HaveNoEnds()
    {
        var crop = new ViewFrame(-10, -10, 10, 10);

        Assert.Null(Plan.Cut([25, 0, 0], [25, 40, 0], crop, 0));
        Assert.Null(Plan.Cut([10, 20, 0], [10, 20, 9], crop, 0));
        Assert.Null(Plan.Cut([10, 0, 0], [10, 40, 0], crop, -10)); // nothing would be left
    }

    private static void AssertFrame(double[] asked, ViewFrame frame)
    {
        double[] got = [frame.MinU, frame.MinV, frame.MaxU, frame.MaxV];
        AssertPoint(asked, got);
    }

    private static void AssertPoint(double[] asked, double[] got) => Assert.All(asked.Zip(got), p => Assert.Equal(p.First, p.Second, Near));
}
