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
    public void AFullCylinderAroundTheRunIsASleeve_ATankIsNot()
    {
        var pipe = Pipe(At(0), At(1000), 100);
        Assert.True(Clashes.IsSleeve(pipe, CheckGeometryTests.Cube(At(400, -75, -75), At(600, 75, 75))));
        Assert.False(Clashes.IsSleeve(pipe, CheckGeometryTests.Cube(At(400, -800, -800), At(600, 800, 800)))); // the run goes through a tank
        Assert.False(Clashes.IsSleeve(pipe, CheckGeometryTests.Cube(At(400, 20, -75), At(600, 175, 75)))); // beside it
        Assert.False(Clashes.IsSleeve(pipe, CheckGeometryTests.Cube(At(1400, -75, -75), At(1600, 75, 75)))); // past its end
        Assert.False(Clashes.IsSleeve(pipe, new TriMesh()));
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
}
