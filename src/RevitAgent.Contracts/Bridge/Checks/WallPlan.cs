namespace RevitAgent.Contracts.Bridge.Checks
{
    using System;
    using System.Collections.Generic;
    using System.Linq;
    using RevitAgent.Contracts.Bridge.ShopDrawing;

    /// <summary>On which side of a wall the outside of the building is, seen along the wall from its start to its end.</summary>
    public readonly struct OuterSide
    {
        public const string Left = "left";
        public const string Right = "right";

        public const string BothClosed = "closed on both sides: a wall inside, or beside a courtyard or a light well";
        public const string BothOpen = "open on both sides: not part of a closed outline";
        public const string Mixed = "partly open and partly closed on the same side";
        public const string NoRoom = "no placed room behind it, though the storey has rooms";
        public const string Part = "a part of another wall";

        private OuterSide(string? side, string? why) => (Side, Why) = (side, why);

        /// <summary><see cref="Left"/> or <see cref="Right"/>; null when the plan does not tell.</summary>
        public string? Side { get; }

        /// <summary>Why the plan does not tell; null when it does.</summary>
        public string? Why { get; }

        public static OuterSide On(string side) => new OuterSide(side, null);

        public static OuterSide Unknown(string why) => new OuterSide(null, why);

        /// <summary>
        /// One answer for a wall that stands in several storeys. Where it is open on both sides it may be the parapet of a lower roof, which
        /// says nothing; any other disagreement leaves it open.
        /// </summary>
        public static OuterSide Together(IEnumerable<OuterSide> all)
        {
            var list = all.ToList();
            var telling = list.Where(s => s.Why != BothOpen).ToList();
            return telling.Count == 0 ? Unknown(BothOpen)
                : telling.FirstOrDefault(s => s.Side == null) is { Why: { } why } ? Unknown(why)
                : telling.All(s => s.Side == telling[0].Side) ? telling[0]
                : Unknown(Mixed);
        }

        /// <summary>One answer for a route of walls that all have their outer side on the same hand: what its outer walls say, unless they disagree.</summary>
        public static OuterSide OfRoute(IEnumerable<OuterSide> walls)
        {
            var list = walls.ToList();
            var sides = list.Where(s => s.Side != null).Select(s => s.Side!).Distinct().ToList();
            return sides.Count == 1 ? On(sides[0]) : Unknown(sides.Count > 1 ? Mixed : list.Select(s => s.Why!).Where(w => w != BothOpen).DefaultIfEmpty(BothOpen).First());
        }
    }

    /// <summary>
    /// The plan of the walls of one storey as a net of lines, and which side of each wall is outside: the one from which nothing keeps one from
    /// walking away. The middle lines of the walls are the net; where the body of a wall ends at another one, a short link joins their middle
    /// lines, so corners may be mitred, butted or drawn along a face. The faces of the net are the rooms, and what is around all of it is
    /// open. A courtyard is a closed face like a room, so a wall beside it is never judged. Feet.
    /// </summary>
    public sealed class WallPlan
    {
        /// <summary>Where a storey is cut above its level.</summary>
        public const double CutAbove = 1200 / 304.8;

        private const double Snap = 1 / 304.8;
        private const double Digit = 1e-6; // round lengths and shares are often exactly at a limit: the last digit must not decide
        private const double SmallArea = 0.25 / 0.09290304; // what is left between the lines at a corner
        private const double Cavity = 600 / 304.8; // no room is as narrow as this from wall to wall
        private const double Parallel = 0.02; // sine of the angle between a wall and one that lies in it
        private const double OpenSide = 0.9;
        private const double AlmostNone = 0.1;
        private const double ClosedSide = 0.4;

        private readonly IReadOnlyList<RoomEdge> _walls;
        private readonly int[] _whole; // the wall in whose body each one lies, or -1
        private readonly double[,] _length; // per wall: { left, right } x { open, closed, closed without a room }

        /// <param name="gap">Up to this distance between the bodies of two walls the outline still counts as closed.</param>
        /// <param name="rooms">The points of the placed rooms; when there are any, a closed face without one of them is no part of the building.</param>
        public WallPlan(IReadOnlyList<RoomEdge> walls, double gap, IReadOnlyList<P3>? rooms = null)
        {
            _walls = walls;
            _whole = Wholes(walls);
            _length = new double[walls.Count, 6];
            var net = new Net();
            foreach (var piece in Pieces(gap))
            {
                net.Add(piece.From, piece.To, piece.Wall);
            }

            var faces = net.Faces(rooms ?? Array.Empty<P3>());
            foreach (var (wall, left, right, length) in net.Sides())
            {
                Count(wall, 0, faces[left], length);
                Count(wall, 3, faces[right], length);
            }
        }

        private enum Face
        {
            Open,
            Closed,
            NoRoom,
            Small,
        }

        /// <summary>
        /// The heights at which a model is cut to see its storeys: one above each level, where doors and windows are cut and parapets are not.
        /// Levels that belong to one storey, such as the bare and the finished floor, give one cut.
        /// </summary>
        /// <param name="levels">Elevations in feet.</param>
        public static List<double> Cuts(IEnumerable<double> levels)
        {
            var cuts = new List<double>();
            foreach (var level in levels.OrderBy(l => l))
            {
                if (cuts.Count == 0 || level + CutAbove - cuts[cuts.Count - 1] >= Placing.SameStorey - Snap)
                {
                    cuts.Add(level + CutAbove);
                }
            }

            return cuts;
        }

        /// <summary>The wall in whose body this one lies, as a window wall in its host; -1 when there is none.</summary>
        public int WholeOf(int wall)
        {
            while (_whole[wall] >= 0 && _whole[_whole[wall]] >= 0)
            {
                _whole[wall] = _whole[_whole[wall]];
            }

            return _whole[wall];
        }

        /// <summary>Where the outside is for the wall in whose body this one lies, seen along this one: for a gable on top of its wall.</summary>
        public OuterSide OfWhole(int wall)
        {
            var (part, whole) = (_walls[wall], _walls[WholeOf(wall)]);
            var side = Of(WholeOf(wall));
            return side.Side == null || (part.To - part.From).Dot(whole.To - whole.From) > 0 ? side : OuterSide.On(side.Side == OuterSide.Left ? OuterSide.Right : OuterSide.Left);
        }

        /// <summary>Where the outside is for the wall with this index.</summary>
        public OuterSide Of(int wall)
        {
            if (_whole[wall] >= 0)
            {
                return OuterSide.Unknown(OuterSide.Part);
            }

            double Share(int side, int first, int last)
            {
                var all = _length[wall, side] + _length[wall, side + 1] + _length[wall, side + 2];
                return all <= 0 ? 0 : (Enumerable.Range(first, last - first + 1).Sum(i => _length[wall, side + i]) / all) + Digit;
            }

            var (left, right) = (Share(0, 0, 0), Share(3, 0, 0));
            foreach (var (side, open, behind) in new[] { (OuterSide.Left, left, 3), (OuterSide.Right, right, 0) })
            {
                if (open >= OpenSide && Share(behind, 1, 2) >= ClosedSide)
                {
                    return Share(behind, 1, 1) >= ClosedSide ? OuterSide.On(side) : OuterSide.Unknown(OuterSide.NoRoom);
                }
            }

            return OuterSide.Unknown(left >= OpenSide && right >= OpenSide ? OuterSide.BothOpen
                : left <= AlmostNone + (2 * Digit) && right <= AlmostNone + (2 * Digit) ? OuterSide.BothClosed
                : OuterSide.Mixed);
        }

        /// <summary>
        /// The same for a wall that may stand there already: when it lies in one that <paramref name="counts"/> as itself or as the wall below it,
        /// that one tells.
        /// </summary>
        public OuterSide Of(int wall, Func<int, bool> counts) => WholeOf(wall) is >= 0 and var whole && counts(whole) ? OfWhole(wall) : Of(wall);

        /// <summary>Whether another wall stands along this one within <paramref name="reach"/> on that side; a wall that only ends there does not count.</summary>
        public bool HasNeighbour(int wall, string side, double reach)
        {
            var own = _walls[wall];
            var along = (own.To - own.From).Unit();
            var outward = new P3(-along.Y, along.X, 0) * (side == OuterSide.Left ? 1 : -1);
            var near = own.Extent.Grown(reach + Snap);
            var others = _walls.Where((w, i) => i != wall && _whole[i] < 0 && w.Extent.Overlaps(near)).ToList();
            return new[] { 0.1, 0.3, 0.5, 0.7, 0.9 }.Count(at =>
            {
                var p = own.From + ((own.To - own.From) * at) + (outward * ((own.Width / 2) + Snap));
                return others.Any(o => o.Reach(p, outward) <= reach);
            }) >= 2;
        }

        private static int[] Wholes(IReadOnlyList<RoomEdge> walls)
        {
            var whole = Enumerable.Repeat(-1, walls.Count).ToArray();
            BoxPairs.Within(walls.Select(w => w.Extent).ToList(), 2 * Snap, (i, j) =>
            {
                // Of two that lie in each other, the same wall twice, the first one stays.
                if (whole[i] < 0 && whole[j] < 0)
                {
                    if (LiesIn(walls[j], walls[i]))
                    {
                        whole[j] = i;
                    }
                    else if (LiesIn(walls[i], walls[j]))
                    {
                        whole[i] = j;
                    }
                }

                return true;
            });
            return whole;
        }

        /// <summary>
        /// Whether the line of one wall runs in the body of the other, at most on its face: that is where a wall drawn along its face finds itself.
        /// At a corner such a line is longer or shorter than the wall, so it may stick out by the thickness as long as most of it lies inside.
        /// </summary>
        private static bool LiesIn(RoomEdge part, RoomEdge whole)
        {
            var (a, b) = ((part.To - part.From).Unit(), (whole.To - whole.From).Unit());
            var (length, end) = (part.From.DistanceTo(part.To), whole.From.DistanceTo(whole.To));
            if (Math.Abs((a.X * b.Y) - (a.Y * b.X)) > Parallel || new[] { part.From, part.To }.Any(p => (p - whole.From - (b * (p - whole.From).Dot(b))).Length > (whole.Width / 2) + Snap))
            {
                return false;
            }

            var (from, to) = ((part.From - whole.From).Dot(b), (part.To - whole.From).Dot(b));
            var (first, last) = (Math.Min(from, to), Math.Max(from, to));
            return first >= -whole.Width - Snap && last <= end + whole.Width + Snap && Math.Min(last, end) - Math.Max(first, 0) >= Math.Min(length - (2 * Snap), length / 2);
        }

        /// <summary>The middle lines and the links between them.</summary>
        private List<(P3 From, P3 To, int Wall)> Pieces(double gap)
        {
            var pieces = new List<(P3 From, P3 To, int Wall)>();
            var touched = new bool[_walls.Count * 2];
            var nearest = new (double Distance, P3 To)?[_walls.Count * 2];
            for (var i = 0; i < _walls.Count; i++)
            {
                if (_whole[i] < 0 && _walls[i].From.DistanceTo(_walls[i].To) > Snap)
                {
                    pieces.Add((_walls[i].From, _walls[i].To, i));
                }
            }

            void Look(int wall, int end, RoomEdge other)
            {
                var (tip, p) = Tip(_walls[wall], end);
                var (away, to, _) = Lines.ToPiece(p, other.From, other.To);
                var apart = away <= Snap || other.Contains(p) ? 0 : tip.GapTo(other).Distance;
                var index = (wall * 2) + end;
                if (apart <= Snap)
                {
                    touched[index] = true;
                    if (away > Snap)
                    {
                        pieces.Add((p, to, -1));
                    }
                }
                else if (apart <= gap + Digit && (nearest[index] == null || apart < nearest[index]!.Value.Distance))
                {
                    nearest[index] = (apart, to);
                }
            }

            BoxPairs.Within(_walls.Select(w => w.Extent).ToList(), Math.Max(gap, Snap) + Snap, (i, j) =>
            {
                if (_whole[i] < 0 && _whole[j] < 0)
                {
                    Look(i, 0, _walls[j]);
                    Look(i, 1, _walls[j]);
                    Look(j, 0, _walls[i]);
                    Look(j, 1, _walls[i]);
                }

                return true;
            });

            for (var i = 0; i < nearest.Length; i++)
            {
                if (!touched[i] && nearest[i] is { } link)
                {
                    pieces.Add((Tip(_walls[i / 2], i % 2).End, link.To, -1));
                }
            }

            return pieces;
        }

        /// <summary>The last piece of the body at one end, as long as half the width.</summary>
        private static (RoomEdge Body, P3 End) Tip(RoomEdge wall, int end)
        {
            var (p, q) = end == 0 ? (wall.From, wall.To) : (wall.To, wall.From);
            var back = p + ((q - p).Unit() * Math.Min(p.DistanceTo(q), Math.Max(wall.Width / 2, Snap)));
            return (new RoomEdge(wall.Id, wall.What, back, p, wall.Width), p);
        }

        private void Count(int wall, int side, Face face, double length)
        {
            if (face != Face.Small)
            {
                _length[wall, side + (int)face] += length;
            }
        }

        /// <summary>A net of straight lines in the plan: cut where they meet, and the faces between them.</summary>
        private sealed class Net
        {
            private readonly List<(P3 From, P3 To, int Wall)> _lines = new List<(P3 From, P3 To, int Wall)>();
            private readonly List<P3> _points = new List<P3>();
            private readonly List<(int From, int To)> _ways = new List<(int From, int To)>(); // every edge twice, there and back
            private readonly Dictionary<(int From, int To), int> _wayOf = new Dictionary<(int From, int To), int>();
            private readonly List<(int Way, int Wall)> _of = new List<(int Way, int Wall)>();
            private int[] _loop = Array.Empty<int>();

            public void Add(P3 from, P3 to, int wall) => _lines.Add((from, to, wall));

            /// <summary>For every piece of a wall the loops on its left and on its right, seen from its start to its end.</summary>
            public IEnumerable<(int Wall, int Left, int Right, double Length)> Sides() =>
                _of.Where(o => o.Wall >= 0).Select(o => (o.Wall, _loop[o.Way], _loop[Back(o.Way)], _points[_ways[o.Way].From].DistanceTo(_points[_ways[o.Way].To])));

            /// <summary>What each loop runs around.</summary>
            public Face[] Faces(IReadOnlyList<P3> rooms)
            {
                Cut();
                var loops = Loops();
                var net = Nets();
                var area = loops.Select(Area).ToList();

                // One loop of each net runs around its outside and turns the other way, so its area is the lowest, however thin the faces inside are.
                // The net stands in the smallest loop of another one around it, or in the open.
                int NetOf(int loop) => net[_ways[loops[loop][0]].From];
                var outsides = Enumerable.Range(0, loops.Count).GroupBy(NetOf).Select(g => g.OrderBy(i => area[i]).First()).ToList();
                var round = Enumerable.Range(0, loops.Count).Except(outsides).OrderBy(i => area[i]).ToList();
                int Around(P3 p, int not) => round.Where(i => (not < 0 || NetOf(i) != not) && Holds(loops[i], p)).DefaultIfEmpty(-1).First();
                var face = Enumerable.Range(0, loops.Count).ToArray();
                var length = loops.Select(Length).ToList();
                foreach (var i in outsides)
                {
                    face[i] = Around(_points[_ways[loops[i][0]].From], NetOf(i));
                }

                var (free, edge) = (area.ToArray(), length.ToArray());
                foreach (var i in outsides.Where(i => face[i] >= 0))
                {
                    free[face[i]] += area[i]; // below 0
                    edge[face[i]] += length[i];
                }

                var withRoom = new HashSet<int>(rooms.Select(r => Around(new P3(r.X, r.Y, 0), -1)));
                var kinds = new Face[loops.Count];
                for (var i = 0; i < kinds.Length; i++)
                {
                    var f = face[i];
                    kinds[i] = f < 0 ? Face.Open
                        : free[f] < SmallArea - Digit ? Face.Small
                        : rooms.Count == 0 || withRoom.Contains(f) || 2 * free[f] / Math.Max(edge[f], Digit) < Cavity - Digit ? Face.Closed
                        : Face.NoRoom;
                }

                return kinds;
            }

            private void Cut()
            {
                var cuts = _lines.Select(l => new List<double> { 0, l.From.DistanceTo(l.To) }).ToList();
                BoxPairs.Within(_lines.Select(l => Box.Around(new[] { l.From, l.To })!.Value).ToList(), 2 * Snap, (i, j) =>
                {
                    var (a, b) = (_lines[i], _lines[j]);
                    foreach (var (end, line, at) in new[] { (a.From, b, cuts[j]), (a.To, b, cuts[j]), (b.From, a, cuts[i]), (b.To, a, cuts[i]) })
                    {
                        var hit = Lines.ToPiece(end, line.From, line.To);
                        if (hit.Distance <= Snap)
                        {
                            at.Add(hit.At);
                        }
                    }

                    var near = Lines.Nearest(a.From, a.To, b.From, b.To);
                    if (near.Distance < 1e-6)
                    {
                        cuts[i].Add(near.OnFirst.DistanceTo(a.From));
                        cuts[j].Add(near.OnSecond.DistanceTo(b.From));
                    }

                    return true;
                });

                var places = new List<P3>();
                var ends = new int[_lines.Count + 1]; // where the places of each line begin
                for (var i = 0; i < _lines.Count; i++)
                {
                    var (from, along) = (_lines[i].From, (_lines[i].To - _lines[i].From).Unit());
                    places.AddRange(cuts[i].OrderBy(c => c).Select(c => from + (along * c)));
                    ends[i + 1] = places.Count;
                }

                var point = Points(places);
                for (var i = 0; i < _lines.Count; i++)
                {
                    for (var at = ends[i] + 1; at < ends[i + 1]; at++)
                    {
                        if (point[at] != point[at - 1])
                        {
                            _of.Add((Way(point[at - 1], point[at]), _lines[i].Wall));
                        }
                    }
                }
            }

            /// <summary>
            /// The points of the net: places that lie together are one. An end and the cut that it makes in another line are up to the snap
            /// distance apart and must become the same point whatever lies near them, so the places are joined by pairs, not to the first one found.
            /// </summary>
            private int[] Points(List<P3> places)
            {
                var groups = new Groups(places.Count);
                var grid = new Dictionary<(long X, long Y), List<int>>();
                for (var i = 0; i < places.Count; i++)
                {
                    var (x, y) = ((long)Math.Floor(places[i].X / (2 * Snap)), (long)Math.Floor(places[i].Y / (2 * Snap)));
                    for (var cell = 0; cell < 9; cell++)
                    {
                        if (grid.TryGetValue((x + (cell % 3) - 1, y + (cell / 3) - 1), out var near))
                        {
                            foreach (var other in near.Where(o => places[o].DistanceTo(places[i]) <= 1.5 * Snap))
                            {
                                groups.Join(other, i);
                            }
                        }
                    }

                    if (!grid.TryGetValue((x, y), out var here))
                    {
                        grid[(x, y)] = here = new List<int>();
                    }

                    if (!here.Any(o => places[o].DistanceTo(places[i]) < Digit)) // the same place again tells nothing new
                    {
                        here.Add(i);
                    }
                }

                var number = new Dictionary<int, int>();
                return Enumerable.Range(0, places.Count).Select(i =>
                {
                    if (!number.TryGetValue(groups.Of(i), out var known))
                    {
                        number[groups.Of(i)] = known = _points.Count;
                        _points.Add(places[i]);
                    }

                    return known;
                }).ToArray();
            }

            private int Way(int from, int to)
            {
                if (!_wayOf.TryGetValue((from, to), out var way))
                {
                    _wayOf[(from, to)] = way = _ways.Count;
                    _wayOf[(to, from)] = way + 1;
                    _ways.Add((from, to));
                    _ways.Add((to, from));
                }

                return way;
            }

            /// <summary>Walks along every way with its face on the left: at each point on to the next way clockwise from the one that leads back.</summary>
            private List<List<int>> Loops()
            {
                double Angle(int way)
                {
                    var d = _points[_ways[way].To] - _points[_ways[way].From];
                    return Math.Atan2(d.Y, d.X);
                }

                var next = new int[_ways.Count];
                foreach (var point in Enumerable.Range(0, _ways.Count).GroupBy(w => _ways[w].From))
                {
                    var turning = point.OrderBy(Angle).ToList();
                    for (var i = 0; i < turning.Count; i++)
                    {
                        next[Back(turning[i])] = turning[(i + turning.Count - 1) % turning.Count];
                    }
                }

                _loop = Enumerable.Repeat(-1, _ways.Count).ToArray();
                var loops = new List<List<int>>();
                for (var start = 0; start < _ways.Count; start++)
                {
                    if (_loop[start] >= 0)
                    {
                        continue;
                    }

                    var loop = new List<int>();
                    for (var way = start; _loop[way] < 0; way = next[way])
                    {
                        _loop[way] = loops.Count;
                        loop.Add(way);
                    }

                    loops.Add(loop);
                }

                return loops;
            }

            private static int Back(int way) => way % 2 == 0 ? way + 1 : way - 1;

            /// <summary>For every point the number of the net it hangs together with.</summary>
            private int[] Nets()
            {
                var groups = new Groups(_points.Count);
                foreach (var (from, to) in _ways)
                {
                    groups.Join(from, to);
                }

                return Enumerable.Range(0, _points.Count).Select(groups.Of).ToArray();
            }

            private double Area(List<int> loop)
            {
                var o = _points[_ways[loop[0]].From];
                return loop.Sum(w =>
                {
                    var (a, b) = (_points[_ways[w].From] - o, _points[_ways[w].To] - o);
                    return ((a.X * b.Y) - (a.Y * b.X)) / 2;
                });
            }

            /// <summary>How long the walls around a face are, without those that only stand in it.</summary>
            private double Length(List<int> loop) =>
                loop.Where(w => _loop[w] != _loop[Back(w)]).Sum(w => _points[_ways[w].From].DistanceTo(_points[_ways[w].To]));

            private bool Holds(List<int> loop, P3 p)
            {
                var inside = false;
                foreach (var way in loop)
                {
                    var (a, b) = (_points[_ways[way].From], _points[_ways[way].To]);
                    if ((a.Y > p.Y) != (b.Y > p.Y) && p.X < a.X + ((p.Y - a.Y) / (b.Y - a.Y) * (b.X - a.X)))
                    {
                        inside = !inside;
                    }
                }

                return inside;
            }
        }

        /// <summary>Numbers that belong together because pairs of them do.</summary>
        private sealed class Groups
        {
            private readonly int[] _up;

            public Groups(int count) => _up = Enumerable.Range(0, count).ToArray();

            public int Of(int i)
            {
                while (_up[i] != i)
                {
                    i = _up[i] = _up[_up[i]];
                }

                return i;
            }

            public void Join(int a, int b) => _up[Of(a)] = Of(b);
        }
    }
}
