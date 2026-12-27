namespace RevitAgent.Contracts.Bridge.AlongRuns
{
    using System;
    using System.Collections.Generic;
    using System.Linq;
    using RevitAgent.Contracts.Bridge.Checks;

    /// <summary>The surface of the ground (a toposolid or a topography surface) as triangles. Feet.</summary>
    public sealed class GroundSurface
    {
        /// <summary>As far as this beside its edge the ground still says how high it is: paths and terraces are cut out of it.</summary>
        public const double Near = 10 / 0.3048;

        private const double Same = 1 / 304.8;

        private readonly TriMesh _mesh;

        /// <param name="name">For an answer: its id, with the link it is in.</param>
        public GroundSurface(string name, TriMesh mesh) =>
            (Name, _mesh, Top) = (name, mesh, Enumerable.Range(0, mesh.Count).Select(i => mesh.Boxes()[i].Max.Z).DefaultIfEmpty(double.MinValue).Max());

        public string Name { get; }

        /// <summary>Its highest point: what is above that lies in no ground, without a further look.</summary>
        public double Top { get; }

        /// <summary>The highest point of the ground on the vertical through <paramref name="p"/>; null beside it.</summary>
        public double? At(P3 p)
        {
            double? highest = null;
            for (var i = 0; i < _mesh.Count; i++)
            {
                var box = _mesh.Boxes()[i];
                if (p.X < box.Min.X || p.X > box.Max.X || p.Y < box.Min.Y || p.Y > box.Max.Y || box.Max.Z <= highest)
                {
                    continue;
                }

                var (a, b, c) = _mesh.Triangle(i);
                if (MeshGap.Pierce(new P3(p.X, p.Y, 0), new P3(0, 0, 1), a, b, c) is { } z && !(z <= highest))
                {
                    highest = z;
                }
            }

            return highest;
        }

        /// <summary>The height of the ground at its nearest edge, seen from above, and how far away that is; null when it is farther than <see cref="Near"/>.</summary>
        public (double Z, double Away)? Beside(P3 p)
        {
            (double Z, double Away)? best = null;
            var flat = new P3(p.X, p.Y, 0);
            for (var i = 0; i < _mesh.Count; i++)
            {
                var box = _mesh.Boxes()[i];
                var (dx, dy) = (Math.Max(0, Math.Max(box.Min.X - p.X, p.X - box.Max.X)), Math.Max(0, Math.Max(box.Min.Y - p.Y, p.Y - box.Max.Y)));
                if (Math.Sqrt((dx * dx) + (dy * dy)) > (best?.Away ?? Near) + Same)
                {
                    continue;
                }

                var (a, b, c) = _mesh.Triangle(i);
                foreach (var (from, to) in new[] { (a, b), (b, c), (c, a) })
                {
                    var (away, _, at) = Lines.ToPiece(flat, new P3(from.X, from.Y, 0), new P3(to.X, to.Y, 0));
                    var length = new P3(to.X - from.X, to.Y - from.Y, 0).Length;
                    var z = length < 1e-9 ? Math.Max(from.Z, to.Z) : from.Z + ((to.Z - from.Z) * at / length); // an upright edge counts with its top
                    if (away <= Near && (best == null || away < best.Value.Away - Same || (away < best.Value.Away + Same && z > best.Value.Z)))
                    {
                        best = (z, away);
                    }
                }
            }

            return best;
        }
    }

    /// <summary>A part of a line that needs no hanger, with the reason.</summary>
    public sealed class BarePart
    {
        public BarePart(double from, double to, string why, bool ground) => (From, To, Why, Ground) = (from, to, why, ground);

        public double From { get; }

        public double To { get; }

        public string Why { get; }

        /// <summary>It lies in the ground; else in a floor.</summary>
        public bool Ground { get; }
    }

    /// <summary>
    /// Finds the runs that lie in the ground. Only what has no floor below it can: a basement lies below the ground as well, but it has a floor.
    /// </summary>
    public static class Buried
    {
        private const double Step = 100 / 304.8;

        /// <summary>The ground that covers a run at <paramref name="p"/> and how far above its axis the ground ends; null when the run is not in the ground.</summary>
        /// <param name="half">From the axis of the run up to its outside.</param>
        /// <param name="floorBelow">A floor or a foundation slab lies anywhere below the place.</param>
        public static (GroundSurface Ground, double Depth, bool Beside)? At(P3 p, double half, bool floorBelow, IReadOnlyList<GroundSurface> grounds)
        {
            if (floorBelow || grounds.Count == 0)
            {
                return null;
            }

            var here = grounds.Select(g => (Ground: g, Z: g.At(p))).Where(g => g.Z != null).OrderByDescending(g => g.Z).FirstOrDefault();
            if (here.Ground != null)
            {
                return here.Z > p.Z + half ? (here.Ground, here.Z!.Value - p.Z, false) : ((GroundSurface Ground, double Depth, bool Beside)?)null; // below it: the run hangs over the ground
            }

            // Under a path or a terrace, which the ground leaves free: what lies beside it says how high it is.
            var near = grounds.Select(g => (Ground: g, Edge: g.Beside(p))).Where(g => g.Edge != null).OrderBy(g => g.Edge!.Value.Away).FirstOrDefault();
            return near.Ground != null && near.Edge!.Value.Z > p.Z + half ? (near.Ground, near.Edge.Value.Z - p.Z, true) : ((GroundSurface Ground, double Depth, bool Beside)?)null;
        }

        /// <summary>The parts of a line that lie in the ground, ascending.</summary>
        /// <param name="half">From the axis up to the outside of the run.</param>
        public static List<BarePart> Along(HangerLine line, double half, Func<P3, bool> floorBelow, IReadOnlyList<GroundSurface> grounds, CheckUnit unit)
        {
            var parts = new List<BarePart>();
            if (grounds.Count == 0)
            {
                return parts;
            }

            var count = Math.Max(1, (int)Math.Ceiling(line.Length / Step));
            var step = line.Length / count;
            Part? open = null;
            for (var i = 0; i < count; i++)
            {
                var p = line.Point((i + 0.5) * step);
                var found = grounds.Any(g => g.Top > p.Z + half) ? At(p, half, floorBelow(p), grounds) : null;
                if (open != null && (found == null || open.Ground != found.Value.Ground || open.Beside != found.Value.Beside))
                {
                    parts.Add(open.Told(unit));
                    open = null;
                }

                if (found is { } f)
                {
                    open ??= new Part(i * step, f.Ground, f.Beside);
                    (open.To, open.Depth) = ((i + 1) * step, Math.Max(open.Depth, f.Depth));
                }
            }

            if (open != null)
            {
                parts.Add(open.Told(unit));
            }

            return parts;
        }

        private sealed class Part
        {
            private readonly double _from;

            public Part(double from, GroundSurface ground, bool beside) => (_from, Ground, Beside) = (from, ground, beside);

            public GroundSurface Ground { get; }

            public bool Beside { get; }

            public double To { get; set; }

            public double Depth { get; set; }

            public BarePart Told(CheckUnit unit) => new BarePart(
                _from, To, "in the ground: no floor is below it and the ground " + Ground.Name + (Beside ? " beside it" : string.Empty) + " ends " + unit.Text(Depth) + " above its axis", true);
        }
    }
}
