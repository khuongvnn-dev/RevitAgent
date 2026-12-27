using RevitAgent.Contracts.Bridge.ShopDrawing;

namespace RevitAgent.Tests.Bridge.ShopDrawing;

/// <summary>An opening across the ridge of a roof (40 degrees, 230 mm thick, so 300.2 mm plumb), judged by volumes. Lengths in mm.</summary>
public class CutVolumeTests
{
    private const double Mm = 1 / 304.8;
    private const double Depth = 230 / 0.766044443;
    private const double Roof = 20_000 * 6000 * Depth;

    private static readonly double[][] Outline = [.. new[] { (18_700, 2700), (19_300, 2700), (19_300, 3300), (18_700, 3300) }.Select(p => new[] { p.Item1 * Mm, p.Item2 * Mm })];

    /// <summary>The opening that was cut, as the lengths of its sides; <paramref name="left"/>: how wide a strip of the outline is still solid.</summary>
    private static CutVolume Cut(double width, double height, double left = 0, double outside = Roof - (600 * 600 * Depth)) => new(
        Cubic(Roof), Cubic(600 * 600 * Depth), Cubic(outside), Cubic(Roof - (((width * height) - (600 * left)) * Depth)), Cubic(600 * left * Depth));

    private static double Cubic(double mm3) => mm3 * Mm * Mm * Mm;

    [Fact]
    public void ACutAsLargeAsItsOutline_IsRight_AlsoWithTheEdgesOfAMillimetre()
    {
        Assert.True(Cut(600, 600).IsSound(Outline));
        Assert.Null(Cut(600, 600).Wrong(Outline));
        Assert.Null(Cut(602, 602).Wrong(Outline));
        Assert.Null(Cut(600, 600, left: 2).Wrong(Outline));
    }

    [Fact]
    public void ACutThatTakesMore_OrLeavesSomething_IsTold()
    {
        Assert.Equal("more of the host is gone than the outline (10 % more)", Cut(600, 660).Wrong(Outline));
        Assert.Equal("the host is still solid in a part of the outline (5 % of it)", Cut(600, 600, left: 30).Wrong(Outline));
        Assert.Equal("the host is still solid in a part of the outline (100 % of it)", Cut(600, 600, left: 600).Wrong(Outline));
    }

    [Fact]
    public void NumbersThatContradictEachOther_SayNothing()
    {
        Assert.False(Cut(600, 600, outside: Roof).IsSound(Outline)); // Revit gave the whole roof back instead of what is outside
        Assert.False(new CutVolume(1, 0, 1, 1, 0).IsSound(Outline)); // nothing of the host in the outline
    }
}
