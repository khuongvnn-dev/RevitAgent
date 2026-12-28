using RevitAgent.Contracts.Bridge.Mep;

namespace RevitAgent.Tests.Bridge;

/// <summary>The note about elements that were named for insulation and got none (<see cref="MepInsulation"/>).</summary>
public class MepInsulationTests
{
    [Fact]
    public void ElementsThatTakeNone_AreNamedByCategory_WithTheReason()
    {
        Assert.Equal(
            "NOT insulated: 12, 14 (Conduits); 13 (Mechanical Equipment); 15 (Pipe Insulations, a cover itself). Only pipes, ducts and their fittings and accessories take insulation.",
            MepInsulation.Without([(12, "Conduits", false), (13, "Mechanical Equipment", false), (14, "Conduits", false), (15, "Pipe Insulations", true)]));
    }

    [Fact]
    public void WhenAllGotIt_NothingIsSaid() => Assert.Null(MepInsulation.Without([]));

    [Fact]
    public void ALongList_IsCut_AndSaysHowManyMore()
    {
        var note = MepInsulation.Without(Enumerable.Range(1, 25).Select(i => ((long)i, "Cable Trays", false)));
        Assert.Contains("19, 20 (+5 more) (Cable Trays)", note);
    }
}
