using System.Globalization;
using RevitAgent.Contracts.Bridge.Mep;

namespace RevitAgent.Tests.Bridge;

/// <summary>
/// The side of a level drain on which the water leaves (<see cref="MepDownstream"/>). The networks with places in millimetres are cut out of
/// a real condensate drain; a tee stands between the pipes 1 and 2 and is not in them.
/// </summary>
public class MepDownstreamTests
{
    private const double Mm = 1 / 304.8;

    // ---- networks of a real drain ----

    [Fact]
    public void OneSideRisesToAnElbow_TheOtherReachesAStack_WaterLeavesThroughTheStack()
    {
        var net = Net(
            "1 pipe 25149.8 11745 20250 > 25149.8 11549.6 20250",
            "3 part 25149.8 11549.6 20250 > 25149.8 11491.6 20308",
            "4 pipe 25149.8 11491.6 20308 > 25149.8 11491.6 20392", // comes down from above
            "2 pipe 25149.8 11824.3 20250 > 25149.8 12851 20250",
            "5 part 25149.8 12851 20250 > 25149.8 12942 20159 > 25149.8 12942 20301",
            "6 pipe 25149.8 12942 20159 > 25149.8 12942 17221", // the stack below
            "7 pipe 25149.8 12942 20301 > 25149.8 12942 21100"); // and above
        Assert.Equal(1, Side(net));
        Assert.Equal(0, MepDownstream.Side(net.Read, (2, net.Tee(2)), (1, net.Tee(1))));
    }

    [Fact]
    public void AShortDropOf84Millimetres_IsEnough_AndTheLongLevelSideIsUpstream()
    {
        var net = Net(
            "1 pipe 25149.8 10166.4 8300 > 25149.8 11433.6 8300",
            "3 part 25149.8 11433.6 8300 > 25149.8 11491.6 8242",
            "4 pipe 25149.8 11491.6 8242 > 25149.8 11491.6 8158",
            "2 pipe 25149.8 10087.1 8300 > 25149.8 4465.3 8300",
            "5 part 25149.8 4465.3 8300 > 25194.4 4419.7 8300 > 25149.8 4386.1 8300", // the next tee of the main
            "6 pipe 25194.4 4419.7 8300 > 29399 4419.7 8300",
            "7 pipe 25149.8 4386.1 8300 > 25149.8 4238.1 8300",
            "8 part 29399 4419.7 8300 > 29459.7 4419.7 8349",
            "9 pipe 29459.7 4419.7 8349 > 29459.7 4419.7 8412.8");
        Assert.Equal(0, Side(net));
    }

    // ---- when it stays open ----

    [Fact]
    public void WhenBothSidesGoDown_OrNone_NothingIsDecided()
    {
        string[] down = ["1 pipe 0 0 0 > 1000 0 0", "3 pipe 1000 0 0 > 1000 0 -500", "2 pipe -50 0 0 > -1000 0 0"];
        Assert.Equal(0, Side(Net(down)));
        Assert.Null(Side(Net([.. down, "4 pipe -1000 0 0 > -1000 0 -500"])));
        Assert.Null(Side(Net("1 pipe 0 0 0 > 1000 0 0", "2 pipe -50 0 0 > -1000 0 0")));
    }

    [Fact]
    public void ASlope_CountsAsDown_FromTwoTenthsOfAPercent()
    {
        Assert.Equal(1, Side(Net("1 pipe 0 0 0 > 1000 0 0", "2 pipe -50 0 0 > -1000 0 0", "3 pipe -1000 0 0 > -3000 0 -20")));
        Assert.Null(Side(Net("1 pipe 0 0 0 > 1000 0 0", "2 pipe -50 0 0 > -1000 0 0", "3 pipe -1000 0 0 > -3000 0 -2")));
    }

    [Fact]
    public void WhatLiesBehindARisingPipe_FlowsToTheTee_AndIsNotFollowed() =>
        Assert.Null(Side(Net("1 pipe 0 0 0 > 1000 0 0", "3 pipe 1000 0 0 > 1000 0 500", "4 pipe 1000 0 500 > 2000 0 500", "5 pipe 2000 0 500 > 2000 0 -900", "2 pipe -50 0 0 > -1000 0 0")));

    [Fact]
    public void TheNetworkEndsAtAFixture()
    {
        var net = Net("1 pipe 0 0 0 > 1000 0 0", "3 fixture 1000 0 0 > 1200 0 0", "4 pipe 1200 0 0 > 1200 0 -900", "2 pipe -50 0 0 > -1000 0 0");
        Assert.Null(Side(net));
    }

    [Fact]
    public void ATap_EntersAMainInItsMiddle_AndBothItsEndsAreFollowed()
    {
        var net = Net("1 pipe 0 0 0 > 1000 0 0", "5 pipe 1500 -900 0 > 1500 -900 -400", "2 pipe -50 0 0 > -1000 0 0");
        net.Add(3, false, (Point("1000 0 0"), 1), (Point("1500 0 0"), 4));
        net.Link(1, Point("1000 0 0"), 3);
        net.Add(4, true, (Point("1500 900 0"), null), (Point("1500 -900 0"), 5)); // the main that the tap sits on
        Assert.Equal(0, Side(net));
    }

    [Fact]
    public void ALoop_Ends_AndALargeNetworkIsLeftOpen()
    {
        var loop = Net("1 pipe 0 0 0 > 1000 0 0", "3 pipe 1000 0 0 > 1000 900 0", "4 pipe 1000 900 0 > -1000 900 0", "5 pipe -1000 900 0 > -1000 0 0", "2 pipe -50 0 0 > -1000 0 0");
        Assert.Null(Side(loop));

        string Level(int i) => $"{i + 3} pipe {1000 + (i * 100)} 0 0 > {1100 + (i * 100)} 0 0";
        string[] both = ["1 pipe 0 0 0 > 1000 0 0", "2 pipe -50 0 0 > -1000 0 0", "900 pipe -1000 0 0 > -1000 0 -500"];
        Assert.Equal(1, Side(Net([.. both, .. Enumerable.Range(0, 150).Select(Level)])));
        Assert.Null(Side(Net([.. both, .. Enumerable.Range(0, 250).Select(Level)]))); // the end of side 0 was not seen
    }

    // ---- which systems ----

    [Theory]
    [InlineData("Sanitary", "Soil", true)]
    [InlineData("Vent", "Vent", true)]
    [InlineData("Storm", "Roof", true)]
    [InlineData("CondensateDrain", "AC", true)]
    [InlineData("OtherPipe", "Condensate drain", true)]
    [InlineData("OtherPipe", "M_ドレン", true)]
    [InlineData("OtherPipe", "Nước ngưng", true)]
    [InlineData("OtherPipe", "Refrigerant 2 way", false)]
    [InlineData("Sanitary", "Pumped drain", false)]
    [InlineData("Sanitary", "ポンプアップ排水", false)]
    [InlineData("SupplyHydronic", "Drain of the chiller", false)]
    [InlineData("DomesticColdWater", "Cold water", false)]
    public void OnlyDrainsWithoutAPump_RunByGravity(string classification, string name, bool gravity) => Assert.Equal(gravity, MepDownstream.IsGravity(classification, name));

    // ---- helpers ----

    private static int? Side(Network net) => MepDownstream.Side(net.Read, (1, net.Tee(1)), (2, net.Tee(2)));

    private static Vec Point(string text)
    {
        var p = text.Split(' ').Select(t => double.Parse(t, CultureInfo.InvariantCulture) * Mm).ToArray();
        return new Vec(p[0], p[1], p[2]);
    }

    /// <summary>Elements from lines "id pipe|part|fixture x y z > x y z ..."; ends at one place are connected. The first end of pipes 1 and 2 is at the tee.</summary>
    private static Network Net(params string[] lines)
    {
        var net = new Network();
        var all = lines.Select(l => l.Split(' ', 3)).Select(l => (Id: long.Parse(l[0], CultureInfo.InvariantCulture), Sort: l[1], Ends: l[2].Split(" > ").Select(Point).ToList())).ToList();
        foreach (var e in all.Where(e => e.Sort != "fixture"))
        {
            net.Add(e.Id, e.Sort == "pipe", e.Ends.Select(p => (p, all.Where(o => o.Id != e.Id && o.Ends.Any(q => q.To(p) < Mm)).Select(o => (long?)o.Id).FirstOrDefault())).ToArray());
        }

        return net;
    }

    private sealed class Network
    {
        private readonly Dictionary<long, MepStep> _steps = [];

        public void Add(long id, bool isRun, params (Vec At, long? To)[] ends) => _steps[id] = new MepStep(id, isRun, ends);

        public void Link(long id, Vec at, long to) => _steps[id] = new MepStep(id, _steps[id].IsRun, _steps[id].Ends.Select(e => e.At.To(at) < Mm ? (e.At, to) : e).ToList());

        public Vec Tee(long id) => _steps[id].Ends[0].At;

        public MepStep? Read(long id) => _steps.GetValueOrDefault(id);
    }
}
