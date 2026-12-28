namespace RevitAgent.Bridge.Tools
{
    using System;
    using System.Collections.Generic;
    using System.Linq;
    using Autodesk.Revit.DB;
    using RevitAgent.Contracts.Bridge.Mep;

    /// <summary>
    /// Pipes, ducts, trays, conduits, fittings and equipment as the plans in Contracts/Bridge/Mep see them: axes, free connectors, sizes and
    /// systems. Only the connectors that a pipe, duct, tray or conduit can be put on count; electrical ones do not.
    /// </summary>
    internal static class MepElements
    {
        private static readonly BuiltInCategory[] FittingCategories =
        {
            BuiltInCategory.OST_PipeFitting, BuiltInCategory.OST_DuctFitting, BuiltInCategory.OST_ConduitFitting, BuiltInCategory.OST_CableTrayFitting,
            BuiltInCategory.OST_PipeAccessory, BuiltInCategory.OST_DuctAccessory,
        };

        public static Vec V(XYZ p) => new Vec(p.X, p.Y, p.Z);

        public static XYZ P(Vec v) => new XYZ(v.X, v.Y, v.Z);

        public static MepUnits Units(CreateItem item) => new MepUnits(item.Unit?.Name);

        public static ConnectorManager? ManagerOf(Element? e) => e switch
        {
            InsulationLiningBase => null, // a curve to Revit, but nothing connects to it
            MEPCurve curve => curve.ConnectorManager,
            FamilyInstance instance => instance.MEPModel?.ConnectorManager,
            FabricationPart part => part.ConnectorManager,
            _ => null,
        };

        /// <summary>The connectors at the ends of an element; none for an element without any.</summary>
        public static List<Connector> Ends(Element? e)
        {
            var manager = ManagerOf(e);
            return manager == null
                ? new List<Connector>()
                : manager.Connectors.Cast<Connector>().Where(c => c.ConnectorType == ConnectorType.End && c.Domain is Domain.DomainHvac or Domain.DomainPiping or Domain.DomainCableTrayConduit).ToList();
        }

        /// <summary>The end connector of an element nearest to a point.</summary>
        public static Connector EndAt(Element e, XYZ point) => Ends(e).OrderBy(c => c.Origin.DistanceTo(point)).First();

        /// <summary>A straight pipe, duct, tray or conduit; a flexible one cannot be lengthened or broken.</summary>
        public static bool IsRun(Element? e) => e is MEPCurve { Location: LocationCurve { Curve: Line } } and not InsulationLiningBase;

        /// <summary>The line of a run now. A copy, because the line that Revit hands out changes together with the run.</summary>
        public static Line Axis(MEPCurve run) => (Line)((LocationCurve)run.Location).Curve.Clone();

        public static XYZ Direction(MEPCurve run) => Axis(run).Direction;

        public static MepProfile Profile(Connector c) => c.Shape == ConnectorProfileType.Round
            ? MepProfile.Round(c.Radius * 2)
            : new MepProfile(c.Shape == ConnectorProfileType.Oval ? MepProfile.OvalShape : MepProfile.RectangularShape, c.Width, c.Height);

        /// <summary>The size of a run as its parameters show it: of a conduit the trade size, which its connectors do not have.</summary>
        public static MepProfile Nominal(MEPCurve run)
        {
            var diameter = run.get_Parameter(BuiltInParameter.RBS_CONDUIT_DIAMETER_PARAM) ?? run.get_Parameter(BuiltInParameter.RBS_PIPE_DIAMETER_PARAM);
            return diameter == null ? Profile(Ends(run)[0]) : MepProfile.Round(diameter.AsDouble());
        }

        /// <summary>
        /// The elements as parts to join. Equipment can have connectors for pipes and for ducts: it takes part with those that another element
        /// of the list can use.
        /// </summary>
        public static List<MepPart> Parts(Document doc, IEnumerable<ElementId> ids)
        {
            var sets = ids.Distinct().Select(id => doc.GetElement(id)).Where(e => e != null && !(e is InsulationLiningBase)).Select(Parts).ToList();
            return sets.SelectMany((set, i) =>
            {
                var shared = set.Where(p => sets.Where((_, j) => j != i).Any(other => other.Any(o => o.Domain == p.Domain))).ToList();
                return shared.Count > 0 ? shared : set.Take(1);
            }).ToList();
        }

        private static List<MepPart> Parts(Element e)
        {
            var id = Ids.Of(e.Id);
            var ends = Ends(e);
            if (ends.Count == 0)
            {
                throw ToolArgs.Invalid("Element " + id + " (" + (e.Category?.Name ?? e.GetType().Name) + ") has no connector for a pipe, duct, cable tray or conduit.");
            }

            var run = IsRun(e) ? (MEPCurve)e : null;
            var system = run == null ? null : SystemOf(run);
            return ends.GroupBy(DomainOf).Select(g => new MepPart(
                id,
                g.Key,
                g.Where(c => !c.IsConnected).Select(c => End(c, run, system)),
                run == null ? null : V(Axis(run).GetEndPoint(0)),
                run == null ? null : V(Axis(run).GetEndPoint(1)),
                run?.Document.GetElement(run.GetTypeId()) is MEPCurveType type && MepCatalog.UsesRouting(type) && type.RoutingPreferenceManager.PreferredJunctionType == PreferredJunctionType.Tap,
                system)).ToList();
        }

        private static MepEnd End(Connector c, MEPCurve? run, string? system)
        {
            if (run == null)
            {
                return new MepEnd(Ids.Of(c.Owner.Id), V(c.Origin), V(c.CoordinateSystem.BasisZ), Profile(c), false, SystemOf(c));
            }

            var axis = Axis(run);
            var outward = c.Origin.DistanceTo(axis.GetEndPoint(0)) < c.Origin.DistanceTo(axis.GetEndPoint(1)) ? axis.Direction.Negate() : axis.Direction;
            return new MepEnd(Ids.Of(run.Id), V(c.Origin), V(outward), Profile(c), true, system);
        }

        /// <summary>What a connector is for, as a message says it. A conduit and a cable tray share a domain, but nothing joins them.</summary>
        public static string DomainOf(Connector c) => c.Domain switch
        {
            Domain.DomainHvac => "duct",
            Domain.DomainPiping => "pipe",
            _ => c.Shape == ConnectorProfileType.Round ? "conduit" : "cable tray",
        };

        /// <summary>The classification of the system type of a run, when connectors of equipment can have the same; else null.</summary>
        private static string? SystemOf(MEPCurve run)
        {
            var parameter = run.get_Parameter(BuiltInParameter.RBS_PIPING_SYSTEM_TYPE_PARAM) ?? run.get_Parameter(BuiltInParameter.RBS_DUCT_SYSTEM_TYPE_PARAM);
            var name = parameter != null && run.Document.GetElement(parameter.AsElementId()) is MEPSystemType type ? type.SystemClassification.ToString() : null;
            return name != null && (Enum.IsDefined(typeof(Autodesk.Revit.DB.Plumbing.PipeSystemType), name) || Enum.IsDefined(typeof(Autodesk.Revit.DB.Mechanical.DuctSystemType), name)) ? Named(name) : null;
        }

        /// <summary>What a connector is for; null when Revit knows no system for it.</summary>
        public static string? SystemOf(Connector c)
        {
            try
            {
                return c.Domain == Domain.DomainPiping ? Named(c.PipeSystemType.ToString()) : c.Domain == Domain.DomainHvac ? Named(c.DuctSystemType.ToString()) : null;
            }
            catch (Autodesk.Revit.Exceptions.InvalidOperationException)
            {
                return null; // Revit knows no system for it
            }
        }

        private static string? Named(string system) => system is "Global" or "Fitting" or "UndefinedSystemType" ? null : system;

        /// <summary>The elements that the end connectors of an element are joined to.</summary>
        public static List<ElementId> JoinedTo(Element? e) => e == null
            ? new List<ElementId>()
            : Ends(e).Where(c => c.IsConnected).SelectMany(c => c.AllRefs.Cast<Connector>())
                .Where(c => c.ConnectorType != ConnectorType.Logical && c.Owner.Id != e.Id).Select(c => c.Owner.Id).Distinct().ToList();

        /// <summary>The system types of the model for pipes or for ducts, each with the number of runs that have it.</summary>
        public static List<MepSystem> SystemTypes(Document doc, bool pipes)
        {
            var used = new FilteredElementCollector(doc).OfClass(pipes ? typeof(Autodesk.Revit.DB.Plumbing.Pipe) : typeof(Autodesk.Revit.DB.Mechanical.Duct))
                .Select(run => SystemTypeOf(run, pipes)).Where(id => id != null).GroupBy(id => id!.Value).ToDictionary(g => g.Key, g => g.Count());
            return Find.Types(doc, typeClass: pipes ? typeof(Autodesk.Revit.DB.Plumbing.PipingSystemType) : typeof(Autodesk.Revit.DB.Mechanical.MechanicalSystemType)).Cast<MEPSystemType>()
                .Select(t => new MepSystem(Ids.Of(t.Id), t.Name, t.SystemClassification.ToString(), used.TryGetValue(Ids.Of(t.Id), out var runs) ? runs : 0)).ToList();
        }

        /// <summary>The system that a run gets by being joined to an element: its system type, else what its free connector nearest to one of the points is for.</summary>
        public static (long Element, long? Type, string? Classification) AskedSystem(Element e, bool pipes, IReadOnlyList<XYZ> points)
        {
            var type = SystemTypeOf(e, pipes);
            var free = type != null ? null : Ends(e).Where(c => c.Domain == (pipes ? Domain.DomainPiping : Domain.DomainHvac) && !c.IsConnected).OrderBy(c => points.Min(p => p.DistanceTo(c.Origin))).FirstOrDefault();
            return (Ids.Of(e.Id), type, free == null ? null : SystemOf(free));
        }

        /// <summary>A pipe, fitting or valve as a step of a walk through its network; null for anything else, where the network ends.</summary>
        public static MepStep? Step(Element? e)
        {
            long? Next(Connector end) => !end.IsConnected ? default(long?)
                : end.AllRefs.Cast<Connector>().Where(c => c.ConnectorType != ConnectorType.Logical && c.Owner.Id != end.Owner.Id).Select(c => (long?)Ids.Of(c.Owner.Id)).FirstOrDefault();
            return e is MEPCurve || IsFitting(e) ? new MepStep(Ids.Of(e!.Id), e is MEPCurve, Ends(e).Select(c => (V(c.Origin), Next(c))).ToList()) : null;
        }

        /// <summary>Whether a pipe belongs to a system that empties itself by its fall.</summary>
        public static bool IsGravity(Element run) =>
            SystemTypeOf(run, pipes: true) is { } id && run.Document.GetElement(Ids.Make(id)) is MEPSystemType type && MepDownstream.IsGravity(type.SystemClassification.ToString(), type.Name);

        private static long? SystemTypeOf(Element e, bool pipes) =>
            e.get_Parameter(pipes ? BuiltInParameter.RBS_PIPING_SYSTEM_TYPE_PARAM : BuiltInParameter.RBS_DUCT_SYSTEM_TYPE_PARAM)?.AsElementId() is { } id && id != ElementId.InvalidElementId ? Ids.Of(id) : default(long?);

        // ---- what an item made ----

        public static bool IsFitting(Element? e) => e is FamilyInstance && FittingCategories.Any(c => e.Category != null && Ids.Of(e.Category.Id) == (long)c);

        /// <summary>The part type of a fitting family (Tee, Elbow...), which decides where it may stand in the routing preferences.</summary>
        public static string? PartTypeOf(FamilySymbol? symbol)
        {
            var value = symbol?.Family?.get_Parameter(BuiltInParameter.FAMILY_CONTENT_PART_TYPE)?.AsInteger();
            return value != null && Enum.IsDefined(typeof(PartType), value.Value) ? ((PartType)value.Value).ToString() : null;
        }

        /// <summary>What is connected and what is open at the elements that still exist.</summary>
        /// <param name="made">The new elements of the item: their fittings are listed.</param>
        /// <param name="around">Other elements that the item joined.</param>
        /// <param name="direct">Pairs that it connected without a fitting.</param>
        public static MepReport Report(Document doc, IEnumerable<ElementId> made, IEnumerable<ElementId> around, IEnumerable<(ElementId A, ElementId B)> direct)
        {
            var report = new MepReport();
            var ids = made.ToList();
            foreach (var e in ids.Select(id => doc.GetElement(id)).Where(IsFitting).Cast<FamilyInstance>())
            {
                var fitting = new MepMade(Ids.Of(e.Id), Find.TypeName(e.Symbol), PartTypeOf(e.Symbol));
                fitting.Joins.AddRange(JoinedTo(e).Select(Ids.Of));
                report.Fittings.Add(fitting);
            }

            report.Direct.AddRange(direct.Where(d => JoinedTo(doc.GetElement(d.A)).Contains(d.B)).Select(d => (Ids.Of(d.A), Ids.Of(d.B))));

            foreach (var e in ids.Concat(around).Distinct().Select(id => doc.GetElement(id)))
            {
                var run = IsRun(e) ? (MEPCurve)e : null;
                report.Open.AddRange(Ends(e).Where(c => !c.IsConnected).Select(c => End(c, run, null)));
            }

            return report;
        }
    }
}
