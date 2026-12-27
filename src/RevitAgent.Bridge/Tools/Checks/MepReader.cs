namespace RevitAgent.Bridge.Tools.Checks
{
    using System;
    using System.Collections.Generic;
    using System.Linq;
    using Autodesk.Revit.DB;
    using Autodesk.Revit.DB.Electrical;
    using Autodesk.Revit.DB.Mechanical;
    using Autodesk.Revit.DB.Plumbing;
    using RevitAgent.Contracts.Bridge.Checks;
    using RevitException = Autodesk.Revit.Exceptions.ApplicationException;

    /// <summary>Reads pipes, ducts, cable trays, conduits and what is connected to them for the checks.</summary>
    internal static class MepReader
    {
        /// <summary>A piece of a pipe, duct, tray or conduit (not its insulation, which Revit calls a curve as well, and not an electrical wire).</summary>
        public static bool IsRun(Element e) => e is MEPCurve && !(e is InsulationLiningBase) && !(e is Wire);

        /// <summary>Everything that is connected to pipes, ducts, trays or conduits.</summary>
        public static bool IsMep(Element e) => IsMep(e, null);

        /// <param name="source">Is told when Revit cannot say it; the element then counts as something that is not connected.</param>
        public static bool IsMep(Element e, ModelSource? source)
        {
            try
            {
                return IsRun(e) || Connectors(e).Any();
            }
            catch (RevitException ex)
            {
                source?.Unread.Add("Revit cannot read its connectors, so it counts as not connected: " + Attempt.Why(ex), source.IdOf(e));
                return false;
            }
        }

        /// <summary>The ends that a pipe, duct, tray or conduit can be connected to. Electrical connectors have no body and are left out.</summary>
        public static List<Connector> Ends(Element e) => Connectors(e).Where(c => c.ConnectorType == ConnectorType.End).ToList();

        /// <summary>The connectors of other elements that <paramref name="c"/> is joined to; taps on the side of a run have type Curve.</summary>
        public static List<Connector> Joined(Connector c)
        {
            if (!c.IsConnected)
            {
                return new List<Connector>();
            }

            var own = c.Owner.Id;
            return c.AllRefs.Cast<Connector>()
                .Where(r => (r.ConnectorType == ConnectorType.End || r.ConnectorType == ConnectorType.Curve || r.ConnectorType == ConnectorType.Surface)
                    && r.Owner is { } o && o.Id != own && !(o is InsulationLiningBase) && !(o is MEPSystem))
                .OrderBy(r => Ids.Of(r.Owner.Id)).ThenBy(r => r.Id)
                .ToList();
        }

        /// <summary>The elements that <paramref name="e"/> is connected to.</summary>
        public static IEnumerable<long> JoinedTo(Element e) => Connectors(e).SelectMany(Joined).Select(c => Ids.Of(c.Owner.Id)).Distinct();

        /// <summary>Where <paramref name="e"/> is connected to the element with the id <paramref name="other"/>, and how far each of these connectors reaches from its middle.</summary>
        public static List<(P3 At, double Half)> Nozzles(Element e, long other)
        {
            try
            {
                return Connectors(e).Where(c => Joined(c).Any(j => Ids.Of(j.Owner.Id) == other))
                    .Select(c => (ModelSource.Of(c.Origin), c.Shape == ConnectorProfileType.Round ? c.Radius : Math.Max(c.Width, c.Height) / 2)).ToList();
            }
            catch (RevitException)
            {
                return new List<(P3 At, double Half)>(); // then every place counts
            }
        }

        /// <summary>The axis and the outside of a straight run; null with the reason when it has none.</summary>
        public static RunBody? Body(Element e, out string why)
        {
            why = string.Empty;
            try
            {
                if (!(e.Location is LocationCurve { Curve: Line line }))
                {
                    why = "a flexible or bent run has no straight axis";
                    return null;
                }

                var end = Ends(e).FirstOrDefault();
                var round = end == null ? e is Pipe || e is Conduit : end.Shape == ConnectorProfileType.Round;
                var (width, height) = round ? (Outside(e), 0.0) : (Number(e, BuiltInParameter.RBS_CURVE_WIDTH_PARAM, BuiltInParameter.RBS_CABLETRAY_WIDTH_PARAM), Number(e, BuiltInParameter.RBS_CURVE_HEIGHT_PARAM, BuiltInParameter.RBS_CABLETRAY_HEIGHT_PARAM));
                if (width <= 0 || (!round && height <= 0))
                {
                    why = "its size cannot be read";
                    return null;
                }

                return new RunBody(
                    ModelSource.Of(line.GetEndPoint(0)), ModelSource.Of(line.GetEndPoint(1)), round, width, height,
                    end == null ? default : ModelSource.Of(end.CoordinateSystem.BasisX), Number(e, BuiltInParameter.RBS_REFERENCE_INSULATION_THICKNESS));
            }
            catch (RevitException ex)
            {
                why = "Revit could not read its size: " + Attempt.Why(ex);
                return null;
            }
        }

        /// <summary>Which of the elements are one run, and which are connected.</summary>
        public static RunGraph Graph(IEnumerable<Element> elements, ModelSource source)
        {
            var graph = new RunGraph();
            foreach (var e in elements)
            {
                try
                {
                    var id = Ids.Of(e.Id);
                    graph.Add(id, EndsRun(e));
                    foreach (var c in Connectors(e))
                    {
                        foreach (var other in Joined(c))
                        {
                            graph.Add(Ids.Of(other.Owner.Id), EndsRun(other.Owner));
                            graph.Connect(id, Ids.Of(other.Owner.Id), Out(c), Out(other));
                        }
                    }
                }
                catch (RevitException ex)
                {
                    source.Unread.Add("Revit cannot tell what it is connected to, so it may be listed as a clash with that: " + Attempt.Why(ex), source.IdOf(e));
                }
            }

            return graph;
        }

        /// <summary>The direction out of the element at a connector; zero when it has none.</summary>
        public static P3 Out(Connector c)
        {
            try
            {
                return ModelSource.Of(c.CoordinateSystem.BasisZ);
            }
            catch (RevitException)
            {
                return default;
            }
        }

        /// <summary>The size as Revit writes it, e.g. "300 mm x 200 mm".</summary>
        public static string? SizeText(Element e) => e.get_Parameter(BuiltInParameter.RBS_CALCULATED_SIZE)?.AsString();

        /// <summary>The system it belongs to; null when it has none.</summary>
        public static string? SystemName(Element e) =>
            e.get_Parameter(BuiltInParameter.RBS_SYSTEM_NAME_PARAM)?.AsString() is { Length: > 0 } name ? name : (e as MEPCurve)?.MEPSystem?.Name;

        private static bool EndsRun(Element e) => !IsRun(e) && !(e is FabricationPart) && !((e as FamilyInstance)?.MEPModel is MechanicalFitting)
            && !(e.Category is { } c && (Ids.Of(c.Id) == (long)BuiltInCategory.OST_PipeAccessory || Ids.Of(c.Id) == (long)BuiltInCategory.OST_DuctAccessory
                || Ids.Of(c.Id) == (long)BuiltInCategory.OST_CableTrayFitting || Ids.Of(c.Id) == (long)BuiltInCategory.OST_ConduitFitting));

        private static IEnumerable<Connector> Connectors(Element e) =>
            (Manager(e)?.Connectors.Cast<Connector>() ?? Enumerable.Empty<Connector>())
                .Where(c => c.Domain == Domain.DomainPiping || c.Domain == Domain.DomainHvac || c.Domain == Domain.DomainCableTrayConduit)
                .Where(c => c.ConnectorType == ConnectorType.End || c.ConnectorType == ConnectorType.Curve || c.ConnectorType == ConnectorType.Surface)
                .OrderBy(c => c.Id); // Revit gives them in another order every time

        private static ConnectorManager? Manager(Element e)
        {
            switch (e)
            {
                case MEPCurve curve:
                    return IsRun(curve) ? curve.ConnectorManager : null;
                case FamilyInstance instance:
                    return instance.MEPModel?.ConnectorManager;
                case FabricationPart part:
                    return part.ConnectorManager;
                default:
                    return null;
            }
        }

        private static double Outside(Element e)
        {
            var outside = Number(e, BuiltInParameter.RBS_PIPE_OUTER_DIAMETER, BuiltInParameter.RBS_CONDUIT_OUTER_DIAM_PARAM);
            return outside > 0 ? outside : ((MEPCurve)e).Diameter;
        }

        /// <summary>The first of the parameters that has a value, in feet; 0 when none has.</summary>
        internal static double Number(Element e, params BuiltInParameter[] names) =>
            names.Select(n => e.get_Parameter(n)).FirstOrDefault(p => p is { HasValue: true, StorageType: StorageType.Double })?.AsDouble() ?? 0;
    }
}
