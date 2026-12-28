using RevitAgent.Contracts.Bridge.Checks;

namespace RevitAgent.Tests.Bridge.Checks;

/// <summary>What 'rotation' means for a family instance, when it is refused, and how the finished turn is measured.</summary>
public class InstanceTurnTests
{
    [Theory]
    [InlineData("OneLevelBased", null)]
    [InlineData("TwoLevelsBased", null)]
    [InlineData("ViewBased", null)]
    [InlineData("WorkPlaneBased", 1.0)]
    [InlineData("WorkPlaneBased", -1.0)] // the underside of a ceiling
    [InlineData("WorkPlaneBased", 0.8)] // a sloping roof
    [InlineData("OneLevelBasedHosted", null)] // on a floor or a ceiling
    public void WhatStandsFree_CanTurn(string placement, double? normalZ) => Assert.Null(InstanceTurn.Refusal(placement, false, normalZ));

    [Theory]
    [InlineData("OneLevelBasedHosted", true, 0.0, "opens_to")]
    [InlineData("OneLevelBasedHosted", false, 0.0, "upright face")]
    [InlineData("WorkPlaneBased", false, 1e-9, "upright face")]
    [InlineData("CurveDrivenStructural", false, null, "STRUCTURAL_BEND_DIR_ANGLE")]
    [InlineData("CurveBased", false, null, "two points")]
    [InlineData("CurveBasedDetail", false, null, "two points")]
    public void WhatItsHostOrItsPointsTurn_IsRefusedWithTheWayOut(string placement, bool isOpening, double? normalZ, string says)
    {
        var refusal = InstanceTurn.Refusal(placement, isOpening, normalZ);
        Assert.Contains(says, refusal);
        Assert.Contains("leave out 'rotation'", refusal);
    }

    [Theory]
    [InlineData(0, true)]
    [InlineData(360, true)]
    [InlineData(-720, true)]
    [InlineData(180, false)]
    [InlineData(0.5, false)]
    public void AFullTurn_IsNone(double degrees, bool isNone) => Assert.Equal(isNone, InstanceTurn.IsNone(degrees));

    [Theory]
    [InlineData(270, 0, -90)]
    [InlineData(30, 350, 40)]
    [InlineData(180, 0, 180)]
    [InlineData(-180, 0, 180)]
    [InlineData(725, 5, 0)]
    public void Left_IsTheShortWay(double asked, double now, double left) => Assert.Equal(left, InstanceTurn.Left(asked, now), 9);

    [Theory]
    [InlineData(1, 0, false, 0)]
    [InlineData(0, 1, false, 90)]
    [InlineData(-1, 0, false, 180)] // a half turn, though a symmetrical family looks the same
    [InlineData(-1, 0, true, 0)] // mirrored, not turned
    [InlineData(0, 1, true, -90)]
    public void Heading_TakesAFlipOfTheHandBack(double x, double y, bool flipped, double heading) =>
        Assert.Equal(0, InstanceTurn.Left(heading, InstanceTurn.Heading(x, y, flipped)!.Value), 9);

    [Theory]
    [InlineData(45, 45.0, true)] // a column turned by 45 degrees, in the list and in the model
    [InlineData(45, 45.9, true)]
    [InlineData(45, 46.5, false)]
    [InlineData(360, 0.0, true)]
    [InlineData(-90, 270.0, true)]
    [InlineData(0, 180.0, false)] // also when it looks the same
    [InlineData(45, null, false)]
    public void ADesign_ComparesTheTurnToOneDegree(double asked, double? now, bool isSame)
    {
        var check = DesignKinds.Compare("mm");
        Assert.Equal(isSame, InstanceTurn.CompareDesign(check, asked, now));
        Assert.Equal(isSame ? [] : ["rotation"], check.Differs.Select(d => d["what"]));
        Assert.Equal(0.1, check.Angles); // the slope of a pipe is still compared more exactly
    }

    [Theory]
    [InlineData(0, -1, 0)] // as it is drawn: the front to -y
    [InlineData(1, 0, 90)]
    [InlineData(0, 1, 180)]
    [InlineData(-1, 0, 270)]
    public void AWall_GivesTheRotationWithWhichTheFrontLooksOutOfIt(double x, double y, double degrees)
    {
        Assert.Equal(degrees, InstanceTurn.OfWall(x, y));
        Assert.Equal(degrees, InstanceTurn.OfWall(x + 1e-9, y - 1e-9)); // never 360
        Assert.True(InstanceTurn.IsSame(degrees - 360, InstanceTurn.OfWall(x, y)));
        Assert.True(InstanceTurn.IsSame(degrees + 0.9, InstanceTurn.OfWall(x, y)));
        Assert.False(InstanceTurn.IsSame(degrees + 180, InstanceTurn.OfWall(x, y)));

        // The same as the heading of the x axis that model_create_elements gives a family on that face: up x normal.
        Assert.Equal(0, InstanceTurn.Left(degrees, InstanceTurn.Heading(-y, x, false)!.Value), 6);
    }

    [Fact]
    public void Heading_OfAnAxisThatPointsUp_IsNotKnown() => Assert.Null(InstanceTurn.Heading(0, 1e-9, false));

    [Theory]
    [InlineData(0, 0, 1)]
    [InlineData(0, 0, -1)]
    [InlineData(0.5, 0, 0.8660254)]
    [InlineData(-0.1, 0.3, 0.9486833)]
    public void InFace_LiesInTheFaceAndHasTheHeading(double x, double y, double z)
    {
        var normal = new P3(x, y, z);
        foreach (var degrees in new[] { 0.0, 30, 135, 270 })
        {
            var way = InstanceTurn.InFace(normal, degrees);
            Assert.Equal(0, way.Dot(normal), 6);
            Assert.Equal(1, way.Length, 9);
            Assert.Equal(0, InstanceTurn.Left(degrees, InstanceTurn.Heading(way.X, way.Y, false)!.Value), 6);
        }
    }
}
