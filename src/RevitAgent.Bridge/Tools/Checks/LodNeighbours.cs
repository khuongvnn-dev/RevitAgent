namespace RevitAgent.Bridge.Tools.Checks
{
    using System;
    using System.Collections.Generic;
    using System.Linq;
    using Autodesk.Revit.DB;
    using Autodesk.Revit.DB.Architecture;
    using RevitAgent.Contracts.Bridge.Checks;
    using RevitException = Autodesk.Revit.Exceptions.ApplicationException;

    /// <summary>
    /// What can stand beside, under or above an element, in the model and its links: read once for a whole check with its boxes, and the surface
    /// of each only when something comes near.
    /// </summary>
    internal sealed class LodNeighbours
    {
        private static readonly string[] Names =
        {
            "OST_Walls", "OST_Floors", "OST_Roofs", "OST_Ceilings", "OST_StructuralColumns", "OST_Columns", "OST_StructuralFraming", "OST_StructuralTruss", "OST_StructuralFoundation", "OST_StructConnections",
            "OST_StairsRuns", "OST_StairsLandings", "OST_Ramps", "OST_Topography", "OST_Toposolid", "OST_BuildingPad", "OST_Hardscape", "OST_Roads",
            "OST_Furniture", "OST_FurnitureSystems", "OST_Casework", "OST_SpecialityEquipment", "OST_FoodServiceEquipment", "OST_MedicalEquipment", "OST_MechanicalEquipment", "OST_ElectricalEquipment",
            "OST_PipeAccessory", "OST_DuctAccessory", "OST_FabricationHangers", "OST_GenericModel", "OST_Site", "OST_Doors", "OST_Windows",
        };

        /// <summary>A beam may lie this far beside the line it was placed on.</summary>
        private const double Astray = 1;

        private static readonly HashSet<string> Stairs = new HashSet<string> { "OST_StairsRuns", "OST_StairsLandings" };

        private readonly CheckRun _run;
        private readonly Dictionary<Neighbour, (ModelSource Source, Element Element)> _of = new Dictionary<Neighbour, (ModelSource Source, Element Element)>();
        private List<Neighbour>? _all;
        private List<Neighbour>? _runs;
        private List<Neighbour>? _rails;
        private List<Neighbour>? _solids;

        public LodNeighbours(CheckRun run) => _run = run;

        /// <summary>Everything of a building that can hold, carry or be hit.</summary>
        private List<Neighbour> All => _all ??= _run.Sources.SelectMany(s => Read(s, new ElementMulticategoryFilter(Categories(Names)), CheckRun.IsBody)).ToList();

        /// <summary>The pipes, ducts, trays and conduits, with their insulation.</summary>
        private List<Neighbour> Runs => _runs ??= _run.Sources.SelectMany(s => Read(s, new ElementClassFilter(typeof(MEPCurve)), CheckRun.IsBody)).ToList();

        /// <summary>Flights and landings in place of their stair, and the ground for what stands on it.</summary>
        private List<Neighbour> Solids => _solids ??= _run.Sources.SelectMany(s => Read(s, new ElementMulticategoryFilter(
            Categories(ClashKinds.Solid.Where(c => c != "OST_Stairs").Concat(new[] { "OST_StairsRuns", "OST_StairsLandings", "OST_StairsSupports", "OST_StairsStringerCarriage", "OST_Topography", "OST_Toposolid", "OST_BuildingPad", "OST_Hardscape", "OST_Roads" }))), CheckRun.IsPart)).ToList();

        /// <summary>The railings, which are no bodies for the checks (see <see cref="LodStairs.Rails"/>).</summary>
        private List<Neighbour> Rails => _rails ??= _run.Sources.SelectMany(s => Read(s, new ElementMulticategoryFilter(Categories(LodStairs.Rails)), _ => true)).ToList();

        public (ModelSource Source, Element Element) Of(Neighbour n) => _of[n];

        /// <summary>An element of the model itself as a neighbour of others; null when it has no box.</summary>
        public Neighbour? OfOwn(Element e)
        {
            var own = _run.Sources[0];
            return own.BoxOf(e) is { } box ? new Neighbour(Ids.Of(e.Id), e.Category == null ? string.Empty : Ids.BuiltInCategoryName(e.Category.Id) ?? string.Empty, box, () => MeshOf(own, e)) : null;
        }

        /// <summary>What comes near the element, without itself and its own parts.</summary>
        public List<Neighbour> Near(Element e, Box box, double reach = Contacts.Look) => Near(All, e, box, reach);

        /// <summary>The location lines of the walls that come under one of the boxes in plan.</summary>
        public List<PlanWall> WallsUnder(IReadOnlyCollection<Box> covers)
        {
            bool IsUnder(Box b) => covers.Any(c => new Box(new P3(c.Min.X, c.Min.Y, b.Min.Z), new P3(c.Max.X, c.Max.Y, b.Max.Z)).Grown(Astray).Overlaps(b));
            var lines = new List<PlanWall>();
            foreach (var n in All.Where(n => n.Category == "OST_Walls" && IsUnder(n.Box)))
            {
                var (source, wall) = _of[n];
                var (min, max) = (n.Box.Min, n.Box.Max);
                var points = wall.Location is LocationCurve { Curve: { IsBound: true } curve } ? curve.Tessellate().Select(source.Point).ToList()
                    : new List<P3> { min, new P3(max.X, min.Y, 0), max, new P3(min.X, max.Y, 0), min }; // a wall drawn as a family has only its box
                var half = wall is Wall { WallType: { Kind: not WallKind.Curtain } type } ? type.Width / 2 : 0;
                lines.AddRange(points.Skip(1).Select((p, i) => new PlanWall(points[i], p, min.Z, max.Z, half)));
            }

            return lines;
        }

        public List<Neighbour> RunsNear(Element e, Box box) => Near(Runs, e, box, Contacts.Look);

        public List<Neighbour> RailsNear(Element e, Box box) => Near(Rails, e, box, LodStairs.RailNear);

        /// <summary>Everything that clash_free compares with an element (<see cref="ClashKinds"/>), whatever it holds or carries.</summary>
        public List<Neighbour> SolidsNear(Element e, Box box) => Near(Solids, e, box, Contacts.Look);

        public bool IsHanger(Neighbour n) => IsHanger(Of(n).Element, n.Category);

        public static bool IsHanger(Element e, string? category)
        {
            var symbol = (e as FamilyInstance)?.Symbol;
            return HangerStandIn.Is(e) || LodQuestions.IsHanger(category, symbol?.FamilyName, symbol?.Name, hasEnds: false);
        }

        /// <summary>The surface of an element with its shared nested families, and of a run with its insulation.</summary>
        public static TriMesh MeshOf(ModelSource source, Element e) => MeshOf(source, e, out _);

        /// <param name="isSwallowed">A join left it without a solid of its own, so this is its body before the join.</param>
        public static TriMesh MeshOf(ModelSource source, Element e, out bool isSwallowed)
        {
            var mesh = MeshNow(source, e);
            isSwallowed = false;
            if (mesh.Count > 0 || mesh.IsPartial || !(e is FamilyInstance member) || !(CheckRun.Is(e, BuiltInCategory.OST_StructuralFraming) || CheckRun.Is(e, BuiltInCategory.OST_StructuralColumns)))
            {
                return mesh;
            }

            var before = HostSolids.MeshBeforeJoins(source, member);
            isSwallowed = before.Around is { } box && Placed(member).All(p => box.Grown(Astray).Overlaps(new Box(source.Point(p), source.Point(p))));
            return isSwallowed ? before : mesh;
        }

        /// <summary>Where it was placed; its body has to be there.</summary>
        private static IEnumerable<XYZ> Placed(FamilyInstance member) => member.Location switch
        {
            LocationCurve { Curve: { IsBound: true } line } => new[] { line.GetEndPoint(0), line.GetEndPoint(1) },
            LocationPoint at => new[] { new XYZ(at.Point.X, at.Point.Y, member.get_BoundingBox(null)?.Min.Z ?? at.Point.Z) },
            _ => Enumerable.Empty<XYZ>(),
        };

        private static TriMesh MeshNow(ModelSource source, Element e)
        {
            var parts = e is FamilyInstance family ? HostSolids.Whole(family).Cast<Element>().ToList()
                : MepReader.IsRun(e) ? Covers(source, e).Concat(new[] { e }).ToList()
                : new List<Element> { e };
            return Together(parts.Select(p => HostSolids.Mesh(source, p)));
        }

        /// <summary>A run and each insulation or lining of it.</summary>
        public static List<TriMesh> SurfacesOf(ModelSource source, Element run) => Covers(source, run).Concat(new[] { run }).Select(e => HostSolids.Mesh(source, e)).ToList();

        public static TriMesh Together(IEnumerable<TriMesh> parts)
        {
            var all = new TriMesh();
            foreach (var part in parts)
            {
                all.Add(part.Points, Enumerable.Range(0, part.Count).Select(part.Corners).ToList());
                all.IsPartial |= part.IsPartial;
            }

            return all;
        }

        private List<Neighbour> Near(List<Neighbour> all, Element e, Box box, double reach)
        {
            var wide = box.Grown(reach);
            var whole = _run.Belonging.WholeOf(e)?.Id;
            return all.Where(n => n.Box.Overlaps(wide)).Where(n =>
            {
                var (source, other) = _of[n];
                return source.Link != null || (other.Id != e.Id && other.Id != whole && _run.Belonging.WholeOf(other)?.Id != e.Id);
            }).ToList();
        }

        private IEnumerable<Neighbour> Read(ModelSource source, ElementFilter filter, Func<Element, bool> isBody)
        {
            foreach (var e in new FilteredElementCollector(source.Doc).WhereElementIsNotElementType().WherePasses(filter))
            {
                if (e.Category == null || !ModelSource.IsBuilt(e) || !isBody(e) || e.ViewSpecific || !(source.BoxOf(e) is { } box))
                {
                    continue;
                }

                var name = Ids.BuiltInCategoryName(e.Category.Id) ?? string.Empty;
                var grown = MepReader.IsRun(e) ? box.Grown(MepReader.Number(e, BuiltInParameter.RBS_REFERENCE_INSULATION_THICKNESS)) : box;
                var neighbour = new Neighbour(source.IdOf(e), Stairs.Contains(name) ? "OST_Stairs" : name, grown, () => MeshOf(source, e));
                _of[neighbour] = (source, e);
                yield return neighbour;
            }
        }

        private static IEnumerable<Element> Covers(ModelSource source, Element run)
        {
            try
            {
                return InsulationLiningBase.GetInsulationIds(source.Doc, run.Id).Select(source.Doc.GetElement).Where(c => c != null).ToList();
            }
            catch (RevitException)
            {
                return Enumerable.Empty<Element>(); // trays and conduits cannot be insulated
            }
        }

        /// <summary>Some of them came with a later Revit.</summary>
        private static List<ElementId> Categories(IEnumerable<string> names) =>
            names.Select(n => Enum.TryParse(n, out BuiltInCategory category) ? new ElementId(category) : null).Where(id => id != null).Select(id => id!).ToList();
    }
}
