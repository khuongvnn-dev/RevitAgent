namespace RevitAgent.Bridge.Tools
{
    using System.Collections.Generic;
    using System.Linq;
    using Autodesk.Revit.DB;
    using RevitAgent.Bridge.Tools.Checks;
    using RevitAgent.Contracts.Bridge.AlongRuns;
    using RevitAgent.Contracts.Bridge.Checks;
    using RevitException = Autodesk.Revit.Exceptions.ApplicationException;

    /// <summary>The ground around the runs of a scope and the floors below them, in the model and in links: what lies in the ground needs no hanger.</summary>
    internal sealed class HangerGround
    {
        private const double Deep = 30 / 0.3048; // an atrium has its floor far below

        private static readonly List<ElementId> FloorCategories =
            new[] { BuiltInCategory.OST_Floors, BuiltInCategory.OST_StructuralFoundation, BuiltInCategory.OST_BuildingPad }.Select(c => new ElementId(c)).ToList();

        private static readonly List<ElementId> GroundCategories = new[]
        {
            BuiltInCategory.OST_Topography,
#if REVIT2024_OR_GREATER
            BuiltInCategory.OST_Toposolid,
#endif
        }.Select(c => new ElementId(c)).ToList();

        private readonly List<GroundSurface> _grounds = new List<GroundSurface>();
        private readonly List<(ModelSource Source, Element Element, Box Box)> _floors = new List<(ModelSource Source, Element Element, Box Box)>();
        private readonly Dictionary<int, List<HostFace>> _faces = new Dictionary<int, List<HostFace>>();
        private readonly CheckUnit _unit;

        public HangerGround(RunScope scope, IEnumerable<RunBody> runs)
        {
            _unit = scope.Unit;
            if (!(Box.Around(runs.SelectMany(r => new[] { r.Box.Min, r.Box.Max })) is { } all))
            {
                return;
            }

            var below = new Box(all.Min - new P3(0, 0, Deep), all.Max);
            var around = new Box(all.Min - new P3(GroundSurface.Near, GroundSurface.Near, Deep), all.Max + new P3(GroundSurface.Near, GroundSurface.Near, Deep));
            foreach (var source in scope.Check.Sources)
            {
                foreach (var e in source.Near(FloorCategories, below).Where(e => e is CeilingAndFloor)) // a footing is no floor
                {
                    scope.StopWhenLate();
                    if (source.BoxOf(e) is { } box)
                    {
                        _floors.Add((source, e, box));
                    }
                }

                foreach (var e in source.Near(GroundCategories, around))
                {
                    scope.StopWhenLate();
                    if (Surface(source, e) is { Count: > 0 } mesh)
                    {
                        _grounds.Add(new GroundSurface(source.IdOf(e).ToString() ?? string.Empty, mesh));
                    }
                }
            }
        }

        /// <summary>The model or a link shows where the ground is.</summary>
        public bool IsKnown => _grounds.Count > 0;

        public List<BarePart> Along(HangerLine line) => Buried.Along(line, line.Pieces.Max(p => HangerShape.Below(p.Body)), FloorBelow, _grounds, _unit);

        /// <summary>A floor or a foundation slab lies anywhere below the place.</summary>
        public bool FloorBelow(P3 p)
        {
            var down = new P3(0, 0, -1);
            for (var i = 0; i < _floors.Count; i++)
            {
                var (source, element, box) = _floors[i];
                if (box.Min.Z >= p.Z || p.X < box.Min.X || p.X > box.Max.X || p.Y < box.Min.Y || p.Y > box.Max.Y)
                {
                    continue;
                }

                if (!_faces.TryGetValue(i, out var faces))
                {
                    _faces[i] = faces = HostSolids.Faces(source, element);
                }

                if (faces.SelectMany(f => f.Hits(p, down)).Any(h => h.Hole == null && h.At > 0))
                {
                    return true;
                }
            }

            return false;
        }

        /// <summary>A toposolid is a solid, a topography surface only a mesh.</summary>
        private static TriMesh Surface(ModelSource source, Element e)
        {
            var mesh = HostSolids.Mesh(source, e);
            if (mesh.Count > 0)
            {
                return mesh;
            }

            try
            {
                foreach (var part in (e.get_Geometry(new Options()) ?? Enumerable.Empty<GeometryObject>()).OfType<Mesh>())
                {
                    mesh.Add(
                        part.Vertices.Select(source.Point),
                        Enumerable.Range(0, part.NumTriangles).Select(part.get_Triangle).Select(t => ((int)t.get_Index(0), (int)t.get_Index(1), (int)t.get_Index(2))));
                }
            }
            catch (RevitException ex)
            {
                source.Unread.Add("Revit cannot read this ground, so runs in it may have got hangers: " + Attempt.Why(ex), source.IdOf(e));
            }

            return mesh;
        }
    }
}
