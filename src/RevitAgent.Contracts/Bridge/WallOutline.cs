namespace RevitAgent.Contracts.Bridge
{
    using System;
    using System.Collections.Generic;
    using System.Linq;

    /// <summary>
    /// One wall given by the corners of its face in order (kind "wall" of model_create_elements with points of different z, for a gable):
    /// the vertical plane through them and which side of it is outside. Lengths are feet, points { x, y, z }. Without Revit, so that it
    /// can be tested; linked as source into the Bridge. Plain C# for net48 and net8+.
    /// </summary>
    public sealed class WallOutline
    {
        private const double SameHeight = 1 / 304.8; // 1 mm, as for the points of a route
        private const double InPlane = 2 / 304.8; // corners rounded to whole millimetres are up to 1.4 mm beside their plane

        /// <param name="points">The corners; a last one that repeats the first is left out.</param>
        public WallOutline(IReadOnlyList<double[]> points)
        {
            var corners = points.Where((p, i) => i == 0 || i < points.Count - 1 || Length(p[0] - points[0][0], p[1] - points[0][1], p[2] - points[0][2]) > SameHeight).ToList();
            var start = corners[0];
            var ways = corners.Select(p => Length(p[0] - start[0], p[1] - start[1])).ToList();

            // The corner farthest from the first gives the most exact direction, whatever the first edge looks like.
            Far = ways.IndexOf(ways.Max());
            var (x, y) = ways[Far] > 0 ? ((corners[Far][0] - start[0]) / ways[Far], (corners[Far][1] - start[1]) / ways[Far]) : (1.0, 0.0);
            Face = corners.Select(p => new[] { ((p[0] - start[0]) * x) + ((p[1] - start[1]) * y), p[2] }).ToList();
            Corners = Face.Select(p => new[] { start[0] + (p[0] * x), start[1] + (p[0] * y), p[1] }).ToList();
            var beside = corners.Select((p, i) => Length(p[0] - Corners[i][0], p[1] - Corners[i][1])).ToList();
            Distance = beside.Max();
            Off = Distance > InPlane ? beside.IndexOf(Distance) : -1;

            // Counter-clockwise with z up means that the base, below the rest of the face, runs in the direction (x, y).
            var side = Area(Face) < 0 ? -1 : 1;
            Way = new[] { x, y };
            Outside = new[] { -y * side, x * side, 0 };
        }

        /// <summary>The corners, moved by up to 2 mm into one vertical plane.</summary>
        public List<double[]> Corners { get; }

        /// <summary>The same corners in that plane: { distance along the wall from the first one, z }.</summary>
        public List<double[]> Face { get; }

        /// <summary>The direction along the wall in which <see cref="Face"/> counts, { x, y } of length 1.</summary>
        public double[] Way { get; }

        /// <summary>Horizontal, of length 1: to the left of the base of the face when one walks along it in the order of the corners.</summary>
        public double[] Outside { get; }

        /// <summary>The corner that gives the plane its direction from the first one.</summary>
        public int Far { get; }

        /// <summary>The corner farthest from the plane when that is too far for a wall, else -1.</summary>
        public int Off { get; }

        /// <summary>How far the farthest corner is beside the plane.</summary>
        public double Distance { get; }

        /// <summary>A point { x, y, z } beside the corners in <see cref="Face"/>.</summary>
        public double[] On(double[] p) => new[] { ((p[0] - Corners[0][0]) * Way[0]) + ((p[1] - Corners[0][1]) * Way[1]), p[2] };

        /// <summary>True when the points can only be the corners of a face: the walls of a route stand on one height.</summary>
        public static bool IsOne(IReadOnlyList<double[]> points) => points.Count > 2 && points.Any(p => Math.Abs(p[2] - points[0][2]) > SameHeight);

        private static double Area(List<double[]> face) => face.Select((p, i) => Cross(p, face[(i + 1) % face.Count])).Sum() / 2;

        private static double Cross(double[] a, double[] b) => (a[0] * b[1]) - (a[1] * b[0]);

        private static double Length(double x, double y, double z = 0) => Math.Sqrt((x * x) + (y * y) + (z * z));
    }
}
