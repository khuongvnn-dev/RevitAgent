namespace RevitAgent.Contracts.Bridge.Checks
{
    using System;
    using System.Collections.Generic;
    using System.Linq;

    /// <summary>
    /// What stands around a run in one plane square to it: the edge of a hole in a wall, or a sleeve cut by that plane. The run is in the
    /// middle, at 0,0, with its width along x. Measures the free space around the run from geometry alone: families name their size
    /// parameters as they like, in any language.
    /// </summary>
    public sealed class Surround
    {
        private const int Rays = 24;
        private const double RoundEnough = 0.5 / 304.8; // a circle of straight pieces has its corners this close to the true circle
        private const double RoundEnoughPart = 0.03; // of the radius: 0.5 mm would make a circle of an oval of 10 x 11 mm

        private readonly List<Edge> _edges;
        private readonly double[] _free = new double[Rays]; // from the middle to the first edge, in each direction
        private readonly (double X, double Y, double Radius)? _circle;

        private Surround(List<Edge> edges)
        {
            _edges = edges = WithoutMiddles(edges);
            var first = new HashSet<int>();
            for (var i = 0; i < Rays; i++)
            {
                var angle = 2 * Math.PI * i / Rays;
                _free[i] = Reach(0, 0, Math.Cos(angle), Math.Sin(angle), out var edge);
                if (edge >= 0)
                {
                    first.Add(edge);
                }
            }

            Encloses = _free.All(f => f < double.MaxValue);
            _circle = Encloses ? CircleOf(first.SelectMany(i => new[] { (edges[i].Ax, edges[i].Ay), (edges[i].Bx, edges[i].By) }).ToList()) : null;
        }

        /// <summary>Something stands on every side of the axis of the run.</summary>
        public bool Encloses { get; }

        /// <summary>The free opening is a circle.</summary>
        public bool Round => _circle != null;

        /// <summary>The free width of the opening through the axis; the diameter of a round one.</summary>
        public double Width => _circle is { } c ? 2 * c.Radius : _free[0] + _free[Rays / 2];

        public double Height => _circle is { } c ? 2 * c.Radius : _free[Rays / 4] + _free[Rays * 3 / 4];

        /// <summary>The middle of the opening as seen along the run, whose axis is at 0,0.</summary>
        public (double X, double Y) Middle => _circle is { } c ? (c.X, c.Y) : ((_free[0] - _free[Rays / 2]) / 2, (_free[Rays / 4] - _free[Rays * 3 / 4]) / 2);

        /// <summary>The edge of a hole, seen along the run.</summary>
        public static Surround OfLoop(IReadOnlyList<P3> loop, RunBody run) =>
            new Surround(Enumerable.Range(0, loop.Count).Select(i => Flat(run, loop[i], loop[(i + 1) % loop.Count])).ToList());

        /// <summary>A body cut square to the run at <paramref name="at"/>, a point of its axis.</summary>
        public static Surround OfMesh(TriMesh mesh, RunBody run, P3 at) =>
            new Surround(mesh.Cut(at, run.Along).Select(c => Flat(run, c.From, c.To)).ToList());

        /// <summary>The smallest free distance between the outside of the run and what surrounds it; below 0 the run does not fit. Null when it is not enclosed.</summary>
        public double? Clearance(RunBody run)
        {
            if (!Encloses)
            {
                return null;
            }

            var (w, h) = (run.Width / 2, run.Height / 2);
            var corners = new[] { (X: w, Y: h), (X: -w, Y: h), (X: -w, Y: -h), (X: w, Y: -h) };
            if (_circle is { } c)
            {
                return c.Radius - (run.Round
                    ? Math.Sqrt((c.X * c.X) + (c.Y * c.Y)) + w
                    : corners.Max(p => Math.Sqrt(((p.X - c.X) * (p.X - c.X)) + ((p.Y - c.Y) * (p.Y - c.Y)))));
            }

            if (run.Round)
            {
                return _edges.Min(e => e.DistanceTo(0, 0)) - w;
            }

            // A rectangle: how far it sticks out, or the free distance when it fits.
            const int Steps = 8;
            var out_ = 0.0;
            for (var side = 0; side < 4; side++)
            {
                var (a, b) = (corners[side], corners[(side + 1) % 4]);
                for (var i = 0; i < Steps; i++)
                {
                    var (x, y) = (a.X + ((b.X - a.X) * i / Steps), a.Y + ((b.Y - a.Y) * i / Steps));
                    var far = Math.Sqrt((x * x) + (y * y));
                    if (Reach(0, 0, x / far, y / far, out _) < far)
                    {
                        out_ = Math.Max(out_, _edges.Min(e => e.DistanceTo(x, y)));
                    }
                }
            }

            return out_ > 0 ? -out_ : _edges.Min(e => corners.Select((a, i) => e.DistanceTo(new Edge(a.X, a.Y, corners[(i + 1) % 4].X, corners[(i + 1) % 4].Y))).Min());
        }

        private static Edge Flat(RunBody run, P3 a, P3 b) =>
            new Edge((a - run.From).Dot(run.Across), (a - run.From).Dot(run.Up), (b - run.From).Dot(run.Across), (b - run.From).Dot(run.Up));

        /// <summary>
        /// Puts edges together that go straight on. A mesh cuts the flat sides of a round sleeve into two triangles each, and the point
        /// between them does not lie on the circle.
        /// </summary>
        private static List<Edge> WithoutMiddles(List<Edge> edges)
        {
            const double Same = 1e-6;
            var result = new List<Edge>(edges.Where(e => e.Length > Same));
            for (var i = 0; i < result.Count; i++)
            {
                for (var j = i + 1; j < result.Count; j++)
                {
                    if (result[i].GoesOnIn(result[j], Same) is { } longer)
                    {
                        result[i] = longer;
                        result.RemoveAt(j);
                        j = i; // the longer edge may go on in one that was looked at before
                    }
                }
            }

            return result;
        }

        /// <summary>How far one sees from a point in a direction; MaxValue when nothing is there.</summary>
        private double Reach(double x, double y, double dx, double dy, out int edge)
        {
            var best = double.MaxValue;
            edge = -1;
            for (var i = 0; i < _edges.Count; i++)
            {
                var e = _edges[i];
                var (ex, ey) = (e.Bx - e.Ax, e.By - e.Ay);
                var det = (dx * ey) - (dy * ex);
                if (Math.Abs(det) < 1e-15)
                {
                    continue;
                }

                var (px, py) = (e.Ax - x, e.Ay - y);
                var t = ((px * ey) - (py * ex)) / det;
                var u = ((px * dy) - (py * dx)) / det;
                if (t >= 0 && u >= -1e-9 && u <= 1 + 1e-9 && t < best)
                {
                    best = t;
                    edge = i;
                }
            }

            return best;
        }

        /// <summary>The circle through all points (least squares), or null when they do not lie on one.</summary>
        private static (double X, double Y, double Radius)? CircleOf(List<(double X, double Y)> points)
        {
            if (points.Count < 12)
            {
                return null; // the corners of a rectangle lie on a circle too
            }

            var (mx, my) = (points.Average(p => p.X), points.Average(p => p.Y));
            double uu = 0, uv = 0, vv = 0, uuu = 0, vvv = 0, uvv = 0, vuu = 0;
            foreach (var (x, y) in points)
            {
                var (u, v) = (x - mx, y - my);
                uu += u * u;
                uv += u * v;
                vv += v * v;
                uuu += u * u * u;
                vvv += v * v * v;
                uvv += u * v * v;
                vuu += v * u * u;
            }

            var det = (uu * vv) - (uv * uv);
            if (Math.Abs(det) < 1e-18)
            {
                return null;
            }

            var cu = (((uuu + uvv) / 2 * vv) - ((vvv + vuu) / 2 * uv)) / det;
            var cv = (((vvv + vuu) / 2 * uu) - ((uuu + uvv) / 2 * uv)) / det;
            var radius = Math.Sqrt((cu * cu) + (cv * cv) + ((uu + vv) / points.Count));
            return points.Select(p => (int)Math.Round(p.X * 1e4) + ":" + (int)Math.Round(p.Y * 1e4)).Distinct().Count() >= 10
                && points.All(p => Math.Abs(Math.Sqrt(((p.X - mx - cu) * (p.X - mx - cu)) + ((p.Y - my - cv) * (p.Y - my - cv))) - radius) < Math.Min(RoundEnough, radius * RoundEnoughPart))
                ? (mx + cu, my + cv, radius)
                : ((double X, double Y, double Radius)?)null;
        }

        private readonly struct Edge
        {
            public Edge(double ax, double ay, double bx, double by)
            {
                Ax = ax;
                Ay = ay;
                Bx = bx;
                By = by;
            }

            public double Ax { get; }

            public double Ay { get; }

            public double Bx { get; }

            public double By { get; }

            public double Length => Math.Sqrt(((Bx - Ax) * (Bx - Ax)) + ((By - Ay) * (By - Ay)));

            /// <summary>Both edges as one when they share an end and have the same direction.</summary>
            public Edge? GoesOnIn(Edge o, double same)
            {
                bool Is(double x, double y, double u, double v) => Math.Abs(x - u) < same && Math.Abs(y - v) < same;
                var turned = new Edge(Bx, By, Ax, Ay);
                var (first, second) = Is(Bx, By, o.Ax, o.Ay) ? (this, o)
                    : Is(Bx, By, o.Bx, o.By) ? (this, new Edge(o.Bx, o.By, o.Ax, o.Ay))
                    : Is(Ax, Ay, o.Ax, o.Ay) ? (turned, o)
                    : Is(Ax, Ay, o.Bx, o.By) ? (turned, new Edge(o.Bx, o.By, o.Ax, o.Ay))
                    : (default, default);
                if (first.Length == 0)
                {
                    return null;
                }

                var (ux, uy, vx, vy) = (first.Bx - first.Ax, first.By - first.Ay, second.Bx - second.Ax, second.By - second.Ay);
                return (ux * vx) + (uy * vy) > 0 && Math.Abs((ux * vy) - (uy * vx)) < 0.005 * first.Length * second.Length ? new Edge(first.Ax, first.Ay, second.Bx, second.By) : (Edge?)null;
            }

            public double DistanceTo(double x, double y) => Lines.ToPiece(new P3(x, y, 0), new P3(Ax, Ay, 0), new P3(Bx, By, 0)).Distance;

            public double DistanceTo(Edge o) => Lines.Nearest(new P3(Ax, Ay, 0), new P3(Bx, By, 0), new P3(o.Ax, o.Ay, 0), new P3(o.Bx, o.By, 0)).Distance;
        }
    }
}
