namespace RevitAgent.Contracts.Bridge.ShopDrawing
{
    using System;
    using System.Collections.Generic;
    using System.Globalization;
    using System.Linq;
    using RevitAgent.Contracts.Bridge.Checks;

    /// <summary>A straight piece of a wall or of a room separation line as it stands in the plan of a level. Feet; z does not count.</summary>
    public sealed class RoomEdge
    {
        /// <param name="bounding">False for a wall that is there but does not bound rooms.</param>
        public RoomEdge(long id, string what, P3 from, P3 to, double width, bool bounding = true)
        {
            (Id, What, From, To, Width, Bounding) = (id, what, new P3(from.X, from.Y, 0), new P3(to.X, to.Y, 0), width, bounding);
            var along = (To - From).Unit();
            var side = new P3(-along.Y, along.X, 0) * (width / 2);
            Outline = new[] { From + side, To + side, To - side, From - side };
            Extent = Box.Around(Outline)!.Value;
        }

        public long Id { get; }

        public string What { get; }

        public P3 From { get; }

        public P3 To { get; }

        public double Width { get; }

        public bool Bounding { get; }

        public string Name => What + " " + Id.ToString(CultureInfo.InvariantCulture);

        internal P3[] Outline { get; }

        internal Box Extent { get; }

        internal bool Contains(P3 p)
        {
            var (_, _, at) = Lines.ToPiece(p, From, To);
            return at > 0 && at < From.DistanceTo(To) && Lines.ToPiece(p, From, To).Distance < (Width / 2) - 1e-6;
        }

        /// <summary>The nearest points of two of them.</summary>
        internal (double Distance, P3 Middle) GapTo(RoomEdge other)
        {
            var best = (Distance: double.MaxValue, Middle: From);
            for (var i = 0; i < 4; i++)
            {
                for (var j = 0; j < 4; j++)
                {
                    var near = Lines.Nearest(Outline[i], Outline[(i + 1) % 4], other.Outline[j], other.Outline[(j + 1) % 4]);
                    if (near.Distance < best.Distance)
                    {
                        best = (near.Distance, (near.OnFirst + near.OnSecond) * 0.5);
                    }
                }
            }

            return best;
        }

        /// <summary>How far one sees from <paramref name="p"/> until this stands in the way; null when it does not.</summary>
        internal double? Reach(P3 p, P3 direction)
        {
            double? best = null;
            for (var i = 0; i < 4; i++)
            {
                var (a, b) = (Outline[i], Outline[(i + 1) % 4]);
                var e = b - a;
                var det = (direction.X * e.Y) - (direction.Y * e.X);
                if (Math.Abs(det) < 1e-15)
                {
                    continue;
                }

                var d = a - p;
                var (t, u) = (((d.X * e.Y) - (d.Y * e.X)) / det, ((d.X * direction.Y) - (d.Y * direction.X)) / det);
                if (t >= 0 && u >= -1e-9 && u <= 1 + 1e-9 && (best == null || t < best))
                {
                    best = t;
                }
            }

            return best;
        }
    }

    /// <summary>
    /// Says why Revit finds no closed region around a point: it looks around in the plan and names the walls between which one can look out.
    /// Only for the message; whether a region is closed is decided by Revit.
    /// </summary>
    public static class RoomGaps
    {
        private const int Rays = 720;
        private const int MaxTold = 3;
        internal const double Hairline = 1 / 304.8; // nobody can close a smaller one, and it keeps no room open
        private const double Step = 2 * Math.PI / Rays;
        private const double Small = 1000 / 304.8;

        internal static string Explain(P3 at, IReadOnlyList<RoomEdge> all, CheckUnit unit)
        {
            var p = new P3(at.X, at.Y, 0);
            var bounding = all.Where(b => b.Bounding).ToList();
            if (bounding.FirstOrDefault(b => b.Contains(p)) is { } inside)
            {
                return "the point lies inside " + inside.Name + ": take a point in the free space beside it";
            }

            var hits = Look(p, bounding, out var farthest);
            var behind = hits.Any(h => h == null) ? Look(p, all.Where(b => !b.Bounding), out _) : hits;
            var ignored = behind.Where((b, i) => b != null && hits[i] == null).Select(b => b!).Distinct().ToList();

            if (Free(hits) >= Rays / 2) // nothing in half a turn: the point lies beside all walls and not in front of a gap
            {
                var nearest = bounding.Select(b => (Edge: b, Away: Lines.ToPiece(p, b.From, b.To).Distance - (b.Width / 2))).OrderBy(b => b.Away).FirstOrDefault();
                var others = nearest.Edge == null || behind.Count(b => b != null) >= Rays / 2; // walls that do not count stand around it, not just somewhere
                return (nearest.Edge == null
                    ? "no wall and no room separation line stands around the point on this level"
                    : "the point lies outside the outline of all walls of this level, " + unit.Text(nearest.Away) + " from the nearest one (" + nearest.Edge.Name + ")") + (others ? Not(ignored) : string.Empty);
            }

            var gaps = hits.Any(h => h == null) ? Open(p, hits, unit) : Narrow(p, bounding.Where(b => Lines.ToPiece(p, b.From, b.To).Distance < (2 * farthest) + Small).ToList(), unit);
            return gaps.Count == 0
                ? "the walls around it look closed in the plan: check that they reach the height at which this level computes rooms" + Not(ignored)
                : "open " + string.Join("; ", gaps.Take(MaxTold)) + (gaps.Count > MaxTold ? "; and " + (gaps.Count - MaxTold) + " more" : string.Empty) + Not(ignored);
        }

        private static string Not(List<RoomEdge> ignored) =>
            ignored.Count == 0 ? string.Empty : ". " + string.Join(", ", ignored.Take(MaxTold).Select(b => b.Name)) + " stand" + (ignored.Count == 1 ? "s" : string.Empty) + " there, but Room Bounding is off";

        /// <summary>The most directions in a row in which nothing stands.</summary>
        private static int Free(IReadOnlyList<RoomEdge?> hits)
        {
            var (most, now) = (0, 0);
            for (var i = 0; i < 2 * hits.Count; i++) // twice, for a row that goes over the start
            {
                now = hits[i % hits.Count] == null ? now + 1 : 0;
                most = Math.Max(most, now);
            }

            return Math.Min(most, hits.Count);
        }

        /// <summary>The openings one can look out of, the widest first.</summary>
        private static List<string> Open(P3 p, RoomEdge?[] hits, CheckUnit unit)
        {
            var found = new List<(double Width, string Text)>();
            for (var i = 0; i < hits.Length; i++)
            {
                var before = hits[(i + hits.Length - 1) % hits.Length];
                if (hits[i] != null || before == null)
                {
                    continue;
                }

                var next = i;
                while (hits[next % hits.Length] == null)
                {
                    next++;
                }

                var after = hits[next % hits.Length]!;
                var (width, middle) = before.GapTo(after);
                var ray = (int)Math.Floor(Math.Atan2(middle.Y - p.Y, middle.X - p.X) / Step);
                if (width < Hairline || (((ray - i + 1) % Rays) + Rays) % Rays > next - i + 1)
                {
                    // They are nearest where one does not look out, in the corner behind the point for example: take the ends one looks past.
                    var (a, b) = (End(p, before, i - 1, 1), End(p, after, next, -1));
                    (width, middle) = (a.DistanceTo(b), (a + b) * 0.5);
                }

                if (width < Hairline)
                {
                    continue;
                }

                found.Add((width, "between " + before.Name + " and " + after.Name + ": " + unit.Text(width) + " at " + At(middle, unit)));
            }

            return found.OrderByDescending(f => f.Width).Select(f => f.Text).Distinct().ToList();
        }

        /// <summary>The corner of an edge that is seen farthest to one side of a ray that meets it.</summary>
        private static P3 End(P3 p, RoomEdge edge, int ray, int side) =>
            edge.Outline.OrderByDescending(c => side * Math.IEEERemainder(Math.Atan2(c.Y - p.Y, c.X - p.X) - ((ray + 0.5) * Step), 2 * Math.PI)).First();

        /// <summary>Gaps that cannot be seen from the point: ends of walls that nearly meet another one, the nearest to the point first.</summary>
        private static List<string> Narrow(P3 p, List<RoomEdge> near, CheckUnit unit)
        {
            // The ends in the order of x, so that each wall meets only those beside it: a level can have thousands of walls.
            var ends = near.SelectMany(b => new[] { (b.From, Other: b.To), (b.To, Other: b.From) }.Select(e =>
                (Of: b, Tip: new RoomEdge(b.Id, b.What, e.Item1, e.Item1 + ((e.Item1 - e.Other).Unit() * 1e-6), b.Width)))).OrderBy(e => e.Tip.Extent.Min.X).ToList();
            var starts = ends.Select(e => e.Tip.Extent.Min.X).ToList();
            var widest = ends.Select(e => e.Tip.Extent.Max.X - e.Tip.Extent.Min.X).DefaultIfEmpty(0).Max();
            var beside = ends.Select(_ => new List<(double AtLeast, RoomEdge Other)>()).ToList();
            foreach (var other in near)
            {
                var around = other.Extent.Grown(Small);
                var first = starts.BinarySearch(around.Min.X - widest);
                for (var i = first < 0 ? ~first : first; i < ends.Count && starts[i] <= around.Max.X; i++)
                {
                    if (ends[i].Of != other && around.Overlaps(ends[i].Tip.Extent))
                    {
                        beside[i].Add((Between(ends[i].Tip.Extent, other.Extent), other));
                    }
                }
            }

            return ends.Select((e, i) => (e.Of, Gap: Nearest(e.Tip, beside[i])))
                .Where(e => e.Gap.Other != null && e.Gap.Distance > Hairline && e.Gap.Distance < Small)
                .OrderBy(e => p.DistanceTo(e.Gap.Middle))
                .Select(e => "between " + e.Of.Name + " and " + e.Gap.Other!.Name + ": " + unit.Text(e.Gap.Distance) + " at " + At(e.Gap.Middle, unit))
                .Distinct()
                .ToList();
        }

        /// <summary>The one nearest to the end of a wall. Most ends touch one, and then the others need not be measured.</summary>
        private static (double Distance, P3 Middle, RoomEdge? Other) Nearest(RoomEdge tip, List<(double AtLeast, RoomEdge Other)> beside)
        {
            (double Distance, P3 Middle, RoomEdge? Other) best = (double.MaxValue, default, null);
            foreach (var (atLeast, other) in beside.OrderBy(b => b.AtLeast))
            {
                if (best.Distance <= Hairline || atLeast >= best.Distance)
                {
                    break;
                }

                var gap = tip.GapTo(other);
                best = gap.Distance < best.Distance ? (gap.Distance, gap.Middle, other) : best;
            }

            return best;
        }

        /// <summary>The distance of two boxes in the plan.</summary>
        private static double Between(Box a, Box b)
        {
            var (x, y) = (Math.Max(0, Math.Max(a.Min.X - b.Max.X, b.Min.X - a.Max.X)), Math.Max(0, Math.Max(a.Min.Y - b.Max.Y, b.Min.Y - a.Max.Y)));
            return Math.Sqrt((x * x) + (y * y));
        }

        /// <summary>What one sees first from <paramref name="p"/> in each direction; null where nothing stands.</summary>
        private static RoomEdge?[] Look(P3 p, IEnumerable<RoomEdge> edges, out double farthest)
        {
            var hits = new (RoomEdge? Edge, double Far)[Rays];
            foreach (var edge in edges)
            {
                // Only the directions between its corners. From inside it the corners lie all around, more than half a turn.
                var start = Math.Atan2(edge.Outline[0].Y - p.Y, edge.Outline[0].X - p.X);
                var turns = edge.Outline.Select(c => Math.IEEERemainder(Math.Atan2(c.Y - p.Y, c.X - p.X) - start, 2 * Math.PI)).ToList();
                var (low, high) = (turns.Min(), turns.Max());
                var around = high - low > Math.PI - Step;
                var first = around ? 0 : (int)Math.Floor(((start + low) / Step) - 0.5);
                var last = around ? Rays - 1 : (int)Math.Ceiling(((start + high) / Step) - 0.5);
                for (var i = first; i <= last; i++)
                {
                    var ray = ((i % Rays) + Rays) % Rays;
                    var angle = (ray + 0.5) * Step;
                    if (edge.Reach(p, new P3(Math.Cos(angle), Math.Sin(angle), 0)) is { } far && (hits[ray].Edge == null || far < hits[ray].Far))
                    {
                        hits[ray] = (edge, far);
                    }
                }
            }

            farthest = hits.Max(h => h.Far);
            return hits.Select(h => h.Edge).ToArray();
        }

        private static string At(P3 p, CheckUnit unit) =>
            "[" + unit.Length(p.X).ToString(CultureInfo.InvariantCulture) + ", " + unit.Length(p.Y).ToString(CultureInfo.InvariantCulture) + "]";
    }
}
