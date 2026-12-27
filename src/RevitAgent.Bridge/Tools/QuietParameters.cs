namespace RevitAgent.Bridge.Tools
{
    using System;
    using System.Collections.Generic;
    using System.Linq;
    using Autodesk.Revit.DB;
    using RevitAgent.Contracts.Bridge.Mep;
    using RevitException = Autodesk.Revit.Exceptions.ApplicationException;

    /// <summary>
    /// The parameters of an element of a network, found without going through them on the element: from what Revit lists for its category in a
    /// view filter. Used only while Revit may be calculating (<see cref="NetworkCalculation.Avoids"/>), because the list does not have the
    /// parameters that a family keeps to itself; of those only the ones that the call has written are known.
    /// </summary>
    internal sealed class QuietParameters
    {
        private static readonly Dictionary<(int Doc, long Category), QuietParameters> Lists = new Dictionary<(int Doc, long Category), QuietParameters>();

        private static readonly Dictionary<(int Doc, long Type, string Name), Definition> Written = new Dictionary<(int Doc, long Type, string Name), Definition>();

        private readonly Document _doc;
        private readonly List<(ElementId Id, string Name, bool IsResult)> _known = new List<(ElementId Id, string Name, bool IsResult)>();

        private QuietParameters(Document doc, ElementId? category)
        {
            _doc = doc;
            foreach (var id in category == null ? new List<ElementId>() : Listed(doc, category))
            {
                var result = IsBuiltIn(id) && NetworkCalculation.IsResult(BuiltIn(id));
                if (NameOf(id) is { Length: > 0 } name)
                {
                    _known.Add((id, name, result));
                }
            }
        }

        /// <summary>The results of the calculation among them, by name; they are not fetched.</summary>
        public IEnumerable<(string Name, BuiltInParameter BuiltIn)> Results => _known.Where(k => k.IsResult).Select(k => (k.Name, BuiltIn(k.Id)));

        public static void Forget()
        {
            Lists.Clear();
            Written.Clear();
        }

        /// <summary>Keeps the definition of a parameter that the call writes, to read the value back after the change.</summary>
        public static void Remember(Element e, string name, Parameter p)
        {
            if (!NetworkCalculation.IsResult(p))
            {
                Written[Key(e, name)] = p.Definition;
            }
        }

        public static QuietParameters Of(Element e)
        {
            var key = (e.Document.GetHashCode(), e.Category is { } category ? Ids.Of(category.Id) : 0);
            if (!Lists.TryGetValue(key, out var list))
            {
                Lists[key] = list = new QuietParameters(e.Document, e.Category?.Id);
            }

            return list;
        }

        /// <summary>All parameters of the element but the results.</summary>
        public IEnumerable<Parameter> On(Element e) => _known.Where(k => !k.IsResult).Select(k => Fetch(e, k.Id)).OfType<Parameter>();

        /// <summary>The parameters of a display name; none also for a name that means a result, or that the category does not have.</summary>
        public IReadOnlyList<Parameter> Named(Element e, string name) =>
            Written.TryGetValue(Key(e, name), out var own) && e.get_Parameter(own) is { } p ? new[] { p }
            : MepCalculated.Find(_known.Select(k => (k.Name, k.IsResult)).ToList(), name)?.Select(i => Fetch(e, _known[i].Id)).OfType<Parameter>().ToList() ?? new List<Parameter>();

        private static (int Doc, long Type, string Name) Key(Element e, string name) => (e.Document.GetHashCode(), Ids.Of(e.GetTypeId() ?? ElementId.InvalidElementId), name.Trim().ToUpperInvariant());

        private static IEnumerable<ElementId> Listed(Document doc, ElementId category)
        {
            try
            {
                return ParameterFilterUtilities.GetFilterableParametersInCommon(doc, new[] { category });
            }
            catch (RevitException)
            {
                return new ElementId[0];
            }
        }

        private static bool IsBuiltIn(ElementId id) => Ids.Of(id) < 0;

        private static BuiltInParameter BuiltIn(ElementId id) => (BuiltInParameter)(int)Ids.Of(id);

        private string? NameOf(ElementId id)
        {
            try
            {
                return IsBuiltIn(id) ? LabelUtils.GetLabelFor(BuiltIn(id)) : (_doc.GetElement(id) as ParameterElement)?.GetDefinition()?.Name;
            }
            catch (RevitException)
            {
                return null; // Revit has no label for it, so nobody can ask for it by one
            }
        }

        private Parameter? Fetch(Element e, ElementId id) =>
            IsBuiltIn(id) ? e.get_Parameter(BuiltIn(id)) : (_doc.GetElement(id) as ParameterElement)?.GetDefinition() is { } definition ? e.get_Parameter(definition) : null;
    }
}
