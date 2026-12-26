namespace RevitAgent.Contracts.Bridge.Mep
{
    using System.Collections.Generic;
    using System.Linq;

    /// <summary>A piping or duct system type of the model.</summary>
    internal sealed class MepSystem
    {
        /// <param name="runs">How many pipes or ducts of the model are of this type.</param>
        public MepSystem(long id, string name, string classification, int runs)
        {
            Id = id;
            Name = name;
            Classification = classification;
            Runs = runs;
        }

        public long Id { get; }

        public string Name { get; }

        public string Classification { get; }

        public int Runs { get; }
    }

    /// <summary>
    /// The system type of a new pipe or duct when the call names none: that of the element it is joined to, else the one that most runs have.
    /// The first type of a model is there by chance (a refrigerant line in one, sprinklers in the next).
    /// </summary>
    internal static class MepSystems
    {
        /// <param name="types">Not empty.</param>
        /// <param name="joined">The elements that the run is joined to, each with its system type, or with the classification that its connector asks for.</param>
        /// <param name="usual">The classification to take in a model without runs.</param>
        /// <returns>The type, and the rest of the sentence "used 'X'".</returns>
        public static (MepSystem Type, string Why) Choose(IReadOnlyList<MepSystem> types, IReadOnlyList<(long Element, long? Type, string? Classification)> joined, string usual)
        {
            var known = joined.Select(j => (j.Element, Type: types.FirstOrDefault(t => t.Id == j.Type))).Where(j => j.Type != null).ToList();
            if (known.Count > 0)
            {
                var others = known.Where(k => k.Type!.Id != known[0].Type!.Id).Select(k => k.Element + " has '" + k.Type!.Name + "'").ToList();
                return (known[0].Type!, " like " + known[0].Element + ", which it is joined to" + (others.Count > 0 ? "; " + string.Join(", ", others) : string.Empty));
            }

            var sorted = types.OrderByDescending(t => t.Runs).ThenByDescending(t => t.Classification == usual).ToList();
            foreach (var (element, _, classification) in joined)
            {
                if (sorted.FirstOrDefault(t => t.Classification == classification) is { } asked)
                {
                    return (asked, " because the connector of " + element + " is for " + classification);
                }
            }

            var all = types.Sum(t => t.Runs);
            return (sorted[0], all > 0 ? ", which most runs of this kind have (" + sorted[0].Runs + " of " + all + ")" : "; the model has no run of this kind yet");
        }
    }
}
