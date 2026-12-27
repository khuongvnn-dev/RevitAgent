namespace RevitAgent.Bridge.Tools
{
    using System.Collections.Generic;
    using System.Linq;
    using Autodesk.Revit.DB;

    /// <summary>
    /// The faces of walls, floors, ceilings and roofs, read once per element: a slab with many openings has thousands. They are good only until the
    /// model changes, because Revit then makes new ones. So a check keeps them for all its items, and a call that creates for one item.
    /// </summary>
    internal sealed class HostFaces
    {
        private readonly Dictionary<ElementId, List<Face>> _known = new Dictionary<ElementId, List<Face>>();

        /// <summary>The faces a family can stand on.</summary>
        public List<Face> Of(Element host)
        {
            if (!_known.TryGetValue(host.Id, out var faces))
            {
                var geometry = host.get_Geometry(new Options { ComputeReferences = true }) ?? Enumerable.Empty<GeometryObject>();
                _known[host.Id] = faces = geometry.OfType<Solid>().SelectMany(s => s.Faces.Cast<Face>()).Where(f => f.Reference != null).ToList();
            }

            return faces;
        }

        /// <summary>To call whenever the model was changed or regenerated.</summary>
        public void Forget() => _known.Clear();
    }
}
