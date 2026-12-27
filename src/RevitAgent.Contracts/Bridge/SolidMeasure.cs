namespace RevitAgent.Contracts.Bridge
{
    using System;
    using System.Collections.Generic;
    using System.Linq;

    /// <summary>
    /// How large the parts of a solid are together, from what the caller wrote, to compare it with the element Revit keeps.
    /// Compiled into the Bridge as linked source; plain C# for net48 and net8+.
    /// </summary>
    internal static class SolidMeasure
    {
        /// <summary>The sum of the volumes in cubic feet (parts that overlap count twice, as in Revit); null when one is made of flat faces instead of its real surface.</summary>
        public static double? Volume(IReadOnlyList<SolidPart> parts) => parts.Any(p => p.Axis < 0) ? (double?)null : parts.Sum(Volume);

        /// <summary>The share of the volume that may differ: a sphere can be made of flat faces when Revit refuses the round one.</summary>
        public static double Tolerance(IReadOnlyList<SolidPart> parts) => parts.Any(p => p.Shape == SolidPart.Sphere) ? 0.05 : 0.005;

        /// <summary>
        /// The lowest and highest x, y and z of parts with flat sides around the point <paramref name="at"/>, when the item is turned by
        /// <paramref name="turn"/> degrees; null with a round part, whose box in Revit can be larger than its shape.
        /// </summary>
        public static (double[] Low, double[] High)? Extents(IReadOnlyList<SolidPart> parts, double[] at, double turn)
        {
            if (parts.Any(p => p.Outline == null))
            {
                return null;
            }

            var corners = parts.SelectMany(p => Corners(p, at, turn)).ToList();
            double[] Each(Func<IEnumerable<double>, double> pick) => Enumerable.Range(0, 3).Select(i => pick(corners.Select(c => c[i]))).ToArray();
            return (Each(v => v.Min()), Each(v => v.Max()));
        }

        private static IEnumerable<double[]> Corners(SolidPart part, double[] at, double turn)
        {
            var middle = part.Middle(turn);
            var (x, y, z) = (part.Direction(0, turn), part.Direction(1, turn), part.Direction(2, turn));
            return from p in part.Outline!
                   from half in new[] { -part.Size[2] / 2, part.Size[2] / 2 }
                   select Enumerable.Range(0, 3).Select(i => at[i] + middle[i] + (p[0] * x[i]) + (p[1] * y[i]) + (half * z[i])).ToArray();
        }

        private static double Volume(SolidPart part)
        {
            var size = part.Size;
            switch (part.Shape)
            {
                case SolidPart.Cylinder: return Math.PI / 4 * size[0] * size[1] * size[2];
                case SolidPart.Sphere: return Math.PI / 6 * size[0] * size[1] * size[2];
                case SolidPart.Cone: return Math.PI / 3 * size[part.Axis] * ((part.Radius * part.Radius) + (part.Radius * part.TopRadius) + (part.TopRadius * part.TopRadius));
                default: return Math.Abs(PlanGeometry.SignedArea(part.Outline!)) * size[2];
            }
        }
    }
}
