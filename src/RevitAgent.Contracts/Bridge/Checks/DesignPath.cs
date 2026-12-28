namespace RevitAgent.Contracts.Bridge.Checks
{
    using System;
    using System.Collections.Generic;
    using System.Linq;

    /// <summary>
    /// A path of several straight segments that Revit keeps as one element, such as a railing: is an element on it, and is it all there? The model
    /// can have it in several pieces and drawn the other way round. Everything counts in plan; lengths are feet.
    /// </summary>
    internal static class DesignPath
    {
        private const double Step = 250 * DesignMatcher.Millimeter;
        private const double SameLine = 50 * DesignMatcher.Millimeter;
        private const double Turned = 0.17; // the sine of 10 degrees
        private const int MaxCorners = 3;

        /// <summary>How far <paramref name="got"/> lies beside the asked path, a little more when it is shorter or longer; null when it is another one.</summary>
        public static double? Apart(IReadOnlyList<P3> asked, IReadOnlyList<P3> got)
        {
            var (own, other) = (Samples(got).ToList(), Samples(asked).ToList());
            var near = own.Select(s => Beside(asked, s)).Where(d => d <= DesignMatcher.Reach).Select(d => d!.Value).ToList();
            var covered = other.Count(s => Beside(got, s) <= DesignMatcher.Reach);
            return near.Count > 0 && (near.Count * 2 >= own.Count || covered * 2 >= other.Count)
                ? near.Average() + (0.05 * Step * (own.Count - near.Count)) + (0.002 * Step * (other.Count - covered))
                : null;
        }

        /// <summary>A further piece of the same path: on it, and not where another piece is already.</summary>
        public static bool Continues(IReadOnlyList<P3> asked, IEnumerable<IReadOnlyList<P3>> own, IReadOnlyList<P3> piece)
        {
            var samples = Samples(piece).ToList();
            return samples.All(s => Beside(asked, s) <= SameLine) && samples.Count(s => own.Any(o => Beside(o, s) <= SameLine)) * 10 <= samples.Count;
        }

        public static void Compare(Comparison check, IReadOnlyList<P3> asked, IReadOnlyList<IReadOnlyList<P3>> pieces)
        {
            var got = pieces.Where(p => p.Count > 1).Select(p => p.Select(Flat).ToList()).ToList();
            if (got.Count == 0)
            {
                return;
            }

            var path = asked.Select(Flat).ToList();
            var known = check.Differs.Count;
            var corners = path;
            if (!IsClosed(path))
            {
                var (from, to) = (path[0], path[path.Count - 1]);
                var ends = got.SelectMany(p => new[] { p[0], p[p.Count - 1] }).ToList();
                var (start, end) = got.Count > 1 ? (Nearest(ends, from), Nearest(ends, to)) : IsTurned(path, got[0]) ? (ends[1], ends[0]) : (ends[0], ends[1]);
                check.Point("start", Numbers(from), Numbers(start));
                check.Point("end", Numbers(to), Numbers(end));
                corners = path.Skip(1).Take(path.Count - 2).ToList();
            }

            var there = got.SelectMany(p => p).ToList();
            foreach (var (corner, near) in corners.Distinct().Select(c => (c, Nearest(there, c))).Where(c => c.c.DistanceTo(c.Item2) > check.Places).Take(MaxCorners))
            {
                check.Point("corner", Numbers(corner), Numbers(near));
            }

            var (length, model) = (Length(path), got.Sum(Length));
            if (Math.Abs(length - model) > check.Places * (path.Count + got.Count) && check.MovedBy() == null)
            {
                check.Length("path length", length, model); // a gap, a piece that goes elsewhere, one that is doubled
            }
            else if (check.Differs.Count == known)
            {
                foreach (var corner in there.Where(p => p.DistanceTo(OnPath(path, p)) > check.Places).Take(1))
                {
                    check.Point("corner", Numbers(OnPath(path, corner)), Numbers(corner));
                }
            }
        }

        private static bool IsClosed(IReadOnlyList<P3> path) => path.Count > 3 && path[0].DistanceTo(path[path.Count - 1]) < DesignMatcher.Millimeter;

        /// <summary>Drawn from its other end.</summary>
        private static bool IsTurned(IReadOnlyList<P3> asked, IReadOnlyList<P3> got)
        {
            var (a, b, c, d) = (asked[0], asked[asked.Count - 1], got[0], got[got.Count - 1]);
            return a.DistanceTo(d) + b.DistanceTo(c) < a.DistanceTo(c) + b.DistanceTo(d);
        }

        private static double Length(IReadOnlyList<P3> path) => Segments(path).Sum(s => s.From.DistanceTo(s.To));

        private static IEnumerable<(P3 From, P3 To)> Segments(IReadOnlyList<P3> path) => Enumerable.Range(1, Math.Max(0, path.Count - 1)).Select(i => (Flat(path[i - 1]), Flat(path[i])));

        /// <summary>Points at even distances in the segments, with the direction there.</summary>
        private static IEnumerable<(P3 At, P3 Way)> Samples(IReadOnlyList<P3> path)
        {
            foreach (var (from, to) in Segments(path))
            {
                var count = Math.Max(1, (int)Math.Round(from.DistanceTo(to) / Step));
                for (var i = 0; i < count; i++)
                {
                    yield return (from + ((to - from) * ((i + 0.5) / count)), (to - from).Unit());
                }
            }
        }

        /// <summary>From a sample to the nearest segment that runs the same way; null when none does.</summary>
        private static double? Beside(IReadOnlyList<P3> path, (P3 At, P3 Way) sample)
        {
            var near = Segments(path).Where(s => (s.To - s.From).Unit().Cross(sample.Way).Length <= Turned).Select(s => sample.At.DistanceTo(OnSegment(s, sample.At))).ToList();
            return near.Count == 0 ? (double?)null : near.Min();
        }

        private static P3 OnPath(IReadOnlyList<P3> path, P3 p) => Nearest(Segments(path).Select(s => OnSegment(s, p)), p);

        private static P3 OnSegment((P3 From, P3 To) s, P3 p)
        {
            var (way, length) = ((s.To - s.From).Unit(), s.From.DistanceTo(s.To));
            return s.From + (way * Math.Max(0, Math.Min(length, (p - s.From).Dot(way))));
        }

        private static P3 Nearest(IEnumerable<P3> points, P3 to) => points.OrderBy(p => p.DistanceTo(to)).First();

        private static double[] Numbers(P3 p) => new[] { p.X, p.Y };

        private static P3 Flat(P3 p) => new P3(p.X, p.Y, 0);
    }
}
