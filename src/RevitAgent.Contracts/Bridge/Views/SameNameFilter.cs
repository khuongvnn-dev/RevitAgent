namespace RevitAgent.Contracts.Bridge.Views
{
    using System.Collections.Generic;
    using System.Linq;

    /// <summary>
    /// A filter of a schedule holds one element and not a name, and types of several families can have the name that the caller gave. Whether Revit
    /// compares the type or its name is not documented, so the finished table decides: what it holds is counted by type and judged here. Compiled
    /// into the Bridge as linked source; plain C# for net48 and net8+.
    /// </summary>
    internal static class SameNameFilter
    {
        private const int Shown = 5;

        /// <param name="op">equals or not_equals.</param>
        /// <param name="types">Every type with the name: "Family: Type", whether a filter holds it, and how many of its elements the model and the table have.</param>
        /// <param name="alone">The schedule has no other filter that could keep elements out.</param>
        /// <returns>A note, null when the table is as asked, and what the table has instead when that is certain.</returns>
        public static (string? Note, string? Instead) Judge(string field, string op, string value, IReadOnlyList<(string Type, bool Held, int InModel, int InTable)> types, bool alone)
        {
            if (types.Count < 2 || !types.Any(t => t.Held))
            {
                return (null, null);
            }

            if (op == "not_equals")
            {
                var left = types.Where(t => t.InTable > 0).Select(t => (t.Type, t.InTable)).ToList();
                return left.Count == 0 ? (null, null)
                    : ("the filter " + field + " not_equals '" + value + "' does not reach every type of this name: the table still has " + List(left) + ".", "still has " + List(left));
            }

            var others = types.Where(t => !t.Held).ToList();
            if (others.Any(t => t.InTable > 0))
            {
                return (null, null); // Revit compares the name
            }

            var held = string.Join(", ", types.Where(t => t.Held).Select(t => "'" + t.Type + "'"));
            var missing = others.Where(t => t.InModel > 0).Select(t => (t.Type, t.InModel)).ToList();
            return missing.Count == 0
                ? (types.Count + " types are named '" + value + "': the filter on " + field + " holds " + held + ", and no element has one of the others now.", null)
                : (types.Count + " types are named '" + value + "' and the filter on " + field + " holds one, " + held + ": not in the table are " + List(missing)
                    + (alone ? string.Empty : " (this filter or another one leaves them out)") + ". Make one schedule for each type, with the value 'Family: Type', or filter by a field that they share.",
                    alone ? "only " + held : null);
        }

        private static string List(IReadOnlyList<(string Type, int Elements)> types) =>
            string.Join(", ", types.Take(Shown).Select(t => t.Elements + " of '" + t.Type + "'")) + (types.Count > Shown ? " and of " + (types.Count - Shown) + " more types" : string.Empty);
    }
}
