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
            "OST_StairsRuns", "OST_StairsLandings", "OST_StairsRailing", "OST_RailingTopRail", "OST_RailingHandRail", "OST_Ramps", "OST_Topography", "OST_Toposolid", "OST_BuildingPad", "OST_Hardscape", "OST_Roads",
            "OST_Furniture", "OST_FurnitureSystems", "OST_Casework", "OST_SpecialityEquipment", "OST_FoodServiceEquipment", "OST_MedicalEquipment", "OST_MechanicalEquipment", "OST_ElectricalEquipment",
            "OST_PipeAccessory", "OST_DuctAccessory", "OST_GenericModel", "OST_Site", "OST_Doors", "OST_Windows",
        };

        private static readonly HashSet<string> Stairs = new HashSet<string> { "OST_StairsRuns", "OST_StairsLandings" };

        private readonly CheckRun _run;
        private readonly Dictionary<Neighbour, (ModelSource Source, Element Element)> _of = new Dictionary<Neighbour, (ModelSource Source, Element Element)>();
        private List<Neighbour>? _all;
        private List<Neighbour>? _runs;

        public LodNeighbours(CheckRun run) => _run = run;

        /// <summary>Everything of a building that can hold, carry or be hit.</summary>
        private List<Neighbour> All => _all ??= _run.Sources.SelectMany(s => Read(s, new ElementMulticategoryFilter(Categories()))).ToList();

        /// <summary>The pipes, ducts, trays and conduits, with their insulation.</summary>
        private List<Neighbour> Runs => _runs ??= _run.Sources.SelectMany(s => Read(s, new ElementClassFilter(typeof(MEPCurve)))).ToList();

        public (ModelSource Source, Element Element) Of(Neighbour n) => _of[n];

        /// <summary>What comes near the element, without itself and its own parts.</summary>
        public List<Neighbour> Near(Element e, Box box, double reach = Contacts.Look) => Near(All, e, box, reach);

        public List<Neighbour> RunsNear(Element e, Box box) => Near(Runs, e, box, Contacts.Look);

        public bool IsHanger(Neighbour n)
        {
            var symbol = (Of(n).Element as FamilyInstance)?.Symbol;
            return HangerStandIn.Is(Of(n).Element) || LodQuestions.IsHanger(n.Category, symbol?.FamilyName, symbol?.Name, hasEnds: false);
        }

        /// <summary>The surface of an element with its shared nested families, and of a run with its insulation.</summary>
        public static TriMesh MeshOf(ModelSource source, Element e)
        {
            var parts = e is FamilyInstance family ? HostSolids.Whole(family).Cast<Element>().ToList()
                : MepReader.IsRun(e) ? Covers(source, e).Concat(new[] { e }).ToList()
                : new List<Element> { e };
            return Together(parts.Select(p => HostSolids.Mesh(source, p)));
        }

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

        private IEnumerable<Neighbour> Read(ModelSource source, ElementFilter filter)
        {
            foreach (var e in new FilteredElementCollector(source.Doc).WhereElementIsNotElementType().WherePasses(filter))
            {
                if (e.Category == null || !ModelSource.IsBuilt(e) || !CheckRun.IsBody(e) || e.ViewSpecific || !(source.BoxOf(e) is { } box))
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
        private static List<ElementId> Categories() =>
            Names.Select(n => Enum.TryParse(n, out BuiltInCategory category) ? new ElementId(category) : null).Where(id => id != null).Select(id => id!).ToList();
    }
}
