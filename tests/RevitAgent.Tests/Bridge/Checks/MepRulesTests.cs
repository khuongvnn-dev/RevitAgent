using RevitAgent.Contracts.Bridge.Checks;

namespace RevitAgent.Tests.Bridge.Checks;

/// <summary>Open ends, joints, sizes, elbows, duplicates and clashes: the decisions of model_check without Revit.</summary>
public class MepRulesTests
{
    private const double Mm = 1 / 304.8;
    private static readonly P3 X = new(1, 0, 0);
    private static readonly P3 Y = new(0, 1, 0);

    private static P3 At(double x, double y = 0, double z = 0) => new P3(x, y, z) * Mm;

    private static RunBody Pipe(P3 from, P3 to, double size, double insulation = 0) => new(from, to, true, size * Mm, 0, default, insulation * Mm);

    private static JointEnd Round(double size, P3 at, P3 outwards) => new("round", size * Mm, 0, at, outwards, Y);

    private static JointEnd Duct(double width, double height, P3 at, P3 outwards, P3 across) => new("rectangular", width * Mm, height * Mm, at, outwards, across);

    [Fact]
    public void OpenEnds_FindTheNearestOneOfAnotherElementAndTheSameKind()
    {
        OpenEnd[] ends = [new(1, At(0), "pipe"), new(1, At(10), "pipe"), new(2, At(40), "pipe"), new(3, At(12), "duct"), new(4, At(5000), "pipe"), new(5, At(12, 9000), "duct")];
        var nearest = OpenEnds.Nearest(ends);
        Assert.Equal([2, 2, 1, 5, 2, 3], nearest.Select(n => n.Index));
        Assert.Equal(30, nearest[1].Distance / Mm, 6);
        Assert.True(nearest[1].Distance <= OpenEnds.NearMiss);
        Assert.Equal(4960, nearest[4].Distance / Mm, 6);
        Assert.Equal(-1, OpenEnds.Nearest([new(1, At(0), "pipe"), new(1, At(10), "pipe")])[0].Index); // both ends of one pipe
    }

    [Fact]
    public void OpenEnds_FindTheSameAsComparingAll()
    {
        var random = new Random(11);
        var ends = Enumerable.Range(0, 400).Select(i => new OpenEnd(i / 2, new P3(random.NextDouble() * 80, random.NextDouble() * 40, random.NextDouble() * 9), i % 3 == 0 ? "duct" : "pipe")).ToList();
        var found = OpenEnds.Nearest(ends);
        for (var i = 0; i < ends.Count; i++)
        {
            Assert.Equal(ends.Where(e => e.Kind == ends[i].Kind && e.Element != ends[i].Element).Min(e => e.At.DistanceTo(ends[i].At)), found[i].Distance, 9);
        }
    }

    [Fact]
    public void OpenEnds_NameTheMainABranchStopsAt()
    {
        OpenEnd[] ends = [new(1, At(500, 60), "pipe"), new(2, At(500, 400), "pipe"), new(3, At(500, 60), "duct"), new(4, At(500, 55), "pipe")];
        (long, string, RunBody)[] runs = [(9, "pipe", Pipe(At(0), At(1000), 100))];
        var sides = OpenEnds.AtSide(ends, runs, (a, _) => a == 4);
        Assert.Equal([0], sides.Keys);
        Assert.Equal(10, sides[0].Gap / Mm, 6);
    }

    [Fact]
    public void Joints_ThatFit_HaveNoDifferences()
    {
        Assert.Empty(Joints.Differences(Round(100, At(0), X), Round(100.4, At(0.5), X * -1)));
        Assert.Empty(Joints.Differences(Duct(300, 200, At(0), X, Y), Duct(300, 200, At(0), X * -1, Y * -1)));
        Assert.Empty(Joints.Differences(Duct(300, 200, At(0), X, Y), Duct(200, 300, At(0), X * -1, new P3(0, 0, 1)))); // the same opening, named the other way round
    }

    [Fact]
    public void Joints_SayWhatDoesNotAgreeAndByHowMuch()
    {
        Assert.Equal(("size", 20.0), One(Round(100, At(0), X), Round(80, At(0), X * -1)));
        Assert.Equal(("position", 5.0), One(Round(100, At(0), X), Round(100, At(0, 5), X * -1)));
        Assert.Equal(("shape", 0.0), One(Round(100, At(0), X), Duct(100, 100, At(0), X * -1, Y)));
        Assert.Equal(("size", 100.0), One(Duct(300, 200, At(0), X, Y), Duct(200, 300, At(0), X * -1, Y))); // width against height
        var bent = Joints.Differences(Round(100, At(0), X), Round(100, At(0), new P3(-1, Math.Tan(5 * Math.PI / 180), 0).Unit()));
        Assert.Equal("direction", Assert.Single(bent).What);
        Assert.Equal(5, bent[0].By, 6);
        Assert.True(bent[0].IsAngle);
        var twisted = Joints.Differences(Duct(300, 200, At(0), X, Y), Duct(300, 200, At(0), X * -1, new P3(0, Math.Cos(0.1), Math.Sin(0.1))));
        Assert.Equal("twist", Assert.Single(twisted).What);

        static (string, double) One(JointEnd a, JointEnd b)
        {
            var d = Assert.Single(Joints.Differences(a, b));
            return (d.What, d.IsAngle ? d.By : Math.Round(d.By / Mm, 6));
        }
    }

    [Fact]
    public void Sizes_AreComparedWithTheNearestRow()
    {
        double[] table = [50 * Mm, 65 * Mm, 80 * Mm];
        Assert.True(Joints.InTable(65.05 * Mm, table, out _));
        Assert.False(Joints.InTable(70 * Mm, table, out var nearest));
        Assert.Equal(65, nearest / Mm, 6);
        Assert.Null(Joints.InTable(70 * Mm, [], out _)); // no table: not "right"
    }

    [Theory]
    [InlineData(90, null)]
    [InlineData(45.3, null)]
    [InlineData(22.5, null)]
    [InlineData(47, 2.0)]
    [InlineData(3, 8.25)]
    public void Elbows_WithAnOddAngle(double turn, double? offBy)
    {
        var second = new P3(Math.Cos((180 - turn) * Math.PI / 180), Math.Sin((180 - turn) * Math.PI / 180), 0);
        Assert.Equal(turn, Joints.Turn(X, second), 6);
        var by = Joints.OddBy(Joints.Turn(X, second));
        Assert.Equal(offBy, by is { } b ? Math.Round(b, 6) : null);
    }

    [Theory] // the turns of a real plumbing model: 88.8, 89.4 and 44.4 are 1/4" and 1/8" of fall per foot
    [InlineData(1 / 48.0, 90, 88.8, true)]
    [InlineData(1 / 96.0, 90, 89.4, true)]
    [InlineData(1 / 96.0, 45, 44.4, true)]
    [InlineData(-1 / 48.0, 90, 91.2, true)] // seen from the lower end
    [InlineData(0.06, 90, 86.6, true)]
    [InlineData(0.08, 90, 85.4, false)] // too steep for a drain
    [InlineData(1 / 48.0, 82.5, 81.3, false)] // odd without the fall, too
    [InlineData(1 / 200.0, 90, 89.7, false)] // near enough to 90 anyway
    public void TheFallOfADrain_IsNoOddElbow(double fall, double from, double turn, bool byFall)
    {
        var up = new P3(-Math.Cos(from * Math.PI / 180), 0, Math.Sin(from * Math.PI / 180)); // the stack, or a branch that comes down at 45 degrees
        var drain = new P3(1, 0, -fall);
        Assert.Equal(turn, Math.Round(Joints.Turn(drain, up), 1));
        var by = Joints.OddBy(drain, up, out var seen);
        Assert.Equal(byFall, seen);
        Assert.Equal(!byFall && Math.Abs(turn - 90) > 0.5, by != null);
        Assert.Equal(by, Joints.OddBy(up, drain, out _)); // from both ends
    }

    [Fact]
    public void AWrongAngleInPlan_IsOdd_ThoughThePipesFall()
    {
        var turn = 88.8 * Math.PI / 180;
        foreach (var fall in new[] { 0, 1 / 48.0 })
        {
            var by = Joints.OddBy(new P3(1, 0, -fall), new P3(-Math.Cos(turn), Math.Sin(turn), fall), out var byFall);
            Assert.False(byFall);
            Assert.Equal(1.2, by!.Value, 1);
        }
    }

    [Fact]
    public void ManySmallFindings_AreOnePerKind_WithTheWorstInFront()
    {
        // 25 short pieces of one type and one of another: count, the shortest, 20 ids.
        var all = Enumerable.Range(1, 25).Select(i => ("copper", (long)i, (double)(50 - i))).Append(("steel", 99L, 12.0)).ToList();
        var folds = Fold.By(all, largest: false);
        Assert.Equal(["copper", "steel"], folds.Select(f => f.Key));
        Assert.Equal((25, 25.0, 20), (folds[0].Count, folds[0].Worst, folds[0].Ids.Count));
        Assert.Equal([25, 24, 23], folds[0].Ids.Take(3));

        // Below the level counts as far as above it, and keeps its sign.
        var level = Assert.Single(Fold.By([("Level 2", 7, 4.8), ("Level 2", 8, -9.1), ("Level 2", 5, 4.8)], largest: true));
        Assert.Equal(-9.1, level.Worst);
        Assert.Equal([8, 5, 7], level.Ids);
        Assert.Empty(Fold.By([], largest: true));
    }

    [Theory]
    [InlineData("OST_PipeCurves", true)]
    [InlineData("OST_DuctFitting", true)]
    [InlineData("OST_CableTray", true)]
    [InlineData("OST_MechanicalEquipment", false)]
    [InlineData("OST_PlumbingFixtures", false)]
    [InlineData("OST_Doors", false)]
    [InlineData("OST_Walls", false)]
    [InlineData(null, false)]
    public void TheLevelOfARun_SaysLittle(string? category, bool isRun) => Assert.Equal(isRun, CheckVocabulary.IsRunOrFitting(category));

    [Fact]
    public void TheCornerOfAnElbow_IsTheSameFromBothEnds()
    {
        var (a, b) = (At(100), At(0, 100));
        foreach (var corner in new[] { Joints.Corner(a, X, b, Y), Joints.Corner(b, Y, a, X) })
        {
            Assert.Equal(0, corner.DistanceTo(At(0)), 9);
        }

        Assert.Equal(0, Joints.Corner(At(0), X * -1, At(100), X).DistanceTo(At(50)), 9); // straight on: the middle
    }

    [Fact]
    public void OfTwoOpenEndsAtTheSameDistance_TheLowerIdIsNamed()
    {
        foreach (var order in new[] { new[] { 7L, 5L, 9L }, [9L, 5L, 7L], [5L, 9L, 7L] })
        {
            var ends = order.Select(id => new OpenEnd(id, id == 5 ? At(0) : At(id == 7 ? 30 : -30), "pipe")).ToList();
            var nearest = OpenEnds.Nearest(ends)[Array.IndexOf(order, 5L)];
            Assert.Equal(7, ends[nearest.Index].Element);
        }
    }

    [Fact]
    public void Duplicates_AreAtTheSamePlace()
    {
        var box = new Box(At(0), At(100, 100, 100));
        Assert.Equal(0, Duplicates.Apart(box, box));
        Assert.Equal(5, Duplicates.Apart(box, new Box(At(5), At(105, 100, 100)))!.Value / Mm, 6);
        Assert.Null(Duplicates.Apart(box, new Box(At(20), At(120, 100, 100))));
        Assert.Null(Duplicates.Apart(box, new Box(At(0), At(100, 100, 200)))); // one is higher
    }

    [Fact]
    public void Overlaps_NeedOneLineAndACommonPiece()
    {
        Assert.Equal(400, Duplicates.Overlap(At(0), At(1000), At(600), At(2000))!.Value.Length / Mm, 6);
        Assert.Equal(400, Duplicates.Overlap(At(0), At(1000), At(2000), At(600))!.Value.Length / Mm, 6); // drawn the other way
        Assert.Equal(4, Duplicates.Overlap(At(0), At(1000), At(600, 4), At(2000, 4))!.Value.Beside / Mm, 6);
        Assert.Null(Duplicates.Overlap(At(0), At(1000), At(1000), At(2000))); // end to end
        Assert.Null(Duplicates.Overlap(At(0), At(1000), At(0, 50), At(1000, 50))); // beside each other
        Assert.Null(Duplicates.Overlap(At(0), At(1000), At(500, -500), At(500, 500))); // crossing
        Assert.Null(Duplicates.Overlap(At(0), At(0), At(0), At(1000))); // no length
    }

    [Fact]
    public void RoundRuns_AreMeasuredExactly()
    {
        var pipe = Pipe(At(0), At(1000), 100);
        Assert.Equal(50, Clashes.RoundGap(pipe, Pipe(At(500, -500, 150), At(500, 500, 150), 100)) / Mm, 6);
        Assert.Equal(-40, Clashes.RoundGap(pipe, Pipe(At(500, -500, 60), At(500, 500, 60), 100)) / Mm, 6);
        Assert.Equal(-20, Clashes.RoundGap(pipe, Pipe(At(500, -500, 120), At(500, 500, 120), 100, 40)) / Mm, 6); // the insulation counts
    }

    [Fact]
    public void TwoRunsOfOneEquipment_MayTouchAtItsNozzles_NotFartherAway()
    {
        // Two nozzles of 60 side by side, 100 apart, with 30 of insulation: 20 too close from the first millimetre on.
        const double Half = 30;
        var nozzles = Clashes.BesideNozzles(At(0), Half * Mm, At(0, 100), Half * Mm)!.Value;
        Assert.Equal((-260, 360), (Math.Round(nozzles.Min.Y / Mm), Math.Round(nozzles.Max.Y / Mm)));
        Box[] space = [nozzles];
        var a = Pipe(At(0), At(3000), 60, 30);
        var apart = Pipe(At(0, 100), At(3000, 1000), 60, 30);
        Assert.True(Clashes.RoundGap(a, apart) < 0);
        Assert.True(Clashes.RoundGapBeyond(a, apart, space)!.Value.Gap > 0);

        var back = Pipe(At(0, 100), At(3000, -300), 60, 30); // crosses the other one at 750
        var hit = Clashes.RoundGapBeyond(a, back, space)!.Value;
        Assert.Equal(-120, hit.Gap / Mm, 3);
        Assert.Equal(750, hit.At.X / Mm, 0);
        Assert.Equal(-20, Clashes.RoundGapBeyond(a, Pipe(At(0, 100), At(3000, 100), 60, 30), space)!.Value.Gap / Mm, 3); // side by side all the way
        Assert.Null(Clashes.RoundGapBeyond(a, Pipe(At(0, 100), At(200, 100), 60, 30), space)); // ends at the nozzle

        Assert.True(Clashes.IsAtNozzles(space, new Box(At(0, 40), At(250, 60))));
        Assert.False(Clashes.IsAtNozzles(space, new Box(At(0, 40), At(2000, 60)))); // goes on beyond the nozzles
        Assert.False(Clashes.IsAtNozzles([], new Box(At(0, 40), At(250, 60))));
        Assert.Null(Clashes.BesideNozzles(At(0), Half * Mm, At(0, 1000), Half * Mm)); // on two ends of the equipment
    }

    [Fact]
    public void TheOtherSide_IsWhatTheCallerNamed()
    {
        string[] usual = ["walls", "floors"];
        Assert.Equal(usual, CheckVocabulary.OtherSide([], 0, usual));
        Assert.Equal(["beams"], CheckVocabulary.OtherSide(["beams"], 0, usual));
        Assert.Empty(CheckVocabulary.OtherSide([], 2, usual)); // two elements by id: only these, not all walls
        Assert.Equal(["beams"], CheckVocabulary.OtherSide(["beams"], 2, usual));
    }

    [Fact]
    public void AFullCylinderAroundTheRunIsASleeve_ATankIsNot()
    {
        var pipe = Pipe(At(0), At(1000), 100);
        Assert.True(Clashes.IsSleeve(pipe, CheckGeometryTests.Cube(At(400, -75, -75), At(600, 75, 75))));
        Assert.False(Clashes.IsSleeve(pipe, CheckGeometryTests.Cube(At(400, -800, -800), At(600, 800, 800)))); // the run goes through a tank
        Assert.False(Clashes.IsSleeve(pipe, CheckGeometryTests.Cube(At(400, 20, -75), At(600, 175, 75)))); // beside it
        Assert.False(Clashes.IsSleeve(pipe, CheckGeometryTests.Cube(At(1400, -75, -75), At(1600, 75, 75)))); // past its end
        Assert.False(Clashes.IsSleeve(pipe, new TriMesh()));

        Assert.True(Clashes.IsSleeve(pipe, CheckGeometryTests.Cube(At(400, -800, -800), At(600, 800, 800)), named: true)); // the caller says that it is one
        Assert.False(Clashes.IsSleeve(pipe, CheckGeometryTests.Cube(At(400, 20, -75), At(600, 175, 75)), named: true)); // not around this run
    }

    [Fact]
    public void Clashes_OfOnePairOfRunsAreOneFinding()
    {
        static ClashPlace Place(double? volume, double gap = 0) => new(1, 2, default, volume, gap, null, false);
        var groups = ClashGroup.Of(
        [
            (("run 5", "run 1"), Place(0.1)), (("run 1", "run 5"), Place(0.3)), (("run 1", "9"), Place(null, 0.01)), (("run 1", "8"), Place(0.2)), (("run 1", "7"), Place(null)),
        ]);
        Assert.Equal([2, 1, 1, 1], groups.Select(g => g.Places.Count));
        Assert.Equal(0.3, groups[0].Worst.Volume);
        Assert.Equal([true, true, true, false], groups.Select(g => g.IsClash)); // what is only too close comes last
        Assert.Null(groups[2].Worst.Volume);
    }

    [Theory]
    [InlineData("Clearance", true)]
    [InlineData("Service_Space", true)]
    [InlineData("メンテナンススペース", true)]
    [InlineData("点検", true)]
    [InlineData("Khoảng hở bảo trì", true)]
    [InlineData("Clearance Front_Door", true)]
    [InlineData("Service Space", true)]
    [InlineData("WorkingSpace", true)]
    [InlineData("free-zone", true)]
    [InlineData("Access", true)]
    [InlineData("Door Swing", true)]
    [InlineData("サービススペース", true)]
    [InlineData("ｻｰﾋﾞｽｽﾍﾟｰｽ", true)] // half width
    [InlineData("クリアランス", true)]
    [InlineData("作業スペース", true)]
    [InlineData("点検口スペース", true)]
    [InlineData("Freiraum", true)]
    [InlineData("Wartung", true)]
    [InlineData("Bedienraum", true)]
    [InlineData("Dégagement", true)]
    [InlineData("Entretien", true)]
    [InlineData("Espace de service", true)]
    [InlineData("Zone d'entretien", true)]
    [InlineData("Espacio libre", true)]
    [InlineData("Mantenimiento", true)]
    [InlineData("Spazio di manutenzione", true)]
    [InlineData("Espaço livre", true)]
    [InlineData("MANUTENÇÃO", true)]
    [InlineData("간격", true)]
    [InlineData("유지보수", true)]
    [InlineData("점검구역", true)]
    [InlineData("间隙", true)]
    [InlineData("检修", true)]
    [InlineData("維修空間", true)]
    [InlineData("维修空间", true)]
    [InlineData("Зона обслуживания", true)]
    [InlineData("Свободная зона", true)]
    [InlineData("Strefa serwisowa", true)]
    [InlineData("Servisní prostor", true)]
    [InlineData("Khoảng hở", true)]
    [InlineData("Không gian bảo trì", true)]
    [InlineData("Panel", false)]
    [InlineData("Service Pipe", false)]
    [InlineData("Access Door", false)]
    [InlineData("Swing Check Valve", false)]
    [InlineData("Maintenance Hatch", false)]
    [InlineData("扉", false)]
    [InlineData("点検口", false)]
    [InlineData("スペーサー", false)]
    [InlineData("Wartungsklappe", false)]
    [InlineData("Trappe d'entretien", false)]
    [InlineData("점검구", false)]
    [InlineData("检修门", false)]
    [InlineData("Nắp bảo trì", false)]
    [InlineData("", false)]
    [InlineData(null, false)]
    public void ANameForFreeSpace_IsKnown(string? name, bool expected) => Assert.Equal(expected, FreeZones.IsName(name));

    [Fact]
    public void Crossings_AreCountedByHost_WhatMattersFirst()
    {
        var tally = new HostTally();
        foreach (var (category, structural, link, opening) in new[]
        {
            ("OST_Walls", false, "Architecture", "none"), ("OST_Walls", false, "Architecture", "none"), ("OST_Walls", true, "Architecture", "sleeve"),
            ("OST_StructuralFraming", true, "Structure", "none"), ("OST_Floors", false, null, "hole"), ("OST_StructuralFraming", true, "Structure", "sleeve"),
        })
        {
            tally.Add(HostKinds.Of(category, structural), link, opening);
        }

        var rows = tally.Rows().ToList();
        Assert.Equal(["beam", "structural_wall", "floor", "wall"], rows.Select(r => r.Kind));
        Assert.Equal([2, 1, 1, 2], rows.Select(r => r.Crossings));
        Assert.Equal((1, 1, "Structure"), (rows[0].Openings["none"], rows[0].Openings["sleeve"], rows[0].Link));
        Assert.Equal(string.Empty, rows[2].Link);
        Assert.Equal("other", HostKinds.Of("OST_Stairs", false));
    }

    private static Box Mm3(double x0, double y0, double z0, double x1, double y1, double z1) => new(At(x0, y0, z0), At(x1, y1, z1));

    /// <summary>A distribution board of 700 x 300 x 2000 that asks for 700 in front (as much as its width) and 100 at both sides.</summary>
    [Fact]
    public void FreeZones_OfABoard_AreNotTheBoard()
    {
        (string, double)[] clearances = [("Clearance Front_Door", 700 * Mm), ("Clearance Left", 100 * Mm), ("Clearance Right", 100 * Mm), ("Clearance Top", 0)];
        var board = Mm3(0, 0, 0, 700, 300, 2000);
        var front = Mm3(0, 300, 0, 700, 1000, 2000);
        string Zones(params Box[] solids) => string.Join(", ", FreeZones.Find(solids, clearances).Select(z => z ?? "-"));
        Assert.Equal("-, Clearance Left, Clearance Left, Clearance Front_Door", Zones(board, Mm3(-100, 0, 0, 0, 300, 2000), Mm3(700, 0, 0, 800, 300, 2000), front));
        Assert.Equal("-, Clearance Front_Door", Zones(board, front)); // the board is 700 wide too, but nothing of the family is beside it along its width
        Assert.Equal("-, Clearance Left", Zones(board, Mm3(-100, 0, 0, 800, 1000, 2000))); // one zone around everything, named by its first side
        Assert.Equal("-, Clearance Left, Clearance Front_Door", Zones(board, Mm3(-100, 0, 0, 800, 300, 2000), front)); // one solid for both sides, another one in front
        Assert.Equal("-, -, Clearance Front_Door", Zones(board, Mm3(-60, 0, 0, 800, 300, 2000), front)); // 60 is no clearance of this board
        Assert.Equal("-, -", Zones(board, Mm3(300, 300, 900, 400, 330, 1000))); // a handle
        Assert.Equal("-", Zones(Mm3(0, 0, 0, 100, 300, 2000))); // the only solid is the thing
        clearances = [];
        Assert.Equal("-, -", Zones(board, front)); // nothing asks for free space
    }

    [Fact]
    public void ASubCategoryWhollyBesideTheRest_MayBeAFreeZone()
    {
        var board = Mm3(0, 0, 0, 700, 300, 2000);
        var front = Mm3(0, 300, 0, 700, 1000, 2000);
        static string Maybe(params (Box, string?)[] solids) => string.Join(", ", FreeZones.MayBe(solids).Select(m => m ? "maybe" : "-"));
        Assert.Equal("-, maybe", Maybe((board, null), (front, "X")));
        Assert.Equal("-, maybe, maybe", Maybe((board, null), (front, "X"), (Mm3(700, 0, 0, 800, 300, 2000), "X"))); // solids of one name do not count as the rest
        Assert.Equal("-, -", Maybe((board, null), (front, null))); // no name of its own
        Assert.Equal("-, -", Maybe((board, null), (Mm3(0, 310, 0, 700, 1000, 2000), "X"))); // apart
        Assert.Equal("-, -", Maybe((board, null), (Mm3(0, 200, 0, 700, 1000, 2000), "X"))); // reaches into the board
        Assert.Equal("-, -", Maybe((board, null), (Mm3(700, 300, 0, 900, 900, 2000), "X"))); // only an edge touches
        Assert.Equal("-, -", Maybe((board, null), (Mm3(300, 300, 900, 400, 330, 1000), "X"))); // a handle
        Assert.Equal("-", Maybe((front, "X"))); // the only solid is the thing
    }

    [Fact]
    public void FreeZones_AreAFindingOfTheirOwn_AfterTheClashes()
    {
        static ((string, string), ClashPlace) Place(string b, double? volume, double gap, string? zone) => (("1", b), new ClashPlace(1, 2, default, volume, gap, null, false) { FreeZone = zone });
        var groups = ClashGroup.Of([Place("a", 9, 0, FreeZones.Overlap), Place("b", null, 0.1, null), Place("c", 5, 0, FreeZones.Blocked), Place("d", 0.1, 0, null), Place("e", null, 0, null)]);
        Assert.Equal(["1+d", "1+e", "1+c", "1+b", "1+a"], groups.Select(g => g.Key));
        Assert.Equal([true, true, false, false, false], groups.Select(g => g.IsClash));
    }
}
