using RevitAgent.Contracts.Bridge.Mep;

namespace RevitAgent.Tests.Bridge;

/// <summary>
/// Which fitting belongs where pipes, ducts, trays and equipment meet (model_create_elements, kind "fitting" and the ends of a route):
/// chosen from positions, directions and sizes alone. Whether a family takes the fitting needs a live Revit.
/// </summary>
public class MepJointsTests
{
    private const double Mm = 1 / 304.8; // feet
    private static readonly MepUnits Units = new("mm");

    // ---- two ends ----

    [Theory]
    [InlineData(90, "elbow", 90)]
    [InlineData(45, "elbow", 45)]
    [InlineData(30, "elbow", 30)]
    [InlineData(120, "elbow", 120)] // a sharp turn back: whether a family takes it is for Revit to say
    [InlineData(3, "elbow", 3)]
    [InlineData(1, "union", 0)]
    [InlineData(0, "union", 0)]
    public void TwoEndsThatMeet_GetAnElbow_OrAUnionWhenTheyAreInLine(double turn, string fitting, double angle)
    {
        var a = turn * Math.PI / 180;
        var joint = Single([Pipe(1, (-3000, 0, 0), (0, 0, 0)), Pipe(2, (0, 0, 0), (3000 * Math.Cos(a), 3000 * Math.Sin(a), 0))]);
        Assert.Equal(fitting, joint.Fitting);
        Assert.Equal(angle, joint.Angle, 3);
        AssertPoint(0, 0, 0, joint.At);
        Assert.Equal([1L, 2L], joint.Elements);
        Assert.Empty(joint.Through);
    }

    [Fact]
    public void AnElbow_IsFoundInAnyPlane_AndForAnyDirectionOfDrawing()
    {
        foreach (var (b, c) in new[] { ((0, 0, 0), (0, 0, 2500)), ((0, 0, 2500), (0, 0, 0)), ((0, 0, 0), (1500, 1500, 700)) })
        {
            Assert.Equal("elbow", Single([Pipe(1, (0, 0, 0), (-3000, 0, 0)), Pipe(2, b, c)]).Fitting);
        }
    }

    [Theory]
    [InlineData(100, 80, "transition")]
    [InlineData(80, 100, "transition")]
    [InlineData(100, 100, "union")]
    [InlineData(100, 100.05, "union")] // rounding of a size table
    public void EndsInLine_WithTwoSizes_GetATransition(double first, double second, string fitting) =>
        Assert.Equal(fitting, Single([Pipe(1, (-3000, 0, 0), (0, 0, 0), first), Pipe(2, (0, 0, 0), (3000, 0, 0), second)]).Fitting);

    [Fact]
    public void ARoundAndARectangularDuctInLine_GetATransition() =>
        Assert.Equal("transition", Single([
            Run(1, "duct", (-3000, 0, 0), (0, 0, 0), MepProfile.Rectangular(300 * Mm, 300 * Mm)),
            Run(2, "duct", (0, 0, 0), (3000, 0, 0), MepProfile.Round(300 * Mm))]).Fitting);

    // ---- three and four ends ----

    [Theory]
    [InlineData(90)]
    [InlineData(45)]
    [InlineData(135)]
    public void ThreeEnds_GetATee_WithTheTwoInLineFirst_WhateverTheOrderOfTheElements(double toMain)
    {
        var a = toMain * Math.PI / 180;
        var parts = new[] { Pipe(1, (-3000, 0, 0), (0, 0, 0)), Pipe(2, (0, 0, 0), (2000 * Math.Cos(a), 2000 * Math.Sin(a), 0), 50), Pipe(3, (0, 0, 0), (3000, 0, 0)) };
        foreach (var order in new[] { new[] { 0, 1, 2 }, [1, 0, 2], [2, 1, 0], [1, 2, 0], [0, 2, 1], [2, 0, 1] })
        {
            var joint = Single(order.Select(i => parts[i]).ToArray());
            Assert.Equal("tee", joint.Fitting);
            Assert.Equal(2, joint.Ends[2].Element); // NewTeeFitting wants the branch last
            Assert.Equal(Math.Min(toMain, 180 - toMain), joint.Angle, 3);
        }
    }

    [Fact]
    public void ThreeEnds_OfWhichNoTwoAreInLine_FitNoTee()
    {
        var plan = Plan([Pipe(1, (-3000, 0, 0), (0, 0, 0)), Pipe(2, (0, 0, 0), (0, 3000, 0)), Pipe(3, (0, 0, 0), (0, 0, 3000))]);
        Assert.Empty(plan.Joints);
        Assert.Contains("a tee needs two of the three ends in line", Assert.Single(plan.Problems));
    }

    [Fact]
    public void FourEndsInAPlane_GetACross_WithOneLineAfterTheOther_TheLargeOneFirst()
    {
        var joint = Single([
            Pipe(1, (0, -2000, 0), (0, 0, 0), 50), Pipe(2, (-3000, 0, 0), (0, 0, 0)), Pipe(3, (0, 0, 0), (0, 2000, 0), 50), Pipe(4, (0, 0, 0), (3000, 0, 0))]);
        Assert.Equal("cross", joint.Fitting);
        Assert.Equal([2L, 4L], joint.Ends.Take(2).Select(e => e.Element).Order());
        Assert.Equal([1L, 3L], joint.Ends.Skip(2).Select(e => e.Element).Order());
        Assert.Equal(90, joint.Angle, 3);
    }

    [Fact]
    public void FourEnds_WithOnlyOneLine_FitNoCross()
    {
        var plan = Plan([Pipe(1, (-3000, 0, 0), (0, 0, 0)), Pipe(2, (0, 0, 0), (3000, 0, 0)), Pipe(3, (0, 0, 0), (0, 2000, 0)), Pipe(4, (0, 0, 0), (0, 0, 2000))]);
        Assert.Empty(plan.Joints);
        Assert.Contains("two straight lines", Assert.Single(plan.Problems));
    }

    [Fact]
    public void FiveEnds_AreTooMany()
    {
        var plan = Plan([
            Pipe(1, (-3000, 0, 0), (0, 0, 0)), Pipe(2, (0, 0, 0), (3000, 0, 0)), Pipe(3, (0, 0, 0), (0, 2000, 0)), Pipe(4, (0, 0, 0), (0, -2000, 0)), Pipe(5, (0, 0, 0), (0, 0, 2000))]);
        Assert.Empty(plan.Joints);
        Assert.Contains("four is the most", Assert.Single(plan.Problems));
    }

    // ---- an end and the middle of a run ----

    [Theory]
    [InlineData(90, 90)]
    [InlineData(60, 60)]
    [InlineData(135, 45)]
    public void AnEndInTheMiddleOfARun_BreaksIt_ForATee(double toMain, double angle)
    {
        var a = toMain * Math.PI / 180;
        var joint = Single([Pipe(1, (0, 0, 0), (6000, 0, 0)), Pipe(2, (2000, 0, 0), (2000 + (1500 * Math.Cos(a)), 1500 * Math.Sin(a), 0), 50)]);
        Assert.Equal("tee", joint.Fitting);
        Assert.Equal([1L], joint.Through);
        Assert.Equal(2, Assert.Single(joint.Ends).Element);
        Assert.Equal(angle, joint.Angle, 3);
        AssertPoint(2000, 0, 0, joint.At);
    }

    [Theory]
    [InlineData(false, null, "tee")]
    [InlineData(true, null, "takeoff")] // the type of the main prefers taps
    [InlineData(false, "takeoff", "takeoff")] // asked for
    [InlineData(true, "tee", "tee")]
    public void ABranch_IsATakeoff_WhenTheTypePrefersTapsOrItIsAsked(bool prefersTap, string? junction, string fitting)
    {
        var parts = new[] { Pipe(1, (0, 0, 0), (6000, 0, 0), taps: prefersTap), Pipe(2, (2000, 0, 0), (2000, 1500, 0), 50) };
        Assert.Equal(fitting, Assert.Single(MepJoints.Plan(parts, 10 * Mm, junction, Units).Joints).Fitting);
    }

    [Fact]
    public void TwoOppositeEndsInTheMiddleOfARun_GetACross_OrTwoTakeoffs()
    {
        MepPart[] Parts(bool taps) => [Pipe(1, (0, 0, 0), (6000, 0, 0), taps: taps), Pipe(2, (2000, 0, 0), (2000, 1500, 0), 50), Pipe(3, (2000, -1500, 0), (2000, 0, 0), 50)];
        var cross = Single(Parts(false));
        Assert.Equal("cross", cross.Fitting);
        Assert.Equal([1L], cross.Through);
        Assert.Equal([2L, 3L], cross.Ends.Select(e => e.Element).Order());

        var plan = Plan(Parts(true));
        Assert.Equal(["takeoff", "takeoff"], plan.Joints.Select(j => j.Fitting));
        Assert.All(plan.Joints, j => Assert.Equal([1L], j.Through));
    }

    [Fact]
    public void TwoBranchesAtOnePlace_ThatDoNotFaceEachOther_AreRefused()
    {
        var plan = Plan([Pipe(1, (0, 0, 0), (6000, 0, 0)), Pipe(2, (2000, 0, 0), (2000, 1500, 0), 50), Pipe(3, (2000, 0, 0), (2000, 0, 1500), 50)]);
        Assert.Empty(plan.Joints);
        Assert.Contains("do not face each other", Assert.Single(plan.Problems));
    }

    [Fact]
    public void AnEndNearTheFreeEndOfARun_MakesAnElbow_AndNoTeeWithoutRoom()
    {
        Assert.Equal("elbow", Single([Pipe(1, (0, 0, 0), (6000, 0, 0)), Pipe(2, (5995, 0, 0), (5995, 1500, 0))]).Fitting);
        Assert.Equal("tee", Single([Pipe(1, (0, 0, 0), (6000, 0, 0)), Pipe(2, (5700, 0, 0), (5700, 1500, 0))]).Fitting);

        var connected = new MepPart(1, "pipe", [], P(0, 0, 0), P(6000, 0, 0));
        Assert.Contains("5 mm from an end that is connected already", Assert.Single(Plan([connected, Pipe(2, (5995, 0, 0), (5995, 1500, 0))]).Problems));
        Assert.Equal("tee", Single([connected, Pipe(2, (3000, 0, 0), (3000, 1500, 0))]).Fitting); // the middle of a connected run is free
    }

    [Fact]
    public void TwoRunsThatCrossInTheirMiddle_GetACross_OnlyWhenNothingElseIsInTheList()
    {
        var (a, b) = (Pipe(1, (0, 0, 0), (6000, 0, 0)), Pipe(2, (3000, -2000, 0), (3000, 2000, 0)));
        var joint = Single([a, b]);
        Assert.Equal("cross", joint.Fitting);
        Assert.Equal([1L, 2L], joint.Through);
        Assert.Empty(joint.Ends);

        Assert.Empty(Plan([a, b, Pipe(3, (0, 9000, 0), (1000, 9000, 0))]).Joints); // a clash in a longer list stays a clash
        Assert.Empty(Plan([a, Pipe(2, (3000, -2000, 200), (3000, 2000, 200))]).Joints); // one passes above the other
    }

    // ---- a whole system in one call ----

    [Fact]
    public void AMainWithBranches_GetsEveryJointInOneCall()
    {
        var plan = Plan([
            Pipe(1, (0, 0, 0), (9000, 0, 0)), Pipe(2, (9000, 0, 0), (9000, 4000, 0)), // main with a corner
            Pipe(3, (2000, 0, 0), (2000, 1500, 0), 50), Pipe(4, (4000, 0, 0), (4000, 1500, 0), 50), Pipe(5, (4000, 1500, 0), (4000, 1500, -2000), 50)]);
        Assert.Empty(plan.Problems);
        Assert.Equal(["elbow", "elbow", "tee", "tee"], plan.Joints.Select(j => j.Fitting).Order());
        Assert.Equal([2000.0, 4000.0], plan.Joints.Where(j => j.Fitting == "tee").Select(j => Math.Round(j.At.X / Mm)).Order());
        Assert.All(plan.Joints.Where(j => j.Fitting == "tee"), j => Assert.Equal([1L], j.Through));
    }

    [Fact]
    public void EveryEnd_IsInOneJointAtMost()
    {
        // Two mains one above the other: the riser ends at the lower one and passes the axis of none twice.
        var plan = Plan([Pipe(1, (0, 0, 0), (6000, 0, 0)), Pipe(2, (0, 0, 8), (6000, 0, 8)), Pipe(3, (3000, 0, 0), (3000, 0, -2000), 50)]);
        Assert.Equal([1L], Assert.Single(plan.Joints).Through);
    }

    // ---- tolerance ----

    [Theory]
    [InlineData(9.9, true)]
    [InlineData(10, true)]
    [InlineData(10.1, false)]
    public void AnEndThatIsShort_IsJoinedUpToTheTolerance_AndTheMessageSaysHowMuchIsMissing(double gap, bool joined)
    {
        var plan = Plan([Pipe(1, (0, 0, 0), (6000, 0, 0)), Pipe(2, (2000, gap, 0), (2000, 1500, 0), 50)]);
        Assert.Equal(joined ? 1 : 0, plan.Joints.Count);
        if (!joined)
        {
            Assert.Equal("the end of 2 at [2000, 10.1, 0] is 10.1 mm short of 1; tolerance is 10 mm. Pass a larger 'tolerance' to lengthen it.", Assert.Single(plan.Problems));
        }
    }

    [Fact]
    public void ALargerTolerance_LengthensARun_ButNeverMovesItSideways()
    {
        var parts = new[] { Pipe(1, (0, 0, 0), (6000, 0, 0)), Pipe(2, (2000, 300, 0), (2000, 1500, 0), 50) };
        Assert.Empty(MepJoints.Plan(parts, 200 * Mm, null, Units).Joints);
        Assert.Equal("tee", Assert.Single(MepJoints.Plan(parts, 300 * Mm, null, Units).Joints).Fitting);

        var beside = new[] { Pipe(1, (0, 0, 0), (6000, 0, 0)), Pipe(2, (2000, 0, 35), (2000, 1500, 35), 50) };
        var plan = MepJoints.Plan(beside, 300 * Mm, null, Units);
        Assert.Empty(plan.Joints);
        Assert.Contains("miss each other by 35 mm near [2000, 0, 0]; at most 10 mm is closed", Assert.Single(plan.Problems));
        beside[1] = Pipe(2, (2000, 0, 9), (2000, 1500, 9), 50);
        Assert.Single(MepJoints.Plan(beside, 300 * Mm, null, Units).Joints);
        Assert.Empty(MepJoints.Plan(beside, 5 * Mm, null, Units).Joints); // a smaller tolerance counts for both
    }

    [Fact]
    public void AnEndDrawnBeyondTheOtherRun_IsCutOnlyInsideItsBody()
    {
        MepPart[] Parts(double beyond) => [Pipe(1, (0, 0, 0), (6000, 0, 0)), Pipe(2, (2000, -beyond, 0), (2000, 1500, 0), 50)];
        Assert.Single(MepJoints.Plan(Parts(50), 400 * Mm, null, Units).Joints); // up to the far side of a 100 mm pipe
        var plan = MepJoints.Plan(Parts(200), 400 * Mm, null, Units);
        Assert.Empty(plan.Joints);
        Assert.Contains("the end of 2 goes 200 mm beyond the place where it meets 1, [2000, 0, 0]", Assert.Single(plan.Problems));
    }

    [Fact]
    public void ALargeTolerance_DoesNotCutTheMain_InsteadOfMakingATee()
    {
        var joint = Assert.Single(MepJoints.Plan([Pipe(1, (0, 0, 0), (6000, 0, 0)), Pipe(2, (5600, 450, 0), (5600, 1500, 0), 50)], 500 * Mm, null, Units).Joints);
        Assert.Equal("tee", joint.Fitting);
        AssertPoint(5600, 0, 0, joint.At);
    }

    [Fact]
    public void AGapInLine_IsClosedAtTheEndOfTheLongerRun_WithinTheTolerance()
    {
        var joint = Single([Pipe(1, (-3000, 0, 0), (0, 0, 0)), Pipe(2, (8, 0, 0), (3000, 0, 0))]);
        Assert.Equal("union", joint.Fitting);
        AssertPoint(0, 0, 0, joint.At);
        Assert.Contains("is 40 mm short of", Assert.Single(Plan([Pipe(1, (-3000, 0, 0), (0, 0, 0)), Pipe(2, (40, 0, 0), (3000, 0, 0))]).Problems));
    }

    // ---- what cannot be joined ----

    [Fact]
    public void ParallelRunsBesideEachOther_AreToldHowToBridgeTheOffset()
    {
        var problem = Assert.Single(Plan([Pipe(1, (-3000, 0, 0), (0, 0, 0)), Pipe(2, (0, 150, 0), (3000, 150, 0))]).Problems);
        Assert.Contains("1 and 2 are parallel, 150 mm apart", problem);
        Assert.Contains("points [[0, 0, 0], [0, 150, 0]], element [1, 2]", problem);
    }

    [Fact]
    public void ASmallParallelOffset_IsClosed() =>
        Assert.Equal("union", Single([Pipe(1, (-3000, 0, 0), (0, 0, 0)), Pipe(2, (0, 6, 0), (3000, 6, 0))]).Fitting);

    [Fact]
    public void SkewAxes_AreRefused_WithTheirDistance() =>
        Assert.Contains("the axes of 1 and 2 miss each other by 80 mm", Assert.Single(Plan([Pipe(1, (-3000, 0, 0), (0, 0, 0)), Pipe(2, (0, 0, 80), (0, 3000, 80))]).Problems));

    [Fact]
    public void EndsThatLookTheSameWay_AreNotJoined() =>
        Assert.Contains("look the same way", Assert.Single(Plan([Pipe(1, (-3000, 0, 0), (0, 0, 0)), new MepPart(2, "pipe", [End(2, (0, 40, 0), (1, 0, 0))])]).Problems));

    [Fact]
    public void DifferentServices_AreNotJoined_AndDifferentSystemsOnlyBetweenRuns()
    {
        var pipe = Pipe(1, (-3000, 0, 0), (0, 0, 0));
        Assert.Contains("1 is a pipe and 2 a duct", Assert.Single(Plan([pipe, Run(2, "duct", (0, 0, 0), (0, 3000, 0), MepProfile.Round(100 * Mm))]).Problems));

        var hot = Run(1, "pipe", (-3000, 0, 0), (0, 0, 0), MepProfile.Round(50 * Mm), system: "DomesticHotWater");
        var cold = Run(2, "pipe", (0, 0, 0), (0, 3000, 0), MepProfile.Round(50 * Mm), system: "DomesticColdWater");
        var joined = Plan([hot, cold]); // runs are joined, a vent goes into a drain, but the caller is told
        Assert.Single(joined.Joints);
        Assert.Equal("joined runs of different systems: 1 (DomesticHotWater) and 2 (DomesticColdWater): check that this was meant.", Assert.Single(joined.Notes));
        Assert.Empty(Plan([hot, Pipe(3, (0, 0, 0), (0, 3000, 0))]).Notes);

        var tap = new MepPart(4, "pipe", [End(4, (0, 0, 0), (-1, 0, 0), 50, fix: true, system: "DomesticColdWater")]);
        Assert.Contains("1 belongs to a system DomesticHotWater and 4 to DomesticColdWater", Assert.Single(Plan([hot, tap]).Problems));
    }

    [Fact]
    public void ElementsWithoutAFreeEnd_AreNamed()
    {
        var closed = new MepPart(7, "pipe", [], P(0, 0, 0), P(1000, 0, 0));
        Assert.Contains("7 has no free end", Assert.Single(Plan([closed, Pipe(8, (0, 5000, 0), (1000, 5000, 0))]).Problems));
        Assert.Contains("7 and 9 have no free end", Assert.Single(Plan([closed, new MepPart(9, "pipe", [])]).Problems));
    }

    [Fact]
    public void InALongList_OnlyNearMissesAreTold()
    {
        var plan = Plan([Pipe(1, (0, 0, 0), (6000, 0, 0)), Pipe(2, (2000, 0, 0), (2000, 1500, 0), 50), Pipe(3, (4000, 60, 0), (4000, 1500, 0), 50), Pipe(4, (0, 90000, 0), (6000, 90000, 0))]);
        Assert.Single(plan.Joints);
        Assert.Contains("the end of 3 at [4000, 60, 0] is 60 mm short of 1", Assert.Single(plan.Problems));
    }

    // ---- equipment, fixtures, terminals ----

    [Fact]
    public void ARunThatEndsAtAConnector_IsConnectedDirectly_OrWithATransition()
    {
        var unit = new MepPart(9, "pipe", [End(9, (500, 0, 1000), (0, 0, 1), 100, fix: true), End(9, (700, 0, 1000), (0, 0, 1), 100, fix: true)]);
        var joint = Single([unit, Pipe(1, (700, 0, 1004), (700, 0, 3000))]);
        Assert.Equal("connection", joint.Fitting);
        AssertPoint(700, 0, 1000, joint.At); // the run goes to the connector, never the other way round
        Assert.Equal([1L, 9L], joint.Ends.Select(e => e.Element)); // the run first, as Revit wants it for a transition
        Assert.Empty(joint.Risers);

        Assert.Equal("transition", Single([unit, Pipe(1, (700, 0, 1000), (700, 0, 3000), 50)]).Fitting);
    }

    [Fact]
    public void AConnectorThatLooksAtTheMiddleOfAMain_GetsARiserAndATee_FromTheNearestConnectorOnly()
    {
        var terminal = new MepPart(9, "duct", [End(9, (2000, 0, 2600), (0, 0, 1), 200, fix: true), End(9, (2300, 0, 2400), (0, 0, 1), 200, fix: true)]);
        var joint = Single([Run(1, "duct", (0, 0, 3400), (6000, 0, 3400), MepProfile.Rectangular(400 * Mm, 300 * Mm)), terminal]);
        Assert.Equal("tee", joint.Fitting);
        AssertPoint(2000, 0, 3400, joint.At);
        Assert.Equal(2600, Assert.Single(joint.Risers).At.Z / Mm, 6);
    }

    [Fact]
    public void AConnectorTakesTheNearerOfTwoMains()
    {
        var terminal = new MepPart(9, "duct", [End(9, (2000, 0, 2600), (0, 0, 1), 200, fix: true)]);
        var plan = Plan([
            Run(1, "duct", (0, 0, 4400), (6000, 0, 4400), MepProfile.Round(300 * Mm)), Run(2, "duct", (0, 0, 3400), (6000, 0, 3400), MepProfile.Round(300 * Mm)), terminal]);
        Assert.Equal([2L], Assert.Single(plan.Joints).Through);
    }

    [Fact]
    public void ARunThatEndsAboveAConnector_GetsARiserAndAnElbow()
    {
        var joint = Single([Pipe(1, (0, 0, 3000), (1996, 0, 3000)), new MepPart(9, "pipe", [End(9, (2000, 0, 800), (0, 0, 1), fix: true)])]);
        Assert.Equal("elbow", joint.Fitting);
        AssertPoint(2000, 0, 3000, joint.At);
        Assert.Single(joint.Risers);
    }

    [Fact]
    public void AConnectorThatLooksAway_IsNotJoined_AndTheMessageSaysWhereItLooks()
    {
        var problem = Assert.Single(Plan([Pipe(1, (0, 0, 3000), (2000, 0, 3000)), new MepPart(9, "pipe", [End(9, (2000, 0, 3500), (0, 0, 1), fix: true)])]).Problems);
        Assert.Contains("the connector of 9 at [2000, 0, 3500] looks along [0, 0, 1]", problem);
    }

    [Fact]
    public void TheConnectorOfTheSameSystem_IsTaken_NotTheNearerOne()
    {
        var unit = new MepPart(9, "pipe", [
            End(9, (2000, 0, 800), (0, 0, 1), fix: true, system: "ReturnHydronic"), End(9, (2100, 0, 600), (0, 0, 1), fix: true, system: "SupplyHydronic")]);
        var joint = Single([Run(1, "pipe", (0, 0, 3000), (6000, 0, 3000), MepProfile.Round(100 * Mm), system: "SupplyHydronic"), unit]);
        AssertPoint(2100, 0, 3000, joint.At);
    }

    [Fact]
    public void TwoPiecesOfEquipment_NeedARunBetweenThem()
    {
        var problem = Assert.Single(Plan([new MepPart(8, "pipe", [End(8, (0, 0, 0), (1, 0, 0), fix: true)]), new MepPart(9, "pipe", [End(9, (3000, 0, 0), (-1, 0, 0), fix: true)])]).Problems);
        Assert.Contains("Draw a run between them with element [8, 9]", problem);
        Assert.Equal("connection", Single([new MepPart(8, "pipe", [End(8, (0, 0, 0), (1, 0, 0), fix: true)]), new MepPart(9, "pipe", [End(9, (0, 0, 0), (-1, 0, 0), fix: true)])]).Fitting);
    }

    // ---- helpers ----

    private static MepPlan Plan(MepPart[] parts) => MepJoints.Plan(parts, MepJoints.DefaultTolerance, null, Units);

    private static MepJoint Single(MepPart[] parts)
    {
        var plan = Plan(parts);
        Assert.Empty(plan.Problems);
        return Assert.Single(plan.Joints);
    }

    private static Vec P(double x, double y, double z) => new(x * Mm, y * Mm, z * Mm);

    private static MepPart Pipe(long id, (double X, double Y, double Z) from, (double X, double Y, double Z) to, double size = 100, bool taps = false) =>
        Run(id, "pipe", from, to, MepProfile.Round(size * Mm), taps);

    private static MepPart Run(long id, string domain, (double X, double Y, double Z) from, (double X, double Y, double Z) to, MepProfile size, bool taps = false, string? system = null)
    {
        var (a, b) = (P(from.X, from.Y, from.Z), P(to.X, to.Y, to.Z));
        return new MepPart(id, domain, [new MepEnd(id, a, a - b, size, true, system), new MepEnd(id, b, b - a, size, true, system)], a, b, taps, system);
    }

    private static MepEnd End(long id, (double X, double Y, double Z) at, (double X, double Y, double Z) outward, double size = 100, bool fix = false, string? system = null) =>
        new(id, P(at.X, at.Y, at.Z), new Vec(outward.X, outward.Y, outward.Z), MepProfile.Round(size * Mm), !fix, system);

    private static void AssertPoint(double x, double y, double z, Vec point)
    {
        Assert.Equal(x, point.X / Mm, 3);
        Assert.Equal(y, point.Y / Mm, 3);
        Assert.Equal(z, point.Z / Mm, 3);
    }
}
