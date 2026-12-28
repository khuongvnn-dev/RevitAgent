namespace RevitAgent.Contracts.Bridge.AlongRuns
{
    using System;
    using System.Collections.Generic;
    using System.Linq;

    /// <summary>
    /// Looks for a wider hanger among the types of a model when the type asked for is too narrow for runs side by side. Each type has to be placed
    /// once to be measured, so only some are: one of each family first, because a family with a type for each pipe size would use them all up.
    /// </summary>
    public static class HangerTypes
    {
        /// <summary>So many types are measured at most.</summary>
        public const int Most = 12;

        /// <summary>Measures types until all or <see cref="Most"/> are known.</summary>
        /// <param name="types">Family and name of the types that can be placed, without the one asked for.</param>
        /// <param name="asked">The family of the type asked for: it comes first, or not at all when it is a ring.</param>
        /// <param name="measure">Gets the number of a type; false when the other types of its family are of no use then: it is a ring, or its width can be set.</param>
        /// <returns>The types that were measured, in this order, and how many were not because of the limit.</returns>
        public static (List<int> Tried, int Left) Try(IReadOnlyList<(string Family, string Type)> types, string asked, bool askedIsRing, Func<int, bool> measure)
        {
            var families = Enumerable.Range(0, types.Count).GroupBy(i => types[i].Family).Where(g => !(askedIsRing && g.Key == asked))
                .OrderByDescending(g => g.Key == asked).ThenBy(g => g.Key, StringComparer.Ordinal)
                .Select(g => new Queue<int>(g.OrderBy(i => types[i].Type, StringComparer.Ordinal))).ToList();
            var tried = new List<int>();
            while (families.Count > 0)
            {
                foreach (var family in families)
                {
                    if (tried.Count == Most)
                    {
                        return (tried, families.Sum(f => f.Count));
                    }

                    tried.Add(family.Dequeue());
                    if (!measure(tried[tried.Count - 1]))
                    {
                        family.Clear();
                    }
                }

                families.RemoveAll(f => f.Count == 0);
            }

            return (tried, 0);
        }

        /// <summary>The end of the note about the type asked for, when stand-ins are made because no other one is wide enough. It must not advise what cannot help.</summary>
        /// <param name="left">Of <see cref="Try"/>.</param>
        /// <param name="hosted">Hanger types of the model that stand on a ceiling, wall or face and cannot be placed along a run.</param>
        public static string NoneWider(int tried, int left, int hosted) =>
            (left == 0 ? " and no hanger family of the model" + (hosted > 0 ? " that can be placed here" : string.Empty) + " is wider, so stand-ins are there: load or make a wider type and send the item again with rule.replace true."
                : " and none of the " + tried + " other hanger types that were measured is wider, so stand-ins are there: pass a wide one as 'type' with rule.replace true. " + left + " more hanger type(s) of the model were not measured.")
            + (hosted > 0 ? " " + hosted + " hanger type(s) stand on a ceiling, wall or face, which this kind does not place." : string.Empty);
    }
}
