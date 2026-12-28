using RevitAgent.Contracts.Bridge.Checks;

namespace RevitAgent.Tests.Bridge.Checks;

/// <summary>The faces of a host are kept from item to item until its measures say that it has another shape.</summary>
public class HostStampTests
{
    private static readonly double[] Slab = [0, 0, -1, 80, 20, 0, 1600, 1600]; // box, area, volume; feet

    private static bool IsSame(int changed, double value)
    {
        var now = Slab.ToArray();
        now[changed] = value;
        return new HostStamp(Slab).IsSame(new HostStamp(now));
    }

    [Theory]
    [InlineData(6, 1600, true)] // a box was set on it
    [InlineData(7, 1599.98, false)] // the box is let into it: 100 x 100 x 50 mm
    [InlineData(6, 1599.9, false)] // a hole
    [InlineData(5, 0.01, false)] // it went up
    [InlineData(3, double.NaN, false)]
    public void AHostIsAnotherOne_WhenAMeasureChanged(int changed, double value, bool same) => Assert.Equal(same, IsSame(changed, value));

    [Fact] // a ceiling without a volume
    public void AMissingMeasure_IsTheSameAsAMissingOne()
    {
        Assert.True(new HostStamp([1, double.NaN]).IsSame(new HostStamp([1, double.NaN])));
        Assert.False(new HostStamp([1]).IsSame(new HostStamp([1, 2])));
    }
}
