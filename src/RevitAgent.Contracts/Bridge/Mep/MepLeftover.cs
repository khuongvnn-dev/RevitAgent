namespace RevitAgent.Contracts.Bridge.Mep
{
    using System.Collections.Generic;
    using System.Linq;

    /// <summary>
    /// When two networks of one kind are joined, Revit gives the runs of both to one of their two systems. The connection of a tap on the side
    /// of a run can stay in the other one: that system looks empty but stays in the model, and Revit warns that the elements of the first are
    /// "not connected in a single physical network" although every end is joined. This finds such systems.
    /// </summary>
    internal static class MepLeftover
    {
        /// <param name="connectors">All of one connected network: the element, the system of the connector, and whether a tap is joined there to the side of a run.</param>
        /// <returns>The systems that only taps still have, each with the system that the network belongs to now and the elements on both sides of the taps.</returns>
        public static IReadOnlyList<(long System, long Now, IReadOnlyList<long> Elements)> Find(IReadOnlyList<(long Element, long? System, bool IsTap)> connectors)
        {
            var ends = connectors.Where(c => !c.IsTap && c.System != null).GroupBy(c => c.System!.Value).OrderByDescending(g => g.Count()).ThenBy(g => g.Key).Select(g => g.Key).ToList();
            return ends.Count == 0 ? new List<(long, long, IReadOnlyList<long>)>()
                : connectors.Where(c => c.IsTap && c.System != null && !ends.Contains(c.System.Value)).GroupBy(c => c.System!.Value).OrderBy(g => g.Key)
                    .Select(g => (g.Key, ends[0], (IReadOnlyList<long>)g.Select(c => c.Element).Distinct().OrderBy(id => id).ToList())).ToList();
        }

        /// <summary>Whether such systems are gone and nothing else changed: the same connectors, all with a system, and only with those that the ends had before.</summary>
        public static bool IsClean(IReadOnlyList<(long Element, long? System, bool IsTap)> before, IReadOnlyList<(long Element, long? System, bool IsTap)> after)
        {
            var systems = new HashSet<long?>(before.Where(c => !c.IsTap).Select(c => c.System));
            return before.Select(c => (c.Element, c.IsTap)).OrderBy(c => c).SequenceEqual(after.Select(c => (c.Element, c.IsTap)).OrderBy(c => c))
                && before.Where(c => !c.IsTap).Select(c => (c.Element, c.System)).OrderBy(c => c).SequenceEqual(after.Where(c => !c.IsTap).Select(c => (c.Element, c.System)).OrderBy(c => c))
                && after.Where(c => c.IsTap).All(c => c.System != null && systems.Contains(c.System));
        }

        /// <summary>
        /// What speaks against deleting such a system, or null. A system can have several networks that are not connected, and its list of
        /// terminals does not name the runs of the others: nothing in the document but the two sides of the taps may belong to it.
        /// </summary>
        /// <param name="taps">The elements on both sides of the taps.</param>
        /// <param name="network">All elements of the network at hand: their connectors tell their systems, so a name counts for nothing there.</param>
        /// <param name="carriers">Every element of the document that belongs to the system by any of its lists or connectors.</param>
        /// <param name="named">The runs of the document that have its name as System Name. A hint only, but in doubt the system stays.</param>
        /// <param name="whole">Whether the document was read to its end for these lists.</param>
        public static string? Kept(IEnumerable<long> taps, IEnumerable<long> network, IEnumerable<long> carriers, IEnumerable<long> named, bool whole = true)
        {
            var others = carriers.Except(taps).OrderBy(id => id).ToList();
            var hints = named.Except(network).OrderBy(id => id).ToList();
            return others.Count > 0 ? "other elements belong to it: " + Text(others)
                : hints.Count > 0 ? "runs elsewhere have its name as System Name: " + Text(hints)
                : whole ? null : "the model was not looked at to the end for want of time, so other elements may belong to it";
        }

        /// <summary>Whether a System Name is that of a system; an element of several systems has them all, with commas between.</summary>
        public static bool HasName(string? value, string system) =>
            value != null && system.Length > 0 && (value.Trim() == system.Trim() || value.Split(',').Any(n => n.Trim() == system.Trim()));

        /// <summary>The note of a call that leaves such a system behind.</summary>
        /// <param name="kept">Why it was not deleted (<see cref="Kept"/>); null when deleting it did not help.</param>
        public static string Note(string system, long id, string now, IReadOnlyList<long> elements, string? kept) =>
            (kept == null ? "system '" + system + "' (id " + id + ") has no element of its own any more, only the tap connection of " + Text(elements)
                : "of this network only the tap connection of " + Text(elements) + " still belongs to system '" + system + "' (id " + id + "), which was not deleted: " + kept)
            + "; the network belongs to '" + now + "'. Everything is joined, but Revit can warn that '" + now + "' is not connected in a single physical network. Delete the tap and make it again now that both networks are one.";

        private static string Text(IReadOnlyList<long> ids) => string.Join(", ", ids.Take(10)) + (ids.Count > 10 ? " (+" + (ids.Count - 10) + " more)" : string.Empty);
    }
}
