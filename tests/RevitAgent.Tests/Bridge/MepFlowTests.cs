using RevitAgent.Contracts.Bridge.Mep;

namespace RevitAgent.Tests.Bridge;

/// <summary>
/// To which side the branch of a tee bends, told by the equipment and terminals that are connected (<see cref="MepFlow"/>). Runs 1 and 2 are the
/// main and 3 is the branch of a tee that is not made yet. AHU, terminals and the like are told by what their connectors do.
/// </summary>
public class MepFlowTests
{
    // ---- the head of the system is connected ----

    [Fact]
    public void ASupplyBranch_BendsToTheAirHandler() // the air comes from there
    {
        Assert.Equal(0, Side(true, "1-10 source", "2-20 sink", "3-30 sink"));
        Assert.Equal(1, Side(true, "1-20 sink", "2-10 source", "3-30 sink"));
    }

    [Fact]
    public void AReturnBranch_BendsToTheAirHandler() // the air leaves there
    {
        Assert.Equal(0, Side(false, "1-10 sink", "2-20 source", "3-30 source"));
        Assert.Equal(1, Side(false, "1-20 source", "2-10 sink", "3-30 source"));
    }

    [Fact]
    public void WhatHangsBetweenTheHeadAndTheTee_ChangesNothing() =>
        Assert.Equal(0, Side(true, "1-4", "4-21 sink", "4-5", "5-22 sink", "5-10 source", "2-20 sink", "3-30 sink"));

    [Fact]
    public void ABranchWithoutTerminals_GoesByTheSystem()
    {
        Assert.Equal(0, Side(true, "1-10 source"));
        Assert.Equal(1, Side(false, "2-10 sink"));
        Assert.Null(Side(null, "1-10 source")); // refrigerant, for example
        Assert.Equal(0, Side(null, "1-10 source", "3-30 sink")); // the branch tells it
    }

    // ---- it is not connected yet ----

    [Fact]
    public void WithoutAHead_TheOnlyOpenEnd_IsWhereItComes()
    {
        Assert.Equal(1, Side(true, "1-20 sink", "3-30 sink"));
        Assert.Equal(0, Side(false, "2-20 source", "3-30 source"));
        Assert.Equal(1, Side(true, "1-4", "4-20 sink", "2-5", "5-21 sink", "5-6", "3-30 sink", "4 closed", "5 closed")); // run 6 is open
    }

    [Fact]
    public void WithSeveralOpenEnds_NothingIsDecided()
    {
        Assert.Null(Side(true)); // three bare ducts
        Assert.Null(Side(true, "1-20 sink", "1-4", "3-30 sink"));
        Assert.Null(Side(true, "1-20 sink", "3-30 sink", "3-4")); // the air handler can come on the branch
        Assert.Null(Side(true, "1-20 sink")); // so it can here
        Assert.Null(Side(true, "1-20 sink", "2-21 sink", "3-30 sink")); // and here it is nowhere
    }

    // ---- other answers are possible ----

    [Fact]
    public void AHeadOnTheBranch_FeedsBothSides()
    {
        Assert.Null(Side(true, "1-20 sink", "2-21 sink", "3-10 source"));
        Assert.Null(Side(true, "1-20 sink", "3-10 source"));
        Assert.Null(Side(false, "1-20 source", "2-21 source", "3-10 sink"));
        Assert.Null(Side(true, "1-20 sink", "2-21 sink", "3-10 source", "3-30 sink"));
    }

    [Fact]
    public void AHeadOnBothSides_OrARing_StaysOpen()
    {
        Assert.Null(Side(true, "1-10 source", "2-11 source", "3-30 sink"));
        Assert.Null(Side(true, "1-4", "4-2", "4-10 source", "3-30 sink"));
    }

    [Fact]
    public void AnElementOfUnknownRole_CountsOnlyWhereItMatters()
    {
        Assert.Null(Side(true, "1-10 source", "2-20 unknown", "3-30 sink"));
        Assert.Null(Side(true, "1-10 source", "2-20 sink", "3-30 unknown"));
        Assert.Equal(0, Side(true, "1-10 source", "1-4", "4-20 unknown", "2-21 sink", "3-30 sink")); // the head is on that side anyway
        Assert.Null(Side(true, "1-20 unknown", "3-30 sink"));
    }

    [Fact]
    public void EquipmentCountsByTheConnectorThatIsReached()
    {
        // The supply duct is on connector 1 of the air handler, the return duct on 2.
        MepRole Role(long id, int by) => id != 10 ? MepRole.Sink : by == 1 ? MepRole.Source : MepRole.Sink;
        Dictionary<long, MepLink[]> net = new() { [1] = [Tee, new(Far, 10, 1)], [2] = [Tee, new(Far, 20, 1)], [3] = [Tee, new(Far, 30, 1)] };

        Assert.Equal(0, MepFlow.Side(net.GetValueOrDefault, Role, true, (1, Origin), (2, Origin), (3, Origin)));
        net[1] = [Tee, new(Far, 10, 2)];
        Assert.Null(MepFlow.Side(net.GetValueOrDefault, Role, true, (1, Origin), (2, Origin), (3, Origin)));
    }

    [Fact]
    public void ALargeNetwork_IsLeftOpen_UnlessTheHeadIsNear()
    {
        string[] Chain(int n) => [.. Enumerable.Range(0, n).Select(i => (i == 0 ? "2" : (99 + i).ToString()) + "-" + (100 + i)), $"{99 + n}-20 sink"];

        Assert.Equal(0, Side(true, ["1-10 source", "3-30 sink", .. Chain(MepFlow.Most - 10)]));
        Assert.Null(Side(true, ["1-10 source", "3-30 sink", .. Chain(MepFlow.Most + 10)])); // another air handler may stand behind it
    }

    // ---- roles and systems ----

    [Theory]
    [InlineData("Out", false, false, null, "Source")]
    [InlineData("In", false, false, null, "Sink")]
    [InlineData("In", false, false, true, "Sink")] // a box or coil on a supply that is not its base equipment
    [InlineData("Bidirectional", true, false, true, "Source")]
    [InlineData("Bidirectional", true, false, false, "Sink")]
    [InlineData(null, false, true, true, "Sink")]
    [InlineData(null, false, true, false, "Source")]
    [InlineData("Out", false, true, true, "Unknown")] // a supply diffuser that blows into the duct: the family is wrong, or the system
    [InlineData("Out", true, false, false, "Unknown")]
    [InlineData("Bidirectional", false, false, true, "Unknown")]
    [InlineData("Bidirectional", true, false, null, "Unknown")]
    public void AConnector_DoesWhatItsFamilySays_ElseWhatIsUsualInItsSystem(string? assigned, bool isHead, bool isTerminal, bool? supplies, string role) =>
        Assert.Equal(role, MepFlow.Role(assigned, isHead, isTerminal, supplies).ToString());

    [Theory]
    [InlineData("SupplyAir", "", true)]
    [InlineData("DomesticColdWater", "", true)]
    [InlineData("FireProtectWet", "", true)]
    [InlineData("ReturnAir", "", false)]
    [InlineData("ExhaustAir", "", false)]
    [InlineData("ReturnHydronic", "", false)]
    [InlineData("Sanitary", "", false)]
    [InlineData("OtherPipe", "Condensate drain", false)]
    [InlineData("OtherPipe", "Refrigerant", null)]
    [InlineData("Vent", "", null)]
    [InlineData("OtherAir", "", null)]
    [InlineData(null, "", null)]
    public void SystemsThatCarryTheFlowAway_AreTold(string? classification, string name, bool? supplies) => Assert.Equal(supplies, MepFlow.Supplies(classification, name));

    // ---- helpers ----

    private static readonly Vec Origin = new(0, 0, 0);
    private static readonly Vec Far = new(9, 0, 0);
    private static readonly MepLink Tee = new(Origin);

    /// <summary>
    /// Links such as "1-4", and "4-20 sink" where the second one is equipment. A run with one link has its other end open, except when there is
    /// "4 closed"; runs 1 to 3 have their first end at the tee, and the other one is open only when nothing is joined to it.
    /// </summary>
    private static int? Side(bool? supplies, params string[] links)
    {
        var net = new Dictionary<long, List<MepLink>> { [1] = [Tee], [2] = [Tee], [3] = [Tee] };
        var roles = new Dictionary<long, MepRole>();
        List<MepLink> Of(long id) => net.TryGetValue(id, out var found) ? found : net[id] = [];
        foreach (var link in links.Where(l => !l.EndsWith("closed", StringComparison.Ordinal)))
        {
            var parts = link.Split('-', ' ');
            var (from, to) = (long.Parse(parts[0]), long.Parse(parts[1]));
            Of(from).Add(new MepLink(Far, to, 1));
            if (parts.Length == 3)
            {
                roles[to] = Enum.Parse<MepRole>(parts[2], ignoreCase: true);
            }
            else
            {
                Of(to).Add(new MepLink(Far, from, 1));
            }
        }

        foreach (var (id, ends) in net.Where(n => n.Value.Count < 2 && !links.Contains(n.Key + " closed")))
        {
            ends.Add(new MepLink(Far));
        }

        return MepFlow.Side(id => net.GetValueOrDefault(id), (id, _) => roles[id], supplies, (1, Origin), (2, Origin), (3, Origin));
    }
}
