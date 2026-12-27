namespace RevitAgent.Contracts.Bridge.Checks
{
    using System;
    using System.Collections.Generic;
    using System.Linq;

    /// <summary>
    /// The outline that a wall was given by its corners beside the body Revit made of it, both in the plane of the wall: { distance along it, height } in
    /// feet (<see cref="WallOutline.On"/>). Where Revit joins such a wall to another one it draws the end of the wall to the middle line of that one and
    /// drags the outline along. The ends then look like any corner and all heights are right, so only the edges themselves tell. Plain C# for net48 and net8+.
    /// </summary>
    internal sealed class OutlineMatch
    {
        private const double Steep = 0.01; // of its length that an edge has to rise before it can tell where it is along the wall
        private const int MaxTries = 60;
        private const int MaxNames = 5;

        private readonly double _tolerance;
        private int _placed; // edges found that hold the outline at its place along the wall

        private OutlineMatch(double tolerance) => _tolerance = tolerance;

        /// <summary>How far the body reaches past the outline; 0 when it stays inside. What a joined end may add does not count.</summary>
        public double Past { get; private set; }

        /// <summary>The edges of the outline where the body does not end, all along or in part.</summary>
        public List<OutlineGap> Gaps { get; } = new List<OutlineGap>();

        /// <summary>How far the whole outline went along the wall, more than 0 away from its first corner; null when it did not, or is no longer the same outline.</summary>
        public double? Moved { get; private set; }

        /// <summary>The outline is where it was asked, though something may have cut a piece off the body.</summary>
        public bool IsThere => Past <= _tolerance && Gaps.All(g => !g.IsWhole);

        /// <param name="asked">The corners in order.</param>
        /// <param name="body">The edges of the body, or of the sketch of a wall that has none.</param>
        /// <param name="giveLow">How much of the wall a join may take or add at its lower end along the wall: the thickness of the wall there, 0 without one.</param>
        public static OutlineMatch Of(IReadOnlyList<double[]> asked, IReadOnlyCollection<(double[] From, double[] To)> body, double giveLow, double giveHigh, double tolerance)
        {
            var match = Compare(asked, body, giveLow, giveHigh, tolerance);
            if (!match.IsThere)
            {
                foreach (var by in Moves(asked, body, tolerance))
                {
                    var trial = Compare(asked.Select(p => new[] { p[0] + by, p[1] }).ToList(), body, giveLow + Math.Abs(by), giveHigh + Math.Abs(by), tolerance);
                    if (trial.IsThere && trial._placed > 0)
                    {
                        match.Moved = by;
                        break;
                    }
                }
            }

            return match;
        }

        /// <summary>Writes every difference; what something cut off the body of a wall that stands right is only told.</summary>
        /// <param name="points">The corners as the caller gave them, { x, y, z }.</param>
        /// <param name="way">The direction along the wall, { x, y }.</param>
        /// <param name="cuts">What cuts this wall. Only what reaches a missing piece explains it.</param>
        /// <param name="tell">Takes a note.</param>
        /// <param name="text">A length in the unit of the call.</param>
        /// <returns>True when the outline is where it was asked.</returns>
        public bool Tell(Comparison check, IReadOnlyList<double[]> points, double[] way, string? because, IReadOnlyCollection<OutlineCut> cuts, Action<string> tell, Func<double, string> text)
        {
            if (Moved is { } by)
            {
                // One corner says it for all: the one farthest from both ends, where no join hides it.
                double Along(double[] p) => (p[0] * way[0]) + (p[1] * way[1]);
                var (low, high) = (points.Min(Along), points.Max(Along));
                var corner = Enumerable.Range(0, points.Count).OrderByDescending(i => Math.Round(Math.Min(Along(points[i]) - low, high - Along(points[i])), 6)).ThenByDescending(i => points[i][2]).First();
                var at = points[corner];
                check.Point("outline at points[" + corner + "]", at, new[] { at[0] + (way[0] * by), at[1] + (way[1] * by), at[2] });
                check.Because("the whole outline is " + text(Math.Abs(by)) + " off along the wall" + (because == null ? string.Empty : ": " + because));
                return false;
            }

            if (Past > _tolerance)
            {
                check.Length("body past the asked outline", 0, Past);
                check.Because(because);
            }

            var isRight = IsThere;
            foreach (var gap in Gaps)
            {
                var edge = "points[" + gap.From + "] to points[" + gap.To + "]";
                var near = cuts.Where(gap.IsReachedBy).ToList();
                var names = string.Join(", ", near.Take(MaxNames).Select(c => c.Name)) + (near.Count > MaxNames ? ", ... " + near.Count + " in all" : string.Empty);
                var open = gap.Open(near);
                if (gap.IsWhole || open > 4 * _tolerance)
                {
                    isRight = false;
                    check.Length("missing at the edge " + edge, 0, gap.IsWhole ? gap.Length : open);
                    check.Because(gap.IsWhole && near.Count > 0 ? "cut away by " + names : because ?? "no opening and no joined element of this wall reaches there");
                }
                else
                {
                    tell("the outline is as asked, but over " + text(gap.Length) + " of the edge " + edge + " the body is cut away by " + names + ".");
                }
            }

            return isRight ? check.Value("outline", true, null, null) : isRight;
        }

        private static OutlineMatch Compare(IReadOnlyList<double[]> asked, IReadOnlyCollection<(double[] From, double[] To)> body, double giveLow, double giveHigh, double tolerance)
        {
            var match = new OutlineMatch(tolerance);
            var (low, high) = (asked.Min(p => p[0]), asked.Max(p => p[0]));
            var least = 4 * tolerance; // a corner within the tolerance can shorten an edge by more than that
            foreach (var p in body.SelectMany(e => new[] { e.From, new[] { (e.From[0] + e.To[0]) / 2, (e.From[1] + e.To[1]) / 2 }, e.To }))
            {
                var along = p[0] < low && p[0] >= low - giveLow - tolerance ? low : p[0] > high && p[0] <= high + giveHigh + tolerance ? high : p[0];
                match.Past = Math.Max(match.Past, Outside(asked, new[] { along, p[1] }));
            }

            // What lies in the thickness of a joined wall belongs to the corner.
            var (first, last) = (giveLow > 0 ? low + giveLow + tolerance : double.NegativeInfinity, giveHigh > 0 ? high - giveHigh - tolerance : double.PositiveInfinity);
            for (var i = 0; i < asked.Count; i++)
            {
                var next = (i + 1) % asked.Count;
                var (a, b) = (asked[i], asked[next]);
                var length = PlanGeometry.Distance(a, b);
                if (length <= least || !(PlanGeometry.Inside(a, b, new[] { first, double.NegativeInfinity }, new[] { last, double.PositiveInfinity }) is { } part) || (part.To - part.From) * length <= least)
                {
                    continue;
                }

                var (from, to) = (part.From * length, part.To * length);
                double[] At(double on) => new[] { a[0] + (on / length * (b[0] - a[0])), a[1] + (on / length * (b[1] - a[1])) };
                var missing = Missing(a, b, length, from, to, body, tolerance);
                var gap = missing.Sum(m => m.To - m.From);
                var isWhole = to - from - gap <= least;
                if (gap > least)
                {
                    match.Gaps.Add(new OutlineGap(i, next, gap, isWhole, missing.Select(m => (At(m.From), At(m.To))).ToList()));
                }

                if (!isWhole && Places(a, b, length, low, high, tolerance))
                {
                    match._placed++;
                }
            }

            return match;
        }

        /// <summary>The stretches of the edge between two places on it where no edge of the body lies.</summary>
        private static List<(double From, double To)> Missing(double[] a, double[] b, double length, double from, double to, IReadOnlyCollection<(double[] From, double[] To)> body, double tolerance)
        {
            var (x, z) = ((b[0] - a[0]) / length, (b[1] - a[1]) / length);
            double Beside(double[] p) => Math.Abs(((p[0] - a[0]) * z) - ((p[1] - a[1]) * x));
            double On(double[] p) => ((p[0] - a[0]) * x) + ((p[1] - a[1]) * z);
            var (missing, reached) = (new List<(double From, double To)>(), from);
            foreach (var (start, end) in body.Where(e => Beside(e.From) <= tolerance && Beside(e.To) <= tolerance).Select(e => (On(e.From), On(e.To)))
                .Select(e => (Start: Math.Min(e.Item1, e.Item2), End: Math.Min(to, Math.Max(e.Item1, e.Item2)))).OrderBy(e => e.Start))
            {
                if (Math.Min(start, to) > reached)
                {
                    missing.Add((reached, Math.Min(start, to)));
                }

                reached = Math.Max(reached, end);
            }

            if (to > reached)
            {
                missing.Add((reached, to));
            }

            return missing;
        }

        /// <summary>An edge that rises and is no end of the wall: it cannot lie elsewhere along the wall without being seen.</summary>
        private static bool Places(double[] a, double[] b, double length, double low, double high, double tolerance) =>
            Math.Abs(b[1] - a[1]) > Steep * length && !(Math.Max(a[0], b[0]) <= low + tolerance) && !(Math.Min(a[0], b[0]) >= high - tolerance);

        /// <summary>The ways along the wall that would bring an edge of the outline onto an edge of the body beside it; the shortest first.</summary>
        private static List<double> Moves(IReadOnlyList<double[]> asked, IReadOnlyCollection<(double[] From, double[] To)> body, double tolerance)
        {
            var (low, high) = (asked.Min(p => p[0]), asked.Max(p => p[0]));
            var moves = new List<double>();
            for (var i = 0; i < asked.Count; i++)
            {
                var (a, b) = (asked[i], asked[(i + 1) % asked.Count]);
                var length = PlanGeometry.Distance(a, b);
                if (length <= tolerance || !Places(a, b, length, low, high, tolerance))
                {
                    continue;
                }

                var (x, z) = ((b[0] - a[0]) / length, (b[1] - a[1]) / length);
                double Beside(double[] p) => ((p[0] - a[0]) * z) - ((p[1] - a[1]) * x);
                moves.AddRange(body.Where(e => PlanGeometry.Distance(e.From, e.To) > 4 * tolerance && Math.Abs(Beside(e.From) - Beside(e.To)) <= tolerance)
                    .Select(e => (Beside(e.From) + Beside(e.To)) / 2 / z).Where(by => Math.Abs(by) > tolerance));
            }

            return moves.GroupBy(by => Math.Round(by / tolerance)).Select(g => g.First()).OrderBy(Math.Abs).Take(MaxTries).ToList();
        }

        private static double Outside(IReadOnlyList<double[]> loop, double[] p) =>
            PlanGeometry.Contains(loop, p) ? 0 : Enumerable.Range(0, loop.Count).Min(i => ToEdge(loop[i], loop[(i + 1) % loop.Count], p));

        private static double ToEdge(double[] a, double[] b, double[] p)
        {
            var length = PlanGeometry.Distance(a, b);
            var part = length < 1e-9 ? 0 : Math.Max(0, Math.Min(1, (((p[0] - a[0]) * (b[0] - a[0])) + ((p[1] - a[1]) * (b[1] - a[1]))) / (length * length)));
            return PlanGeometry.Distance(p, new[] { a[0] + (part * (b[0] - a[0])), a[1] + (part * (b[1] - a[1])) });
        }
    }

    /// <summary>A stretch of an edge of an outline where the body of the wall does not end. From and To are the indexes of its corners.</summary>
    internal readonly struct OutlineGap
    {
        private readonly List<(double[] From, double[] To)> _missing;

        public OutlineGap(int from, int to, double length, bool isWhole, List<(double[] From, double[] To)> missing) =>
            (From, To, Length, IsWhole, _missing) = (from, to, length, isWhole, missing);

        public int From { get; }

        public int To { get; }

        /// <summary>How much of the edge is missing, in feet.</summary>
        public double Length { get; }

        /// <summary>Nothing of the edge is left, so nobody knows whether the wall stands right.</summary>
        public bool IsWhole { get; }

        public bool IsReachedBy(OutlineCut cut) => _missing.Any(m => cut.On(m) != null);

        /// <summary>How much of what is missing none of these can have taken away.</summary>
        public double Open(IReadOnlyCollection<OutlineCut> cuts) => _missing.Sum(m =>
        {
            var (open, reached) = (0.0, 0.0);
            foreach (var (from, to) in cuts.Select(c => c.On(m)).OfType<(double From, double To)>().OrderBy(part => part.From))
            {
                open += Math.Max(0, from - reached);
                reached = Math.Max(reached, to);
            }

            return (open + 1 - reached) * PlanGeometry.Distance(m.From, m.To);
        });
    }

    /// <summary>Something that can cut a piece off a wall: an opening in it or an element it is joined with.</summary>
    internal sealed class OutlineCut
    {
        private const double Reach = 0.1; // feet, 30 mm: a hole can be a little wider than what stands in it

        private readonly double[] _low = { double.NegativeInfinity, double.NegativeInfinity };
        private readonly double[] _high = { double.PositiveInfinity, double.PositiveInfinity };

        /// <param name="corners">The corners of its box in the plane of the wall, { along it, height }; empty when nobody knows how far it reaches.</param>
        public OutlineCut(string name, IReadOnlyCollection<double[]> corners)
        {
            Name = name;
            if (corners.Count > 0)
            {
                var (low, high) = PlanGeometry.Extents(corners);
                (_low, _high) = (low.Select(v => v - Reach).ToArray(), high.Select(v => v + Reach).ToArray());
            }
        }

        public string Name { get; }

        /// <summary>The part of a stretch, from 0 to 1, that it reaches.</summary>
        public (double From, double To)? On((double[] From, double[] To) stretch) => PlanGeometry.Inside(stretch.From, stretch.To, _low, _high);
    }
}
