namespace RevitAgent.Contracts.Bridge
{
    using System;
    using System.Collections.Generic;
    using System.Linq;

    /// <summary>
    /// Plane geometry of what a call asks for, to compare it with what Revit made. Points are { x, y } or { x, y, z } in feet; only x and y
    /// count here. Compiled into the Bridge as linked source; plain C# for net48 and net8+.
    /// </summary>
    internal static class PlanGeometry
    {
        private const double Smallest = 1e-9;

        /// <summary>The enclosed area, positive for a counter-clockwise outline.</summary>
        public static double SignedArea(IReadOnlyList<double[]> loop) =>
            loop.Select((p, i) => (A: p, B: loop[(i + 1) % loop.Count])).Sum(e => ((e.A[0] - loop[0][0]) * (e.B[1] - loop[0][1])) - ((e.B[0] - loop[0][0]) * (e.A[1] - loop[0][1]))) / 2;

        /// <summary>The area of an outline (the first loop) without its holes (the others).</summary>
        public static double Area(IReadOnlyList<IReadOnlyList<double[]>> loops) =>
            loops.Select((l, i) => Math.Abs(SignedArea(l)) * (i == 0 ? 1 : -1)).Sum();

        public static double Perimeter(IReadOnlyList<IReadOnlyList<double[]>> loops) =>
            loops.Sum(l => l.Select((p, i) => Distance(p, l[(i + 1) % l.Count])).Sum());

        /// <summary>The lowest and the highest x and y.</summary>
        public static (double[] Low, double[] High) Extents(IEnumerable<double[]> points)
        {
            var all = points.ToList();
            return (new[] { all.Min(p => p[0]), all.Min(p => p[1]) }, new[] { all.Max(p => p[0]), all.Max(p => p[1]) });
        }

        public static double Distance(double[] a, double[] b) => Math.Sqrt(((a[0] - b[0]) * (a[0] - b[0])) + ((a[1] - b[1]) * (a[1] - b[1])));

        /// <summary>Whether a point lies inside a closed outline.</summary>
        public static bool Contains(IReadOnlyList<double[]> loop, double[] p)
        {
            var inside = false;
            for (var i = 0; i < loop.Count; i++)
            {
                var (a, b) = (loop[i], loop[(i + 1) % loop.Count]);
                if (a[1] > p[1] != b[1] > p[1] && p[0] < a[0] + ((b[0] - a[0]) * (p[1] - a[1]) / (b[1] - a[1])))
                {
                    inside = !inside;
                }
            }

            return inside;
        }

        /// <summary>The part of the line from a to b, in shares of it from 0 to 1, that lies in an upright rectangle; null when none does.</summary>
        public static (double From, double To)? Inside(double[] a, double[] b, double[] low, double[] high)
        {
            var (from, to) = (0.0, 1.0);
            for (var i = 0; i < 2; i++)
            {
                var way = b[i] - a[i];
                if (Math.Abs(way) < 1e-9)
                {
                    if (a[i] < low[i] || a[i] > high[i])
                    {
                        return null;
                    }

                    continue;
                }

                var (p, q) = ((low[i] - a[i]) / way, (high[i] - a[i]) / way);
                (from, to) = (Math.Max(from, Math.Min(p, q)), Math.Min(to, Math.Max(p, q)));
            }

            return from <= to ? (from, to) : ((double, double)?)null;
        }

        /// <summary>The direction from a to b in degrees, counter-clockwise from +x; null when the points are one above the other.</summary>
        public static double? Heading(double[] a, double[] b) => Distance(a, b) < 1e-6 ? (double?)null : Heading(new[] { b[0] - a[0], b[1] - a[1] });

        public static double Heading(double[] direction) => Math.Atan2(direction[1], direction[0]) * 180 / Math.PI;

        /// <summary>How far <paramref name="p"/> lies along the line that starts at <paramref name="a"/> and runs in <paramref name="direction"/> (any length).</summary>
        public static double Along(double[] p, double[] a, double[] direction)
        {
            var length = Math.Sqrt((direction[0] * direction[0]) + (direction[1] * direction[1]));
            return length < Smallest ? 0 : (((p[0] - a[0]) * direction[0]) + ((p[1] - a[1]) * direction[1])) / length;
        }

        /// <summary><paramref name="p"/> turned counter-clockwise around <paramref name="center"/>; its z stays.</summary>
        public static double[] Turned(double[] p, double[] center, double degrees)
        {
            var (sin, cos) = (Math.Sin(degrees * Math.PI / 180), Math.Cos(degrees * Math.PI / 180));
            var (x, y) = (p[0] - center[0], p[1] - center[1]);
            var turned = (double[])p.Clone();
            turned[0] = center[0] + (x * cos) - (y * sin);
            turned[1] = center[1] + (x * sin) + (y * cos);
            return turned;
        }

        /// <summary>
        /// A route moved sideways by <paramref name="left"/> (to the right when negative), with its corners cut to fit, so that neighbours
        /// still meet. A route that ends where it starts stays closed. FormatException when a part is too short to be moved so far.
        /// </summary>
        public static List<double[]> Shifted(IReadOnlyList<double[]> route, double left)
        {
            if (Math.Abs(left) < Smallest)
            {
                return route.ToList();
            }

            var parts = route.Count - 1;
            var closed = parts > 2 && Distance(route[0], route[parts]) < Comparison.LengthTolerance;
            double[] Left(int part)
            {
                var (a, b) = (route[part], route[part + 1]);
                var length = Distance(a, b);
                return new[] { -(b[1] - a[1]) / length, (b[0] - a[0]) / length };
            }

            var moved = new List<double[]>();
            for (var i = 0; i <= parts; i++)
            {
                var before = Left(i > 0 ? i - 1 : closed ? parts - 1 : 0);
                var after = Left(i < parts ? i : closed ? 0 : parts - 1);
                var bend = 1 + (before[0] * after[0]) + (before[1] * after[1]);
                if (bend < 0.01)
                {
                    throw new FormatException("points[" + i + "] turns back, so the line of the wall cannot be moved to its side there");
                }

                var p = (double[])route[i].Clone();
                p[0] += (before[0] + after[0]) * left / bend;
                p[1] += (before[1] + after[1]) * left / bend;
                moved.Add(p);
            }

            for (var i = 0; i < parts; i++)
            {
                var (was, now) = (route[i + 1], moved[i + 1]);
                if (((was[0] - route[i][0]) * (now[0] - moved[i][0])) + ((was[1] - route[i][1]) * (now[1] - moved[i][1])) <= 0)
                {
                    throw new FormatException("the part from points[" + i + "] to points[" + (i + 1) + "] is shorter than the wall is thick");
                }
            }

            return moved;
        }
    }

    /// <summary>
    /// The line of a wall that the points of a caller follow, and where the middle of the wall lies then. The order of
    /// <see cref="Names"/> is that of Revit's WallLocationLine, so the index is the value of its parameter Location Line.
    /// </summary>
    internal static class WallLine
    {
        public const string Center = "center";

        public static readonly string[] Names = EditVocabulary.LocationLines;

        /// <summary>How deep the line lies behind the outer face of a wall with these layers outside the core, in it and inside of it.</summary>
        public static double Depth(string name, double outer, double core, double inner)
        {
            switch (name)
            {
                case "core_center": return outer + (core / 2);
                case "exterior": return 0;
                case "interior": return outer + core + inner;
                case "core_exterior": return outer;
                case "core_interior": return outer + core;
                default: return (outer + core + inner) / 2;
            }
        }

        /// <summary>How far the middle of the wall lies to the left of the line; the outer side is on the left, with <paramref name="flip"/> on the right.</summary>
        public static double CenterToLeft(string name, double outer, double core, double inner, bool flip) =>
            (Depth(name, outer, core, inner) - ((outer + core + inner) / 2)) * (flip ? -1 : 1);
    }
}
