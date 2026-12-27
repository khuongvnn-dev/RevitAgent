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

    [Fact]
    public void TheMiddleOfAWall_NamesNoSide()
    {
        Assert.True(Wall(-100).HasNoSide);
        Assert.False(Wall(-90).HasNoSide);
        Assert.False(Wall(0).HasNoSide);
        Assert.False(Ceiling(-100).HasNoSide);
    }
}
