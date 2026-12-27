namespace RevitAgent.Bridge.Tools.Checks
{
    using System.Collections.Generic;
    using System.Linq;
    using Autodesk.Revit.DB;
    using Autodesk.Revit.DB.Architecture;
    using Autodesk.Revit.DB.Structure;
    using RevitAgent.Contracts.Bridge.Checks;
    using RevitException = Autodesk.Revit.Exceptions.ApplicationException;

    /// <summary>
    /// What an element belongs to that Revit keeps no level for: the stair of a run or landing, the railing of a rail, the wall of a panel, and
    /// for a fitting the run it is connected to (<see cref="RunLevels"/>).
    /// </summary>
    internal sealed class Belonging
    {
        private const int Deepest = 5; // a part of a part of a wall

        private static readonly HashSet<long> Listed = new HashSet<long>
        {
            (long)BuiltInCategory.OST_StairsStringerCarriage, (long)BuiltInCategory.OST_StairsSupports, (long)BuiltInCategory.OST_RailingSupport,
            (long)BuiltInCategory.OST_CurtainWallPanels, (long)BuiltInCategory.OST_CurtainWallMullions, (long)BuiltInCategory.OST_Walls,
        };

        private static readonly BuiltInCategory[] Edges = { BuiltInCategory.OST_Fascia, BuiltInCategory.OST_Gutter, BuiltInCategory.OST_EdgeSlab };

        private static readonly HashSet<long> Fittings = new HashSet<long>
        {
            (long)BuiltInCategory.OST_PipeFitting, (long)BuiltInCategory.OST_DuctFitting, (long)BuiltInCategory.OST_CableTrayFitting, (long)BuiltInCategory.OST_ConduitFitting,
            (long)BuiltInCategory.OST_PipeAccessory, (long)BuiltInCategory.OST_DuctAccessory,
        };

        private readonly Document _doc;
        private Dictionary<ElementId, ElementId>? _listed;
        private Dictionary<ElementId, ElementId>? _edges;

        public Belonging(Document doc) => _doc = doc;

        /// <summary>The level of the element, else of what it is a part of, else of the run it is connected to.</summary>
        public Level? LevelOf(Element e)
        {
            var level = LevelReader.LevelOf(e);
            var part = e;
            for (var i = 0; level == null && i < Deepest && WholeOf(part) is { } whole; i++)
            {
                (part, level) = (whole, LevelReader.LevelOf(whole));
            }

            return level ?? LevelOfRun(e);
        }

        /// <summary>It has a level, stands on or in something, or is a part of something that does.</summary>
        public bool HasPlace(Element e)
        {
            var part = e;
            for (var i = 0; i < Deepest; i++)
            {
                if (LevelReader.LevelOf(part) != null || (part as FamilyInstance)?.Host != null)
                {
                    return true;
                }

                if (!(WholeOf(part) is { } whole))
                {
                    break;
                }

                part = whole;
            }

            return LevelOfRun(e) != null;
        }

        /// <summary>What the element is a part of; null when it is a thing of its own.</summary>
        public Element? WholeOf(Element e)
        {
            try
            {
                var id = Direct(e);
                if (id == null && e.Category is { } category && LevelReader.LevelOf(e) == null)
                {
                    var owners = Listed.Contains(Ids.Of(category.Id)) ? _listed ??= ReadListed() : Edges.Any(c => CheckRun.Is(e, c)) ? _edges ??= ReadEdges() : null;
                    id = owners != null && owners.TryGetValue(e.Id, out var whole) ? whole : null;
                }

                return id == null || id == e.Id ? null : _doc.GetElement(id);
            }
            catch (RevitException)
            {
                return null; // then it is judged as a thing of its own
            }
        }

        private static ElementId? Direct(Element e)
        {
            switch (e)
            {
                case StairsRun run:
                    return run.GetStairs()?.Id;
                case StairsLanding landing:
                    return landing.GetStairs()?.Id;
                case ContinuousRail rail:
                    return rail.HostRailingId;
                case Wall { IsStackedWallMember: true } member:
                    return member.StackedWallOwnerId;
                case WallSweep sweep:
                    return sweep.GetHostIds().FirstOrDefault();
                case WallFoundation foundation:
                    return foundation.WallId;
                case Panel panel when panel.Host is { } host:
                    return host.Id;
                case Mullion mullion when mullion.Host is { } host:
                    return host.Id;
                case Part part:
                    return part.GetSourceElementIds().FirstOrDefault()?.HostElementId;
                case Rebar bar:
                    return bar.GetHostId();
                case RebarInSystem bar:
                    return bar.GetHostId();
                case RebarContainer bars:
                    return bars.GetHostId();
                case AreaReinforcement area:
                    return area.GetHostId();
                case PathReinforcement path:
                    return path.GetHostId();
                case FabricArea fabric:
                    return fabric.HostId;
                case FabricSheet sheet:
                    return sheet.HostId;
                default:
                    return null;
            }
        }

        /// <summary>The parts that do not know themselves what they belong to; only the whole names them.</summary>
        private Dictionary<ElementId, ElementId> ReadListed()
        {
            var owners = new Dictionary<ElementId, ElementId>();
            foreach (var stairs in All<Stairs>())
            {
                Add(owners, stairs, stairs.GetStairsSupports);
            }

            foreach (var railing in All<Railing>())
            {
                Add(owners, railing, () => railing.GetHandRails().Concat(new[] { railing.TopRail }).Select(_doc.GetElement).OfType<ContinuousRail>().SelectMany(r => r.GetSupports()));
            }

            void OfGrids(Element whole, System.Func<IEnumerable<CurtainGrid>> grids) => Add(owners, whole, () => grids().SelectMany(g => g.GetPanelIds().Concat(g.GetMullionIds())));
            foreach (var wall in All<Wall>().Where(w => w.CurtainGrid != null))
            {
                OfGrids(wall, () => new[] { wall.CurtainGrid });
            }

            foreach (var system in All<CurtainSystem>())
            {
                OfGrids(system, () => system.CurtainGrids?.Cast<CurtainGrid>() ?? Enumerable.Empty<CurtainGrid>());
            }

            foreach (var roof in All<RoofBase>())
            {
                OfGrids(roof, () => ((roof as FootPrintRoof)?.CurtainGrids ?? (roof as ExtrusionRoof)?.CurtainGrids)?.Cast<CurtainGrid>() ?? Enumerable.Empty<CurtainGrid>());
            }

            return owners;
        }

        /// <summary>A fascia, a gutter and the edge of a slab go when their roof or floor goes; nothing else tells whose they are.</summary>
        private Dictionary<ElementId, ElementId> ReadEdges()
        {
            var owners = new Dictionary<ElementId, ElementId>();
            var edges = new ElementMulticategoryFilter(Edges);
            foreach (var slab in All<RoofBase>().Cast<Element>().Concat(All<Floor>()))
            {
                Add(owners, slab, () => slab.GetDependentElements(edges));
            }

            return owners;
        }

        private IEnumerable<T> All<T>()
            where T : Element => new FilteredElementCollector(_doc).OfClass(typeof(T)).Cast<T>();

        private static void Add(Dictionary<ElementId, ElementId> owners, Element whole, System.Func<IEnumerable<ElementId>> parts)
        {
            try
            {
                foreach (var id in parts())
                {
                    owners[id] = whole.Id;
                }
            }
            catch (RevitException)
            {
                // this one does not say it
            }
        }

        private Level? LevelOfRun(Element e)
        {
            if (!IsFitting(e))
            {
                return null;
            }

            try
            {
                Element Get(long id) => _doc.GetElement(Ids.Make(id));
                var run = RunLevels.Nearest(Ids.Of(e.Id), id => MepReader.JoinedTo(Get(id)), id => MepReader.IsRun(Get(id)) && LevelReader.LevelOf(Get(id)) != null, id => MepReader.IsRun(Get(id)) || IsFitting(Get(id)));
                return run is { } found ? LevelReader.LevelOf(Get(found)) : null;
            }
            catch (RevitException)
            {
                return null; // nobody can tell what it is connected to
            }
        }

        private static bool IsFitting(Element e) => e is FamilyInstance { Category: { } category } && Fittings.Contains(Ids.Of(category.Id));
    }
}
