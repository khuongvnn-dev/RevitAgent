using RevitAgent.Contracts.Bridge.Checks;

namespace RevitAgent.Tests.Bridge.Checks;

/// <summary>What is said when a change of a size takes a part of a family away. Volumes are given in m3.</summary>
public class BodyLossTests
{
    private const double M3 = 1 / (0.3048 * 0.3048 * 0.3048);
    private static readonly (long Before, long Now) SameType = (7, 7);

    [Fact]
    public void AFrameThatVanishes_IsTold()
    {
        var note = BodyLoss.Note("Door: 900", 12, SameType, Body("Frame:0.02", "Frame:0.01", "Panel:0.07", "Handle:0.001"), Body("Panel:0.07", "Handle:0.001"));
        Assert.StartsWith("'Door: 900' lost a part of its body (seen at element 12): 4 solids with 0.101 m3 before, 2 solids with 0.071 m3 now (Frame -2). ", note);
    }

    [Fact]
    public void AnEmptyBody_IsTold() =>
        Assert.StartsWith("'Door: 900' lost its whole body (seen at element 12): 1 solid with 0.07 m3 before, none now. ", BodyLoss.Note("Door: 900", 12, SameType, Body("Panel:0.07"), Body()));

    [Fact]
    public void AnotherSizeOrOneMorePart_IsNoLoss()
    {
        Assert.Null(BodyLoss.Note("Door", 1, SameType, Body("Panel:0.07"), Body("Panel:0.02")));
        Assert.Null(BodyLoss.Note("Door", 1, SameType, Body("Panel:0.07"), Body("Panel:0.02", "Frame:0.02")));
    }

    /// <summary>A window with a frame became one without, and its sill height was set in the same call: "lost a part of its body" was wrong.</summary>
    [Fact]
    public void AnotherType_HasItsOwnParts_AndLostNothing()
    {
        Assert.Null(BodyLoss.Note("Window", 1, (7, 8), Body("Frame:0.02", "Panel:0.07"), Body("Panel:0.07")));
        Assert.Null(BodyLoss.Note("Window", 1, (7, 8), Body("Panel:0.07"), Body()));
    }

    [Fact]
    public void ALossInTheFamilyItself_HasNoNameOfAPart() =>
        Assert.Contains("2 solids with 0.03 m3 before, 1 solid with 0.02 m3 now. The values", BodyLoss.Note("Door", 1, SameType, Body(":0.01", ":0.02"), Body(":0.02")));

    private static List<(string? Part, double Volume)> Body(params string[] solids) =>
        [.. solids.Select(s => s.Split(':')).Select(s => (s[0].Length == 0 ? null : s[0], double.Parse(s[1], System.Globalization.CultureInfo.InvariantCulture) * M3))];
}
