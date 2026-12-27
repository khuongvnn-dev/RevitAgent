namespace RevitAgent.Contracts.Bridge.Checks
{
    using System;
    using System.Collections.Generic;
    using System.Linq;

    /// <summary>
    /// The sleeves of a clash check, each with the runs that go through it. A sleeve does not clash with what it is made for: its own run, and
    /// the wall or beam it stands in. With everything else it does, also with another sleeve.
    /// </summary>
    public sealed class SleeveSet
    {
        private const int Shown = 10;

        private readonly Dictionary<string, List<long>> _runs = new Dictionary<string, List<long>>(StringComparer.Ordinal);
        private readonly List<string> _families;

        /// <param name="bodies">What may be a sleeve, with the name of its family.</param>
        /// <param name="around">Which of them stands around which run (<see cref="Clashes.IsSleeve"/>).</param>
        /// <param name="families">Families that are sleeves for another reason: the caller says so, or one that is not in <paramref name="bodies"/> stands around a run.</param>
        public SleeveSet(IEnumerable<(string Key, string Family)> bodies, IEnumerable<(string Key, long Run)> around, IEnumerable<string>? families = null)
        {
            var all = bodies.ToList();
            var runs = around.ToLookup(a => a.Key, a => a.Run, StringComparer.Ordinal);
            var known = new HashSet<string>(all.Where(b => runs.Contains(b.Key)).Select(b => b.Family).Concat(families ?? Enumerable.Empty<string>()), StringComparer.Ordinal);
            foreach (var body in all.Where(b => known.Contains(b.Family)))
            {
                _runs[body.Key] = runs[body.Key].Distinct().ToList(); // none: made for a run that is not drawn yet
            }

            _families = all.Where(b => _runs.ContainsKey(b.Key)).Select(b => b.Family).Distinct().OrderBy(f => f, StringComparer.Ordinal).ToList();
        }

        public int Count => _runs.Count;

        public bool Contains(string key) => _runs.ContainsKey(key);

        /// <summary>The element belongs to a run that goes through the sleeve: a piece or a fitting of it.</summary>
        public bool IsItsOwn(string key, long element, RunGraph graph) =>
            _runs.TryGetValue(key, out var runs) && runs.Any(r => graph.RunOf(r) == graph.RunOf(element) || graph.AreJoined(r, element));

        /// <summary>A sleeve, and something that sleeves are put into.</summary>
        /// <param name="category">The built-in category of the other element.</param>
        public bool IsInItsPlace(string key, string? category) => Contains(key) && Array.IndexOf(CheckVocabulary.SleeveHosts, category) >= 0;

        /// <summary>
        /// The host is solid inside the sleeve, so nobody made the hole. False when there is one that is only narrower than the sleeve is outside.
        /// </summary>
        /// <param name="common">Around what the sleeve and the host both fill: for a tube a ring, with its middle inside the tube.</param>
        public static bool IsUncut(Box common, TriMesh host) => host.Contains((common.Min + common.Max) * 0.5);

        /// <summary>One sentence about the sleeves that share material with their hosts; null when there are none.</summary>
        /// <param name="standing">Uncut is null where it could not be told.</param>
        public string? Note(IReadOnlyCollection<(string Sleeve, string Host, bool? Uncut)> standing)
        {
            if (standing.Count == 0)
            {
                return null;
            }

            int Sleeves(Func<(string Sleeve, string Host, bool? Uncut), bool> which) => standing.Where(which).Select(s => s.Sleeve).Distinct().Count();
            var (uncut, narrow) = (standing.Where(s => s.Uncut == true).ToList(), Sleeves(s => s.Uncut == false));
            return Sleeves(_ => true) + " sleeve(s) stand in the material of a wall, floor, roof or structure: their place, no clash (family '" + string.Join("', '", _families.Take(Shown)) + "')."
                + (uncut.Count == 0 ? string.Empty : " The host is not cut there at " + Sleeves(s => s.Uncut == true) + " of them: tell the structural engineer (" + string.Join(", ", uncut.Take(Shown).Select(s => s.Sleeve + " in " + s.Host)) + (uncut.Count > Shown ? ", ..." : string.Empty) + ").")
                + (narrow == 0 ? string.Empty : " At " + narrow + " the hole of the host is narrower than the outside of the sleeve.");
        }
    }
}
