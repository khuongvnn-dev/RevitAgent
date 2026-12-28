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
        JoinOrder.Compare(check, Beam, 0, Lintel, [(Wall, "wall 100 (items[2])")]);

        var row = Assert.Single(check.Differs);
        Assert.Equal(JoinOrder.OwnVolume, row["what"]);
        Assert.Equal(0.0546, row["asked"]);
        Assert.Equal(0.0, row["got"]);
        Assert.Equal("m3", row["unit"]);
        Assert.Equal("nothing is left of it: wall 100 (items[2]) holds its volume (join order). model_transform_elements, action cut_joined, ids [1], target 100 gives it back", row["because"]);
    }

    /// <summary>A ring beam inside a wall is joined to its slab and column too. Without a target cut_joined would turn those joins as well.</summary>
    [Fact]
    public void TheWayBack_AlwaysNamesTheTarget()
    {
        var check = new Comparison("mm");
        JoinOrder.Compare(check, Beam, 0, Lintel, [(Wall, "wall 100"), (Column, "column 50")]);

        Assert.EndsWith("wall 100, column 50 hold its volume (join order). model_transform_elements, action cut_joined, ids [1], target one of them gives back what that one holds: a call for each that shall give way",
            (string)Assert.Single(check.Differs)["because"]!);
        Assert.Contains("with the wall as target", JoinOrder.Swallowed);
    }

    [Fact]
    public void AThinRest_IsToldAsSuch()
    {
        var check = new Comparison("mm");
        JoinOrder.Compare(check, 9, Lintel / 4, Lintel, [(1, "wall 1"), (2, "wall 2"), (3, "floor 3"), (4, "floor 4"), (5, "floor 5"), (6, "floor 6")]);

        Assert.StartsWith("less than half of it is left: wall 1, wall 2, floor 3, floor 4, floor 5 (+1 more) hold its volume", (string)Assert.Single(check.Differs)["because"]!);
    }

    [Fact]
    public void AnElementThatKeepsItsBody_IsComparedAndRight()
    {
        var check = new Comparison("mm");
        JoinOrder.Compare(check, Beam, Lintel * 0.77, Lintel, [(7, "column 7")]);
        JoinOrder.Compare(check, Beam, Lintel * 1.8, Lintel, [(7, "wall 7")]); // a join can also make a beam longer
        JoinOrder.Compare(check, Beam, 3, null, [(7, "wall 7")]);

        Assert.Empty(check.Differs);
        Assert.Equal(3, check.Count);
    }

    [Fact]
    public void AWallOfUnknownVolume_WithoutABody_IsADifference()
    {
        var check = new Comparison(null);
        JoinOrder.Compare(check, Beam, 0, null, [(Wall, "wall 100")]);

        Assert.Equal("a body of its own", Assert.Single(check.Differs)["asked"]);
    }

    /// <summary>A wall attached to a low roof has less than half of length x height x thickness, and no join took it.</summary>
    [Fact]
    public void AWallThatSomethingElseShapes_HasNoKnownVolume_SoASmallBodyIsNoLoss()
    {
        Assert.Equal(30.0, JoinOrder.OfWall(10, 1, 3, isShaped: false));
        Assert.Null(JoinOrder.OfWall(10, 1, null, isShaped: false));

        var check = new Comparison("mm");
        JoinOrder.Compare(check, Wall, 12, JoinOrder.OfWall(10, 1, 3, isShaped: true), [(OldWall, "wall 101")]);
        Assert.Empty(check.Differs);
    }

    [Fact]
    public void AnOlderElement_CutOnlyByNewOnes_KeepsTheReason_AndHadItsWholeVolumeBefore()
    {
        var row = Assert.Single(JoinOrder.Changes(Lost(), []));

        Assert.Equal(0.0546, row["was"]);
        Assert.Equal(0.0, row["now"]);
        Assert.StartsWith("nothing is left of it: wall 100 holds its volume", (string)row["because"]!);
        Assert.False(row.ContainsKey("without_joins"));
    }

    /// <summary>A wall of an earlier call had emptied the lintel. The new one is joined to it too, but took nothing.</summary>
    [Fact]
    public void AnOlderElement_ThatAnOlderOneCutsToo_IsNotToldAsLostInThisCall()
    {
        var row = Assert.Single(JoinOrder.Changes(Lost(), ["wall 101"]));

        Assert.Null(row["was"]);
        Assert.Equal(0.0546, row["without_joins"]);
        Assert.EndsWith("Not measured before the call: wall 101 stood there too, so it may have been like this already", (string)row["because"]!);
    }

    [Theory]
    [InlineData("4 of 4 as asked", 0, "4 of 4 as asked")]
    [InlineData(null, 0, null)]
    [InlineData("4 of 4 as asked", 15, "4 of 4 as asked; but 15 elements that stood there have less than half of the volume left, cut by the new ones: see 'also_changed'")]
    [InlineData(null, 1, "1 element that stood there has less than half of the volume left, cut by the new ones: see 'also_changed'")]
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
    public void BeamsOverWalls_ABeamWithoutAWall_AndAWallWithoutABeam_AreNamed()
    {
        var plan = new Joins((Column, Beam)).Beams([Beam, Wall]);

        Assert.Empty(plan.Pairs);
        Assert.Equal([Beam, Wall], plan.Alone);
    }

    /// <summary>13 of 14 lintels made after their walls lay in them without a join. Turning the joins that exist did nothing for them.</summary>
    [Fact]
    public void BeamsOverWalls_ABeamThatLiesInAWallWithoutAJoin_IsJoinedFirst_AndIsNotAlone()
    {
        var model = new Joins((Column, Beam), (OldWall, OtherBeam)) { Bodies = [(Beam, Wall), (OtherBeam, OldWall)] };

        var ofBeams = model.Beams([Beam, OtherBeam]);
        Assert.Equal([(Beam, Wall)], ofBeams.Loose);
        Assert.Equal([(OtherBeam, OldWall)], ofBeams.Pairs); // joined already: only turned
        Assert.Empty(ofBeams.Alone);

        Assert.Equal([(Beam, Wall)], model.Beams([Wall]).Loose); // the wall can ask for it too
        Assert.Equal([(Beam, Wall)], model.Beams([Wall, Beam]).Loose); // both ask: joined once
    }

    /// <summary>A long wall across a hall has thousands of beams in its box. When the time is over, "it lies in none" would be a guess.</summary>
    [Fact]
    public void BeamsOverWalls_WhatWasNotLookedAtInFull_IsNamed_NotCalledAlone_AndWhatWasFoundIsDone()
    {
        var plan = new Joins { Bodies = [(OtherBeam, Wall)], Late = [Beam, Wall] }.Beams([Beam, Wall]);

        Assert.Equal([Beam, Wall], plan.Unseen);
        Assert.Empty(plan.Alone);
        Assert.Equal([(OtherBeam, Wall)], plan.Loose);
    }

    /// <summary>A renovation: the old wall is demolished, and the new beam lies where it stood. A join would change the plan of what was there.</summary>
    [Theory]
    [InlineData(false, null, false, null, true)]
    [InlineData(true, null, false, null, false)] // demolished
    [InlineData(false, 7L, true, null, true)] // the primary option is what stands beside the main model
    [InlineData(false, 8L, false, null, false)] // another option
    [InlineData(false, 8L, false, 8L, true)] // both in one option, also when it is not the primary one
    [InlineData(true, 8L, false, 8L, false)]
    [InlineData(false, 7L, true, 8L, false)] // the primary option instead of the own one
    [InlineData(false, null, false, 8L, true)]
    public void StandsWith_OnlyWhatIsThereAtTheSameTime(bool isDemolished, long? option, bool isPrimary, long? mine, bool expected) =>
        Assert.Equal(expected, JoinOrder.StandsWith(isDemolished, option, isPrimary, mine));

    [Fact]
    public void InTwo_NamesBeamsAndWallsThatHoldTheSameVolume_AndTheWayOut()
    {
        Assert.Null(JoinOrder.InTwo([], "mm"));
        Assert.Equal(
            "a beam lies in a wall that it is not joined to, so both hold the same volume and a take-off counts it twice: beam 1 in wall 100 (0.0546 m3). "
            + "To let the beam cut the wall: model_transform_elements, action join, with the beam in ids and the wall as target, then cut_joined with the same",
            JoinOrder.InTwo([(Beam, Wall, Lintel)], "mm"));
        var many = JoinOrder.InTwo([.. Enumerable.Range(1, 13).Select(i => ((long)i, Wall, 0.5))], "ft");
        Assert.StartsWith("13 times a beam lies in a wall that it is not joined to", many);
        Assert.Contains("beam 5 in wall 100 (0.5 ft3) (+8 more)", many);
    }

    /// <summary>The change is made by then: a call that runs out of time while it measures would hide that.</summary>
    [Fact]
    public void Read_StopsWhenItIsLate_AndCountsTheRest()
    {
        var reads = 0;
        var (volumes, left) = JoinOrder.Read([1, 2, 2, 3, 4], id => { reads++; return id * 1.5; }, () => reads >= 2);

        Assert.Equal(2, reads);
        Assert.Equal(2, left);
        Assert.Equal([1.5, 3.0, null, null], [.. volumes.OrderBy(v => v.Key).Select(v => v.Value)]);
    }

    private static Comparison Lost()
    {
        var check = new Comparison("mm");
        JoinOrder.Compare(check, Beam, 0, Lintel, [(Wall, "wall 100")]);
        return check;
    }

    /// <summary>Joined elements; the first of each pair cuts the second.</summary>
    private sealed class Joins(params (long By, long Of)[] pairs)
    {
        /// <summary>Which beam lies in which wall, joined or not.</summary>
        public (long Beam, long Wall)[] Bodies { get; init; } = [];

        /// <summary>Elements whose neighbours were not all looked at.</summary>
        public long[] Late { get; init; } = [];

        public JoinPlan Plan(string action, long[] ids, long? target = null) => JoinOrder.Plan(action, ids, To, Cuts, target);

        public JoinPlan Beams(long[] asked) => JoinOrder.BeamsOverWalls(asked, To, id => ([.. Bodies.Where(b => b.Beam == id || b.Wall == id).Select(b => b.Beam == id ? b.Wall : b.Beam)], !Late.Contains(id)), id => id is Beam or OtherBeam, id => id is Wall or OldWall, Cuts);

        private IEnumerable<long> To(long id) => pairs.Where(p => p.By == id || p.Of == id).Select(p => p.By == id ? p.Of : p.By);

        private bool Cuts(long by, long of) => pairs.Contains((by, of));
    }
}
