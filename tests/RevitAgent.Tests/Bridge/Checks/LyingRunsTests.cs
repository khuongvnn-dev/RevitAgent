using RevitAgent.Contracts.Bridge.Checks;

namespace RevitAgent.Tests.Bridge.Checks;

/// <summary>model_check penetrations: runs that lie along inside a host are no missing openings. Lengths in mm.</summary>
public class LyingRunsTests
{
    private const double Mm = 1 / 304.8;

    private static P3 P(double x, double y, double z) => new(x * Mm, y * Mm, z * Mm);

    private static RunBody Pipe(P3 from, P3 to, double diameter = 20) => new(from, to, true, diameter * Mm, 0);

    /// <summary>A block from the origin with all six faces; <paramref name="hole"/> is a round hole from top to bottom.</summary>
    private static List<HostFace> Block(double x, double y, double z, (double X, double Y, double Size)? hole = null)
    {
        IReadOnlyList<P3> Loop(params P3[] corners) => corners;
        List<IReadOnlyList<P3>> Slab(double at)
        {
            var loops = new List<IReadOnlyList<P3>> { Loop(P(0, 0, at), P(x, 0, at), P(x, y, at), P(0, y, at)) };
            if (hole is { } h)
            {
                var half = h.Size / 2;
                loops.Add(Loop(P(h.X - half, h.Y - half, at), P(h.X + half, h.Y - half, at), P(h.X + half, h.Y + half, at), P(h.X - half, h.Y + half, at)));
            }

            return loops;
        }

        return
        [
            HostFace.Flat(P(0, 0, 0), new P3(0, 0, -1), Slab(0)),
            HostFace.Flat(P(0, 0, z), new P3(0, 0, 1), Slab(z)),
            HostFace.Flat(P(0, 0, 0), new P3(-1, 0, 0), [Loop(P(0, 0, 0), P(0, y, 0), P(0, y, z), P(0, 0, z))]),
            HostFace.Flat(P(x, 0, 0), new P3(1, 0, 0), [Loop(P(x, 0, 0), P(x, y, 0), P(x, y, z), P(x, 0, z))]),
            HostFace.Flat(P(0, 0, 0), new P3(0, -1, 0), [Loop(P(0, 0, 0), P(x, 0, 0), P(x, 0, z), P(0, 0, z))]),
            HostFace.Flat(P(0, y, 0), new P3(0, 1, 0), [Loop(P(0, y, 0), P(x, y, 0), P(x, y, z), P(0, y, z))]),
        ];
    }

    private static (Crossing Crossing, LyingRun? Lying) One(RunBody run, List<HostFace> faces, double thickness = 0, P3? axis = null)
    {
        var crossing = Assert.Single(Penetrations.Find(run, faces, out _));
        return (crossing, LyingRuns.Find(run, crossing, faces, thickness * Mm, axis));
    }

    [Fact]
    public void APipeInTheBuildUpOfAFloor_LiesAlongInsideIt()
    {
        var run = Pipe(P(500, 1000, 60), P(2700, 1000, 60)); // begins and ends between the faces: elbows lead up
        var (crossing, lying) = One(run, Block(3500, 4000, 160), 160);

        Assert.Equal(3500, crossing.Thickness / Mm, 3); // what was told as the thickness of the floor
        Assert.NotNull(lying);
        Assert.Equal(160, lying.Thickness / Mm, 3);
        Assert.Equal(60, (lying.Normal.Z < 0 ? lying.Depth : lying.Thickness - lying.Depth) / Mm, 3);
        Assert.Equal(2200, LyingRuns.LengthInside(run, crossing) / Mm, 3);
    }

    [Fact]
    public void WhereTheSameRunLeavesTheFloorDownwards_ItIsACrossing() =>
        Assert.Null(One(Pipe(P(2700, 1000, 60), P(2700, 1000, -900)), Block(3500, 4000, 160), 160).Lying);

    [Fact]
    public void ARiserInAWall_LiesAlong_AndAPipeThroughItDoesNot()
    {
        var wall = Block(365, 5000, 2600);
        Assert.NotNull(One(Pipe(P(250, 1000, -500), P(250, 1000, 3000)), wall, 365).Lying);
        Assert.Null(One(Pipe(P(-500, 1000, 1200), P(900, 1000, 1200)), wall, 365).Lying);
        Assert.Null(One(Pipe(P(-500, 1000, 1200), P(900, 3400, 1200)), wall, 365).Lying); // 60 degrees off square
    }

    [Theory]
    [InlineData(10)]
    [InlineData(4)]
    public void AFlatWayFromOneLargeFaceToTheOther_IsStillACrossing(double degrees)
    {
        var rise = 6000 * Math.Tan(degrees * Math.PI / 180);
        Assert.Null(One(Pipe(P(1000, 1000, 80 - (rise / 2)), P(7000, 1000, 80 + (rise / 2))), Block(8000, 4000, 160), 160).Lying);
    }

    [Fact]
    public void AcrossAShortPieceOfWall_IsACrossing() =>
        Assert.Null(One(Pipe(P(-500, 50, 1200), P(900, 50, 1200)), Block(365, 115, 2600), 365).Lying);

    [Fact]
    public void ThroughABeam_OnlyItsOwnDirectionIsAlong()
    {
        var (beam, axis) = (Block(5000, 200, 600), new P3(1, 0, 0));
        Assert.Null(One(Pipe(P(2000, 100, -500), P(2000, 100, 900)), beam, axis: axis).Lying); // drilled from top to bottom: 600 through 200
        Assert.Null(One(Pipe(P(2000, -500, 300), P(2000, 700, 300)), beam, axis: axis).Lying);
        Assert.NotNull(One(Pipe(P(-500, 100, 300), P(6000, 100, 300)), beam, axis: axis).Lying);
    }

    [Fact]
    public void AHoleAboveTheMiddle_DoesNotHideTheFaces() =>
        Assert.NotNull(One(Pipe(P(100, 1000, 60), P(3400, 1000, 60)), Block(3500, 4000, 160, (1750, 1000, 15)), 160).Lying);

    [Fact]
    public void ARoundWall_KnowsItsFacesToo()
    {
        IReadOnlyList<P3> Side(double radius) => Enumerable.Range(0, 11).Select(i => (Angle: i * Math.PI / 20, Z: 0.0)).Concat(Enumerable.Range(0, 11).Select(i => (Angle: (10 - i) * Math.PI / 20, Z: 2600.0)))
            .Select(c => P(radius * Math.Cos(c.Angle), radius * Math.Sin(c.Angle), c.Z)).ToList();
        IReadOnlyList<P3> Ring(double z) => Enumerable.Range(0, 11).Select(i => P(3000 * Math.Cos(i * Math.PI / 20), 3000 * Math.Sin(i * Math.PI / 20), z))
            .Concat(Enumerable.Range(0, 11).Select(i => P(2700 * Math.Cos((10 - i) * Math.PI / 20), 2700 * Math.Sin((10 - i) * Math.PI / 20), z))).ToList();
        var axis = new P3(0, 0, 1);
        List<HostFace> wall =
        [
            HostFace.Curved(P(0, 0, 0), axis, 3000 * Mm, outward: true, [Side(3000)]), HostFace.Curved(P(0, 0, 0), axis, 2700 * Mm, outward: false, [Side(2700)]),
            HostFace.Flat(P(0, 0, 0), axis * -1, [Ring(0)]), HostFace.Flat(P(0, 0, 2600), axis, [Ring(2600)]),
        ];
        var (x, y) = (2800 * Math.Cos(0.7), 2800 * Math.Sin(0.7));

        var lying = One(Pipe(P(x, y, -100), P(x, y, 2700)), wall, 300).Lying;
        Assert.NotNull(lying);
        Assert.Equal(300, lying.Thickness / Mm, 1);
    }

    [Theory]
    [InlineData(60, 10, 0, 0)] // 20 screed... the pipe is in the first layer
    [InlineData(65, 10, 0, 1)]
    [InlineData(120, 10, 1, 1)]
    [InlineData(175, 10, 3, 3)] // behind the layer without thickness
    public void TheLayersThatThePipeTouches(double depth, double half, int first, int last) =>
        Assert.Equal((first, last), LyingRuns.Layers(depth * Mm, half * Mm, [70 * Mm, 90 * Mm, 0, 20 * Mm]));

    [Fact]
    public void OutsideAllLayers_NoLayerIsNamed() => Assert.Null(LyingRuns.Layers(200 * Mm, 10 * Mm, [70 * Mm, 90 * Mm]));
}
