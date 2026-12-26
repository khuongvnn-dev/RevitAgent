namespace RevitAgent.Contracts.Bridge.Checks
{
    using System;
    using System.Collections.Generic;
    using System.Linq;

    /// <summary>
    /// A hole that touches the outline it lies in is no hole but a notch: this gives the outline without it. Points are { x, y } in feet.
    /// </summary>
    internal static class PlanNotch
    {
        private const double Near = 1 / 304.8; // what is this close is one point, or lies on the edge
        private const double Straight = 0.05 / 304.8;

        /// <returns>
        /// The loops that are left, outlines counter-clockwise and holes clockwise, the largest first: more than one outline when the hole cuts it
        /// in pieces, none when nothing is left. Null when a part of the hole lies outside: then it is a wrong hole and no notch.
        /// </returns>
        public static List<List<double[]>>? Cut(IReadOnlyList<double[]> outline, IReadOnlyList<double[]> hole)
        {
            var (a, b) = (CounterClockwise(outline), CounterClockwise(hole));
            var nodes = new List<double[]>();
            int Node(double[] p)
            {
                var known = nodes.FindIndex(n => PlanGeometry.Distance(n, p) < Near);
                if (known < 0)
                {
                    nodes.Add(new[] { p[0], p[1] });
                }

                return known < 0 ? nodes.Count - 1 : known;
            }

            foreach (var p in a.Concat(b))
            {
                Node(p);
            }

            foreach (var (from, to) in Edges(a))
            {
                foreach (var (start, end) in Edges(b))
                {
                    if (Crossing(from, to, start, end) is { } p)
                    {
                        Node(p);
                    }
                }
            }

            var (outer, inner) = (Pieces(a, nodes, Node), Pieces(b, nodes, Node));
            double[] Middle((int From, int To) e) => new[] { (nodes[e.From][0] + nodes[e.To][0]) / 2, (nodes[e.From][1] + nodes[e.To][1]) / 2 };
            var free = inner.Where(e => !outer.Contains(e) && !outer.Contains((e.To, e.From))).ToList();
            if (free.Any(e => !PlanGeometry.Contains(a, Middle(e))) || inner.Any(e => outer.Contains((e.To, e.From))))
            {
                return null;
            }

            // The outline where the hole does not run along it, and the rest of the hole backwards.
            var left = outer.Where(e => !inner.Contains(e)).Concat(free.Select(e => (From: e.To, To: e.From))).ToList();
            return Loops(left, nodes).Select(WithoutStraightCorners).Where(l => l.Count > 2).OrderByDescending(l => Math.Abs(PlanGeometry.SignedArea(l))).ToList();
        }

        private static List<double[]> CounterClockwise(IReadOnlyList<double[]> loop) => (PlanGeometry.SignedArea(loop) < 0 ? loop.Reverse() : loop).ToList();

        private static IEnumerable<(double[] From, double[] To)> Edges(IReadOnlyList<double[]> loop) => loop.Select((p, i) => (p, loop[(i + 1) % loop.Count]));

        private static double[]? Crossing(double[] a, double[] b, double[] c, double[] d)
        {
            var (x, y, u, v) = (b[0] - a[0], b[1] - a[1], d[0] - c[0], d[1] - c[1]);
            var turn = (x * v) - (y * u);
            if (Math.Abs(turn) < 1e-12)
            {
                return null;
            }

            var (s, t) = ((((c[0] - a[0]) * v) - ((c[1] - a[1]) * u)) / turn, (((c[0] - a[0]) * y) - ((c[1] - a[1]) * x)) / turn);
            return s > 0 && s < 1 && t > 0 && t < 1 ? new[] { a[0] + (s * x), a[1] + (s * y) } : null;
        }

        /// <summary>The edges of a loop, cut at every node that lies on them.</summary>
        private static HashSet<(int From, int To)> Pieces(IReadOnlyList<double[]> loop, List<double[]> nodes, Func<double[], int> node)
        {
            var pieces = new HashSet<(int, int)>();
            foreach (var (from, to) in Edges(loop))
            {
                var (first, last, length) = (node(from), node(to), PlanGeometry.Distance(from, to));
                var direction = new[] { to[0] - from[0], to[1] - from[1] };
                var on = Enumerable.Range(0, nodes.Count).Where(i => i != first && i != last).Select(i => (Node: i, At: PlanGeometry.Along(nodes[i], from, direction)))
                    .Where(n => n.At > 0 && n.At < length && PlanGeometry.Distance(nodes[n.Node], new[] { from[0] + (direction[0] * n.At / length), from[1] + (direction[1] * n.At / length) }) < Near)
                    .OrderBy(n => n.At).Select(n => n.Node).ToList();
                var all = new[] { first }.Concat(on).Concat(new[] { last }).ToList();
                pieces.UnionWith(all.Zip(all.Skip(1), (p, q) => (p, q)).Where(e => e.p != e.q));
            }

            return pieces;
        }

        private static IEnumerable<List<double[]>> Loops(List<(int From, int To)> edges, List<double[]> nodes)
        {
            while (edges.Count > 0)
            {
                var edge = edges[0];
                edges.RemoveAt(0);
                var (start, loop) = (edge.From, new List<double[]> { nodes[edge.From] });
                while (edge.To != start)
                {
                    // Where two parts of the outline meet in a point, the sharpest turn to the left stays in the same part.
                    var next = edges.Where(e => e.From == edge.To).OrderByDescending(e => Turn(nodes[edge.From], nodes[edge.To], nodes[e.To])).Take(1).ToList();
                    if (next.Count == 0)
                    {
                        break;
                    }

                    loop.Add(nodes[edge.To]);
                    edge = next[0];
                    edges.Remove(edge);
                }

                yield return loop;
            }
        }

        /// <summary>From -180 to 180 degrees, to the left above 0.</summary>
        private static double Turn(double[] a, double[] b, double[] c)
        {
            var (x, y, u, v) = (b[0] - a[0], b[1] - a[1], c[0] - b[0], c[1] - b[1]);
            return Math.Atan2((x * v) - (y * u), (x * u) + (y * v));
        }

        private static List<double[]> WithoutStraightCorners(List<double[]> loop)
        {
            bool IsCorner(int i)
            {
                var (before, at, after) = (loop[(i + loop.Count - 1) % loop.Count], loop[i], loop[(i + 1) % loop.Count]);
                var length = PlanGeometry.Distance(before, after);
                return length < Near || Math.Abs(((after[0] - before[0]) * (at[1] - before[1])) - ((after[1] - before[1]) * (at[0] - before[0]))) / length > Straight;
            }

            return loop.Where((_, i) => IsCorner(i)).ToList();
        }
    }
}
