namespace RevitAgent.Bridge.Tools
{
    using System;
    using System.Collections.Generic;
    using System.Linq;
    using Autodesk.Revit.DB;
    using RevitAgent.Bridge.Tools.Checks;
    using RevitAgent.Contracts.Bridge.Checks;

    /// <summary>One face of a host, with the outline of a flat one: most faces of a slab with many holes are not opposite a point, and that is told without Revit.</summary>
    internal sealed class HostSide
    {
        private readonly (P3 Origin, P3 Normal, P3 X, P3 Y, (double X, double Y) Min, (double X, double Y) Max)? _plane;

        public HostSide(Face face)
        {
            Face = face;
            if (face is PlanarFace flat)
            {
                var outline = flat.GetBoundingBox();
                _plane = (ModelSource.Of(flat.Origin), ModelSource.Of(flat.FaceNormal), ModelSource.Of(flat.XVector), ModelSource.Of(flat.YVector), (outline.Min.U, outline.Min.V), (outline.Max.U, outline.Max.V));
            }
        }

        public Face Face { get; }

        /// <summary>The nearest points on the face, all of them; null when one point is not opposite the face.</summary>
        public List<IntersectionResult>? Hits(List<XYZ> points)
        {
            if (_plane is { } p && points.Any(x => FaceNear.OnPlane(ModelSource.Of(x), p.Origin, p.Normal, p.X, p.Y, p.Min, p.Max) == null))
            {
                return null;
            }

            var hits = points.Select(Face.Project).ToList();
            return hits.Contains(null!) ? null : hits;
        }
    }

    /// <summary>
    /// The faces of walls, floors, ceilings and roofs, read once per element: a slab with many openings has thousands. A check and a call that creates
    /// keep them for all their items. The faces of a host are read again when it is another one than before: its box, its area or its volume has
    /// changed, as a hole, a cut or a new wall beside it does.
    /// </summary>
    internal sealed class HostFaces
    {
        private static readonly BuiltInParameter[] Measures = { BuiltInParameter.HOST_AREA_COMPUTED, BuiltInParameter.HOST_VOLUME_COMPUTED };

        private readonly Dictionary<ElementId, (HostStamp Stamp, List<HostSide> Sides)> _known = new Dictionary<ElementId, (HostStamp Stamp, List<HostSide> Sides)>();

        private readonly HashSet<ElementId> _kept = new HashSet<ElementId>();

        /// <summary>The faces a family can stand on. The model is regenerated, or nothing has changed it.</summary>
        public List<HostSide> Of(Element host)
        {
            var stamp = StampOf(host);
            if (_known.TryGetValue(host.Id, out var known) && known.Stamp.IsSame(stamp) && IsAlive(known.Sides[0].Face))
            {
                _kept.Add(host.Id);
                return known.Sides;
            }

            var geometry = host.get_Geometry(new Options { ComputeReferences = true }) ?? Enumerable.Empty<GeometryObject>();
            var sides = geometry.OfType<Solid>().SelectMany(s => s.Faces.Cast<Face>()).Where(f => f.Reference != null).Select(f => new HostSide(f)).ToList();
            _kept.Remove(host.Id);
            if (sides.Count > 0) // a wall that is not regenerated yet has none
            {
                _known[host.Id] = (stamp, sides);
            }

            return sides;
        }

        /// <summary>The last answer for this host was read for an earlier item.</summary>
        public bool IsKept(Element host) => _kept.Contains(host.Id);

        /// <summary>To call when a transaction ends: what was read in it is not good in the next one.</summary>
        public void Forget()
        {
            _known.Clear();
            _kept.Clear();
        }

        private static HostStamp StampOf(Element host)
        {
            var box = host.get_BoundingBox(null);
            return new HostStamp(new[] { box?.Min, box?.Max }.SelectMany(p => p == null ? new[] { double.NaN } : new[] { p.X, p.Y, p.Z }).Concat(Measures.Select(m => host.get_Parameter(m)?.AsDouble() ?? double.NaN)));
        }

        private static bool IsAlive(Face face)
        {
            try
            {
                return face.Reference != null;
            }
            catch (Autodesk.Revit.Exceptions.ApplicationException)
            {
                return false; // Revit has made new faces for the element
            }
        }
    }
}
