using RevitAgent.Contracts.Bridge;
using RevitAgent.Contracts.Bridge.Checks;
using RevitAgent.Contracts.Bridge.ShopDrawing;

namespace RevitAgent.Tests.Bridge.Checks;

/// <summary>
/// The outer side does not depend on where in the model a house stands, how it is turned, how thick its walls are or which line of them was
/// drawn: a line along a face lies exactly half a thickness beside the wall that stands there, so the last digit must not decide.
/// </summary>
public class WallPlanPlacesTests
{
    private const double Mm = 1 / 304.8;

    private static readonly double[][] Houses =
    [
        [0, 0, 8000, 0, 8000, 5000, 0, 5000],
        [0, 0, 9000, 0, 9000, 4000, 4000, 4000, 4000, 9000, 0, 9000], // an inner corner: there the wall is longer than its line, or shorter
        [0, 0, 6000, -2000, 9000, 3000, 2000, 7000],
    ];

    /// <summary>Layers outside the core, the core and inside of it.</summary>
    private static readonly (double Outer, double Core, double Inner)[] Types =
        [(0, 200, 0), (0, 150, 0), (102.5, 215, 12.5), (12.7, 88.9, 15.9), (120, 240, 60)];

    private static readonly double[] Turns = [0, 30.71, 211.07];

    public static TheoryData<string> LocationLines => [.. EditVocabulary.LocationLines];

    /// <summary>Places on a grid of 50 mm near the origin, and some up to 300 m away.</summary>
    private static IEnumerable<(double X, double Y)> Places()
    {
        for (var i = 0; i < 5; i++)
        {
            yield return (i * 150, i * 1050);
        }

        yield return (300_000, 300_000);
        yield return (287_654.3, -300_000.7);
    }

    /// <summary>Every house at every place, turned and with every type; its corners run counter-clockwise, the first one is repeated.</summary>
    private static IEnumerable<(List<double[]> Line, List<double[]> Middle, double Width, double Reach, string Name, double ToMiddle)> All(string locationLine)
    {
        foreach (var (outer, core, inner) in Types)
        {
            var (width, depth) = ((outer + core + inner) * Mm, WallLine.Depth(locationLine, outer, core, inner) * Mm);
            var toMiddle = WallLine.CenterToLeft(locationLine, outer, core, inner, flip: true) * Mm; // counter-clockwise the inside is on the left
            foreach (var turn in Turns)
            {
                var (sin, cos) = Math.SinCos(turn * Math.PI / 180);
                foreach (var (x, y) in Places())
                {
                    for (var h = 0; h < Houses.Length; h++)
                    {
                        var house = Houses[h];
                        var line = Enumerable.Range(0, (house.Length / 2) + 1).Select(i => (X: house[2 * i % house.Length], Y: house[((2 * i) + 1) % house.Length]))
                            .Select(p => new[] { (x + (p.X * cos) - (p.Y * sin)) * Mm, (y + (p.X * sin) + (p.Y * cos)) * Mm, 0 }).ToList();
                        yield return (line, PlanGeometry.Shifted(line, toMiddle), width, 2 * Math.Max(depth, width - depth), $"house {h} at {x}, {y} turned {turn}, {outer}/{core}/{inner}", toMiddle);
                    }
                }
            }
        }
    }

    private static RoomEdge[] Walls(IReadOnlyList<double[]> corners, double width) =>
        [.. corners.Skip(1).Select((p, i) => new RoomEdge(i, "wall", new P3(corners[i][0], corners[i][1], 0), new P3(p[0], p[1], 0), width))];

    private static void None(List<string> wrong, int all) => Assert.True(wrong.Count == 0, $"{wrong.Count} of {all}: {string.Join(" | ", wrong.Take(5))}");

    [Theory]
    [MemberData(nameof(LocationLines))]
    public void NewWalls_AlongAnyLine_AreOutside(string locationLine)
    {
        var (wrong, all) = (new List<string>(), 0);
        foreach (var (line, _, _, reach, name, _) in All(locationLine))
        {
            var walls = Walls(line, reach);
            var plan = new WallPlan(walls, RoomGaps.Hairline);
            all++;
            if (walls.Select((_, i) => plan.Of(i)).Any(s => s.Side != OuterSide.Right))
            {
                wrong.Add(name);
            }
        }

        None(wrong, all);
    }

    /// <summary>A part of the list is checked after the house was built: its walls stand there, and only with the others they close an outline.</summary>
    [Theory]
    [MemberData(nameof(LocationLines))]
    public void AskedWalls_AreRecognisedInTheStandingOnes(string locationLine)
    {
        var (wrong, all) = (new List<string>(), 0);
        foreach (var (line, middle, width, reach, name, _) in All(locationLine))
        {
            var asked = Walls(line, reach).Skip(1).ToArray();
            var plan = new WallPlan([.. asked, .. Walls(middle, width)], RoomGaps.Hairline);
            for (var i = 0; i < asked.Length; i++)
            {
                all++;
                var side = plan.Of(i, w => w >= asked.Length);
                if (side.Side != OuterSide.Right)
                {
                    wrong.Add($"{name}, wall {i + 1}: {side.Side ?? side.Why}");
                }
            }
        }

        None(wrong, all);
    }

    /// <summary>One new wall on top of a standing one, drawn from the other end.</summary>
    [Theory]
    [MemberData(nameof(LocationLines))]
    public void AGable_OnStandingWalls_IsOutside(string locationLine)
    {
        var (wrong, all) = (new List<string>(), 0);
        foreach (var (line, middle, width, reach, name, _) in All(locationLine))
        {
            var below = Walls(line, reach);
            for (var i = 0; i < below.Length; i++)
            {
                all++;
                var gable = new RoomEdge(9, "wall", below[i].To, below[i].From, reach);
                var side = new WallPlan([gable, .. Walls(middle, width)], RoomGaps.Hairline).Of(0, _ => true);
                if (side.Side != OuterSide.Left)
                {
                    wrong.Add($"{name}, wall {i}: {side.Side ?? side.Why}");
                }
            }
        }

        None(wrong, all);
    }

    /// <summary>Three walls against the face of a standing house: new, and checked again when they stand there.</summary>
    [Theory]
    [MemberData(nameof(LocationLines))]
    public void AnAnnex_ClosesItsOutlineWithTheHouse(string locationLine)
    {
        var (wrong, all) = (new List<string>(), 0);
        foreach (var (_, middle, width, reach, name, toMiddle) in All(locationLine).Where(h => h.Name.StartsWith("house 0", StringComparison.Ordinal)))
        {
            var house = Walls(middle, width);
            var way = (house[0].To - house[0].From).Unit();
            var (face, away) = (house[0].From + (new P3(way.Y, -way.X, 0) * (width / 2)), new P3(way.Y, -way.X, 0));
            double[] At(double x, double y)
            {
                var q = face + (way * (x * Mm)) + (away * (y * Mm));
                return [q.X, q.Y, 0];
            }

            List<double[]> route = [At(1500, 0), At(1500, 3000), At(6000, 3000), At(6000, 0)]; // the annex on its left
            var asked = Walls(route, reach);
            var plan = new WallPlan([.. asked, .. house], RoomGaps.Hairline);
            var again = new WallPlan([.. asked, .. house, .. Walls(PlanGeometry.Shifted(route, toMiddle), width)], RoomGaps.Hairline);
            for (var i = 0; i < asked.Length; i++)
            {
                all++;
                var (now, then) = (plan.Of(i), again.Of(i, w => w >= asked.Length));
                if (now.Side != OuterSide.Right || then.Side != OuterSide.Right)
                {
                    wrong.Add($"{name}, wall {i}: {now.Side ?? now.Why}; built: {then.Side ?? then.Why}");
                }
            }
        }

        None(wrong, all);
    }

    /// <summary>Two walls whose bodies only touch, end to face, at every place.</summary>
    [Theory]
    [MemberData(nameof(LocationLines))]
    public void Partitions_ThatEndAtTheFace_AreInside(string locationLine)
    {
        var (wrong, all) = (new List<string>(), 0);
        foreach (var (_, middle, width, _, name, _) in All(locationLine))
        {
            // From the inner face of the first wall to the middle of the opposite side of the house.
            P3 At(double[] p) => new(p[0], p[1], 0);
            var (a, b) = (At(middle[0]), At(middle[1]));
            var along = (b - a).Unit();
            var start = a + (along * ((b - a).Length * 0.3)) + (new P3(-along.Y, along.X, 0) * (width / 2));
            var walls = Walls(middle, width).Append(new RoomEdge(9, "wall", start, start + (new P3(-along.Y, along.X, 0) * (1500 * Mm)), width)).ToArray();
            var plan = new WallPlan(walls, RoomGaps.Hairline);
            all++;
            if (walls.Select((_, i) => plan.Of(i)).Where((s, i) => i == walls.Length - 1 ? s.Why != OuterSide.BothClosed : s.Side != OuterSide.Right).Any())
            {
                wrong.Add(name);
            }
        }

        None(wrong, all);
    }

    [Theory]
    [InlineData(1, 1)]
    [InlineData(300, 300)]
    public void AGapOfExactlyTheTolerance_IsClosedEverywhere(double gap, double tolerance)
    {
        var (wrong, all) = (new List<string>(), 0);
        foreach (var (line, _, width, _, name, _) in All("center"))
        {
            var walls = Walls(line, width);
            var first = walls[0];
            var way = (first.To - first.From).Unit();
            var middle = first.From + (way * (first.From.DistanceTo(first.To) / 2));
            var plan = new WallPlan([.. walls.Skip(1), new RoomEdge(8, "wall", first.From, middle, width), new RoomEdge(9, "wall", middle + (way * (gap * Mm)), first.To, width)], tolerance * Mm);
            all++;
            if (Enumerable.Range(0, walls.Length + 1).Any(i => plan.Of(i).Side != OuterSide.Right))
            {
                wrong.Add(name);
            }
        }

        None(wrong, all);
    }

    [Fact]
    public void SharesThatAreExactlyTheLimit_CountAsReached()
    {
        var (wrong, all) = (new List<string>(), 0);
        foreach (var (line, _, _, _, name, _) in All("center").Where(h => h.Name.StartsWith("house 0", StringComparison.Ordinal)))
        {
            // A lower building of 3000 stands against a tenth of the first wall, which is ten times as long as it is wide.
            P3 At(double x, double y)
            {
                var (o, a, b) = (new P3(line[0][0], line[0][1], 0), new P3(line[1][0], line[1][1], 0), new P3(line[3][0], line[3][1], 0));
                return o + ((a - o).Unit() * (x * Mm)) + ((b - o).Unit() * (y * Mm));
            }

            RoomEdge Wall(double x1, double y1, double x2, double y2) => new(0, "wall", At(x1, y1), At(x2, y2), 100 * Mm);
            var plan = new WallPlan([Wall(0, 0, 8000, 0), Wall(8000, 0, 8000, 5000), Wall(8000, 5000, 0, 5000), Wall(0, 5000, 0, 0), Wall(7200, 0, 7200, -3000), Wall(7200, -3000, 8000, -3000), Wall(8000, -3000, 8000, 0)], RoomGaps.Hairline);
            all++;
            if (plan.Of(0).Side != OuterSide.Right)
            {
                wrong.Add(name);
            }
        }

        None(wrong, all);
    }

    [Fact]
    public void ANeighbourAtExactlyTheReach_IsOne()
    {
        var (wrong, all) = (new List<string>(), 0);
        foreach (var (line, _, width, _, name, _) in All("center"))
        {
            var walls = Walls(line, width);
            var way = (walls[0].To - walls[0].From).Unit();
            var away = new P3(way.Y, -way.X, 0) * (width + (1000 * Mm));
            all++;
            if (!new WallPlan([.. walls, new RoomEdge(9, "wall", walls[0].From + away, walls[0].To + away, width)], RoomGaps.Hairline).HasNeighbour(0, OuterSide.Right, 1000 * Mm))
            {
                wrong.Add(name);
            }
        }

        None(wrong, all);
    }
}
