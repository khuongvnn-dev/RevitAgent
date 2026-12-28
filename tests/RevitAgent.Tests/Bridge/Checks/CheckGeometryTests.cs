using RevitAgent.Contracts.Bridge.Checks;

namespace RevitAgent.Tests.Bridge.Checks;

/// <summary>The plain geometry under model_check: distances, pairs of boxes, distances of meshes, runs.</summary>
public class CheckGeometryTests
{
    private static readonly P3 X = new(1, 0, 0);
    private static readonly P3 Y = new(0, 1, 0);

    internal static TriMesh Cube(P3 min, P3 max)
    {
        var mesh = new TriMesh();
        mesh.Add(new Box(min, max).Corners(), [(0, 1, 3), (0, 3, 2), (4, 5, 7), (4, 7, 6), (0, 1, 5), (0, 5, 4), (2, 3, 7), (2, 7, 6), (0, 2, 6), (0, 6, 4), (1, 3, 7), (1, 7, 5)]);
        return mesh;
    }

    [Theory]
    [InlineData(0, 0, 5, 10, 0, 5, 0, 0, 0, 10, 0, 0, 5)] // parallel
    [InlineData(5, -5, 3, 5, 5, 3, 0, 0, 0, 10, 0, 0, 3)] // crossing
    [InlineData(13, 4, 0, 20, 4, 0, 0, 0, 0, 10, 0, 0, 5)] // end to end
    [InlineData(5, 2, 0, 5, 9, 0, 0, 0, 0, 10, 0, 0, 2)] // end to side
    [InlineData(5, 0, 7, 5, 0, 7, 0, 0, 0, 10, 0, 0, 7)] // a point
    public void Nearest_OfTwoPieces(double ax, double ay, double az, double bx, double by, double bz, double cx, double cy, double cz, double dx, double dy, double dz, double expected)
    {
        var (a, b, c, d) = (new P3(ax, ay, az), new P3(bx, by, bz), new P3(cx, cy, cz), new P3(dx, dy, dz));
        var near = Lines.Nearest(a, b, c, d);
        Assert.Equal(expected, near.Distance, 9);
        Assert.Equal(expected, near.OnFirst.DistanceTo(near.OnSecond), 9);
        Assert.Equal(expected, Lines.Nearest(c, d, a, b).Distance, 9);
    }

    [Fact]
    public void BoxPairs_FindTheSameAsComparingAll()
    {
        var random = new Random(7);
        List<Box> Some(int n) => Enumerable.Range(0, n).Select(i =>
        {
            var p = new P3(random.NextDouble() * 50, random.NextDouble() * 50, random.NextDouble() * 10);
            return new Box(p, p + new P3(random.NextDouble() * (i % 20 == 0 ? 40 : 3), random.NextDouble() * 3, random.NextDouble() * 3));
        }).ToList();
        var (a, b) = (Some(300), Some(400));
        foreach (var reach in new[] { 0, 0.5 })
        {
            var found = new List<(int, int)>();
            Assert.True(BoxPairs.Between(a, b, reach, (i, j) => { found.Add((i, j)); return true; }));
            Assert.Equal(from i in Enumerable.Range(0, a.Count) from j in Enumerable.Range(0, b.Count) where a[i].Grown(reach).Overlaps(b[j]) select (i, j), found.Order());

            found.Clear();
            Assert.True(BoxPairs.Within(a, reach, (i, j) => { found.Add((i, j)); return true; }));
            Assert.Equal(from i in Enumerable.Range(0, a.Count) from j in Enumerable.Range(i + 1, a.Count - i - 1) where a[i].Grown(reach).Overlaps(a[j]) select (i, j), found.Order());
        }
    }

    [Fact]
    public void BoxPairs_StopWhenTold()
    {
        var boxes = Enumerable.Repeat(new Box(default, new P3(1, 1, 1)), 10).ToList();
        var seen = 0;
        Assert.False(BoxPairs.Between(boxes, boxes, 0, (_, _) => ++seen < 3));
        Assert.Equal(3, seen);
        Assert.False(BoxPairs.Within(boxes, 0, (_, _) => ++seen < 5));
        Assert.Equal(5, seen);
    }

    [Theory]
    [InlineData(-5, 0.5, 0.5, 5, 0.5, 0.5, true)]
    [InlineData(-5, 2, 0.5, 5, 2, 0.5, false)]
    [InlineData(-5, 0.5, 0.5, -1, 0.5, 0.5, false)] // ends before it
    [InlineData(-1, -1, 0.5, 3, 3, 0.5, true)]
    [InlineData(-1, 1.5, 0.5, 1.5, 4, 0.5, false)] // past its corner
    public void Box_TouchesAPiece(double ax, double ay, double az, double bx, double by, double bz, bool expected) =>
        Assert.Equal(expected, new Box(default, new P3(1, 1, 1)).Touches(new P3(ax, ay, az), new P3(bx, by, bz)));

    [Fact]
    public void MeshGap_MeasuresTheDistanceOfTwoBodies()
    {
        var cube = Cube(default, new P3(1, 1, 1));
        Assert.Equal(0.5, MeshGap.Between(cube, Cube(new P3(1.5, 0, 0), new P3(2, 1, 1)), 1)!.Value.Distance, 9);
        Assert.Equal(Math.Sqrt(0.5), MeshGap.Between(cube, Cube(new P3(1.5, 1.5, 0), new P3(2, 2, 1)), 1)!.Value.Distance, 9); // edge to edge
        Assert.Null(MeshGap.Between(cube, Cube(new P3(3, 0, 0), new P3(4, 1, 1)), 1)); // out of reach
        Assert.Equal(0, MeshGap.Between(cube, Cube(new P3(0.5, 0.5, 0.5), new P3(2, 2, 2)), 1)!.Value.Distance); // they cut
        Assert.Equal(0, MeshGap.Between(cube, Cube(new P3(0.4, 0.4, 0.4), new P3(0.6, 0.6, 0.6)), 0)!.Value.Distance); // one inside the other
        Assert.Equal(0, MeshGap.Between(Cube(new P3(0.4, 0.4, 0.4), new P3(0.6, 0.6, 0.6)), cube, 0)!.Value.Distance);
        Assert.Null(MeshGap.Between(cube, new TriMesh(), 1));
    }

    [Fact]
    public void RunBody_KnowsItsBoxAndItsSide()
    {
        var pipe = new RunBody(default, new P3(10, 0, 0), true, 2, 0, insulation: 0.5);
        Assert.Equal(3, pipe.Width);
        Assert.Equal(new P3(0, -1.5, -1.5), pipe.Box.Min);
        Assert.Equal(new P3(10, 1.5, 1.5), pipe.Box.Max);
        Assert.Equal(1.5, pipe.SideGap(new P3(5, 3, 0)), 9);
        Assert.Equal(-1.5, pipe.SideGap(new P3(5, 0, 0)), 9);

        var duct = new RunBody(default, new P3(0, 0, 10), false, 4, 2, Y); // a riser whose width runs along y
        Assert.Equal(new P3(-1, -2, 0), duct.Box.Min);
        Assert.Equal(1, duct.SideGap(new P3(2, 0, 5)), 9);
        Assert.Equal(5, duct.SideGap(new P3(4, 6, 5)), 9);
        Assert.Equal(-1, duct.SideGap(new P3(0, 0, 5)), 9);
    }

    [Fact]
    public void RunGraph_ARunGoesOnThroughElbows_AndStraightThroughATee_ButNotIntoTheBranch()
    {
        // 1 - elbow 2 - 3 - tee 4 - 5, branch 6 - equipment 7 - 8
        var g = new RunGraph();
        g.Connect(1, 2, X, X * -1);
        g.Connect(2, 3, Y, Y * -1);
        g.Connect(3, 4, X, X * -1);
        g.Connect(4, 5, X, X * -1);
        g.Connect(5, 4, X * -1, X); // the same joint from the other side
        g.Connect(4, 6, Y, Y * -1);
        g.Add(7, ends: true);
        g.Connect(6, 7, Y, Y * -1);
        g.Connect(7, 8, Y, Y * -1);

        Assert.All(new long[] { 1, 2, 3, 4, 5 }, id => Assert.Equal(1, g.RunOf(id)));
        Assert.Equal(new long[] { 6, 7, 8, 99 }, new long[] { 6, 7, 8, 99 }.Select(g.RunOf));
        Assert.True(g.AreNeighbours(1, 2));
        Assert.True(g.AreNeighbours(1, 3)); // both at the elbow
        Assert.True(g.AreNeighbours(3, 6)); // both at the tee
        Assert.False(g.AreNeighbours(1, 4));
        Assert.True(g.AreNeighbours(99, 99));
        Assert.False(g.AreNeighbours(99, 1));

        // 6 and 8 share only the equipment 7: they are not joined and can clash anywhere.
        Assert.True(g.AreNeighbours(6, 8));
        Assert.False(g.AreJoined(6, 8));
        Assert.Equal([7], g.SharedEnds(6, 8));
        Assert.Empty(g.SharedEnds(1, 3)); // an elbow
        Assert.Empty(g.SharedEnds(6, 7)); // connected directly
        Assert.Empty(g.SharedEnds(99, 8));
    }

    [Fact]
    public void RunGraph_ThroughACross_GoTwoRuns()
    {
        var g = new RunGraph();
        g.Connect(10, 1, X, X * -1);
        g.Connect(10, 2, Y, Y * -1);
        g.Connect(10, 3, X * -1, X);
        g.Connect(10, 4, Y * -1, Y);
        Assert.Equal(g.RunOf(1), g.RunOf(3));
        Assert.Equal(g.RunOf(1), g.RunOf(10));
        Assert.Equal(g.RunOf(2), g.RunOf(4));
        Assert.NotEqual(g.RunOf(1), g.RunOf(2));
    }
}
