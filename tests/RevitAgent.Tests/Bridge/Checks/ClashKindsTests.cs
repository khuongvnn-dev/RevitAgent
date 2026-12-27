using RevitAgent.Contracts.Bridge.Checks;

namespace RevitAgent.Tests.Bridge.Checks;

/// <summary>What the check clash and the rule clash_free compare. The numbers are those of a house in which both said that nothing clashes.</summary>
public class ClashKindsTests
{
    private const double Mm = 1 / 304.8;
    private const double CubicMm = Mm * Mm * Mm;

    [Theory]
    [InlineData("OST_Doors", "OST_StructuralFraming")] // a frame in the lintel above it
    [InlineData("OST_Ceilings", "OST_DuctTerminal")] // a diffuser in a ceiling without an opening
    [InlineData("OST_Ceilings", "OST_LightingFixtures")]
    [InlineData("OST_Floors", "OST_LightingFixtures")] // a downlight in the slab above it
    [InlineData("OST_StructuralFraming", "OST_Walls")] // a lintel that is not joined to its wall
    [InlineData("OST_Roofs", "OST_StructuralFraming")]
    [InlineData("OST_Casework", "OST_PipeCurves")]
    [InlineData("OST_Site", "OST_PipeCurves")]
    [InlineData("OST_ElectricalEquipment", "OST_Walls")]
    [InlineData("OST_StairsRuns", "OST_Floors")]
    public void WhatSharedSpaceInTheHouse_IsComparedByBoth(string a, string b)
    {
        Assert.True(ClashKinds.AreCompared(a, b));
        Assert.True(ClashKinds.AreCompared(b, a));
        Assert.Contains(a == "OST_StairsRuns" ? "OST_Stairs" : a, ClashKinds.Solid);
        Assert.Contains(b, ClashKinds.Solid);
        Assert.Contains(LodQuestions.ClashFree, LodQuestions.Of(a, "Family", "Type", hasEnds: false, isHosted: false));
        Assert.Contains(LodQuestions.ClashFree, LodQuestions.Of(b, "Family", "Type", hasEnds: false, isHosted: false));
    }

    [Theory]
    [InlineData("OST_Rebar", "OST_StructuralFraming", false)] // bars lie in their concrete
    [InlineData("OST_Toposolid", "OST_StructuralFoundation", false)] // and foundations in the ground
    [InlineData("OST_Toposolid", "OST_Furniture", true)] // a bench does not
    [InlineData("OST_Planting", "OST_Roofs", false)]
    [InlineData("OST_StairsRailing", "OST_Walls", false)]
    [InlineData(null, "OST_Walls", false)]
    public void WhatIsNotCompared(string? a, string? b, bool compared)
    {
        Assert.Equal(compared, ClashKinds.AreCompared(a, b));
        Assert.Equal(compared, ClashKinds.AreCompared(b, a));
    }

    /// <summary>A rule that is asked of a kind the comparison does not know would pass it with nothing compared.</summary>
    [Fact]
    public void EveryKindThatIsAsked_IsCompared()
    {
        var kinds = LodQuestions.Asking(LodQuestions.ClashFree);
        Assert.True(kinds.Count > 40);
        Assert.All(kinds, k => Assert.True(ClashKinds.AreCompared(k, "OST_Walls"), k));
        Assert.All(ClashKinds.Solid.Except(["OST_CurtainWallPanels", "OST_CurtainWallMullions", "OST_StructuralTruss", "OST_StructConnections", "OST_Ramps", "OST_Fascia", "OST_Gutter", "OST_EdgeSlab", "OST_Cornices", "OST_GenericModel"]), k => Assert.Contains(k, kinds));
    }

    [Theory]
    [InlineData(1000, 105, 100, 10_500_000, 50_000_000, true)] // the frame of a door in a lintel
    [InlineData(300, 300, 62, 5_580_000, 9_000_000, true)] // a diffuser in a ceiling of 62 mm
    [InlineData(173.2, 173.2, 22, 500_000, 3_000_000, true)] // a downlight
    [InlineData(280, 115, 115, 3_710_000, 14_000_000, true)] // a lintel and its wall
    [InlineData(1, 794, 544, 432_000, 60_000_000, false)] // a board that touches its wall
    [InlineData(600, 8, 900, 4_320_000, 4_320_000, true)] // a mirror wholly inside a wall
    [InlineData(40, 40, 5, 8_000, 900_000, false)] // the leg of a chair in a carpet
    public void SharedSpace_IsAClashByItsDepth_OrWhenHalfOfOneIsInside(double x, double y, double z, double volume, double smaller, bool clash) =>
        Assert.Equal(clash, ClashKinds.IsClash(ClashKinds.Depth(Box(0, 0, 0, x, y, z).Corners().ToList(), []), volume * CubicMm, smaller * CubicMm));

    [Theory]
    [InlineData(0, 2)]
    [InlineData(30, 2)] // the box along the axes of the model is more than 300 mm wide
    [InlineData(45, 2)]
    [InlineData(30, 40)] // a cupboard that really is in the wall
    public void TheDepth_IsMeasuredAcrossTheWall_HoweverTheHouseIsTurned(double degrees, double thick)
    {
        var (sin, cos) = Math.SinCos(degrees * Math.PI / 180);
        P3 Turned(P3 p) => new((p.X * cos) - (p.Y * sin), (p.X * sin) + (p.Y * cos), p.Z);
        var sliver = Box(0, 0, 0, 600, thick, 900).Corners().Select(Turned).ToList();
        P3[] faces = [Turned(new P3(0, 1, 0)), Turned(new P3(0, -5, 0)), Turned(new P3(1, 0, 0)), new P3(0, 0, 1), new P3(0, 0, 0)];
        Assert.Equal(thick, ClashKinds.Depth(sliver, faces) / Mm, 6);
        Assert.Equal(thick > 10, ClashKinds.IsClash(ClashKinds.Depth(sliver, faces), 1, 1000));
        Assert.True(degrees == 0 || ClashKinds.Depth(sliver, []) / Mm > 300);
    }

    [Theory]
    [InlineData(10, 10, 21, 10, 10, 500, true)] // the rod of a hanger through the bar of another one
    [InlineData(6, 6, 21, 6, 6, 500, true)]
    [InlineData(60, 120, 8, 500, 450, 8, true)] // the foot plate of a stove, 60 mm in the chimney
    [InlineData(7.5, 10, 21, 10, 10, 500, false)] // the rod only grazes the bar
    [InlineData(10, 10, 8, 10, 10, 500, false)] // its end, 8 mm in the slab
    [InlineData(5, 120, 2, 1250, 120, 2, false)] // the end of a sill in the plaster
    [InlineData(4.8, 69.8, 114.3, 4.8, 69.8, 114.3, false)] // a face plate wholly in the back of a cupboard
    [InlineData(2, 160, 160, 60, 160, 160, false)] // a lamp, 2 mm in the floor above it
    public void AThinPart_IsFoundByHowFarItGoesIn(double x, double y, double z, double ofX, double ofY, double ofZ, bool goesIn)
    {
        foreach (var degrees in new[] { 0.0, 30 })
        {
            var (sin, cos) = Math.SinCos(degrees * Math.PI / 180);
            P3 Turned(P3 p) => new((p.X * cos) - (p.Y * sin), (p.X * sin) + (p.Y * cos), p.Z);
            var (common, part) = (Box(0, 0, 0, x, y, z).Corners().Select(Turned).ToList(), Box(0, 0, 0, ofX, ofY, ofZ).Corners().Select(Turned).ToList());
            Assert.Equal(goesIn, ClashKinds.GoesIn(common, part, [Turned(new P3(1, 0, 0)), Turned(new P3(0, 1, 0))]));
        }

        Assert.False(ClashKinds.GoesIn([], [new P3(0, 0, 0)], []));
    }

    [Fact]
    public void ANeighbourWithoutASolid_IsAskedAboutOnlyWhenItsBoxIsReallyEntered()
    {
        var pump = Box(0, 0, 0, 400, 300, 500);
        Assert.True(ClashKinds.MayClash(pump, Box(-1000, 100, 200, 1000, 150, 250))); // a pipe through it
        Assert.True(ClashKinds.MayClash(Box(-1000, 100, 200, 1000, 150, 250), pump));
        Assert.True(ClashKinds.MayClash(pump, Box(100, 100, 100, 108, 200, 200))); // a sheet of 8 mm wholly inside
        Assert.False(ClashKinds.MayClash(pump, Box(-1000, -1000, -200, 1000, 1000, 0))); // the slab it stands on
        Assert.False(ClashKinds.MayClash(pump, Box(-1000, -1000, -200, 1000, 1000, 4)));
        Assert.False(ClashKinds.MayClash(pump, Box(401, 0, 0, 500, 300, 500)));
    }

    [Fact]
    public void WhenTheTimeIsOver_AClashStaysAClash_AndTheRestIsNotKnown()
    {
        LodMeeting wall = new(5L, "OST_Walls") { IsClash = true, Text = " 40 x 40 x 150 mm" };
        Assert.Equal(LodAnswer.No, LodCoordination.Judge(true, [wall], out _, isLate: true));
        Assert.Equal(LodAnswer.Unknown, LodCoordination.Judge(true, [], out var why, isLate: true));
        Assert.Contains("no time was left", why, StringComparison.Ordinal);
    }

    [Fact]
    public void ARunInItsSleeve_IsRight_AndBesideItNot()
    {
        // A drain of 117.5 through a basement wall of 365, once with a sleeve around it.
        var common = Box(4000, 0, -900, 4117.5, 365, -778.9);
        Assert.True(ClashKinds.IsInSleeve(common, [Box(3980, 0, -920, 4137, 365, -759)]));
        Assert.True(ClashKinds.IsInSleeve(common, [Box(3980, 8, -920, 4137, 357, -759)])); // ends 8 mm inside the wall
        Assert.False(ClashKinds.IsInSleeve(common, []));
        Assert.False(ClashKinds.IsInSleeve(common, [Box(3980, 0, -920, 4137, 200, -759)])); // half way through
        Assert.False(ClashKinds.IsInSleeve(Box(4000, 0, -900, 4117.5, 1400, -778.9), [Box(3980, 0, -920, 4137, 365, -759)])); // it goes on in the wall behind the sleeve
    }

    [Fact]
    public void AHanger_HoldsItsRun_AndHangsOnItsSlab_ButHitsOthers()
    {
        Assert.True(ClashKinds.IsHeld(isRun: true, onlyInsulation: true, touchesTheRun: true)); // the pipe lies on the bar, its insulation around it
        Assert.False(ClashKinds.IsHeld(isRun: true, onlyInsulation: true, touchesTheRun: false)); // a rod through the insulation of a tee
        Assert.False(ClashKinds.IsHeld(isRun: true, onlyInsulation: false, touchesTheRun: true)); // a rod through a pipe
        Assert.False(ClashKinds.IsHeld(isRun: false, onlyInsulation: true, touchesTheRun: true));

        var hanger = Box(0, 0, 2400, 41, 600, 2850);
        Assert.True(ClashKinds.IsAnchored("OST_Floors", hanger, Box(15, 50, 2800, 25, 60, 2850)));
        Assert.False(ClashKinds.IsAnchored("OST_Walls", hanger, Box(0, 500, 2400, 41, 600, 2441))); // its bar in a wall
        Assert.False(ClashKinds.IsAnchored("OST_Floors", hanger, Box(15, 50, 2600, 25, 60, 2850))); // through the whole slab
        Assert.False(ClashKinds.IsAnchored("OST_DuctCurves", hanger, Box(15, 50, 2800, 25, 60, 2850)));
    }

    [Fact]
    public void WaysThroughWalls_AreForPenetrations_AndPairsThatCanBeJoinedAreNamed()
    {
        Assert.True(ClashKinds.IsForPenetrations("OST_PipeCurves", "OST_Walls"));
        Assert.True(ClashKinds.IsForPenetrations("OST_Floors", "OST_DuctFitting"));
        Assert.False(ClashKinds.IsForPenetrations("OST_PipeCurves", "OST_StructuralFraming"));
        Assert.False(ClashKinds.IsForPenetrations("OST_DuctTerminal", "OST_Walls"));
        Assert.False(ClashKinds.IsForPenetrations("OST_PipeCurves", "OST_Ceilings")); // the check penetrations does not look at them
        Assert.True(ClashKinds.CanBeJoined("OST_StructuralFraming", "OST_Walls"));
        Assert.False(ClashKinds.CanBeJoined("OST_Doors", "OST_Walls"));
    }

    [Fact]
    public void NothingCompared_IsNoPass()
    {
        LodMeeting lintel = new(1691237L, "OST_StructuralFraming") { IsClash = true, Text = " 1000 x 105 x 100 mm" };
        LodMeeting unclear = new(7L, "OST_Walls") { IsUnclear = true };
        Assert.Equal(LodAnswer.Yes, LodCoordination.Judge(true, [], out _));
        Assert.Equal(LodAnswer.Unknown, LodCoordination.Judge(false, [], out var why));
        Assert.Contains("compared with nothing", why, StringComparison.Ordinal);
        Assert.Equal(LodAnswer.No, LodCoordination.Judge(true, [unclear, lintel], out why));
        Assert.Equal("it fills the same space as 1691237 (OST_StructuralFraming) 1000 x 105 x 100 mm", why);
        Assert.Equal(LodAnswer.Unknown, LodCoordination.Judge(true, [unclear], out why));
        Assert.Contains("7 (OST_Walls)", why, StringComparison.Ordinal);
        LodCoordination.Judge(true, [lintel, lintel, lintel, lintel, lintel], out why);
        Assert.EndsWith("; and 2 more", why, StringComparison.Ordinal);
    }

    [Fact]
    public void BeingFree_ProvesNo350_AndAClashHoldsItBack()
    {
        LodFacts Door(LodAnswer inWall, LodAnswer free)
        {
            var facts = new LodFacts { Group = LodRules.Insert, Family = "Door", Type = "900 x 2100", HasMaterial = true, HasLevelOrHost = true, InWall = inWall };
            facts.Measured[LodQuestions.ClashFree] = free;
            return facts;
        }

        Assert.Equal(350, LodRules.Grade(Door(LodAnswer.Yes, LodAnswer.Yes)).Level);
        Assert.Equal(300, LodRules.Grade(Door(LodAnswer.Yes, LodAnswer.No)).Level);
        Assert.Equal(300, LodRules.Grade(Door(LodAnswer.Yes, LodAnswer.Unknown)).Level);
        Assert.NotEqual(LodRules.Grade(Door(LodAnswer.No, LodAnswer.No)).Key, LodRules.Grade(Door(LodAnswer.No, LodAnswer.Unknown)).Key); // two findings, not one
        Assert.Equal(LodRules.Grade(Door(LodAnswer.No, LodAnswer.No)).Key, LodRules.Grade(Door(LodAnswer.No, LodAnswer.No)).Key);
        var free = LodRules.Grade(Door(LodAnswer.NotForThis, LodAnswer.Yes));
        Assert.Equal(300, free.Level);
        Assert.True(free.NoHigherRule);
    }

    private static Box Box(double x0, double y0, double z0, double x1, double y1, double z1) => new(new P3(x0 * Mm, y0 * Mm, z0 * Mm), new P3(x1 * Mm, y1 * Mm, z1 * Mm));
}
