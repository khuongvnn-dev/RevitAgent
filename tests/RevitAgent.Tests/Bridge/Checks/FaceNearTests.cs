using RevitAgent.Contracts.Bridge.Checks;

namespace RevitAgent.Tests.Bridge.Checks;

/// <summary>Which face a family without 'element' goes on.</summary>
public class FaceNearTests
{
    private const double Mm = 1 / 304.8;

    private static FaceNear Wall(double off, double thickness = 200) => new(true, off * Mm, thickness * Mm);

    private static FaceNear Floor(double off) => new(false, off * Mm, looksUp: true);

    private static FaceNear Ceiling(double off) => new(false, off * Mm);

    [Theory]
    [InlineData(0, true)]
    [InlineData(100, true)]
    [InlineData(101, false)] // a table beside a wall
    [InlineData(-100, true)] // on the axis, as a window is given
    [InlineData(-180, true)]
    public void APointOnNearOrInAWall_MeansIt(double off, bool isNear) => Assert.Equal(isNear, Wall(off).IsNear);

    [Theory]
    [InlineData(0, true, 3000, 3000, true)] // a socket on a wall, at the level of the slab
    [InlineData(0, true, 3000, 3300, true)]
    [InlineData(0, true, 3000, 2790, false)] // under the slab: its underside can be meant
    [InlineData(0, false, 3000, 3000, false)] // furniture beside a wall stands on the floor
    [InlineData(900, true, 3000, 3000, false)] // the wall is out of reach: a floor box
    public void AFloorUnderAPointOnAWall_IsNotRead(double offWall, bool noFloor, double top, double z, bool isNeedless) =>
        Assert.Equal(isNeedless, FaceNear.IsNeedless([Wall(offWall)], noFloor, top * Mm, z * Mm));

    [Fact]
    public void Nothing_WhenNoFaceIsInReach()
    {
        Assert.Equal(-1, FaceNear.Choose([], noFloor: true));
        Assert.Equal(-1, FaceNear.Choose([Wall(400), Floor(150), Ceiling(-150)], noFloor: true));
    }

    [Fact]
    public void TheNearestWall_IsMeant() => Assert.Equal(1, FaceNear.Choose([Wall(60), Wall(0), Wall(25)], noFloor: true));

    [Fact]
    public void ASocketAtTheFootOfAWall_GoesOnTheWall()
    {
        Assert.Equal(1, FaceNear.Choose([Floor(0), Wall(15)], noFloor: true));
        Assert.Equal(1, FaceNear.Choose([Floor(0), Wall(0.5)], noFloor: false)); // as near
    }

    [Fact]
    public void SomethingElseBesideAWall_StandsOnTheFloor() => Assert.Equal(0, FaceNear.Choose([Floor(0), Wall(15)], noFloor: false));

    [Fact]
    public void ALampUnderACeiling_GoesOnTheCeiling_AlsoBesideAWall()
    {
        Assert.Equal(1, FaceNear.Choose([Wall(900), Ceiling(20)], noFloor: true));
        Assert.Equal(1, FaceNear.Choose([Wall(80), Ceiling(0)], noFloor: true));
    }

    /// <summary>The face y = 0 of a wall 5 m long and 2.4 m high; its hole does not matter, the plane goes on.</summary>
    private static (double Off, P3 Foot)? OnWallFace(double x, double y, double z) => FaceNear.OnPlane(
        new P3(x * Mm, y * Mm, z * Mm), new P3(0, 0, 0), new P3(0, -1, 0), new P3(1, 0, 0), new P3(0, 0, 1), (0, 0), (5000 * Mm, 2400 * Mm));

    [Fact]
    public void APanelInItsOwnHole_StandsOnThePlaneOfTheWall()
    {
        var at = OnWallFace(2000, -60, 1200)!.Value;
        Assert.Equal(60, at.Off / Mm, 6); // in front of the face
        Assert.Equal((2000, 0, 1200), (Math.Round(at.Foot.X / Mm, 6), Math.Round(at.Foot.Y / Mm, 6), Math.Round(at.Foot.Z / Mm, 6)));
        Assert.Equal(-100, OnWallFace(2000, 100, 1200)!.Value.Off / Mm, 6); // in the wall
        Assert.Null(OnWallFace(5200, 0, 1200)); // past its end
        Assert.Null(OnWallFace(2000, 0, 2700)); // above it
    }

    [Theory]
    [InlineData(0, 0, 0, true, true)]
    [InlineData(6, 0, 8, true, true)]
    [InlineData(254, 0, 0, true, false)] // on the side of the hole
    [InlineData(0, 0, 300, true, false)]
    [InlineData(0, 0, 300, false, true)] // nobody asked for a height
    public void AnElementAtItsPoint_IsRight_WhateverFaceIsThere(double x, double y, double z, bool hasHeight, bool isThere) =>
        Assert.Equal(isThere, FaceNear.StandsThere(new P3(1, 2, 3), new P3(1 + (x * Mm), 2 + (y * Mm), 3 + (z * Mm)), hasHeight));

    [Theory]
    [InlineData(0, true, true)]
    [InlineData(60, true, true)] // in front of the wall
    [InlineData(-180, true, true)] // in the wall
    [InlineData(254, true, false)]
    [InlineData(254, false, false)] // the panel in the hole that another one cut into the wall
    [InlineData(35, false, false)] // the same with a socket
    [InlineData(-35, false, false)]
    [InlineData(10, false, true)]
    public void AFace_ExplainsOnlyTheWayOutOfItsBroadSide(double off, bool isBroad, bool explains) => Assert.Equal(explains, Wall(off).Explains(isBroad));

    [Theory]
    [InlineData("OST_ElectricalFixtures", true)]
    [InlineData("OST_ElectricalEquipment", true)]
    [InlineData("OST_LightingDevices", true)]
    [InlineData("OST_DataDevices", true)]
    [InlineData("OST_CommunicationDevices", true)]
    [InlineData("OST_TelephoneDevices", true)]
    [InlineData("OST_FireAlarmDevices", true)]
    [InlineData("OST_SecurityDevices", true)]
    [InlineData("OST_NurseCallDevices", true)]
    [InlineData("OST_LightingFixtures", true)]
    [InlineData("OST_PlumbingFixtures", false)] // a sink 45 mm from a wall lies in its counter
    [InlineData("OST_SpecialityEquipment", false)]
    [InlineData("OST_Casework", false)]
    [InlineData("OST_DuctTerminal", false)]
    [InlineData("OST_Sprinklers", false)]
    [InlineData("OST_GenericModel", false)]
    [InlineData(null, false)]
    public void OnlySocketsAndLamps_LookForAWallByThemselves(string? category, bool seeks) => Assert.Equal(seeks, FaceNear.SeeksWall(category));

    [Fact]
    public void WhatLiesFlat_LiesOnALevelFaceInReach_ElseOnItsLevel()
    {
        FaceNear above = new(false, 20 * Mm, isCeiling: true), over = new(false, -20 * Mm, isCeiling: true), onCeiling = new(false, 0, looksUp: true, isCeiling: true);
        Assert.Equal(-1, FaceNear.ChooseLevel([]));
        Assert.Equal(-1, FaceNear.ChooseLevel([Floor(900)])); // a sink at the height of a counter
        Assert.Equal(1, FaceNear.ChooseLevel([Floor(80), Floor(0)]));
        Assert.Equal(0, FaceNear.ChooseLevel([Floor(-30)])); // the finish of the floor is above the level
        Assert.Equal(0, FaceNear.ChooseLevel([above])); // just below a ceiling
        Assert.Equal(-1, FaceNear.ChooseLevel([over, onCeiling])); // in it or on it

        // An air terminal or a sprinkler belongs in the ceiling, on whichever side of its underside the point is.
        Assert.Equal(1, FaceNear.ChooseLevel([onCeiling, over], hangs: true));
        Assert.Equal(-1, FaceNear.ChooseLevel([new(false, -150 * Mm, isCeiling: true), new(false, 150 * Mm, isCeiling: true)], hangs: true));
    }

    [Theory]
    [InlineData("OST_DuctTerminal", true)]
    [InlineData("OST_Sprinklers", true)]
    [InlineData("OST_PlumbingFixtures", false)]
    [InlineData(null, false)]
    public void AirTerminalsAndSprinklers_NeedACeiling(string? category, bool hangs) => Assert.Equal(hangs, FaceNear.Hangs(category));

    [Theory]
    [InlineData(true, false, 0, 0, true)]
    [InlineData(true, false, 0, 1, false)] // the end of a wall, the side of a hole
    [InlineData(false, true, 1, 0, true)]
    [InlineData(false, true, 0.7, 0, true)] // a pitched roof
    [InlineData(false, true, 0, 0, false)] // the edge of a slab
    [InlineData(false, false, 0, 0, true)] // the side of a column
    public void OnlyWallsAndSlabs_HaveAnEdge(bool isWall, bool isSlab, double normalZ, double along, bool isBroad) => Assert.Equal(isBroad, FaceNear.IsBroad(isWall, isSlab, normalZ, along));

    [Fact]
    public void AWallBesideWhatLiesFlat_IsTold()
    {
        Assert.Equal("it lies flat at z 900 mm; wall 12 is 45 mm away: pass it as 'element' if the family hangs there.", FaceNear.LiesFlat("900 mm", 12, "45 mm"));
        Assert.Equal("it lies flat at z 900 mm; the point is in wall 12: pass it as 'element' if the family hangs there.", FaceNear.LiesFlat("900 mm", 12, null));
    }

    [Fact]
    public void TheMiddleOfAWall_NamesNoSide()
    {
        Assert.True(Wall(-100).HasNoSide);
        Assert.False(Wall(-90).HasNoSide);
        Assert.False(Wall(0).HasNoSide);
        Assert.False(Ceiling(-100).HasNoSide);
    }
}
