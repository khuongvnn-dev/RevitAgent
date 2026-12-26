namespace RevitAgent.Bridge.Tools.Checks
{
    using System.Collections.Generic;
    using System.Linq;
    using Autodesk.Revit.DB;
    using Autodesk.Revit.DB.Electrical;
    using Autodesk.Revit.DB.Mechanical;
    using Autodesk.Revit.DB.Plumbing;
    using RevitAgent.Contracts.Bridge.Checks;
    using RevitException = Autodesk.Revit.Exceptions.ApplicationException;

    /// <summary>
    /// The sizes that exist: the sizes of the segment of a pipe, and the size lists of the project for ducts, trays and conduits. Revit
    /// accepts any other number for a run, but nobody can buy it.
    /// </summary>
    internal sealed class SizeTables
    {
        private readonly Document _doc;
        private readonly Dictionary<string, List<double>> _tables = new Dictionary<string, List<double>>();

        public SizeTables(Document doc) => _doc = doc;

        /// <summary>Whether every size of the run is in its table; null when there is no table for it. <paramref name="wrong"/> has the sizes that are not, each with the nearest one.</summary>
        public bool? Has(Element run, out List<(double Size, double Nearest)> wrong)
        {
            wrong = new List<(double Size, double Nearest)>();
            try
            {
                var (sizes, table) = Read(run);
                foreach (var size in sizes)
                {
                    switch (Joints.InTable(size, table, out var nearest))
                    {
                        case null:
                            return null;
                        case false:
                            wrong.Add((size, nearest));
                            break;
                    }
                }

                return sizes.Count == 0 ? (bool?)null : wrong.Count == 0;
            }
            catch (RevitException)
            {
                return null;
            }
        }

        /// <summary>The table in words, for a finding.</summary>
        public string? NameFor(Element run)
        {
            try
            {
                switch (run)
                {
                    case Pipe pipe:
                        return SegmentOf(pipe) is { } segment ? "segment '" + segment.Name + "'"
                            : "every segment of its type (" + string.Join(", ", SegmentsOfType(pipe).Select(s => "'" + s.Name + "'")) + "); the pipe has none, because no segment has its size";
                    case Duct duct:
                        return "the " + ShapeOf(duct).ToString().ToLowerInvariant() + " duct sizes of the project";
                    case CableTray _:
                        return "the cable tray sizes of the project";
                    case Conduit conduit:
                        return "conduit standard '" + StandardOf(conduit) + "'";
                    default:
                        return null;
                }
            }
            catch (RevitException)
            {
                return null;
            }
        }

        /// <summary>The segment a pipe has; read as a parameter, which is simply empty when it has none.</summary>
        private Segment? SegmentOf(Pipe pipe) => pipe.get_Parameter(BuiltInParameter.RBS_PIPE_SEGMENT_PARAM)?.AsElementId() is { } id ? _doc.GetElement(id) as Segment : null;

        /// <summary>The segments in the routing preferences of the type of a pipe.</summary>
        private List<Segment> SegmentsOfType(Pipe pipe)
        {
            var routing = pipe.PipeType?.RoutingPreferenceManager;
            return routing == null
                ? new List<Segment>()
                : Enumerable.Range(0, routing.GetNumberOfRules(RoutingPreferenceRuleGroupType.Segments))
                    .Select(i => _doc.GetElement(routing.GetRule(RoutingPreferenceRuleGroupType.Segments, i).MEPPartId)).OfType<Segment>()
                    .GroupBy(s => Ids.Of(s.Id)).Select(g => g.First()).ToList();
        }

        private string StandardOf(Conduit conduit) => _doc.GetElement(conduit.GetTypeId())?.get_Parameter(BuiltInParameter.CONDUIT_STANDARD_TYPE_PARAM)?.AsValueString() ?? string.Empty;

        private static DuctShape ShapeOf(Duct duct) =>
            duct.DuctType.Shape == ConnectorProfileType.Round ? DuctShape.Round : duct.DuctType.Shape == ConnectorProfileType.Oval ? DuctShape.Oval : DuctShape.Rectangular;

        private (List<double> Sizes, List<double> Table) Read(Element run)
        {
            switch (run)
            {
                case Pipe pipe:
                    // A pipe with a diameter that no segment of its type has gets no segment at all: then every segment of the type is its table.
                    return (One(pipe.Diameter), SegmentOf(pipe) is { } segment
                        ? Table("pipe " + Ids.Of(segment.Id), () => segment.GetSizes().Select(s => s.NominalDiameter))
                        : Table("pipe type " + Ids.Of(pipe.GetTypeId()), () => SegmentsOfType(pipe).SelectMany(s => s.GetSizes()).Select(s => s.NominalDiameter)));
                case Duct duct:
                    var shape = ShapeOf(duct);
                    return (shape == DuctShape.Round ? One(duct.Diameter) : Two(run, BuiltInParameter.RBS_CURVE_WIDTH_PARAM, BuiltInParameter.RBS_CURVE_HEIGHT_PARAM),
                        Table("duct " + shape, () => DuctSizeSettings.GetDuctSizeSettings(_doc).Where(s => s.Key == shape).SelectMany(s => s.Value).Select(s => s.NominalDiameter)));
                case CableTray _:
                    return (Two(run, BuiltInParameter.RBS_CABLETRAY_WIDTH_PARAM, BuiltInParameter.RBS_CABLETRAY_HEIGHT_PARAM), Table("tray", () => CableTraySizes.GetCableTraySizes(_doc).Select(s => s.NominalDiameter)));
                case Conduit conduit:
                    var standard = StandardOf(conduit);
                    return (One(conduit.Diameter), Table("conduit " + standard, () => ConduitSizeSettings.GetConduitSizeSettings(_doc).Where(s => s.Key == standard).SelectMany(s => s.Value).Select(s => s.NominalDiameter)));
                default:
                    return (new List<double>(), new List<double>());
            }
        }

        private static List<double> One(double size) => new List<double> { size };

        private static List<double> Two(Element e, BuiltInParameter width, BuiltInParameter height) => new[] { MepReader.Number(e, width), MepReader.Number(e, height) }.Where(s => s > 0).ToList();

        private List<double> Table(string key, System.Func<IEnumerable<double>> read)
        {
            if (!_tables.TryGetValue(key, out var table))
            {
                _tables[key] = table = read().ToList();
            }

            return table;
        }
    }
}
