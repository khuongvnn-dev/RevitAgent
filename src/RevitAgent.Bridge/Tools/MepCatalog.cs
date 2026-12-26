namespace RevitAgent.Bridge.Tools
{
    using System;
    using System.Collections.Generic;
    using System.Linq;
    using Autodesk.Revit.DB;
    using Autodesk.Revit.DB.Electrical;
    using Autodesk.Revit.DB.Mechanical;
    using Autodesk.Revit.DB.Plumbing;
    using RevitAgent.Contracts.Bridge.Mep;

    /// <summary>What the model offers for pipes, ducts, trays and conduits: valid sizes, loaded fittings and the fittings that a type uses.</summary>
    internal static class MepCatalog
    {
        // ---- sizes ----

        /// <summary>Refuses the size of a run when the catalogue of its type does not have it.</summary>
        public static void CheckSize(CreateItem item, MEPCurve run)
        {
            var units = MepElements.Units(item);
            var size = MepElements.Nominal(run);
            var (table, widths) = SizesOf(run, size.Shape);
            var what = item.ReqStr("kind").Replace('_', ' ');
            var problems = size.Shape == MepProfile.RoundShape
                ? new[] { MepSizes.Problem(what + " size", size.Width, table, widths, units) }
                : new[] { MepSizes.Problem(what + " width", size.Width, table, widths, units), MepSizes.Problem(what + " height", size.Height, table, widths, units) };
            if (problems.Any(p => p != null))
            {
                throw ToolArgs.Invalid(string.Join(" ", problems.Where(p => p != null)));
            }
        }

        private static (string Table, List<double> Sizes) SizesOf(MEPCurve run, string shape)
        {
            var doc = run.Document;
            switch (run)
            {
                case Pipe pipe:
                    var segments = SegmentsOf(pipe);
                    return ("segment " + string.Join(", ", segments.Select(s => "'" + s.Segment.Name + "'").Distinct()) + " of type '" + pipe.Name + "'",
                        segments.SelectMany(s => s.Segment.GetSizes().Select(size => size.NominalDiameter).Where(s.Allows)).ToList());
                case Duct:
                    var ducts = DuctSizeSettings.GetDuctSizeSettings(doc)[shape == MepProfile.RoundShape ? DuctShape.Round : shape == MepProfile.OvalShape ? DuctShape.Oval : DuctShape.Rectangular];
                    return ("the " + shape + " duct sizes of the project", ducts.Select(s => s.NominalDiameter).ToList());
                case Conduit:
                    var standard = doc.GetElement(run.GetTypeId())?.get_Parameter(BuiltInParameter.CONDUIT_STANDARD_TYPE_PARAM)?.AsValueString();
                    var all = ConduitSizeSettings.GetConduitSizeSettings(doc).ToList();
                    var tables = all.Where(t => string.Equals(t.Key, standard, StringComparison.OrdinalIgnoreCase)).ToList();
                    return ("conduit standard " + (tables.Count > 0 ? "'" + standard + "'" : string.Join(", ", all.Select(t => "'" + t.Key + "'"))),
                        (tables.Count > 0 ? tables : all).SelectMany(t => t.Value.Select(s => s.NominalDiameter)).ToList());
                case CableTray:
                    return ("the cable tray sizes of the project", CableTraySizes.GetCableTraySizes(doc).Select(s => s.NominalDiameter).ToList());
                default:
                    return (string.Empty, new List<double>());
            }
        }

        /// <summary>The segments that the type of a pipe may use, each with the sizes that its rule allows, and the segment that the pipe has now.</summary>
        private static List<(Segment Segment, Func<double, bool> Allows)> SegmentsOf(Pipe pipe)
        {
            var doc = pipe.Document;
            var result = new List<(Segment, Func<double, bool>)>();
            foreach (var rule in Rules((MEPCurveType)doc.GetElement(pipe.GetTypeId()), RoutingPreferenceRuleGroupType.Segments))
            {
                if (doc.GetElement(rule.MEPPartId) is Segment segment)
                {
                    var limits = Enumerable.Range(0, rule.NumberOfCriteria).Select(i => rule.GetCriterion(i)).OfType<PrimarySizeCriterion>().Select(c => (Min: c.MinimumSize, Max: c.MaximumSize)).ToList();
                    result.Add((segment, d => limits.All(l => d > l.Min - 1e-6 && d < l.Max + 1e-6)));
                }
            }

            if (pipe.PipeSegment is { } own && !result.Any(r => r.Item1.Id == own.Id))
            {
                result.Add((own, _ => true));
            }

            return result;
        }

        // ---- fittings ----

        public static BuiltInCategory? FittingsOf(MEPCurveType type) => type switch
        {
            PipeType => BuiltInCategory.OST_PipeFitting,
            DuctType => BuiltInCategory.OST_DuctFitting,
            ConduitType => BuiltInCategory.OST_ConduitFitting,
            CableTrayType => BuiltInCategory.OST_CableTrayFitting,
            _ => null,
        };

        /// <summary>The loaded family types that can be this part of a routing.</summary>
        public static List<FamilySymbol> Loaded(MEPCurveType type, MepRoutingWord word) => FittingsOf(type) is { } category
            ? Find.Types(type.Document, category, typeof(FamilySymbol)).Cast<FamilySymbol>().Where(s => word.PartTypes.Contains(MepElements.PartTypeOf(s))).OrderBy(Find.TypeName, StringComparer.OrdinalIgnoreCase).ToList()
            : new List<FamilySymbol>();

        /// <summary>The parts of this sort that a type uses, in the order in which Revit tries them.</summary>
        public static List<Element> InType(MEPCurveType type, MepRoutingWord word)
        {
            var doc = type.Document;
            if (!UsesRouting(type))
            {
                return ParameterFor(type, word)?.AsElementId() is { } id && doc.GetElement(id) is { } fitting ? new List<Element> { fitting } : new List<Element>();
            }

            // A change of the profile has groups of its own: from rectangular to round and so on.
            var groups = Enum.GetValues(typeof(RoutingPreferenceRuleGroupType)).Cast<RoutingPreferenceRuleGroupType>()
                .Where(g => g.ToString() == word.Group || (word.Word == MepFitting.Transition && g.ToString().StartsWith(word.Group, StringComparison.Ordinal)));
            return groups.SelectMany(g => Rules(type, g)).Select(r => doc.GetElement(r.MEPPartId)).Where(e => e != null && Is(e, word)).ToList();
        }

        /// <summary>Tees and taps share one group of rules and are told apart by the part type of their family.</summary>
        public static bool Is(Element part, MepRoutingWord word) =>
            word.PartTypes.Count == 0 || (part is FamilySymbol symbol && (word.Group != "Junctions" || word.PartTypes.Contains(MepElements.PartTypeOf(symbol))));

        public static bool UsesRouting(MEPCurveType type) => type is PipeType or DuctType;

        public static Parameter? ParameterFor(MEPCurveType type, MepRoutingWord word) =>
            word.Parameters.Select(p => type.get_Parameter((BuiltInParameter)Enum.Parse(typeof(BuiltInParameter), p))).FirstOrDefault(p => p != null);

        public static IEnumerable<RoutingPreferenceRule> Rules(MEPCurveType type, RoutingPreferenceRuleGroupType group)
        {
            var routing = type.RoutingPreferenceManager;
            for (var i = 0; i < routing.GetNumberOfRules(group); i++)
            {
                yield return routing.GetRule(group, i);
            }
        }

        /// <summary>Why a fitting could not be made, and what to load or set.</summary>
        public static string Advice(MEPCurveType? type, string fitting, double angle, string reason)
        {
            var word = MepRouting.Find(fitting);
            return type == null || word == null || FittingsOf(type) == null
                ? reason.Trim().TrimEnd('.') + "."
                : MepRouting.Advice(fitting, angle, type.Name, InType(type, word).Select(Name).ToList(), Loaded(type, word).Select(Find.TypeName).ToList(), reason);
        }

        public static string Name(Element part) => part is ElementType type ? Find.TypeName(type) : part.Name;
    }
}
