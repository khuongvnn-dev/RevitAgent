namespace RevitAgent.Contracts.Bridge.Mep
{
    using System;
    using System.Collections.Generic;
    using System.Linq;

    /// <summary>
    /// Which type is meant when a call names only a family that has several, "Round Elbow" with the types "1 D" and "1.5 D". The first one of
    /// the list is a guess that moves the ends of the runs; the type of the run mostly says which one belongs there.
    /// </summary>
    internal static class TypeChoice
    {
        private const int MaxNames = 10;

        /// <summary>The types in the order in which to try them: those that the run asks for, then those that the model uses most, then as they come.</summary>
        /// <param name="routed">What the type of the run has for this part and size, in its order; also types that nobody named.</param>
        /// <param name="uses">How often a type stands in the model at this size, and at any. Asked only when it decides, because it reads the model.</param>
        public static IEnumerable<long> Order(IReadOnlyList<long> types, IReadOnlyCollection<long> routed, Func<long, (int SameSize, int All)> uses)
        {
            var asked = routed.Where(types.Contains).Distinct().ToList();
            foreach (var type in asked)
            {
                yield return type;
            }

            var rest = types.Except(asked).ToList();
            var used = rest.Count < 2 ? new Dictionary<long, (int SameSize, int All)>() : rest.ToDictionary(t => t, uses);
            foreach (var type in rest.Count < 2 ? rest : rest.OrderByDescending(t => used[t].SameSize).ThenByDescending(t => used[t].All).ToList())
            {
                yield return type;
            }
        }

        /// <summary>What the caller has to know about the choice; null when he named the type himself or the type of the run decided.</summary>
        public static string? Note(string family, IReadOnlyList<string> types, string took, bool routed) => types.Count < 2 || routed
            ? null
            : "'" + family + "' has the types " + string.Join(", ", types.Take(MaxNames)) + (types.Count > MaxNames ? " (+" + (types.Count - MaxNames) + " more)" : string.Empty) + ": took " + took + ".";
    }
}
