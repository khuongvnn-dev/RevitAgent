using RevitAgent.Contracts.Bridge.Checks;
using RevitAgent.Contracts.Bridge.ShopDrawing;

namespace RevitAgent.Tests.Bridge.ShopDrawing;

/// <summary>What a railing gets from its points, and what is said about the height that Revit gave it.</summary>
public class RailingPathTests
{
    private const double Mm = 1 / 304.8;

    private static readonly CheckUnit Unit = CheckUnit.Of("mm")!;

    private static RailingPath Path(params double[][] points) => new([.. points.Select(p => new P3(p[0] * Mm, p[1] * Mm, (p.Length > 2 ? p[2] : 0) * Mm))]);

    [Fact]
    public void AnOpenPath_KeepsItsEnds_AndHasOneSegmentLessThanCorners()
    {
        var path = Path([0, 0], [3000, 0], [3000, 1500]);
        Assert.Null(path.Problem(Unit));
        Assert.False(path.Closed);
        Assert.Equal(2, path.Segments.Count);
        Assert.Equal(4500, path.Length / Mm, 6);
    }

    [Fact]
    public void APathThatEndsWhereItStarts_IsClosed_WithoutTheRepeatedPoint()
    {
        var path = Path([0, 0], [3000, 0], [3000, 1500], [0, 1500], [0, 0.1]);
        Assert.Null(path.Problem(Unit));
        Assert.True(path.Closed);
        Assert.Equal(4, path.Segments.Count);
        Assert.Equal(9000, path.Length / Mm, 0);
        Assert.Equal(path.Segments[0].From, path.Segments[3].To); // Revit wants the very same point, not one beside it
    }

    [Fact]
    public void ThereAndBack_IsNoClosedPath()
    {
        Assert.Contains("runs back over itself at points[1]", Path([0, 0], [3000, 0], [0, 0]).Problem(Unit));
        Assert.Contains("runs back over itself at points[1]", Path([0, 0], [3000, 0], [1000, 0]).Problem(Unit));
        Assert.Contains("runs back over itself at points[0]", Path([1000, 0], [3000, 0], [3000, 1000], [2000, 0], [1000, 0]).Problem(Unit));
    }

    [Fact]
    public void AStraightCornerInTheMiddle_IsAllowed() => Assert.Null(Path([0, 0], [1000, 0], [3000, 0]).Problem(Unit));

    [Fact]
    public void AJunction_IsRefused_WithBothPoints()
    {
        var problem = Path([0, 0], [3000, 0], [3000, 1500], [1000, 1500], [3000, 0], [5000, 0]).Problem(Unit);
        Assert.Contains("points[1] and points[4] are the same place", problem);
        Assert.Contains("one item per branch", problem);
    }

    [Fact]
    public void ASlopingPath_IsRefused_AndSaysWhatFollowsAStair()
    {
        var problem = Path([0, 0, 0], [3000, 0, 1500]).Problem(Unit);
        Assert.Contains("points[1] is 1500 mm higher than points[0]", problem);
        Assert.Contains("element", problem);
        Assert.Contains("points[1] is 200 mm lower than points[0]", Path([0, 0, 200], [3000, 0, 0]).Problem(Unit));
    }

    [Fact]
    public void TheHeight_IsOnlyWorthANote_WhenTheTypeSaysSomethingElse()
    {
        Assert.Null(RailingPath.HeightNote(1000 * Mm, 1000.4 * Mm, Unit));
        Assert.Null(RailingPath.HeightNote(null, 1000 * Mm, Unit));
        Assert.Null(RailingPath.HeightNote(1000 * Mm, null, Unit));
        var note = RailingPath.HeightNote(1000 * Mm, 1025 * Mm, Unit);
        Assert.Contains("1025 mm above its path", note);
        Assert.Contains("1000 mm", note);
    }
}
