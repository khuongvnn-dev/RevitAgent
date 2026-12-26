namespace RevitAgent.Contracts.Bridge.Mep
{
    using System.Collections.Generic;
    using System.Linq;

    /// <summary>Refuses sizes that no catalogue has: Revit draws a 37 mm pipe without a word, and no fitting fits it.</summary>
    internal static class MepSizes
    {
        public const string OptOut = "any_size";
        private const int MaxListed = 30;

        /// <summary>What is wrong with a size, with the nearest valid ones, or null.</summary>
        /// <param name="what">"pipe size", "duct width"...</param>
        /// <param name="table">Where the valid sizes are from, for the message: "segment 'Copper'".</param>
        /// <param name="valid">In feet, any order. Empty: nothing to compare with, so nothing is refused.</param>
        public static string? Problem(string what, double asked, string table, IEnumerable<double> valid, MepUnits units)
        {
            var sizes = valid.OrderBy(s => s).ToList();
            if (sizes.Count == 0 || sizes.Any(s => MepProfile.Equal(s, asked)))
            {
                return null;
            }

            var nearest = new[] { sizes.Where(s => s < asked).Select(s => (double?)s).LastOrDefault(), sizes.Where(s => s > asked).Select(s => (double?)s).FirstOrDefault() }
                .Where(s => s != null).Select(s => units.Num(s!.Value)).Distinct();
            var listed = sizes.Select(units.Plain).Distinct().ToList();
            return what + " " + units.Num(asked) + " is not in " + table + ". Nearest: " + string.Join(" and ", nearest) + ". All: " + string.Join(", ", listed.Take(MaxListed))
                + (listed.Count > MaxListed ? " (+" + (listed.Count - MaxListed) + " more)" : string.Empty) + ". To use it all the same pass " + OptOut + " true.";
        }
    }
}
