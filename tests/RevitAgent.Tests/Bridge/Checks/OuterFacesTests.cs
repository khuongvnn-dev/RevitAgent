using RevitAgent.Contracts.Bridge.Checks;
using RevitAgent.Contracts.Bridge.ShopDrawing;

namespace RevitAgent.Tests.Bridge.Checks;

/// <summary>model_check hosts_levels: beams that show in the outer face of a wall. The wall runs along x at y 0 to 365, outside is -y. Lengths in mm.</summary>
public class OuterFacesTests
{
    private const double Mm = 1 / 304.8;
    private static readonly P3 South = new(0, -1, 0);

    private static P3 P(double x, double y, double z) => new(x * Mm, y * Mm, z * Mm);

    private static readonly RoomEdge Wall = new(1, "wall", P(182.5, 182.5, 0), P(8817.5, 182.5, 0), 365 * Mm);

    private static List<P3> Body(double x0, double x1, double y0, double y1, double z0, double z1) => new Box(P(x0, y0, z0), P(x1, y1, z1)).Corners().ToList();

    private static FaceEnd? End(List<P3> body, P3 from, P3 to, double low = 3000, double high = 5600) => OuterFaces.Of(body, from, to, Wall, low * Mm, high * Mm, South);

    private static FaceEnd? RingBeam(double end) => End(Body(175, 350, end, 6000 - end, 5400, 5600), P(262.5, 350, 5600), P(262.5, 5650, 5600));

    [Theory]
    [InlineData(0, 0.0)] // Revit made it longer, up to the face
    [InlineData(-25, 25.0)]
    [InlineData(5, null)] // ends 5 mm inside
    public void ABeamInTheCorner_ShowsWhenItsBodyReachesTheFace(double end, double? by)
    {
        var found = RingBeam(end);
        Assert.Equal(by, found == null ? null : Math.Round(found.By / Mm, 3));
        Assert.True(found?.AtStart ?? true);
        Assert.False(found?.IsFar ?? false);
    }

    [Fact]
    public void AnEndPastTheFace_IsNotFlush()
    {
        Assert.True(RingBeam(0)!.IsFlush);
        Assert.False(RingBeam(-150)!.IsFlush); // on a bare wall this one is told, the other is right
    }

    [Theory] // S structure, F finish, I insulation, M membrane; C concrete, B brick, ? unknown
    [InlineData("SC200", true, true)] // a bare concrete wall
    [InlineData("SC200 F?15", true, true)] // plaster on the inside only
    [InlineData("M?0 SC200", true, true)] // a membrane has no thickness
    [InlineData("SC100 SC150 F?15", true, true)]
    [InlineData("SC200", false, false)] // a steel or timber beam shows in it
    [InlineData("SB200", true, false)]
    [InlineData("SB200", false, false)]
    [InlineData("S?200", true, false)] // Generic - 200mm
    [InlineData("S?200", null, false)]
    [InlineData("SC200", null, true)] // nobody knows the beam: one layer of concrete is enough
    [InlineData("SC200 F?15", null, false)]
    [InlineData("", true, false)]
    [InlineData("F?15 I?160 SC175 F?15", true, false)] // render and insulation before the structure
    [InlineData("SC80 I?160 SC175", true, false)] // an outer leaf
    [InlineData("FC115", true, false)] // cladding only
    public void OnlyConcreteInBareConcrete_IsRight(string fromOutside, bool? beamIsConcrete, bool expected) =>
        Assert.Equal(expected, OuterFaces.IsBare(fromOutside.Split(' ', StringSplitOptions.RemoveEmptyEntries)
            .Select(l => (double.Parse(l[2..], System.Globalization.CultureInfo.InvariantCulture) * Mm, l[0] == 'S', l[1] == '?' ? (bool?)null : l[1] == 'C')), beamIsConcrete));

    [Theory]
    [InlineData("Concrete", null, "C30", true)]
    [InlineData(" concrete ", "Generic", "C30", true)]
    [InlineData("Beton", null, "C30", true)] // the class is free text in any language, the asset is not
    [InlineData("Eigene", "Concrete", "C30", true)]
    [InlineData("Generic", "Concrete", "C30", true)]
    [InlineData("Masonry", "Concrete", "CMU", false)]
    [InlineData("Concrete", null, "Concrete Masonry Units", false)]
    [InlineData("", null, "Gạch bê tông", false)] // concrete blocks
    [InlineData("Wood", null, "Concrete formwork", false)]
    [InlineData("Unassigned", "Metal", "Steel in concrete", false)]
    [InlineData("", null, "Concrete C30/37", true)] // made by model_create_elements: neither class nor asset
    [InlineData("Generic", "Generic", "Bê tông cốt thép C25/30", true)]
    [InlineData("Generic", null, "BE TONG B30", true)]
    [InlineData(null, null, "Stahlbeton", true)]
    [InlineData(null, null, "Hormigón armado", true)]
    [InlineData("Generic", "Generic", "Default Wall", null)]
    [InlineData(null, null, null, null)]
    public void AMaterialIsConcrete_ByItsClassItsAssetOrItsName(string? materialClass, string? assetClass, string? name, bool? expected) =>
        Assert.Equal(expected, OuterFaces.IsConcrete(materialClass, assetClass, name));

    [Fact]
    public void ThePlaceIsInTheFace_AtTheMiddleOfTheBeam()
    {
        var at = RingBeam(-25)!.At;
        Assert.Equal((262.5, 0.0, 5500.0), (Math.Round(at.X / Mm, 3), Math.Round(at.Y / Mm, 3) + 0.0, Math.Round(at.Z / Mm, 3)));
    }

    [Fact]
    public void TheOtherEndIsNamedByTheLine() =>
        Assert.False(End(Body(175, 350, 0, 6000, 5400, 5600), P(262.5, 5650, 5600), P(262.5, 350, 5600))!.AtStart);

    [Fact]
    public void AnEdgeBeamAlongTheWall_IsNotJudged() =>
        Assert.Null(End(Body(0, 9000, -20, 180, 5400, 5600), P(0, 80, 5600), P(9000, 80, 5600)));

    [Fact]
    public void ABeamOnTopOfTheWallOrUnderAGable_Counts_OneAboveDoesNot()
    {
        var (from, to) = (P(1000, 350, 5600), P(1000, 5650, 5600));
        Assert.NotNull(End(Body(900, 1100, 0, 6000, 5400, 5600), from, to, high: 5400));
        Assert.NotNull(End(Body(900, 1100, 0, 6000, 5400, 5600), from, to, low: 5600, high: 8000));
        Assert.Null(End(Body(900, 1100, 0, 6000, 5400, 5600), from, to, high: 5000));
    }

    [Fact]
    public void WhatDoesNotComeFromInside_IsNotJudged()
    {
        Assert.Null(End(Body(900, 1100, -1500, 0, 5400, 5600), P(1000, 0, 5600), P(1000, -1500, 5600))); // a canopy before the face
        Assert.Null(End(Body(900, 1100, -1500, 200, 5400, 5600), P(1000, 200, 5600), P(1000, -1500, 5600))); // let into the wall
        Assert.Null(End(Body(0, 190, 0, 190, 5400, 5600), P(95, 190, 5500), P(95, 0, 5500))); // a block in the wall
    }

    [Fact]
    public void BesideTheWall_NothingIsFound() =>
        Assert.Null(End(Body(9500, 9700, 0, 6000, 5400, 5600), P(9600, 350, 5600), P(9600, 5650, 5600)));

    [Theory]
    [InlineData(0, 0, true)]
    [InlineData(200, 5, true)] // a fall
    [InlineData(3000, 35, false)] // a rafter
    public void OnlyLevelMembersAreJudged(double rise, double degrees, bool expected)
    {
        _ = degrees;
        Assert.Equal(expected, OuterFaces.IsLevel(P(0, 0, 0), P(0, 4000, rise)));
    }

    [Fact]
    public void AnEndFarOutside_IsToldOnlyWhenItCarriesNothing()
    {
        var purlin = End(Body(900, 1100, -500, 6000, 5400, 5600), P(1000, -500, 5600), P(1000, 6000, 5600))!;
        Assert.True(purlin.IsFar);
        Assert.Equal(500, purlin.By / Mm, 3);
        Assert.False(OuterFaces.CarriesSomething(purlin, [], []));

        HostFace Slab(double z) => HostFace.Flat(P(0, 0, z), new P3(0, 0, -1), [new[] { P(0, -800, z), P(9000, -800, z), P(9000, 7000, z), P(0, 7000, z) }]);
        Assert.True(OuterFaces.CarriesSomething(purlin, [], [Slab(5600)])); // the verge, a balcony
        Assert.True(OuterFaces.CarriesSomething(purlin, [], [Slab(5760)])); // rafters between them
        Assert.False(OuterFaces.CarriesSomething(purlin, [], [Slab(8000)])); // the roof far above
        Assert.False(OuterFaces.CarriesSomething(purlin, [], [Slab(3000)])); // a floor below
        Assert.True(OuterFaces.CarriesSomething(purlin, [new Box(P(900, -700, 2600), P(1100, -500, 5600))], [])); // a column at its end
        Assert.False(OuterFaces.CarriesSomething(purlin, [new Box(P(0, 0, 2600), P(300, 6000, 5600))], [])); // the wall beside it
    }

    [Theory]
    [InlineData(5380, 5600, true)] // a balcony at the height of the beam
    [InlineData(5560, 5760, false)] // it hides only the top of the end
    [InlineData(4000, 4200, false)]
    [InlineData(5650, 5850, false)]
    public void ASlabOutsideHidesTheEndThatItMeets(double bottom, double top, bool expected)
    {
        IReadOnlyList<P3> Loop(double z) => [P(0, -1500, z), P(9000, -1500, z), P(9000, 0, z), P(0, 0, z)];
        IReadOnlyList<HostFace> slab = [HostFace.Flat(P(0, 0, bottom), new P3(0, 0, -1), [Loop(bottom)]), HostFace.Flat(P(0, 0, top), new P3(0, 0, 1), [Loop(top)])];
        Assert.Equal(expected, OuterFaces.IsCovered(RingBeam(0)!, South, [slab]));
    }

    [Theory]
    [InlineData(0, 9000, 182.5, 1)] // the gable on top of it
    [InlineData(9000, 0, 182.5, -1)]
    [InlineData(2000, 4000, 182.5, 1)]
    [InlineData(0, 9000, 300, 1)] // thinner, inside its body
    [InlineData(0, 9000, 600, 0)]
    [InlineData(9000, 12000, 182.5, 0)] // the next house of the row
    public void AWallInTheLineOfAnother_HasItsOuterSide(double from, double to, double y, int expected) =>
        Assert.Equal(expected, OuterFaces.InLine(new RoomEdge(2, "wall", P(from, y, 0), P(to, y, 0), 240 * Mm), Wall));

    [Fact]
    public void ALeafBeforeTheFace_HidesTheEnd()
    {
        var end = RingBeam(0)!;
        RoomEdge Leaf(double y) => new(2, "wall", P(-200, y, 0), P(9000, y, 0), 115 * Mm);
        Assert.True(OuterFaces.IsHidden(end, South, [(Leaf(-100), 3000 * Mm, 6000 * Mm)]));
        Assert.False(OuterFaces.IsHidden(end, South, [(Leaf(-100), 0, 500 * Mm)])); // a plinth
        Assert.False(OuterFaces.IsHidden(end, South, [(Leaf(-1500), 3000 * Mm, 6000 * Mm)])); // the wall of the neighbour
        Assert.False(OuterFaces.IsHidden(end, South, []));
    }
}
