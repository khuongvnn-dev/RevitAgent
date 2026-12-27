using RevitAgent.Contracts.Bridge.Checks;
using RevitAgent.Contracts.Bridge.ShopDrawing;

namespace RevitAgent.Tests.Bridge.Checks;

/// <summary>Which side of a wall is outside, from the plan of a storey. Millimetres; walls are 200 thick unless said otherwise.</summary>
public class WallPlanTests
{
    private const double Mm = 1 / 304.8;
    private const string Left = OuterSide.Left;
    private const string Right = OuterSide.Right;
    private const string In = OuterSide.BothClosed;
    private const string Free = OuterSide.BothOpen;

    private static P3 P(double x, double y) => new(x * Mm, y * Mm, 0);

    private static RoomEdge Wall(double x1, double y1, double x2, double y2, double width = 200) => new(0, "wall", P(x1, y1), P(x2, y2), width * Mm);

    /// <summary>A route of walls through the points x, y, x, y, ...</summary>
    private static RoomEdge[] Route(params double[] p) =>
        Enumerable.Range(0, (p.Length / 2) - 1).Select(i => Wall(p[2 * i], p[(2 * i) + 1], p[(2 * i) + 2], p[(2 * i) + 3])).ToArray();

    private static RoomEdge[] Ring(double x1, double y1, double x2, double y2) => Route(x1, y1, x2, y1, x2, y2, x1, y2, x1, y1);

    private static string[] Sides(IReadOnlyList<RoomEdge> walls, double gap = 1, IReadOnlyList<P3>? rooms = null)
    {
        var plan = new WallPlan(walls, gap * Mm, rooms);
        return walls.Select((_, i) => plan.Of(i)).Select(s => s.Side ?? s.Why!).ToArray();
    }

    [Fact]
    public void CounterClockwise_TheOutsideIsOnTheRight_ClockwiseOnTheLeft()
    {
        Assert.Equal([Right, Right, Right, Right], Sides(Ring(0, 0, 8000, 5000)));
        Assert.Equal([Left, Left, Left, Left], Sides(Route(0, 0, 0, 5000, 8000, 5000, 8000, 0, 0, 0)));
    }

    [Fact]
    public void WallsInAnyDirection_EachIsJudgedByItself() =>
        Assert.Equal([Right, Left, Right, Left], Sides([Wall(0, 0, 8000, 0), Wall(8000, 5000, 8000, 0), Wall(8000, 5000, 0, 5000), Wall(0, 0, 0, 5000)]));

    [Fact]
    public void LShape_TheInnerCornerIsOutsideToo() =>
        Assert.All(Sides(Route(0, 0, 9000, 0, 9000, 4000, 4000, 4000, 4000, 9000, 0, 9000, 0, 0)), s => Assert.Equal(Right, s));

    [Fact]
    public void SlopingWalls_AreNothingSpecial() =>
        Assert.All(Sides(Route(0, 0, 6000, -2000, 9000, 3000, 2000, 7000, 0, 0)), s => Assert.Equal(Right, s));

    [Fact]
    public void TwoRooms_TheSharedWallIsInside()
    {
        var walls = Ring(0, 0, 8000, 5000).Append(Wall(4000, 0, 4000, 5000)).ToArray();
        Assert.Equal([Right, Right, Right, Right, In], Sides(walls));

        // The same rooms, each with its own walls: the shared one is there twice, once in each direction.
        Assert.Equal([Right, In, Right, Right, Right, Right, Right, OuterSide.Part], Sides([.. Ring(0, 0, 4000, 5000), .. Ring(4000, 0, 8000, 5000)]));
    }

    [Fact]
    public void TJoin_APartitionMayEndAtTheFaceOfTheOuterWall_OrStandFree()
    {
        var ring = Ring(0, 0, 8000, 5000);
        Assert.Equal([Right, Right, Right, Right, In], Sides([.. ring, Wall(4000, 100, 4000, 4900)]));
        Assert.Equal([Right, Right, Right, Right, In], Sides([.. ring, Wall(4000, 100, 4000, 2500)])); // the same room on both sides
        Assert.Equal([Right, Right, Right, Right, In], Sides([.. ring, Wall(3000, 2000, 5000, 2000)]));
    }

    [Fact]
    public void AWallGoesOnPastTheCorner_IsStillAnOuterWall()
    {
        Assert.Equal([Right, Right, Right, Right], Sides([Wall(0, 0, 10000, 0), Wall(8000, 0, 8000, 5000), Wall(8000, 5000, 0, 5000), Wall(0, 5000, 0, 0)]));
        Assert.Equal([Right, Right, Right, Right, Free], Sides([.. Ring(0, 0, 8000, 5000), Wall(8000, 5000, 11000, 5000)]));
    }

    [Fact]
    public void ButtedCorners_OnlyTheBodiesMeet()
    {
        // The long walls lie between the outer faces, the short ones between them: no two middle lines meet.
        var walls = new[] { Wall(0, 100, 8000, 100), Wall(7900, 200, 7900, 4800), Wall(8000, 4900, 0, 4900), Wall(100, 4800, 100, 200) };
        Assert.Equal([Right, Right, Right, Right], Sides(walls));

        // Only the corners of the bodies touch.
        Assert.Equal([Right, Right, Right, Right], Sides([Wall(100, 0, 7900, 0), Wall(8000, 100, 8000, 4900), Wall(7900, 5000, 100, 5000), Wall(0, 4900, 0, 100)]));
    }

    [Theory]
    [InlineData(0.5, 1, true)]
    [InlineData(20, 1, false)]
    [InlineData(20, 50, true)]
    [InlineData(60, 50, false)]
    [InlineData(900, 1000, true)]
    public void Gap_UpToTheToleranceIsClosed(double gap, double tolerance, bool closed)
    {
        var sides = Sides([Wall(0, 0, 4000 - gap, 0), Wall(4000, 0, 8000, 0), .. Route(8000, 0, 8000, 5000, 0, 5000, 0, 0)], tolerance);
        Assert.All(sides, s => Assert.Equal(closed ? Right : Free, s));
    }

    [Fact]
    public void Gap_AtACorner_IsMeasuredBetweenTheBodies()
    {
        RoomEdge[] walls = [Wall(0, 0, 7870, 0), .. Route(8000, 0, 8000, 5000, 0, 5000, 0, 0)]; // 30 to the face of the next wall
        Assert.All(Sides(walls, 20), s => Assert.Equal(Free, s));
        Assert.All(Sides(walls, 50), s => Assert.Equal(Right, s));
    }

    [Fact]
    public void AColumnBetweenTwoWalls_ClosesTheOutline() =>
        Assert.Equal([Right, Right, Right, Right, Right], Sides([Wall(0, 0, 3800, 0), Wall(4200, 0, 8000, 0), .. Route(8000, 0, 8000, 5000, 0, 5000, 0, 0), Wall(3800, 0, 4200, 0, 400)]).Take(5));

    [Fact]
    public void RingInARing_OnlyTheOuterOneIsJudged()
    {
        var walls = Ring(0, 0, 12000, 9000).Concat(Ring(4000, 3000, 8000, 6000)).ToArray();
        Assert.Equal([Right, Right, Right, Right, In, In, In, In], Sides(walls));
        Assert.Equal([In, In, In, In, Right, Right, Right, Right], Sides(walls.Reverse().ToArray()));
    }

    [Fact]
    public void TwoHouses_DoNotDisturbEachOther() =>
        Assert.All(Sides([.. Ring(0, 0, 4000, 4000), .. Ring(9000, 1000, 14000, 6000)]), s => Assert.Equal(Right, s));

    [Fact]
    public void WallsThatEncloseNothing_AreNotJudged()
    {
        Assert.Equal([Free], Sides([Wall(0, 0, 8000, 0)]));
        Assert.All(Sides(Route(0, 0, 8000, 0, 8000, 5000, 0, 5000)), s => Assert.Equal(Free, s));
    }

    [Fact]
    public void AWallHalfBesideTheHouse_IsMixed()
    {
        // The wall runs along the house for a third of its outer side only: a lower house stands against the rest.
        var walls = new[] { Wall(0, 0, 9000, 0), Wall(9000, 0, 9000, 5000), Wall(9000, 5000, 0, 5000), Wall(0, 5000, 0, 0), Wall(3000, 0, 3000, -4000), Wall(3000, -4000, 9000, -4000), Wall(9000, -4000, 9000, 0) };
        Assert.Equal([OuterSide.Mixed, Right, Right, Right, Right, Right, Right], Sides(walls));
    }

    [Fact]
    public void AWindowWallInItsHost_DoesNotCount()
    {
        var walls = Ring(0, 0, 8000, 5000).Append(Wall(2000, 40, 5000, 40, 60)).ToArray();
        Assert.Equal([Right, Right, Right, Right, OuterSide.Part], Sides(walls));
        Assert.Equal((0, -1), (new WallPlan(walls, Mm).WholeOf(4), new WallPlan(walls, Mm).WholeOf(0)));
    }

    [Fact]
    public void AGable_IsJudgedByTheWallBelowIt_SeenAlongItself()
    {
        var walls = Ring(0, 0, 8000, 5000).Append(Wall(8000, 5000, 8000, 0)).Append(Wall(0, 0, 8000, 0)).ToArray();
        var plan = new WallPlan(walls, Mm);
        Assert.Equal((Left, Right), (plan.OfWhole(4).Side, plan.OfWhole(5).Side));
        Assert.Equal(In, new WallPlan([.. walls, Wall(4000, 0, 4000, 5000), Wall(4000, 5000, 4000, 1000)], Mm).OfWhole(7).Why);
    }

    [Fact]
    public void DoubleWall_TheOuterLeafIsOutside_TheInnerOneIsNot()
    {
        var walls = Ring(0, 0, 8000, 5000).Append(Wall(0, -250, 8000, -250, 100)).ToArray(); // 100 of air to the leaf of 100 before the first wall
        Assert.Equal(Right, Sides(walls)[0]);
        var touching = Ring(0, 0, 8000, 5000).Append(Wall(0, -150, 8000, -150, 100)).ToArray();
        Assert.Equal([In, Right, Right, Right, Right], Sides(touching));
        Assert.True(new WallPlan(walls, Mm).HasNeighbour(0, Right, 1000 * Mm));
        Assert.False(new WallPlan(walls, Mm).HasNeighbour(0, Right, 50 * Mm));
        Assert.False(new WallPlan(walls, Mm).HasNeighbour(2, Right, 1000 * Mm));
        Assert.False(new WallPlan(walls, Mm).HasNeighbour(0, Left, 1000 * Mm));
    }

    [Fact]
    public void Neighbour_AWallThatOnlyEndsThereIsNone() =>
        Assert.False(new WallPlan([.. Ring(0, 0, 8000, 5000), Wall(4000, -3000, 4000, -100)], Mm).HasNeighbour(0, Right, 1000 * Mm));

    [Fact]
    public void Rooms_AYardWithoutOneIsNoBuilding()
    {
        // A house, and garden walls around a yard at its east side.
        var walls = Ring(0, 0, 8000, 5000).Concat(Route(8000, 0, 14000, 0, 14000, 5000, 8000, 5000)).ToArray();
        Assert.Equal([Right, In, Right, Right, Right, Right, Right], Sides(walls));
        Assert.Equal([Right, In, Right, Right, OuterSide.NoRoom, OuterSide.NoRoom, OuterSide.NoRoom], Sides(walls, rooms: [P(4000, 2500)]));
    }

    [Fact]
    public void Rooms_TheRoomAroundAShaft_IsNotTheShaft()
    {
        var walls = Ring(0, 0, 12000, 9000).Concat(Ring(4000, 3000, 8000, 6000)).ToArray();
        Assert.Equal([Right, Right, Right, Right], Sides(walls, rooms: [P(1000, 1000)]).Take(4));
        Assert.Equal([OuterSide.NoRoom, OuterSide.NoRoom, OuterSide.NoRoom, OuterSide.NoRoom], Sides(walls, rooms: [P(6000, 4500)]).Take(4));
    }

    [Fact]
    public void Storeys_AllMustAgree_AParapetSaysNothing()
    {
        OuterSide On(string s) => OuterSide.On(s);
        OuterSide Not(string why) => OuterSide.Unknown(why);
        Assert.Equal(Right, OuterSide.Together([On(Right), On(Right), Not(Free)]).Side);
        Assert.Equal(OuterSide.Mixed, OuterSide.Together([On(Right), On(Left)]).Why);
        Assert.Equal(In, OuterSide.Together([On(Right), Not(In)]).Why);
        Assert.Equal(Free, OuterSide.Together([Not(Free)]).Why);
        Assert.Equal(Free, OuterSide.Together([]).Why);

        Assert.Equal(Right, OuterSide.OfRoute([On(Right), Not(In), Not(Free)]).Side);
        Assert.Equal(OuterSide.Mixed, OuterSide.OfRoute([On(Right), On(Left)]).Why);
        Assert.Equal(In, OuterSide.OfRoute([Not(Free), Not(In)]).Why);
        Assert.Equal(Free, OuterSide.OfRoute([Not(Free)]).Why);
    }

    [Fact]
    public void CornersOnTheOuterFace_BodiesOnEitherSide()
    {
        // As long as the outer side is not known, a wall that is given by its face is drawn with the body on both sides of the line.
        RoomEdge[] walls = [.. Route(0, 0, 8000, 0, 8000, 5000, 0, 5000, 0, 0).Select(w => new RoomEdge(0, "wall", w.From, w.To, 400 * Mm)), Wall(4000, 200, 4000, 4800)];
        Assert.Equal([Right, Right, Right, Right, In], Sides(walls));
    }

    [Fact]
    public void RandomPlans_AgreeWithWalkingThroughTheCells()
    {
        const int Size = 6;
        for (var seed = 0; seed < 300; seed++)
        {
            var random = new Random(seed);
            var walls = new List<(int X, int Y, bool Up, bool Back)>();
            for (var x = 0; x <= Size; x++)
            {
                for (var y = 0; y <= Size; y++)
                {
                    foreach (var up in new[] { false, true })
                    {
                        if ((up ? y : x) < Size && random.NextDouble() < 0.75)
                        {
                            walls.Add((x, y, up, random.Next(2) == 0));
                        }
                    }
                }
            }

            // The cells one can reach from outside; a wall (x, y, up) stands between the cells (x-1, y) and (x, y), one along x between (x, y-1) and (x, y).
            var there = walls.Select(w => (w.X, w.Y, w.Up)).ToHashSet();
            var open = new HashSet<(int, int)> { (-1, -1) };
            var next = new Queue<(int X, int Y)>(open);
            while (next.TryDequeue(out var c))
            {
                foreach (var (to, wall) in new[] { ((c.X + 1, c.Y), (c.X + 1, c.Y, true)), ((c.X - 1, c.Y), (c.X, c.Y, true)), ((c.X, c.Y + 1), (c.X, c.Y + 1, false)), ((c.X, c.Y - 1), (c.X, c.Y, false)) })
                {
                    if (to.Item1 is >= -1 and <= Size && to.Item2 is >= -1 and <= Size && !there.Contains(wall) && open.Add(to))
                    {
                        next.Enqueue(to);
                    }
                }
            }

            var expected = walls.Select(w =>
            {
                var (left, right) = w.Up ? (open.Contains((w.X - 1, w.Y)), open.Contains((w.X, w.Y))) : (open.Contains((w.X, w.Y)), open.Contains((w.X, w.Y - 1)));
                return left && right ? Free : !left && !right ? In : left != w.Back ? Left : Right;
            }).ToArray();
            var drawn = walls.Select(w =>
            {
                var (a, b) = ((X: w.X * 4000.0, Y: w.Y * 4000.0), (X: (w.X + (w.Up ? 0 : 1)) * 4000.0, Y: (w.Y + (w.Up ? 1 : 0)) * 4000.0));
                return w.Back ? Wall(b.X, b.Y, a.X, a.Y) : Wall(a.X, a.Y, b.X, b.Y);
            }).ToArray();
            Assert.Equal(expected, Sides(drawn));
        }
    }

    [Fact]
    public void Cuts_OnePerStorey()
    {
        double[] Cut(params double[] levels) => [.. WallPlan.Cuts(levels.Select(l => l * Mm)).Select(z => Math.Round(z / Mm))];
        Assert.Equal([1200, 4200, 7200], Cut(3000, 0, 6000));
        Assert.Equal([1050, 4200], Cut(0, -150, 1500, 3000)); // bare floor, finished floor, a landing
        Assert.Equal([1200, 3200], Cut(0, 2000));
        Assert.Empty(Cut());
    }

    [Fact]
    public void ManyWalls_AreFast()
    {
        var walls = new List<RoomEdge>();
        for (var i = 0; i <= 40; i++)
        {
            walls.Add(Wall(0, i * 4000, 160000, i * 4000));
            walls.Add(Wall(i * 4000, 0, i * 4000, 160000));
        }

        var clock = System.Diagnostics.Stopwatch.StartNew();
        var sides = Sides(walls);
        Assert.Equal(4, sides.Count(s => s is Left or Right));
        Assert.Equal((Right, Left), (sides[0], sides[1]));
        Assert.True(clock.Elapsed.TotalSeconds < 5, clock.Elapsed.ToString());
    }

    [Fact]
    public void Layers_TheSameFromBothSides()
    {
        (string, double, long) Brick(double w) => ("Finish1", w, 1);
        (string, double, long) Core(double w) => ("Structure", w, 2);
        Assert.True(OuterSideText.IsSame([Core(0.5)]));
        Assert.True(OuterSideText.IsSame([Brick(0.1), Core(0.5), Brick(0.1)]));
        Assert.False(OuterSideText.IsSame([Brick(0.1), Core(0.5)]));
        Assert.False(OuterSideText.IsSame([Brick(0.1), Core(0.5), Brick(0.2)]));
        Assert.False(OuterSideText.IsSame([("Finish1", 0.1, 1), Core(0.5), ("Finish1", 0.1, 3)]));
        Assert.False(OuterSideText.IsSame([("Finish1", 0.1, 1), Core(0.5), ("Finish2", 0.1, 1)]));
    }

    [Theory]
    [InlineData(0, 1, "north [0, 1]")]
    [InlineData(-1e-12, -1, "south [0, -1]")]
    [InlineData(-1, 1e-9, "west [-1, 0]")]
    [InlineData(-1, -1e-9, "west [-1, 0]")]
    [InlineData(0.7071, -0.7071, "south-east [0.707, -0.707]")]
    public void Direction_InWords(double x, double y, string text) => Assert.Equal(text, OuterSideText.Direction(x, y));

    [Theory]
    [InlineData(0, 0.0, null)]
    [InlineData(0.9, null, null)]
    [InlineData(0, -105.0, "the body stays where it was, the core inside it moved 105 mm, because the layers on its two sides are not equally thick")]
    [InlineData(105, 0.5, "the core stays where it was, because the Location Line belongs to it; the faces moved 105 mm")]
    [InlineData(-300.04, -195.0, "Revit moved the body 300 mm and the core 195 mm: move the wall back if it has to stand where it stood")]
    [InlineData(300, null, "Revit moved the body 300 mm: move the wall back if it has to stand where it stood")]
    public void Moved_SaysWhatDidNotStay(double body, double? core, string? text) => Assert.Equal(text, OuterSideText.Moved(body * Mm, core * Mm));

    [Theory]
    [InlineData("Exterior", null)]
    [InlineData("Interior", "the type is meant for inside (Function Interior)")]
    [InlineData("Soffit", "the type is meant for inside (Function Soffit)")]
    [InlineData("Coreshaft", "the type is meant for inside (Function Coreshaft)")]
    [InlineData("Retaining", "the type is meant for the ground (Function Retaining)")]
    [InlineData("Foundation", "the type is meant for the ground (Function Foundation)")]
    public void Function_OnlyExteriorIsJudged(string function, string? why) => Assert.Equal(why, OuterSideText.NotForOutside(function));

    [Fact]
    public void WithoutRoom_NamesFiveWalls()
    {
        Assert.Null(OuterSideText.WithoutRoom([]));
        Assert.Equal("1 wall of a closed outline has no room behind it, so its outer side was not judged: place the rooms and check again (7).", OuterSideText.WithoutRoom([7]));
        Assert.Equal("6 walls of a closed outline have no room behind them, so their outer side was not judged: place the rooms and check again (1, 2, 3, 4, 5, ...).", OuterSideText.WithoutRoom([1, 2, 3, 4, 5, 6]));
    }

    [Fact]
    public void Notes_AreFolded()
    {
        Assert.Empty(OuterSideText.Notes([]));
        Assert.Equal(["walls items[0-3]: outer side turned to the outside of the closed outline; pass flip to choose."], OuterSideText.Notes([(0, true, null), (1, true, null), (2, true, "x"), (3, true, null)]));
        Assert.Equal(
            ["walls: no closed outline tells the outer side, so it is on the left of start->end: items[4, 6] faces north [0, 1]; items[5] faces east [1, 0]; items[7] left of its route. Pass flip to choose."],
            OuterSideText.Notes([(4, false, "north [0, 1]"), (5, false, "east [1, 0]"), (6, false, "north [0, 1]"), (7, false, null)]));
    }
}
