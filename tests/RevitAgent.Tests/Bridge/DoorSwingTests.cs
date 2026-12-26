using RevitAgent.Contracts.Bridge;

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
}
