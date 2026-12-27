namespace RevitAgent.Contracts.Bridge.Checks
{
    using System;
    using System.Collections.Generic;
    using System.Linq;

    /// <summary>A solid, or what two solids share, as clash_free measures it: points that hold all of it, and its flat faces. Lengths are feet.</summary>
    internal sealed class BodyShape
    {
        /// <summary>Two faces this near to each other are one.</summary>
        private const double Flush = 0.1 / 304.8;

        /// <summary>Directions that are parallel, as the part of 1 that is missing in their product.</summary>
        private const double Parallel = 1e-6;

        /// <summary>A body with more flat faces is a curved one of facets, and each way costs a look at every point.</summary>
        private const int MostWays = 200;

        private static readonly P3[] Axes = { new P3(1, 0, 0), new P3(0, 1, 0), new P3(0, 0, 1) };

        private readonly List<(P3 Normal, double At)> _faces;

        /// <param name="points">They hold all of it.</param>
        /// <param name="faces">The direction each flat face looks to, and a point on it.</param>
        public BodyShape(IReadOnlyCollection<P3> points, IEnumerable<(P3 Normal, P3 On)> faces)
        {
            Points = points;
            _faces = faces.Select(f => (Normal: f.Normal.Unit(), f.On)).Where(f => f.Normal.Length > 0.5).Select(f => (f.Normal, f.On.Dot(f.Normal))).Distinct().ToList();
        }

        public IReadOnlyCollection<P3> Points { get; }

        /// <summary>Along the axes of the model and square to its own flat faces.</summary>
        public IEnumerable<P3> Ways => WaysOf(_faces.Select(f => f.Normal));

        /// <summary>The axes of the model and the given directions, each of them and its opposite once.</summary>
        public static IEnumerable<P3> WaysOf(IEnumerable<P3> normals)
        {
            var known = new HashSet<(double X, double Y, double Z)>();
            return Axes.Concat(normals.Select(n => n.Unit()).Where(n => n.Length > 0.5)).Where(n =>
            {
                var (x, y, z) = (Math.Round(n.X, 4) + 0.0, Math.Round(n.Y, 4) + 0.0, Math.Round(n.Z, 4) + 0.0); // + 0.0: no minus zero
                return known.Add(x < 0 || (x == 0 && (y < 0 || (y == 0 && z < 0))) ? (0 - x, 0 - y, 0 - z) : (x, y, z));
            }).Take(MostWays);
        }

        public static double Across(IReadOnlyCollection<P3> points, P3 way) => points.Max(p => p.Dot(way)) - points.Min(p => p.Dot(way));

        public double Across(P3 way) => Across(Points, way);

        /// <summary>How far it reaches that way.</summary>
        public double Far(P3 way) => Points.Max(p => p.Dot(way));

        /// <summary>One of its flat faces looks that way and lies there.</summary>
        public bool HasFace(P3 way, double at) => _faces.Any(f => f.Normal.Dot(way) > 1 - Parallel && Math.Abs(f.At - at) <= Flush);
    }
}
