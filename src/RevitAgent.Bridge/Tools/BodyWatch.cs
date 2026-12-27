namespace RevitAgent.Bridge.Tools
{
    using System.Collections.Generic;
    using System.Linq;
    using Autodesk.Revit.DB;
    using RevitAgent.Bridge.Tools.Checks;
    using RevitAgent.Contracts.Bridge.Checks;
    using RevitException = Autodesk.Revit.Exceptions.ApplicationException;

    /// <summary>
    /// The solids of a few instances of loadable families whose lengths are about to change, to tell afterwards when a part of them is gone.
    /// Only a sample: one body stands for all instances of its type.
    /// </summary>
    internal sealed class BodyWatch
    {
        private const int MaxInstances = 10;
        private const int PerType = 2; // one can be cut or have values of its own

        private readonly Document _doc;
        private readonly List<(string What, ElementId Changed, ElementId Id, ElementId Type, List<(string? Part, double Volume)> Body)> _before = new List<(string What, ElementId Changed, ElementId Id, ElementId Type, List<(string? Part, double Volume)> Body)>();

        private BodyWatch(Document doc) => _doc = doc;

        /// <param name="changes">The elements with the names of the values they get.</param>
        public static BodyWatch Of(Document doc, IEnumerable<(Element Element, IEnumerable<string> Names)> changes)
        {
            var watch = new BodyWatch(doc);
            foreach (var (element, given) in changes)
            {
                var names = given.ToList();
                if (watch._before.Count >= MaxInstances)
                {
                    break;
                }

                if (element is FamilySymbol or FamilyInstance && !names.Any(n => ParameterWriter.IsType(element, n)) && names.Any(n => ParameterWriter.Lookup(element, n) is { StorageType: StorageType.Double } p && ParameterWriter.IsLength(p)))
                {
                    watch.Add(element);
                }
            }

            return watch;
        }

        /// <summary>One note for each changed type or instance that lost something.</summary>
        public List<string> Notes() => _before.Select(b => (b.Changed, Note: _doc.GetElement(b.Id) is FamilyInstance now && BodyOf(now) is { } body ? BodyLoss.Note(b.What, Ids.Of(b.Id), (Ids.Of(b.Type), Ids.Of(now.Symbol.Id)), b.Body, body) : null))
            .Where(n => n.Note != null).GroupBy(n => n.Changed).Select(g => g.First().Note!).ToList();

        private void Add(Element changed)
        {
            var instances = changed is FamilyInstance one ? new[] { one }
                : new FilteredElementCollector(_doc).WherePasses(new FamilyInstanceFilter(_doc, changed.Id)).Cast<FamilyInstance>();
            foreach (var f in instances.Where(i => !i.Symbol.Family.IsInPlace).Take(PerType))
            {
                if (BodyOf(f) is { Count: > 0 } body)
                {
                    _before.Add((Find.TypeName(f.Symbol), changed.Id, f.Id, f.Symbol.Id, body));
                }
            }
        }

        /// <summary>Null when Revit cannot read it.</summary>
        private static List<(string? Part, double Volume)>? BodyOf(FamilyInstance f)
        {
            try
            {
                return HostSolids.Whole(f).SelectMany(p => HostSolids.Parts(ModelSource.Own(p.Document), p)).Select(s => (s.Part, s.Solid.Volume)).ToList();
            }
            catch (RevitException)
            {
                return null;
            }
        }
    }
}
