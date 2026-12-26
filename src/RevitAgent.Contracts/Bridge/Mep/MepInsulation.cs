namespace RevitAgent.Contracts.Bridge.Mep
{
    using System.Collections.Generic;
    using System.Linq;

    /// <summary>What kind insulation of model_create_elements says about the elements that got none.</summary>
    internal static class MepInsulation
    {
        private const int MaxIds = 20; // per category

        /// <summary>
        /// The note about named elements that take no insulation, by category, or null when there are none. Category is its name
        /// in Revit; Covers: the element is insulation or lining itself.
        /// </summary>
        public static string? Without(IEnumerable<(long Id, string Category, bool Covers)> elements)
        {
            var all = elements.ToList();
            var groups = all.GroupBy(e => (e.Category, e.Covers)).Select(g => string.Join(", ", g.Take(MaxIds).Select(e => e.Id)) + (g.Count() > MaxIds ? " (+" + (g.Count() - MaxIds) + " more)" : string.Empty)
                + " (" + g.Key.Category + (g.Key.Covers ? ", a cover itself" : string.Empty) + ")").ToList();
            return groups.Count == 0 ? null : "NOT insulated: " + string.Join("; ", groups) + ". Only pipes, ducts and their fittings and accessories take insulation.";
        }
    }
}
