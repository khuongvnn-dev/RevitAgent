using RevitAgent.Contracts.Bridge.Checks;

namespace RevitAgent.Tests.Bridge.Checks;

/// <summary>The opening of a door in a wall from -3000 to 5000, 3000 high and 200 thick; the door stands at 0.</summary>
public class HostHoleTests
{
    private const double Mm = 1 / 304.8;

    [Fact]
    public void TheOpeningOfADoorIsMeasured_NotTheWallAndNotItsNeighbour()
    {
        var hole = HostHole.Around([.. Jambs(-3000, 5000, 0, 3000), .. Jambs(-325, 325, 0, 2000), .. Jambs(1500, 2400, 0, 2000)], 0, 650 * Mm);
        Assert.Equal((650.0, 2000.0), Size(hole));
    }

    [Fact]
    public void AWindowBeginsAtItsSill_AndOneAboveADoorIsAnother()
    {
        (P3, P3)[] wall = [.. Jambs(-3000, 5000, 0, 3000), .. Jambs(-450, 450, 0, 2000), .. Jambs(-300, 300, 2200, 2700)];
        Assert.Equal((600.0, 500.0), Size(HostHole.Around(wall, 2200 * Mm, 600 * Mm)));
        Assert.Equal((900.0, 2000.0), Size(HostHole.Around(wall, 0, 900 * Mm)));
    }

    [Fact]
    public void WithoutAnOpening_NothingIsMeasured()
    {
        Assert.Null(HostHole.Around([], 0, 650 * Mm));
        Assert.Null(HostHole.Around(Jambs(-3000, 5000, 0, 3000), 0, 8000 * Mm)); // the ends of the wall
        Assert.Null(HostHole.Around([.. Jambs(-3000, 5000, 0, 3000), .. Jambs(-1600, -700, 0, 2000), .. Jambs(700, 1600, 0, 2000)], 0, 650 * Mm)); // between two doors
    }

    private static (double Width, double Height) Size(Box? box) => (Math.Round((box!.Value.Max.X - box.Value.Min.X) / Mm, 3), Math.Round((box.Value.Max.Z - box.Value.Min.Z) / Mm, 3));

    /// <summary>The upright edges on both faces of the wall, and the level ones above.</summary>
    private static IEnumerable<(P3, P3)> Jambs(double left, double right, double low, double high)
    {
        foreach (var y in new[] { -100.0, 100.0 })
        {
            yield return (P(left, y, low), P(left, y, high));
            yield return (P(right, y, high), P(right, y, low));
            yield return (P(left, y, high), P(right, y, high));
        }
    }

    private static P3 P(double x, double y, double z) => new(x * Mm, y * Mm, z * Mm);
}
