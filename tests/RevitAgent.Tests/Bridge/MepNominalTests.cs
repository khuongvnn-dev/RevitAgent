using RevitAgent.Contracts.Bridge.Checks;
using RevitAgent.Contracts.Bridge.Mep;

namespace RevitAgent.Tests.Bridge;

/// <summary>Inch and metric pipe sizes that are one nominal size (<see cref="MepNominal"/>), and what may be joined directly because of it.</summary>
public class MepNominalTests
{
    private const double Mm = 1 / 304.8;
    private static readonly MepUnits Units = new("mm");

    [Theory]
    [InlineData(25.4, 25, "1\" = DN 25")]
    [InlineData(25, 25.4, "1\" = DN 25")]
    [InlineData(12.7, 15, "1/2\" = DN 15")]
    [InlineData(19.05, 20, "3/4\" = DN 20")]
    [InlineData(31.75, 32, "1 1/4\" = DN 32")]
    [InlineData(38.1, 40, "1 1/2\" = DN 40")]
    [InlineData(50.8, 50, "2\" = DN 50")]
    [InlineData(63.5, 65, "2 1/2\" = DN 65")]
    [InlineData(76.2, 80, "3\" = DN 80")]
    [InlineData(101.6, 100, "4\" = DN 100")]
    [InlineData(203.2, 200, "8\" = DN 200")]
    public void AnInchSizeAndItsMetricOne_AreAPair(double a, double b, string name)
    {
        Assert.Equal(name, MepNominal.Name(a * Mm, b * Mm));
        Assert.True(MepNominal.IsPair(MepProfile.Round(a * Mm), MepProfile.Round(b * Mm)));
    }

    [Theory]
    [InlineData(25.4, 20)] // 1" and DN 20
    [InlineData(25.4, 32)]
    [InlineData(25, 26)] // close, but no inch size
    [InlineData(65, 80)] // nearer to each other than 1/2" and DN 15
    [InlineData(76.2, 75)] // DN 75 is no name for 3"
    [InlineData(25, 25)]
    [InlineData(25.4, 25.4)]
    public void OtherSizes_AreNone(double a, double b) => Assert.Null(MepNominal.Name(a * Mm, b * Mm));

    [Fact]
    public void OnlyRoundOnes_AreCompared() =>
        Assert.False(MepNominal.IsPair(MepProfile.Rectangular(25.4 * Mm, 25.4 * Mm), MepProfile.Rectangular(25 * Mm, 25 * Mm)));

    [Fact]
    public void ModelCheckJoints_TakesAPairOfPipesAsOneSize_ButNotOfDucts()
    {
        Assert.Empty(Differences(50.8, 50, pipe: true));
        Assert.Empty(Differences(12.7, 15, pipe: true));
        Assert.Equal("size", Assert.Single(Differences(50.8, 40, pipe: true)).What);
        Assert.Equal("size", Assert.Single(Differences(203.2, 200, pipe: false)).What);

        static List<Difference> Differences(double a, double b, bool pipe) => Joints.Differences(End(a, 1, pipe), End(b, -1, pipe));
        static JointEnd End(double size, double way, bool pipe) => new("round", size * Mm, 0, default, new P3(way, 0, 0), new P3(0, 1, 0), pipe);
    }

    [Fact]
    public void AConduit_FitsAFittingOfItsTradeSizeOrOfItsOuterOne()
    {
        Assert.Empty(Joints.Differences(Conduit(23.4, 21), Fitting(21)));
        Assert.Empty(Joints.Differences(Fitting(23.4), Conduit(23.4, 21)));
        Assert.Equal("size", Assert.Single(Joints.Differences(Conduit(23.4, 21), Fitting(27))).What);

        static JointEnd Conduit(double outside, double trade) => new("round", outside * Mm, 0, default, new P3(1, 0, 0), new P3(0, 1, 0), trade: trade * Mm);
        static JointEnd Fitting(double size) => new("round", size * Mm, 0, default, new P3(-1, 0, 0), new P3(0, 1, 0));
    }

    // ---- which fitting goes between a pipe and equipment ----

    [Fact]
    public void APipeOnAConnectorOfTheSameNominalSize_IsJoinedDirectly()
    {
        Assert.Equal("connection", Between("pipe", 25, 25.4));
        Assert.Equal("transition", Between("pipe", 25, 25.4, nominal: false)); // the call names a transition
        Assert.Equal("transition", Between("pipe", 25, 19.05));
        Assert.Equal("transition", Between("duct", 200, 203.2)); // the size of a duct is its real one
        Assert.Equal("connection", Between("duct", 200, 200));
    }

    [Fact]
    public void TwoPipesOfOneNominalSize_StillGetATransition()
    {
        var plan = MepJoints.Plan([Run(1, "pipe", 0, 3000, 25), Run(2, "pipe", 3000, 6000, 25.4)], MepJoints.DefaultTolerance, null, Units);
        Assert.Equal("transition", Assert.Single(plan.Joints).Fitting);
    }

    private static string Between(string domain, double run, double equipment, bool nominal = true)
    {
        var part = new MepPart(9, domain, [new MepEnd(9, new Vec(3000 * Mm, 0, 0), new Vec(-1, 0, 0), MepProfile.Round(equipment * Mm), false)]);
        return Assert.Single(MepJoints.Plan([Run(1, domain, 0, 3000, run), part], MepJoints.DefaultTolerance, null, Units, nominal).Joints).Fitting;
    }

    private static MepPart Run(long id, string domain, double from, double to, double size)
    {
        var (start, end, profile) = (new Vec(from * Mm, 0, 0), new Vec(to * Mm, 0, 0), MepProfile.Round(size * Mm));
        return new MepPart(id, domain, [new MepEnd(id, start, new Vec(-1, 0, 0), profile, true), new MepEnd(id, end, new Vec(1, 0, 0), profile, true)], start, end);
    }
}
