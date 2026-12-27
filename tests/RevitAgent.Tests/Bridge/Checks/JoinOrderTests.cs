using RevitAgent.Contracts.Bridge;
using RevitAgent.Contracts.Bridge.Checks;

namespace RevitAgent.Tests.Bridge.Checks;

/// <summary>
/// Concrete lintels of 175 x 240 mm in the middle of a wall of 365 mm. The walls were drawn over them in a later call, Revit joined them and gave all of the
/// concrete to the walls: 23 of 38 lintels had no body, and both calls had answered "as asked".
/// </summary>
public class JoinOrderTests
{
    private const double CubicMeter = 1 / (0.3048 * 0.3048 * 0.3048);
    private const double Lintel = 1.3 * 0.175 * 0.24 * CubicMeter; // cubic feet
    private const long Wall = 100;
    private const long OldWall = 101;
    private const long Beam = 1;
    private const long OtherBeam = 2;
    private const long Column = 50;

    [Theory]
    [InlineData(0, 1.0, true)] // inside the wall: nothing is left
    [InlineData(0.3, 1.0, true)] // a thin rest, whose stirrups cannot be bent
    [InlineData(0.5, 1.0, false)]
    [InlineData(0.77, 1.0, false)] // a beam that loses both ends to its columns
    [InlineData(1.0, 1.0, false)]
    [InlineData(0, null, true)] // a wall with openings: how much it had is not known, but it had something
    [InlineData(0.01, null, false)]
    [InlineData(0, 0.0, false)] // a family without a body has lost none
    public void IsLost_WhenLessThanHalfOfTheVolumeIsLeft(double own, double? whole, bool expected) => Assert.Equal(expected, JoinOrder.IsLost(own, whole));

    [Fact]
    public void ALintelThatTheWallSwallowed_IsADifference_AndNamesTheWall()
    {
        var check = new Comparison("mm");
        JoinOrder.Compare(check, 0, Lintel, ["wall 100 (items[2])"]);

        var row = Assert.Single(check.Differs);
        Assert.Equal(JoinOrder.OwnVolume, row["what"]);
        Assert.Equal(0.0546, row["asked"]);
        Assert.Equal(0.0, row["got"]);
        Assert.Equal("m3", row["unit"]);
        Assert.StartsWith("nothing is left of it: wall 100 (items[2]) holds its volume (join order).", (string)row["because"]!);
        Assert.Contains("cut_joined", (string)row["because"]!);
    }

    [Fact]
    public void AThinRest_IsToldAsSuch()
    {
        var check = new Comparison("mm");
        JoinOrder.Compare(check, Lintel / 4, Lintel, ["wall 1", "wall 2", "floor 3", "floor 4", "floor 5", "floor 6"]);

        Assert.StartsWith("less than half of it is left: wall 1, wall 2, floor 3, floor 4, floor 5 (+1 more) hold its volume", (string)Assert.Single(check.Differs)["because"]!);
    }

    [Fact]
    public void AnElementThatKeepsItsBody_IsComparedAndRight()
    {
        var check = new Comparison("mm");
        JoinOrder.Compare(check, Lintel * 0.77, Lintel, ["column 7"]);
        JoinOrder.Compare(check, Lintel * 1.8, Lintel, ["wall 7"]); // a join can also make a beam longer
        JoinOrder.Compare(check, 3, null, ["wall 7"]);

        Assert.Empty(check.Differs);
        Assert.Equal(3, check.Count);
    }

    [Fact]
    public void AWallOfUnknownVolume_WithoutABody_IsADifference()
    {
        var check = new Comparison(null);
        JoinOrder.Compare(check, 0, null, ["wall 100"]);

        Assert.Equal("a body of its own", Assert.Single(check.Differs)["asked"]);
    }

    [Theory]
    [InlineData("4 of 4 as asked", 0, "4 of 4 as asked")]
    [InlineData(null, 0, null)]
    [InlineData("4 of 4 as asked", 15, "4 of 4 as asked; but 15 elements that stood there have lost their volume to the new ones, all or most of it: see 'also_changed'")]
    [InlineData(null, 1, "1 element that stood there has lost its volume to the new ones, all or most of it: see 'also_changed'")]
    public void Line_NeverSaysOnlyAsAsked_WhenOthersLostTheirVolume(string? line, int taken, string? expected) => Assert.Equal(expected, JoinOrder.Line(line, taken));

    [Fact]
    public void Cut_TurnsOnlyTheJoinsInWhichTheElementIsCut()
    {
        var model = new Joins((Wall, Beam), (Beam, OldWall));
        var plan = model.Plan(JoinOrder.Cut, [Beam]);

        Assert.Equal([(Beam, Wall)], plan.Pairs);
        Assert.Equal([(Beam, OldWall)], plan.Done);
        Assert.Empty(plan.Alone);
    }

    [Fact]
    public void Cut_WithATarget_LeavesTheOtherJoinsAlone()
    {
        var plan = new Joins((Wall, Beam), (Column, Beam)).Plan(JoinOrder.Cut, [Beam, OtherBeam], Wall);

        Assert.Equal([(Beam, Wall)], plan.Pairs);
        Assert.Equal([OtherBeam], plan.Alone);
    }

    /// <summary>Turning them for the first and turning them back for the second would leave an order that depends on the order of the ids.</summary>
    [Fact]
    public void Cut_BetweenTwoGivenElements_ChangesNothing()
    {
        var plan = new Joins((Beam, OtherBeam), (Wall, Beam), (Wall, OtherBeam)).Plan(JoinOrder.Cut, [Beam, OtherBeam]);

        Assert.Equal([(Beam, Wall), (OtherBeam, Wall)], plan.Pairs);
        Assert.Equal([(Beam, OtherBeam)], plan.Between);
    }

    [Fact]
    public void Join_LeavesOutWhatIsJoinedAlready()
    {
        var plan = new Joins((Wall, Beam)).Plan(JoinOrder.Join, [Beam, OtherBeam], Wall);

        Assert.Equal([(OtherBeam, Wall)], plan.Pairs);
        Assert.Equal([(Beam, Wall)], plan.Done);
    }

    [Fact]
    public void Unjoin_TakesEveryPairOnce_AndOnlyTheTargetWhenThereIsOne()
    {
        var model = new Joins((Beam, OtherBeam), (Wall, Beam));

        Assert.Equal([(Beam, OtherBeam), (Beam, Wall)], model.Plan(JoinOrder.Unjoin, [Beam, OtherBeam]).Pairs);
        Assert.Equal([(Beam, Wall)], model.Plan(JoinOrder.Unjoin, [Beam], Wall).Pairs);
        Assert.Equal([Column], model.Plan(JoinOrder.Unjoin, [Column]).Alone);
    }

    /// <summary>The order of the real house: the lintels first, the walls in a later call. So the wall can ask for it too.</summary>
    [Fact]
    public void BeamsOverWalls_ANewWall_IsCutByTheBeamsThatStoodThere()
    {
        var plan = new Joins((Wall, Beam), (Wall, OtherBeam), (Wall, Column), (Wall, OldWall)).Beams([Wall]);

        Assert.Equal([(Beam, Wall), (OtherBeam, Wall)], plan.Pairs);
        Assert.Empty(plan.Alone);
    }

    [Fact]
    public void BeamsOverWalls_ABeamAndItsWallInOneCall_AreTurnedOnce_AndColumnsStay()
    {
        var plan = new Joins((Wall, Beam), (Column, Beam), (Beam, OldWall)).Beams([Beam, Wall]);

        Assert.Equal([(Beam, Wall)], plan.Pairs);
        Assert.Equal([(Beam, OldWall)], plan.Done);
    }

    [Fact]
    public void BeamsOverWalls_ABeamWithoutAWall_IsNamed_AWallWithoutABeamIsNot()
    {
        var plan = new Joins((Column, Beam)).Beams([Beam, Wall]);

        Assert.Empty(plan.Pairs);
        Assert.Equal([Beam], plan.Alone);
    }

    /// <summary>Joined elements; the first of each pair cuts the second.</summary>
    private sealed class Joins(params (long By, long Of)[] pairs)
    {
        public JoinPlan Plan(string action, long[] ids, long? target = null) => JoinOrder.Plan(action, ids, To, Cuts, target);

        public JoinPlan Beams(long[] asked) => JoinOrder.BeamsOverWalls(asked, To, id => id is Beam or OtherBeam, id => id is Wall or OldWall, Cuts);

        private IEnumerable<long> To(long id) => pairs.Where(p => p.By == id || p.Of == id).Select(p => p.By == id ? p.Of : p.By);

        private bool Cuts(long by, long of) => pairs.Contains((by, of));
    }
}
