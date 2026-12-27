namespace RevitAgent.Contracts.Bridge.Checks
{
    using System;
    using System.Collections.Generic;
    using System.Linq;

    /// <summary>Where the line of one bar runs. Lengths are feet.</summary>
    internal sealed class BarCourse
    {
        /// <summary>Length inside the body that was asked for.</summary>
        public double Inside { get; set; }

        /// <summary>Length outside that body and inside a neighbour, for each neighbour.</summary>
        public Dictionary<Neighbour, double> Into { get; } = new Dictionary<Neighbour, double>();

        /// <summary>Length in nothing at all.</summary>
        public double InAir { get; set; }

        /// <summary>Where it first is in the air.</summary>
        public P3 AirAt { get; set; }

        /// <summary>A neighbour without a whole surface: the bar is in its box, and nobody can tell whether it is in the thing.</summary>
        public object? Unclear { get; set; }

        /// <summary>It goes from the body into a neighbour, far enough in both to be more than a rounded number.</summary>
        public bool Ties => Inside >= LodBars.Least && Into.Values.Any(l => l >= LodBars.Least);

        /// <summary>It lies in the body, or in that and what is joined to it, as a starter bar does. An end in the air is no more than a rounded number.</summary>
        public bool Lies => Inside >= LodBars.Least && InAir < LodBars.Least;

        /// <summary>
        /// Like <see cref="Lies"/>, but the concrete that goes on from the host counts as the host: in the corner of two walls only one of them has the
        /// concrete, and the corner bar of the other one lies there. Masonry beside it does not count.
        /// </summary>
        /// <param name="goesOn">Whether a neighbour is concrete and touches the host; null when nobody can tell.</param>
        public LodAnswer LiesIn(Func<Neighbour, bool?> goesOn)
        {
            if (InAir >= LodBars.Least)
            {
                return LodAnswer.No;
            }

            if (Lies)
            {
                return LodAnswer.Yes;
            }

            var parts = Into.Select(i => (GoesOn: goesOn(i.Key), Length: i.Value)).ToList();
            double Sum(bool? of) => parts.Where(p => p.GoesOn == of).Sum(p => p.Length);
            return Sum(false) >= LodBars.Least ? LodAnswer.No
                : Unclear != null || Sum(null) >= LodBars.Least ? LodAnswer.Unknown
                : Inside + Sum(true) >= LodBars.Least ? LodAnswer.Yes : LodAnswer.No;
        }
    }

    /// <summary>
    /// The rules dowels and bar_in_host of model_check lod, measured on the centre line of each bar. The box of a set says little: bars that stick out into
    /// the air leave the box of their beam too, and a set beside a sloping beam is inside its box.
    /// </summary>
    internal static class LodBars
    {
        public const double Least = 50 / 304.8;

        private const double Dot = 1e-6;

        /// <summary>A set of which no bar is in the air or in masonry. One bar at least has to lie in the host itself, else the set may belong to the footing below or the slab beside it.</summary>
        /// <param name="own">Bars that lie in the host.</param>
        /// <param name="corner">Bars that lie only in the concrete that touches it.</param>
        public static LodAnswer OfSet(int own, int corner) => own > 0 ? LodAnswer.Yes : corner == 1 ? LodAnswer.Unknown : LodAnswer.No;

        /// <param name="bar">Its centre line as straight pieces.</param>
        /// <param name="body">The closed surface of a member or host.</param>
        /// <param name="near">What a bar can be anchored in: concrete, and masonry too.</param>
        public static BarCourse Follow(IReadOnlyList<P3> bar, TriMesh body, IReadOnlyCollection<Neighbour> near)
        {
            var course = new BarCourse();
            if (!(body.Around is { } box))
            {
                return course;
            }

            var whole = Box.Around(bar)?.Grown(Dot) ?? box;
            var boxes = body.Boxes();
            var close = Enumerable.Range(0, body.Count).Where(i => boxes[i].Overlaps(whole)).ToList(); // once for the bar, not for each of its bends
            bool? isInside = null; // of the last piece: it goes on over a bend, so a host with thousands of triangles is not asked again for each of them
            for (var i = 1; i < bar.Count; i++)
            {
                var pieces = Cut(bar[i - 1], bar[i], new[] { (box, body, (IReadOnlyList<int>?)close) }, out var startsOnIt, out var endsOnIt);
                for (var k = 0; k < pieces.Count; k++)
                {
                    var (a, b) = pieces[k];
                    var isIn = k == 0 && !startsOnIt && isInside is { } known ? known : IsIn((a + b) * 0.5, box, body);
                    isInside = k == pieces.Count - 1 && endsOnIt ? null : isIn;
                    if (isIn)
                    {
                        course.Inside += a.DistanceTo(b);
                        continue;
                    }

                    var beside = near.Where(n => n.Box.Touches(a, b)).ToList();
                    foreach (var (c, d) in Cut(a, b, beside.Select(n => (n.Box, n.Mesh, (IReadOnlyList<int>?)null)), out _, out _))
                    {
                        Outside(course, c, d, beside);
                    }
                }
            }

            return course;
        }

        private static void Outside(BarCourse course, P3 a, P3 b, List<Neighbour> close)
        {
            var (middle, length) = ((a + b) * 0.5, a.DistanceTo(b));
            if (close.FirstOrDefault(n => IsIn(middle, n.Box, n.Mesh)) is { } by)
            {
                course.Into[by] = (course.Into.TryGetValue(by, out var before) ? before : 0) + length;
            }
            else if (close.FirstOrDefault(n => (n.Mesh.Count == 0 || n.Mesh.IsPartial) && n.Box.Contains(middle)) is { } bare)
            {
                course.Unclear ??= bare.Id;
            }
            else
            {
                course.AirAt = course.InAir > 0 ? course.AirAt : middle;
                course.InAir += length;
            }
        }

        private static bool IsIn(P3 p, Box box, TriMesh mesh) => box.Contains(p) && mesh.Contains(p);

        /// <summary>The pieces between the places where a line meets one of the surfaces: each lies wholly inside or wholly outside of all of them.</summary>
        /// <param name="startsOnIt">The line begins on a surface, so what was before it says nothing about it.</param>
        private static List<(P3 From, P3 To)> Cut(P3 from, P3 to, IEnumerable<(Box Box, TriMesh Mesh, IReadOnlyList<int>? Only)> bodies, out bool startsOnIt, out bool endsOnIt)
        {
            var way = to - from;
            var (length, around) = (way.Length, Box.Around(new[] { from, to })!.Value.Grown(Dot));
            var cuts = new List<double> { 0, 1 };
            (startsOnIt, endsOnIt) = (false, false);
            foreach (var (_, mesh, only) in bodies.Where(b => b.Box.Touches(from, to)))
            {
                var boxes = mesh.Boxes();
                for (var k = 0; k < (only?.Count ?? mesh.Count); k++)
                {
                    var i = only?[k] ?? k;
                    if (!boxes[i].Overlaps(around))
                    {
                        continue;
                    }

                    var (a, b, c) = mesh.Triangle(i);
                    if (MeshGap.Pierce(from, way, a, b, c) is { } at)
                    {
                        startsOnIt |= Math.Abs(at) * length < Dot;
                        endsOnIt |= Math.Abs(1 - at) * length < Dot;
                        if (at > 0 && at < 1)
                        {
                            cuts.Add(at);
                        }
                    }
                }
            }

            cuts.Sort();
            var pieces = new List<(P3 From, P3 To)>();
            for (var i = 1; i < cuts.Count; i++)
            {
                if ((cuts[i] - cuts[i - 1]) * length > Dot)
                {
                    pieces.Add((from + (way * cuts[i - 1]), from + (way * cuts[i])));
                }
            }

            return pieces;
        }
    }
}
