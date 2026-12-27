using RevitAgent.Contracts.Bridge.Checks;

namespace RevitAgent.Tests.Bridge.Checks;

/// <summary>
/// The rule clash_free where the shared body is no thicker than 10 mm: a thin part that goes in is a clash, two bodies that only graze are none.
/// Every case is measured in a house along the axes and in one turned by 30 degrees. Lengths are millimetres.
/// </summary>
public class BodyShapeTests
{
    private const double Mm = 1 / 304.8;

    private static readonly Block Wall = new(-1000, 0, -500, 5000, 200, 3000);

    /// <summary>An IPE 200 along x, from y: flanges of 100 x 8.5, a web of 5.6.</summary>
    private static Block[] Beam(double y, double z = 0) =>
        [new(0, y, z, 4000, y + 100, z + 8.5), new(0, y + 47.2, z + 8.5, 4000, y + 52.8, z + 191.5), new(0, y, z + 191.5, 4000, y + 100, z + 200)];

    /// <summary>A square tube of 100 with walls of 5 mm along x.</summary>
    private static Block[] Tube(double y) =>
        [new(0, y, 0, 4000, y + 5, 100), new(0, y + 95, 0, 4000, y + 100, 100), new(0, y + 5, 0, 4000, y + 95, 5), new(0, y + 5, 95, 4000, y + 95, 100)];

    [Fact]
    public void TheFlangesOfABeam_AreThin_ButGoIntoTheWall()
    {
        var beam = Beam(-60); // 40 mm of it are in the wall: two strips of 40 x 8.5
        Assert.True(Clash(new Block(0, 0, 0, 4000, 40, 8.5), beam, [Wall]));
        Assert.True(Clash(new Block(0, 0, 191.5, 4000, 40, 200), beam, [Wall]));
        Assert.False(Clash(new Block(0, 0, 0, 4000, 8, 8.5), Beam(-92), [Wall])); // 8 mm in it
        Assert.False(Clash(new Block(0, -60, 191.5, 4000, 40, 200), beam, [new(-1000, -2000, 191.5, 5000, 2000, 400)])); // its upper flange in the slab it carries
    }

    [Fact]
    public void APipeThroughAWeb_IsAClash()
    {
        var web = new Body(Round(0, 47.2, 52.8, 25), [(new(0, 1, 0), 52.8), (new(0, -1, 0), 47.2)]);
        var pipe = new Body(Round(0, -500, 500, 25), [(new(0, 1, 0), 500), (new(0, -1, 0), -500)]);
        Assert.True(Clash(web, Beam(0, -100), [pipe]));
        var side = new Body(Round(0, 0, 5, 25), [(new(0, 1, 0), 5), (new(0, -1, 0), 0)]); // through the side of a tube
        Assert.True(Clash(side, Tube(0).Select(b => new Block(b.X0 - 500, b.Y0, b.Z0 - 50, b.X1, b.Y1, b.Z1 - 50)).ToArray(), [pipe]));
    }

    [Fact]
    public void ATube_ThatLies8MmInAWall_OnlyGrazes()
    {
        var tube = Tube(-92);
        Body common = new([.. new Block(0, 0, 0, 4000, 3, 5).Points, .. new Block(0, 0, 95, 4000, 3, 100).Points, .. new Block(0, 3, 0, 4000, 8, 100).Points], [(new(0, 1, 0), 8), (new(0, -1, 0), 0), (new(0, 0, 1), 100), (new(0, 0, -1), 0)]);
        Assert.False(Clash(common, tube, [Wall]));
    }

    [Theory]
    [InlineData(10, 21, true)] // the rod of a hanger through the bar of another one
    [InlineData(6, 21, true)]
    [InlineData(10, 8, false)] // its end, 8 mm in a slab
    public void ARod_GoesThroughABar(double diameter, double deep, bool clash)
    {
        Body Upright(double from, double to) => new(Round(0, from, to, diameter / 2).Select(p => new P3(p.X, p.Z, p.Y)).ToArray(), [(new(0, 0, 1), to), (new(0, 0, -1), from)]);
        Block bar = new(-150, -20, 0, 150, 21, deep < 10 ? 200 : deep);
        Assert.Equal(clash, Clash(Upright(0, deep), [Upright(deep < 10 ? -500 : -100, deep < 10 ? deep : 400)], [bar]));
    }

    [Theory]
    [InlineData(-160)]
    [InlineData(0)] // the chimney begins on the same floor as the stove
    public void TheFootPlateOfAStove_IsFoundInTheChimney(double under)
    {
        Block chimney = new(440, -500, under, 560, 500, 2600);
        Assert.True(Clash(new Block(440, 0, 0, 500, 120, 8), [new(0, 0, 0, 500, 450, 8), new(50, 50, 8, 430, 400, 1000)], [chimney]));
    }

    [Fact]
    public void WhatOnlyLiesInTheSurface_IsNoClash()
    {
        Assert.False(Clash(new Block(0, 0, 0, 80, 5, 80), [new(0, 0, 0, 80, 5, 80)], [Wall])); // a face plate, flush in the plaster
        Assert.False(Clash(new Block(0, 0, 0, 80, 4.8, 80), [new(0, -20, 0, 600, 4.8, 900)], [new(0, 0, 0, 80, 4.8, 80), new(5, 4.8, 5, 75, 60, 75)])); // a cupboard against a socket
        Assert.False(Clash(new Block(500, 0, 0, 600, 3, 700), [new(0, 0, 0, 600, 3, 700), new(0, -500, 0, 600, 0, 700)], [new(500, -2, 0, 5000, 200, 3000)])); // its thin back, and a wall that ends behind it
        Assert.False(Clash(new Block(0, 0, 0, 2, 2, 1000), [new(0, 0, 0, 500, 2, 1000)], [new(0, 0, 0, 2, 500, 1000)])); // two sheets at a corner
        Assert.False(Clash(new Block(0, 0, 0, 100, 200, 8), [new(-2000, -2000, 0, 3000, 3000, 8)], [new(0, 0, 0, 100, 200, 2600)])); // a partition on the slab, in 8 mm of tiles
        Assert.True(Clash(new Block(0, 0, 0, 3000, 15, 8), [new(0, -2000, 0, 3000, 15, 8)], [Wall])); // tiles that run 15 mm into a wall
        Assert.False(Clash(new Block(0, 0, 0, 3000, 5, 8), [new(0, -2000, 0, 3000, 5, 8)], [Wall]));
    }

    [Fact]
    public void BodiesThatGraze_AreNoClash()
    {
        var pipe = new Body(Round(0, 0, 3000, 30).Select(p => new P3(p.Y, p.X, p.Z)).ToArray(), [(new(1, 0, 0), 3000), (new(-1, 0, 0), 0)]);
        Body segment = new(pipe.Points.Where(p => p.Y > 22).Concat([new P3(0, 22, 20), new P3(0, 22, -20), new P3(3000, 22, 20), new P3(3000, 22, -20)]).ToArray(), [(new(0, -1, 0), 22), (new(1, 0, 0), 3000), (new(-1, 0, 0), 0)]);
        Assert.False(Clash(segment, [pipe], [new Block(-1000, 22, -500, 5000, 200, 3000)])); // a pipe that is 8 mm in a wall
        Assert.False(Clash(new Block(2400, 700, 0, 2405, 2000, 900), [new(0, 0, 0, 3000, 600, 900), new(2400, 0, 0, 3000, 3000, 900)], [new(500, 700, 0, 2405, 2000, 2600)])); // a wall in the corner of a counter, 5 mm in one leg of it
        Assert.False(Clash(new Block(0, 0, 0, 3000, 10, 2600), [new(0, -190, 0, 3000, 10, 2600)], [Wall])); // two walls, a number rounded to 10 mm
        Assert.False(Clash(new Block(0, 0, 0, 3000, 200, 3), [new(0, -500, 0, 3000, 500, 160)], [new(0, 0, -2000, 3000, 200, 3)])); // a wall 3 mm in its slab
    }

    [Fact]
    public void EachDirection_IsLookedAtOnce()
    {
        Assert.Equal(3, BodyShape.WaysOf([new(0, 0, -2), new(-1, 0, 0), new(0, 0, 0)]).Count());
        Assert.Equal(4, BodyShape.WaysOf([new(1, 1, 0), new(-1, -1, 0), new(3, 3, 0)]).Count());
        Assert.True(BodyShape.WaysOf(Enumerable.Range(1, 5000).Select(i => new P3(i, 5000 - i, 7))).Count() <= 200); // an imported body of facets
        Assert.False(ClashKinds.GoesIn(new([], []), new([], []), new([], [])));
        Assert.False(ClashKinds.OnlyTouch([], [], [new(1, 0, 0)]));
    }

    private static bool Clash(Block common, Block[] a, Block[] b) => Clash(common.Body, a, b);

    private static bool Clash(Body common, Block[] a, Block[] b) => Clash(common, a.Select(x => x.Body).ToArray(), b.Select(x => x.Body).ToArray(), One(a), One(b));

    private static bool Clash(Body common, Block[] a, Body[] b) => Clash(common, a.Select(x => x.Body).ToArray(), b, One(a), b[0]);

    private static bool Clash(Body common, Body[] a, Block[] b) => Clash(common, a, b.Select(x => x.Body).ToArray(), a[0], One(b));

    /// <param name="one">The solid of the first one that shares the body; here all of its blocks, as in a family that is one solid.</param>
    private static bool Clash(Body common, Body[] a, Body[] b, Body one, Body other)
    {
        var answers = new[] { 0.0, 30 }.Select(degrees =>
        {
            var shared = common.Turned(degrees);
            return ClashKinds.GoesIn(shared, one.Turned(degrees), other.Turned(degrees))
                && !ClashKinds.OnlyTouch(a.Select(x => x.Turned(degrees)).ToList(), b.Select(x => x.Turned(degrees)).ToList(), shared.Ways);
        }).ToList();
        Assert.Equal(answers[0], answers[1]);
        return answers[0];
    }

    private static Body One(Block[] blocks) => new([.. blocks.SelectMany(b => b.Body.Points)], [.. blocks.SelectMany(b => b.Body.Faces)]);

    /// <summary>A cylinder along y with the corners of its two circles.</summary>
    private static P3[] Round(double x, double from, double to, double radius) =>
        [.. new[] { from, to }.SelectMany(y => Enumerable.Range(0, 16).Select(i => new P3(x + (radius * Math.Cos(i * Math.PI / 8)), y, radius * Math.Sin(i * Math.PI / 8))))];

    private sealed record Block(double X0, double Y0, double Z0, double X1, double Y1, double Z1)
    {
        public P3[] Points => [.. new Box(new(X0, Y0, Z0), new(X1, Y1, Z1)).Corners()];

        public Body Body => new(Points, [(new(1, 0, 0), X1), (new(-1, 0, 0), X0), (new(0, 1, 0), Y1), (new(0, -1, 0), Y0), (new(0, 0, 1), Z1), (new(0, 0, -1), Z0)]);
    }

    /// <param name="Faces">The direction a face looks to, and its place on that axis.</param>
    private sealed record Body(P3[] Points, (P3 Normal, double At)[] Faces)
    {
        public BodyShape Turned(double degrees)
        {
            var (sin, cos) = Math.SinCos(degrees * Math.PI / 180);
            P3 Turn(P3 p) => new((p.X * cos) - (p.Y * sin), (p.X * sin) + (p.Y * cos), p.Z);
            return new BodyShape(Points.Select(p => Turn(p) * Mm).ToList(), Faces.Select(f => (Turn(f.Normal), Turn(f.Normal * (f.At * (f.Normal.X + f.Normal.Y + f.Normal.Z))) * Mm)));
        }
    }
}
