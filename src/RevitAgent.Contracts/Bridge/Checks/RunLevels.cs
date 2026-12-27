namespace RevitAgent.Contracts.Bridge.Checks
{
    using System;
    using System.Collections.Generic;
    using System.Linq;

    /// <summary>
    /// The run that a fitting belongs to. Revit keeps no level for a cap or a tray fitting that was placed by its connector, but the run it is
    /// connected to has one.
    /// </summary>
    public static class RunLevels
    {
        private const int Most = 200; // a chain of fittings, never a whole network

        /// <summary>The nearest run with a level that can be reached from joint to joint; of several equally near the one with the lowest id. Null when there is none.</summary>
        /// <param name="joined">The ids of what an element is connected to.</param>
        /// <param name="hasLevel">It is a run and has a level.</param>
        /// <param name="goesOn">A fitting: the way leads through it. Not through equipment, where a run ends.</param>
        public static long? Nearest(long start, Func<long, IEnumerable<long>> joined, Func<long, bool> hasLevel, Func<long, bool> goesOn)
        {
            var seen = new HashSet<long> { start };
            var ring = new List<long> { start };
            while (ring.Count > 0 && seen.Count <= Most)
            {
                var next = ring.SelectMany(joined).Where(seen.Add).OrderBy(id => id).ToList();
                foreach (var id in next)
                {
                    if (hasLevel(id))
                    {
                        return id;
                    }
                }

                ring = next.Where(goesOn).ToList();
            }

            return null;
        }
    }
}
