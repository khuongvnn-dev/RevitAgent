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
        }

        public long Id { get; }

        public string What { get; }

        public P3 From { get; }

        public P3 To { get; }

        public double Width { get; }

        public bool Bounding { get; }

        public string Name => What + " " + Id.ToString(CultureInfo.InvariantCulture);

        internal P3[] Outline { get; }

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
        private const double Hairline = 0.5 / 304.8; // Revit closes smaller ones itself
        private const double Small = 1000 / 304.8;

        internal static string Explain(P3 at, IReadOnlyList<RoomEdge> all, CheckUnit unit)
        {
            var p = new P3(at.X, at.Y, 0);
            var bounding = all.Where(b => b.Bounding).ToList();
            if (bounding.FirstOrDefault(b => b.Contains(p)) is { } inside)
            {
                return "the point lies inside " + inside.Name + ": take a point in the free space beside it";
            }

            var hits = new RoomEdge?[Rays];
            var ignored = new List<RoomEdge>();
            for (var i = 0; i < Rays; i++)
            {
                var angle = 2 * Math.PI * (i + 0.5) / Rays;
                var direction = new P3(Math.Cos(angle), Math.Sin(angle), 0);
                hits[i] = Nearest(bounding, p, direction);
                if (hits[i] == null && Nearest(all.Where(b => !b.Bounding), p, direction) is { } other && !ignored.Contains(other))
                {
                    ignored.Add(other);
                }
            }

            if (hits.All(h => h == null))
            {
                return "no wall and no room separation line stands around the point on this level" + Not(ignored);
            }

            var gaps = hits.Any(h => h == null) ? Open(hits, unit) : Narrow(p, bounding, unit);
            return gaps.Count == 0
                ? "the walls around it look closed in the plan: check that they reach the height at which this level computes rooms" + Not(ignored)
                : "open " + string.Join("; ", gaps.Take(MaxTold)) + (gaps.Count > MaxTold ? "; and " + (gaps.Count - MaxTold) + " more" : string.Empty) + Not(ignored);
        }

        private static string Not(List<RoomEdge> ignored) =>
            ignored.Count == 0 ? string.Empty : ". " + string.Join(", ", ignored.Take(MaxTold).Select(b => b.Name)) + " stand" + (ignored.Count == 1 ? "s" : string.Empty) + " there, but Room Bounding is off";

        /// <summary>The openings one can look out of, the widest first.</summary>
        private static List<string> Open(RoomEdge?[] hits, CheckUnit unit)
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
                if (after == before)
                {
                    found.Add((double.MaxValue, "past the ends of " + before.Name));
                    continue;
                }

                var (width, middle) = before.GapTo(after);
                found.Add((width, "between " + before.Name + " and " + after.Name + ": " + unit.Text(width) + " at " + At(middle, unit)));
            }

            return found.OrderByDescending(f => f.Width).Select(f => f.Text).Distinct().ToList();
        }

        /// <summary>Gaps that cannot be seen from the point: ends of walls that nearly meet another one, the nearest to the point first.</summary>
        private static List<string> Narrow(P3 p, List<RoomEdge> bounding, CheckUnit unit)
        {
            var found = new List<(double From, string Text)>();
            foreach (var b in bounding)
            {
                foreach (var end in new[] { b.From, b.To })
                {
                    var tip = new RoomEdge(b.Id, b.What, end, end + ((end - (end.DistanceTo(b.From) < 1e-9 ? b.To : b.From)).Unit() * 1e-6), b.Width);
                    var near = bounding.Where(o => o != b).Select(o => (Other: o, Gap: tip.GapTo(o))).OrderBy(o => o.Gap.Distance).FirstOrDefault();
                    if (near.Other != null && near.Gap.Distance > Hairline && near.Gap.Distance < Small)
                    {
                        found.Add((p.DistanceTo(near.Gap.Middle), "between " + b.Name + " and " + near.Other.Name + ": " + unit.Text(near.Gap.Distance) + " at " + At(near.Gap.Middle, unit)));
                    }
                }
            }

            return found.OrderBy(f => f.From).Select(f => f.Text).Distinct().ToList();
        }

        private static RoomEdge? Nearest(IEnumerable<RoomEdge> barriers, P3 p, P3 direction) =>
            barriers.Select(b => (RoomEdge: b, Reach: b.Reach(p, direction))).Where(b => b.Reach != null).OrderBy(b => b.Reach).Select(b => b.RoomEdge).FirstOrDefault();

        private static string At(P3 p, CheckUnit unit) =>
            "[" + unit.Length(p.X).ToString(CultureInfo.InvariantCulture) + ", " + unit.Length(p.Y).ToString(CultureInfo.InvariantCulture) + "]";
    }
}
