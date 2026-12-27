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

        /// <summary>The note for a wall with an outline whose ends stayed free.</summary>
        /// <param name="refusal">What Revit said when it did not join them; null when it did, and that moved the outline.</param>
        public static string FreeEnds(string? refusal) => "the ends of this wall are not joined: " + (refusal != null
            ? "Revit refused it: " + refusal.Trim().TrimEnd('.') + ". "
            : "Revit would draw them to the middle lines of the walls that stand there, and move the whole outline along with them. ")
            + "Where it reaches into those walls now, end the outline at their faces; an outline that ends on their middle lines is joined.";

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
        /// <param name="cutBy">What cuts this wall; null when nothing is known that does.</param>
        /// <param name="tell">Takes a note.</param>
        /// <param name="text">A length in the unit of the call.</param>
        /// <returns>True when the outline is where it was asked.</returns>
        public bool Tell(Comparison check, IReadOnlyList<double[]> points, double[] way, string? because, string? cutBy, Action<string> tell, Func<double, string> text)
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
                check.Because(because ?? cutBy);
            }

            foreach (var gap in Gaps)
            {
                var edge = "points[" + gap.From + "] to points[" + gap.To + "]";
                if (gap.IsWhole || cutBy == null)
                {
                    check.Length("missing at the edge " + edge, 0, gap.Length);
                    check.Because(cutBy ?? because);
                }
                else
                {
                    tell("the outline is as asked, but over " + text(gap.Length) + " of the edge " + edge + " the body is cut away: " + cutBy + ".");
                }
            }

            var isRight = IsThere && (cutBy != null || Gaps.Count == 0);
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
                if (length <= least || !(Within(a[0], b[0], first, last) is { } part) || (part.To - part.From) * length <= least)
                {
                    continue;
                }

                var (from, to) = (part.From * length, part.To * length);
                var covered = Covered(a, b, length, from, to, body, tolerance);
                var isWhole = covered <= least;
                if (to - from - covered > least)
                {
                    match.Gaps.Add(new OutlineGap(i, next, to - from - covered, isWhole));
                }

                if (!isWhole && Places(a, b, length, low, high, tolerance))
                {
                    match._placed++;
                }
            }

            return match;
        }

        /// <summary>The part of an edge, from 0 to 1, that lies between two places along the wall; null when none does.</summary>
        private static (double From, double To)? Within(double a, double b, double first, double last)
        {
            if (Math.Abs(b - a) < 1e-9)
            {
                return a >= first && a <= last ? (0, 1) : ((double, double)?)null;
            }

            var (p, q) = ((first - a) / (b - a), (last - a) / (b - a));
            var (from, to) = (Math.Max(0, Math.Min(p, q)), Math.Min(1, Math.Max(p, q)));
            return from < to ? (from, to) : ((double, double)?)null;
        }

        /// <summary>How much of the edge between two places on it the edges of the body lie on.</summary>
        private static double Covered(double[] a, double[] b, double length, double from, double to, IReadOnlyCollection<(double[] From, double[] To)> body, double tolerance)
        {
            var (x, z) = ((b[0] - a[0]) / length, (b[1] - a[1]) / length);
            double Beside(double[] p) => Math.Abs(((p[0] - a[0]) * z) - ((p[1] - a[1]) * x));
            double On(double[] p) => ((p[0] - a[0]) * x) + ((p[1] - a[1]) * z);
            var (covered, reached) = (0.0, from);
            foreach (var (start, end) in body.Where(e => Beside(e.From) <= tolerance && Beside(e.To) <= tolerance).Select(e => (On(e.From), On(e.To)))
                .Select(e => (Start: Math.Min(e.Item1, e.Item2), End: Math.Min(to, Math.Max(e.Item1, e.Item2)))).OrderBy(e => e.Start))
            {
                covered += Math.Max(0, end - Math.Max(start, reached));
                reached = Math.Max(reached, end);
            }

            return covered;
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
        public OutlineGap(int from, int to, double length, bool isWhole) => (From, To, Length, IsWhole) = (from, to, length, isWhole);

        public int From { get; }

        public int To { get; }

        /// <summary>How much of the edge is missing, in feet.</summary>
        public double Length { get; }

        /// <summary>Nothing of the edge is left, so nobody knows whether the wall stands right.</summary>
        public bool IsWhole { get; }
    }
}
