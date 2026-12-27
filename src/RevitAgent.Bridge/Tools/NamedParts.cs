namespace RevitAgent.Bridge.Tools
{
    using System;
    using System.Collections.Generic;
    using System.Linq;
    using Autodesk.Revit.DB;
    using RevitAgent.Contracts.Bridge.Mep;
    using RevitAgent.Contracts.Bridge.Wire;
    using static RevitAgent.Bridge.Tools.MepElements;

    /// <summary>
    /// The family types that a call names for a part of a run: one, or all of a family that is named alone. <see cref="TypeChoice"/> says which
    /// of them is tried first.
    /// </summary>
    internal static class NamedParts
    {
        /// <summary>What the property type names, among all loaded families.</summary>
        public static List<FamilySymbol> Of(CreateItem item)
        {
            var (key, all) = (item.ReqKey("type"), Find.Types(item.Doc, typeClass: typeof(FamilySymbol)).Cast<FamilySymbol>().ToList());
            bool Is(string name) => string.Equals(name, (key as string)?.Trim(), StringComparison.OrdinalIgnoreCase);
            var family = all.Where(t => Is(t.FamilyName)).OrderBy(t => t.Name, StringComparer.OrdinalIgnoreCase).ToList();
            return family.Count > 1 && family.All(t => t.Family.Id == family[0].Family.Id) && !all.Any(t => Is(t.Name))
                ? family
                : new List<FamilySymbol> { (FamilySymbol)Find.OneType(all, key, "family type") };
        }

        /// <param name="routed">What the type of the run has for this part and size.</param>
        public static IEnumerable<FamilySymbol> InTurn(CreateItem item, IReadOnlyList<FamilySymbol> types, IEnumerable<FamilySymbol> routed, double size) =>
            TypeChoice.Order(types.Select(t => Ids.Of(t.Id)).ToList(), routed.Select(t => Ids.Of(t.Id)).ToList(), id => item.Pieces.Uses.Of(types.First(t => Ids.Of(t.Id) == id), size))
                .Select(id => types.First(t => Ids.Of(t.Id) == id));

        /// <summary>Tells once per item when the choice among several types was not that of the run.</summary>
        public static void Tell(CreateItem item, IReadOnlyList<FamilySymbol> types, FamilySymbol took, IEnumerable<FamilySymbol> routed)
        {
            if (TypeChoice.Note(took.FamilyName, types.Select(t => t.Name).ToList(), took.Name, routed.Any(t => t.Id == took.Id)) is { } note && !item.Notes.Contains(note))
            {
                item.Notes.Add(note);
            }
        }

        /// <summary>What the type of a run has for the sort of part that a family is, at this size; nothing for a valve or a damper, which no type names.</summary>
        public static List<FamilySymbol> Routed(CreateItem item, MEPCurveType? type, FamilySymbol part, MepProfile size)
        {
            var sort = PartTypeOf(part) ?? string.Empty;
            return type != null && FittingsOf(type) == part.Category?.Id && MepRouting.Words.FirstOrDefault(w => w.PartTypes.Contains(sort)) is { } word
                ? item.Pieces.Front.Choices(type, word, MepRouting.Group(word, new[] { size.Shape }), size.Width)
                : new List<FamilySymbol>();
        }

        private static ElementId? FittingsOf(MEPCurveType type) => MepCatalog.FittingsOf(type) is { } category ? new ElementId(category) : null;
    }

    /// <summary>How often the types of the fittings and parts stand in the model. Read once per call and category, because a call can have hundreds of joints.</summary>
    internal sealed class PartsInUse
    {
        private const double Near = CreateModelKinds.Millimeter;

        private readonly Dictionary<long, ILookup<long, List<double>>> _widths = new Dictionary<long, ILookup<long, List<double>>>();

        public (int SameSize, int All) Of(FamilySymbol type, double size)
        {
            if (type.Category == null)
            {
                return (0, 0);
            }

            var category = Ids.Of(type.Category.Id);
            if (!_widths.TryGetValue(category, out var widths))
            {
                _widths[category] = widths = new FilteredElementCollector(type.Document).OfClass(typeof(FamilyInstance)).OfCategoryId(type.Category.Id).ToList()
                    .ToLookup(e => Ids.Of(e.GetTypeId()), e => Ends(e).Select(c => Profile(c).Width).ToList());
            }

            var own = widths[Ids.Of(type.Id)].ToList();
            return (own.Count(w => w.Any(x => Math.Abs(x - size) < Near)), own.Count);
        }
    }
}
