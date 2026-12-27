using RevitAgent.Contracts.Bridge.Checks;

namespace RevitAgent.Tests.Bridge.Checks;

/// <summary>The rule run_support: what carries a horizontal run. The numbers are those of a house with ducts on posts and pipes on channels of 41 mm.</summary>
public class LodSupportsTests
{
    private const double Mm = 1 / 304.8;

    private static readonly P3 Start = P(2505, 1900, 6450);
    private static readonly P3 End = P(8505, 1900, 6450);

    [Fact]
    public void WhatLiesUnderADuct_CarriesIt_WhatStandsBesideDoesNot()
    {
        Assert.Equal(LodAnswer.No, Held([]));
        Assert.Equal(LodAnswer.Yes, Held([Of("OST_StructuralColumns", 5000, 1860, 5200, 5080, 1940, 6400)])); // a post of 80 x 80 ends under it
        Assert.Equal(LodAnswer.No, Held([Of("OST_StructuralColumns", 5000, 1860, 5200, 5080, 1940, 6395)])); // 5 mm too short
        Assert.Equal(LodAnswer.Yes, Held([Of("OST_SpecialityEquipment", 5000, 1700, 6359, 5041, 2100, 6400)])); // the channel of a trapeze
        Assert.Equal(LodAnswer.No, Held([Of("OST_SpecialityEquipment", 5000, 1950, 6200, 5010, 1960, 7000)])); // only its rod, beside the duct
        Assert.Equal(LodAnswer.No, Held([Of("OST_Walls", 2505, 1950, 5000, 8505, 2065, 7500)])); // a wall along its side
        Assert.Equal(LodAnswer.No, Held([Of("OST_StructuralFraming", 5000, 1700, 6500, 5080, 2100, 6620)])); // a rafter that lies on it
        Assert.Equal(LodAnswer.No, Held([Of("OST_MechanicalEquipment", 8505, 1700, 6300, 9100, 2100, 6900)])); // the box that its end butts against
        Assert.Equal(LodAnswer.No, Held([Of("OST_MechanicalEquipment", 8507, 1700, 6300, 9100, 2100, 6900)])); // and with a gap of 2 mm
    }

    [Fact]
    public void AFlatDuct_IsNotCarriedByAWallFlushWithItsSide()
    {
        var duct = Block(2505, 1700, 6350, 8505, 2100, 6550);
        LodAnswer By(params Neighbour[] near) => LodSupports.Held([duct], Start, End, near).Answer(Contacts.Touch);
        Assert.Equal(LodAnswer.No, By(Of("OST_Walls", 2505, 2100, 5000, 8505, 2215, 7500)));
        Assert.Equal(LodAnswer.Yes, By(Of("OST_StructuralFraming", 5000, 1000, 6230, 5080, 3000, 6350)));
    }

    [Fact]
    public void AClamp_HoldsBothSides_ARodOnlyOne()
    {
        var clamp = CheckGeometryTests.Cube(P(5000, 1846, 6440), P(5030, 1850, 6600));
        Join(clamp, Block(5000, 1950, 6440, 5030, 1954, 6600));
        Assert.Equal(LodAnswer.Yes, Held([Of("OST_PipeAccessory", clamp)]));
        Assert.Equal(LodAnswer.No, Held([Of("OST_PipeAccessory", Block(5000, 1846, 6440, 5030, 1850, 6600), 1), Of("OST_PipeAccessory", Block(5000, 1950, 6440, 5030, 1954, 6600), 2)])); // two things, one on each side
    }

    [Fact]
    public void APipeInItsInsulation_LiesOnTheChannel()
    {
        // 28 mm with 20 mm around it, the channel cuts through the insulation and touches the pipe.
        TriMesh[] surfaces = [Round(Start, End, 34), Round(Start, End, 14)];
        LodAnswer By(Neighbour n) => LodSupports.Held(surfaces, Start, End, [n]).Answer(Contacts.Touch);
        Assert.Equal(LodAnswer.Yes, By(Of("OST_PipeAccessory", 5000, 1700, 6395, 5041, 2100, 6436)));
        Assert.Equal(LodAnswer.Yes, By(Of("OST_PipeAccessory", 5000, 1700, 6375, 5041, 2100, 6416))); // under the insulation
        Assert.Equal(LodAnswer.Yes, By(Of("OST_PipeAccessory", 5000, 1890, 6426, 5041, 1910, 6436))); // a saddle wholly inside it
        Assert.Equal(LodAnswer.No, By(Of("OST_PipeAccessory", 5000, 1926, 6200, 5010, 1936, 7000))); // a rod through the insulation beside it
    }

    [Fact]
    public void AWallThatTheRunGoesThrough_CarriesItOnlyByItsHole()
    {
        Assert.Equal(LodAnswer.No, Held([Of("OST_Walls", 5000, 0, 5000, 5365, 4000, 7500)])); // no opening: a clash, or a sleeve in a wall that is not cut
        var cut = Block(5000, 0, 5000, 5365, 4000, 6399);
        Join(cut, Block(5000, 0, 6501, 5365, 4000, 7500));
        Assert.Equal(LodAnswer.Yes, Held([Of("OST_Walls", cut)]));
    }

    [Fact]
    public void ASupportOfTheNextPart_CountsWithin500Mm()
    {
        // The run goes down behind an elbow; the riser is clamped 300 mm below it.
        var (from, to) = LodSupports.Within(P(8600, 1900, 6350), P(8600, 1900, 3000), End)!.Value;
        Assert.Equal((6350, 5950), (Math.Round(from.Z / Mm), Math.Round(to.Z / Mm)));
        var riser = Round(P(8600, 1900, 6350), P(8600, 1900, 3000), 50);
        LodAnswer Clamped(double z)
        {
            var ring = Block(8530, 1840, z, 8550, 1960, z + 30);
            Join(ring, Block(8650, 1840, z, 8670, 1960, z + 30));
            return LodSupports.Held([riser], from, to, [Of("OST_PipeAccessory", ring)]).Answer(Contacts.Touch);
        }

        Assert.Equal(LodAnswer.Yes, Clamped(6100));
        Assert.Equal(LodAnswer.No, Clamped(5500));
        Assert.Null(LodSupports.Within(P(9200, 1900, 6450), P(12000, 1900, 6450), End)); // it begins 695 mm away

        // A coupling is measured along the run before it.
        var coupling = Round(End, End + (P(1, 0, 0) * 60), 55);
        Assert.Equal(LodAnswer.Yes, LodSupports.Held([coupling], End, End + (P(1, 0, 0) * 500), [Of("OST_SpecialityEquipment", 8520, 1700, 6354, 8561, 2100, 6395)], 100 * Mm).Answer(Contacts.Touch));
    }

    [Fact]
    public void ANeighbourWithoutASurface_GivesNoAnswer() =>
        Assert.Equal(LodAnswer.Unknown, Held([new Neighbour("family", "OST_GenericModel", new Box(P(5000, 1700, 6300), P(5041, 2100, 6400)), () => new TriMesh())]));

    [Theory]
    [InlineData(true, 1500, 0, null)]
    [InlineData(true, 1499.9, 0, null)] // a rounded number
    [InlineData(true, 1480, 0, LodSupports.Short)]
    [InlineData(true, 6000, 120, null)] // a drain with 2 %
    [InlineData(true, 1000, 2700, LodSupports.Upright)]
    [InlineData(true, 0, 2700, LodSupports.Upright)]
    [InlineData(false, 6000, 0, LodSupports.Flexible)]
    public void OnlyRigidLongHorizontalRuns_AreAsked(bool isRigid, double along, double up, string? reason) =>
        Assert.Equal(reason, LodSupports.NotAsked(isRigid, P(0, 0, 0), P(along, 0, up)));

    [Fact]
    public void WhatLiesFree_IsMeasuredBetweenTheHosts()
    {
        double Free(params Neighbour[] hosts) => Math.Round(LodSupports.Free(Start, End, hosts) / Mm);
        Assert.Equal(6000, Free());
        Assert.Equal(0, Free(Of("OST_Floors", 0, 0, 6400, 10000, 4000, 6500))); // in the screed
        Assert.Equal(3130, Free(Of("OST_Walls", 5010, 0, 5000, 5375, 4000, 7500))); // through a wall of 365: the longer side counts
        Assert.Equal(1000, Free(Of("OST_Walls", 3505, 0, 5000, 8505, 4000, 7500)));
        Assert.Equal(1000, Free(Of("OST_Walls", 3505, 0, 5000, 6000, 4000, 7500), Of("OST_Floors", 5500, 0, 6400, 8505, 4000, 6500))); // they overlap
        Assert.Equal(1000, Free(Of("OST_Walls", 3505, 0, 5000, 8505, 4000, 7500), Of("OST_Floors", 4000, 0, 6400, 5000, 4000, 6500))); // one inside the other
        Assert.Equal(6000, Free(Of("OST_Walls", 2505, 1950, 5000, 8505, 2065, 7500))); // beside it
    }

    [Fact]
    public void ADrainInTheGround_IsNotAsked_APipeInTheCellarIs()
    {
        Neighbour[] ground = [Of("OST_Toposolid", -5000, -5000, -4000, 20000, 9000, 0)];
        var (from, to) = (P(1000, 1000, -900), P(7000, 1000, -960));
        Assert.True(LodSupports.IsInGround(from, to, ground, []));
        Assert.True(LodSupports.IsInGround(from, to, ground, [Of("OST_Floors", 0, 0, -200, 9000, 4000, 0)])); // under the slab of the ground floor
        Assert.False(LodSupports.IsInGround(from, to, ground, [Of("OST_Floors", 0, 0, -2800, 9000, 4000, -2500)])); // above the floor of a cellar
        Neighbour deep = Of("OST_Floors", 0, 0, -5700, 9000, 4000, -5400);
        Assert.True(LodSupports.IsInGround(from, to, ground, [deep])); // 4.5 m above a slab that nothing covers: a deep footing beside the house
        Assert.False(LodSupports.IsInGround(from, to, ground, [deep, Of("OST_Floors", 0, 0, -200, 9000, 4000, 0)])); // a plant room of 5 m
        Assert.False(LodSupports.IsInGround(P(1000, 1000, 500), P(7000, 1000, 500), ground, []));
        Assert.False(LodSupports.IsInGround(from, to, [], []));
    }

    [Theory]
    [InlineData("OST_StructuralColumns", "Post", false, true)]
    [InlineData("OST_PipeAccessory", "Clevis Hanger", true, true)]
    [InlineData("OST_PipeAccessory", "Ball Valve", false, false)]
    [InlineData("OST_SpecialityEquipment", "スリーブ", false, false)]
    [InlineData("OST_Ceilings", null, false, false)]
    [InlineData("OST_Casework", "Sink cabinet", false, false)]
    public void WhatCanCarryARun(string category, string? family, bool isHanger, bool carries) =>
        Assert.Equal(carries, LodSupports.MayCarry(category, family, null, isHanger));

    [Fact]
    public void ARunWithoutASupport_HasNo350()
    {
        LodFacts Pipe(LodAnswer support)
        {
            var facts = new LodFacts { Group = LodRules.Run, Type = "Copper", HasMaterial = true, HasLevelOrHost = true, SizeInTable = true, Ends = 2, JointsAgree = true };
            (facts.Measured[LodQuestions.RunSupport], facts.Measured[LodQuestions.ClashFree]) = (support, LodAnswer.Yes);
            return facts;
        }

        Assert.Equal(300, LodRules.Grade(Pipe(LodAnswer.No)).Level);
        Assert.Equal(LodQuestions.RunSupport, Assert.Single(LodRules.Grade(Pipe(LodAnswer.No)).Missing).Id);
        Assert.Equal(300, LodRules.Grade(Pipe(LodAnswer.Unknown)).Level);
        Assert.Equal(350, LodRules.Grade(Pipe(LodAnswer.Yes)).Level);
        Assert.Equal(350, LodRules.Grade(Pipe(LodAnswer.NotForThis)).Level); // a riser, a short piece
    }

    [Fact]
    public void TheOthersOfARun_GoRoundTheElbowAndNotIntoTheBranch()
    {
        var (x, z) = (new P3(1, 0, 0), new P3(0, 0, 1));
        var graph = new RunGraph();
        graph.Connect(1, 2, x, x * -1); // pipe, elbow
        graph.Connect(2, 3, z, z * -1); // elbow, riser
        graph.Connect(1, 4, x * -1, x); // pipe, tee
        graph.Connect(4, 5, x * -1, x); // straight on
        graph.Connect(4, 6, z, z * -1); // the branch
        Assert.Equal([2, 3, 4, 5], graph.Others(1).Order());
        Assert.Empty(graph.Others(99));
        graph.Connect(5, 7, x * -1, x);
        Assert.Contains(7, graph.Others(1));
    }

    [Fact]
    public void ABuriedRun_LiesOnItsBed()
    {
        // A drain of 110 on a bed of sand 200 wide and 100 thick that falls with it, and one that hangs 30 mm above it.
        var (from, to) = (P(5950, -50, -676.9), P(5950, -2300, -699.4));
        var bed = CheckGeometryTests.Cube(P(5850, -2300, -854.4), P(6050, -50, -754.4));
        var fallen = new TriMesh();
        fallen.Add(bed.Points.Select(p => p + (new P3(0, 0, 1) * ((p.Y - (-2300 * Mm)) * 0.01))), Enumerable.Range(0, bed.Count).Select(bed.Corners));
        LodAnswer On(string category, double up)
        {
            Assert.True(LodSupports.MayCarry(category, null, null, isHanger: false));
            var lift = new P3(0, 0, up * Mm);
            return LodSupports.Held([Round(from + lift, to + lift, 55)], from + lift, to + lift, [Of(category, fallen)]).Answer(Contacts.Touch);
        }

        Assert.Equal(LodAnswer.Yes, On("OST_Toposolid", 0));
        Assert.Equal(LodAnswer.No, On("OST_Toposolid", 30));
    }

    [Fact]
    public void Bars_AreCountedBesideTheGrades()
    {
        var bars = new LodBarTally();
        foreach (var id in Enumerable.Range(1, 1013))
        {
            bars.Add(id, LodAnswer.Yes, [], null);
        }

        bars.Add(2001, LodAnswer.No, ["2001 bar_in_host: a bar is in the air for 300 mm"], null);
        bars.Add(2002, LodAnswer.Unknown, [], "Revit gives no line for it");
        bars.Add(2003, LodAnswer.Unknown, [], "Revit gives no line for it");
        Assert.Null(bars.ToWire()["corner_ids"]);
        foreach (var id in Enumerable.Range(1, 12))
        {
            bars.CornerBars.Add(id);
        }

        var wire = bars.ToWire();
        Assert.Equal(Enumerable.Range(1, 12).Select(i => (long)i), Assert.IsType<List<long>>(wire["corner_ids"]));
        Assert.Equal(12, wire["corner_bars"]);
        Assert.Equal((1016, 1013, 1, 2), (wire["sets"], wire["in_host"], wire["not_in_host"], wire["not_measured"]));
        Assert.Equal([2001L], Assert.IsType<List<long>>(wire["ids"]));
        Assert.StartsWith("2001", Assert.Single(Assert.IsType<List<string>>(wire["where"])), StringComparison.Ordinal);
    }

    private static LodAnswer Held(Neighbour[] near) => LodSupports.Held([Round(Start, End, 50)], Start, End, near).Answer(Contacts.Touch);

    private static void Join(TriMesh mesh, TriMesh more) => mesh.Add(more.Points, Enumerable.Range(0, more.Count).Select(more.Corners).ToList());

    private static P3 P(double x, double y, double z) => new P3(x, y, z) * Mm;

    private static TriMesh Block(double x0, double y0, double z0, double x1, double y1, double z1) => CheckGeometryTests.Cube(P(x0, y0, z0), P(x1, y1, z1));

    private static Neighbour Of(string category, TriMesh mesh, object? id = null) => new(id ?? category, category, mesh.Around!.Value, () => mesh);

    private static Neighbour Of(string category, double x0, double y0, double z0, double x1, double y1, double z1) => Of(category, Block(x0, y0, z0, x1, y1, z1));

    /// <summary>The surface of a round run as flat strips, open at its ends.</summary>
    private static TriMesh Round(P3 from, P3 to, double radius)
    {
        const int Sides = 24;
        var way = (to - from).Unit();
        var side = way.Cross(Math.Abs(way.Z) > 0.5 ? new P3(1, 0, 0) : new P3(0, 0, 1)).Unit();
        var up = side.Cross(way).Unit();
        var mesh = new TriMesh();
        P3 At(P3 p, int i) => p + (((side * Math.Cos(2 * Math.PI * i / Sides)) + (up * Math.Sin(2 * Math.PI * i / Sides))) * (radius * Mm));
        mesh.Add(Enumerable.Range(0, Sides).SelectMany(i => new[] { At(from, i), At(to, i) }), Enumerable.Range(0, Sides).SelectMany(i => new[] { (2 * i, (2 * i) + 1, 2 * ((i + 1) % Sides)), ((2 * i) + 1, (2 * ((i + 1) % Sides)) + 1, 2 * ((i + 1) % Sides)) }));
        return mesh;
    }
}
