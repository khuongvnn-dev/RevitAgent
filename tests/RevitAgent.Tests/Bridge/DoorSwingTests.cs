using RevitAgent.Contracts.Bridge;
using RevitAgent.Contracts.Bridge.Checks;

namespace RevitAgent.Tests.Bridge;

/// <summary>The opening side of a door, read from the arcs of its plan symbol. The door stands at the origin in a wall along x and faces +y.</summary>
public class DoorSwingTests
{
    private const double Width = 3;
    private const double Wall = 0.6;

    [Theory]
    [InlineData(1, 1)]
    [InlineData(1, -1)]
    [InlineData(-1, 1)]
    [InlineData(-1, -1)]
    public void OneLeaf_HasASideAndAHinge(int side, int hinge)
    {
        var swing = Read(Leaf(hinge * Width / 2, side));

        Assert.Equal((side, hinge, 1), (swing.Side, swing.Hinge, swing.Leaves));
        Assert.Equal([hinge * Width / 2, side * Wall / 2], swing.HingePoint!);
    }

    [Fact]
    public void TwoLeaves_HaveASideButNoHinge()
    {
        var swing = Read(Leaf(-Width, 1), Leaf(Width, 1));

        Assert.Equal((1, 0, 2), (swing.Side, swing.Hinge, swing.Leaves));
        Assert.Null(swing.HingePoint);
    }

    [Fact]
    public void ASwingDoor_OpensToBothSides()
    {
        var swing = Read(Leaf(Width / 2, 1), Leaf(Width / 2, -1));

        Assert.Equal((0, 1), (swing.Side, swing.Hinge));
    }

    [Fact]
    public void WithoutArcs_NothingIsKnown() => Assert.Equal(0, Read().Leaves);

    [Fact]
    public void SmallArcsAndCircles_AreNoSwing()
    {
        var handle = new DoorSwing.Arc([1, 1], 0.1, 90, [1, 1.1], [1.1, 1]);
        var table = new DoorSwing.Arc([0, 0], 3, 360, [3, 0], [-3, 0], [3, 0]);
        var farAway = new DoorSwing.Arc([0, 8], 3, 90, [3, 8], [0, 11]);

        Assert.Equal(0, Read(handle, table, farAway).Leaves);
        Assert.Equal(1, Read(handle, Leaf(Width / 2, 1)).Leaves);
    }

    [Fact]
    public void AWallAtAnAngle_ReadsTheSame()
    {
        var (sin, cos) = (Math.Sin(0.7), Math.Cos(0.7));
        double[] Turn(double[] p) => [100 + (p[0] * cos) - (p[1] * sin), 50 + (p[0] * sin) + (p[1] * cos)];
        var leaf = Leaf(-Width / 2, -1);
        var swing = DoorSwing.Read([100, 50], [-sin, cos], [cos, sin], Wall, [new DoorSwing.Arc(Turn(leaf.Center), leaf.Radius, leaf.Sweep, [.. leaf.Points.Select(Turn)])]);

        Assert.Equal((-1, -1), (swing.Side, swing.Hinge));
    }

    /// <summary>A window as measured in a model, in mm: 600 wide in a wall along x, facing -y with its hand to +x, drawn with the hinge at -x and open to +y.</summary>
    [Fact]
    public void ACasementThatOpensAgainstItsFacing_IsReadFromTheDrawing()
    {
        const double Mm = 1 / 304.8;
        double[] hinge = [6525 * Mm, 15545 * Mm];
        var arc = new DoorSwing.Arc(hinge, 600 * Mm, 90, [hinge[0] + (600 * Mm), hinge[1]], [hinge[0] + (424 * Mm), hinge[1] + (424 * Mm)], [hinge[0], hinge[1] + (600 * Mm)]);
        var swing = DoorSwing.Read([6825 * Mm, 15470 * Mm], [0, -1], [1, 0], 150 * Mm, [arc]);

        Assert.Equal((-1, -1, 1), (swing.Side, swing.Hinge, swing.Leaves));
        Assert.Empty(swing.NotSeen("no plan"));
    }

    [Theory]
    [InlineData(1, 1)]
    [InlineData(-1, 1)]
    [InlineData(1, -1)]
    [InlineData(-1, -1)]
    public void AnotherInstanceOfTheType_HasTheSameSwing_AlsoTurnedAndFlipped(int facing, int hand)
    {
        var known = Read(Leaf(Width / 2, -1)); // hinge at its hand, open against its facing
        var other = known.For([100, 50], [facing, 0], [0, hand]);

        Assert.Equal((-1, 1, 1), (other.Side, other.Hinge, other.Leaves));
        Assert.Equal([100 - (facing * Wall / 2), 50 + (hand * Width / 2)], other.HingePoint!);
        Assert.Null(Read(Leaf(-Width, 1), Leaf(Width, 1)).For([100, 50], [facing, 0], [0, hand]).HingePoint);
    }

    [Fact]
    public void WhatIsNotDrawn_IsNotCompared()
    {
        string Told(DoorSwing swing) => string.Join("; ", swing.NotSeen("no plan shows it").Select(n => string.Join(",", n.Properties) + ": " + n.Why));
        Assert.Equal("opens_to,hinge_at: no plan shows it", Told(Read()));
        Assert.Equal("hinge_at: the family has hinges at both ends", Told(Read(Leaf(-Width, 1), Leaf(Width, 1))));
        Assert.Equal("opens_to: the family opens to both sides", Told(Read(Leaf(Width / 2, 1), Leaf(Width / 2, -1))));
        Assert.Equal("hinge_at: the family has hinges at both ends; opens_to: the family opens to both sides", Told(Read(Leaf(-Width, 1), Leaf(Width, -1)))); // both are told, not only the first
    }

    /// <summary>A window at (6825, 15470) whose arc is drawn at detail level Fine only: it opens away from its facing, with the hinge against its hand.</summary>
    [Fact]
    public void TheArcOfACasement_ReadInAPlanAtDetailFine_GivesItsSideAndItsHinge()
    {
        const double Mm = 1 / 304.8;
        double[] hinge = [6525 * Mm, 15470 * Mm];
        var arc = new DoorSwing.Arc(hinge, 600 * Mm, 90, [hinge[0] + (600 * Mm), hinge[1]], [hinge[0] + (424 * Mm), hinge[1] + (424 * Mm)], [hinge[0], hinge[1] + (600 * Mm)]);
        var swing = DoorSwing.Read([6825 * Mm, 15470 * Mm], [0, -1], [1, 0], 150 * Mm, [arc]);
        Assert.Equal((-1, -1), (swing.Side, swing.Hinge));
        Assert.Equal([6525, 15470], swing.HingePoint!.Select(v => Math.Round(v / Mm, 3)));
        Assert.Equal(-1, DoorSwing.SideOf([6825 * Mm, 16000 * Mm], [6825 * Mm, 15470 * Mm], [0, -1], 0.003)); // asked [x, 16000]: opens to [0, 1]
    }

    [Theory]
    [InlineData(1, 1, false, false)]
    [InlineData(-1, 1, true, false)]
    [InlineData(1, -1, false, true)]
    [InlineData(-1, -1, true, true)]
    [InlineData(0, 0, false, false)]
    public void Flips_WhatIsNotAsAsked(int side, int hinge, bool facing, bool hand) =>
        Assert.Equal((facing, hand), Read(Leaf(Width / 2, 1)).Flips(side, hinge));

    [Fact]
    public void Flips_WithoutASwing_TrustTheFacingAndLeaveTheHand()
    {
        Assert.Equal((true, false), Read().Flips(-1, -1));
        Assert.Equal((false, false), Read().Flips(1, 1));
    }

    [Fact]
    public void Flips_ALeafThatOpensBothWays_StaysAsItIs() =>
        Assert.Equal((false, false), Read(Leaf(Width / 2, 1), Leaf(Width / 2, -1)).Flips(-1, 1));

    [Theory]
    [InlineData(0, 5, 1)]
    [InlineData(3, -5, -1)]
    [InlineData(9, 0.001, 0)]
    public void SideOf_TellsTheSideOfTheWall(double x, double y, int side) => Assert.Equal(side, DoorSwing.SideOf([x, y], [0, 0], [0, 1], 0.003));

    private static DoorSwing Read(params DoorSwing.Arc[] arcs) => DoorSwing.Read([0, 0], [0, 1], [1, 0], Wall, arcs);

    /// <summary>A leaf hinged at x on the face of the wall it opens to: a quarter circle from the closed to the open leaf.</summary>
    private static DoorSwing.Arc Leaf(double x, int side)
    {
        double[] hinge = [x, side * Wall / 2];
        return new DoorSwing.Arc(hinge, Width, 90, [.. new[] { 0, 0.5, 1 }.Select(t => t * Math.PI / 2)
            .Select(a => new[] { hinge[0] - (Math.Sign(x) * Width * Math.Cos(a)), hinge[1] + (side * Width * Math.Sin(a)) })]);
    }

    /// <summary>A check that was not allowed to look closer says so, and does not send the agent to a tool that is refused for the same reason.</summary>
    [Fact]
    public void WithoutTheRightToMakeAPlan_TheReasonSaysWhatIsMissing()
    {
        var why = DoorSwing.NoPlanMayBeMade("Level 1");
        Assert.Contains("'Level 1'", why, StringComparison.Ordinal);
        Assert.Contains("no temporary one was made", why, StringComparison.Ordinal);
        Assert.Contains("sandbox copy", why, StringComparison.Ordinal);
        Assert.Contains(RevitAgent.Core.Policy.ActionGuard.DashboardSwitch, why, StringComparison.Ordinal);
        Assert.DoesNotContain("view_export_image", why, StringComparison.Ordinal);
    }

    /// <summary>Each reason has its own way out: ask the owner, make a copy, wait, look elsewhere, or nothing at all.</summary>
    [Fact]
    public void EveryReasonWhyNoSwingIsKnown_IsAnotherOne()
    {
        string[] reasons =
        [
            DoorSwing.NoPlanMayBeMade("L1", CheckVocabulary.NoGrant), DoorSwing.NoPlanMayBeMade("L1", CheckVocabulary.Original), DoorSwing.NoPlanMayBeMade("L1", CheckVocabulary.NotNow),
            DoorSwing.NoPlanMayBeMade("L1", string.Empty), DoorSwing.NoPlanShowsIt("L1"), DoorSwing.NotInOwnPlan("L1"), DoorSwing.DrawsNone,
        ];
        Assert.Equal(reasons.Length, reasons.Distinct().Count());
        Assert.Contains(RevitAgent.Core.Policy.ActionGuard.DashboardSwitch, reasons[0], StringComparison.Ordinal);
        Assert.DoesNotContain("sandbox", reasons[0], StringComparison.Ordinal);
        Assert.Contains("sandbox_copy_model", reasons[1], StringComparison.Ordinal);
        Assert.DoesNotContain(RevitAgent.Core.Policy.ActionGuard.DashboardSwitch, reasons[1], StringComparison.Ordinal);
        Assert.All(reasons[..6], r => Assert.DoesNotContain("draws no swing", r, StringComparison.Ordinal)); // only a plan that showed it proves that
    }
}
