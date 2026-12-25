using RevitAgent.Contracts.Bridge;
using Xunit;

namespace RevitAgent.Tests.Bridge;

/// <summary>Whether a new family instance counts as placed. The numbers of the first case were read from Revit 2024.</summary>
public sealed class PlacementCheckTests
{
    private const double Millimeter = 1 / 304.8;

    private static string? Problem((double X, double Y) asked, (double X, double Y)? at, bool hasShape, bool typeHasShape = true, double reach = Millimeter) =>
        PlacementCheck.Problem(asked, at, reach, hasShape, () => typeHasShape);

    [Fact]
    public void AnInstanceWithoutShapeAtTheOrigin_IsNotPlaced()
    {
        Assert.Equal("it has no shape and no place", Problem((1319.0, 334.6), (0, 0), hasShape: false));
        Assert.Equal("it has no shape", Problem((0, 0), (0, 0), hasShape: false)); // asked for at the origin: only the shape tells
        Assert.Equal("it has no shape", Problem((5, 5), null, hasShape: false, typeHasShape: false));
    }

    [Fact]
    public void AnInstanceAtAnotherPlace_IsNotPlaced() =>
        Assert.Equal("it stands at another place", Problem((10, 10), (10, 12), hasShape: true));

    [Fact]
    public void WhereItWasAskedFor_IsPlaced()
    {
        Assert.Null(Problem((10, 10), (10 + (Millimeter / 2), 10), hasShape: true));
        Assert.Null(Problem((10, 10), (10, 10.4), hasShape: true, reach: 0.5)); // a door on the axis of its wall
        Assert.Null(Problem((10, 10), null, hasShape: true)); // a family without a location point, seen by its shape
    }

    [Fact]
    public void AFamilyThatOnlyDrawsLines_NeedsNoShape() =>
        Assert.Null(Problem((10, 10), (10, 10), hasShape: false, typeHasShape: false));

    [Fact]
    public void TheTypeIsOnlyLookedAt_WhenTheInstanceShowsNoShape() =>
        Assert.Null(PlacementCheck.Problem((1, 1), (1, 1), Millimeter, hasShape: true, () => throw new InvalidOperationException()));
}
