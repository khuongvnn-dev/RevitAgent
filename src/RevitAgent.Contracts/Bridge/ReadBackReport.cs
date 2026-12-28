namespace RevitAgent.Contracts.Bridge
{
    using System;
    using System.Collections;
    using System.Collections.Generic;
    using System.Linq;
    using RevitAgent.Contracts.Bridge.Wire;

    /// <summary>
    /// Puts what <see cref="Comparison"/> found into the answer of a model-changing tool: one line for the whole call, the differences on the
    /// row of each element, and which items a warning of Revit is about. Compiled into the Bridge as linked source; plain C# for net48 and net8+.
    /// </summary>
    internal static class ReadBackReport
    {
        public const string Line = "read_back";
        public const string Differs = "differs";
        public const string Changes = "changes";
        public const int MaxElements = 40; // whose differences are told: an answer of more than 120,000 characters is cut
        public const int MaxPerElement = 5;
        public const int MaxOthers = 30;

        /// <summary>"37 of 37 as asked" or "2 of 37 differ from what was asked".</summary>
        public static string Summary(int compared, int differing) => differing == 0
            ? compared + " of " + compared + " as asked"
            : differing + " of " + compared + " differ from what was asked: see 'differs'";

        /// <summary>
        /// Adds the line and the differences to <paramref name="result"/>. An element that has no row in <c>elements</c>, because only the first
        /// ones are shown, gets a short one. Elements of which nothing could be compared do not count.
        /// </summary>
        public static void Attach(WireObject result, IEnumerable<(long Id, Comparison Check)> checks)
        {
            var all = checks.ToList();
            var skipped = all.SelectMany(c => c.Check.Skipped.Select(s => (c.Id, s.What, s.Why))).GroupBy(s => s.What).ToList();
            if (skipped.Count > 0)
            {
                result["notes"] = (result["notes"] as IEnumerable ?? new List<object?>()).Cast<object?>()
                    .Concat(skipped.Select(s => (object?)("'" + s.Key + "' was written on " + s.Select(x => x.Id).Distinct().Count() + " element(s) but not compared: " + s.First().Why + "."))).ToList();
            }

            var compared = all.Where(c => c.Check.Count > 0).ToList();
            if (compared.Count == 0)
            {
                return;
            }

            var differing = compared.Where(c => c.Check.Differs.Count > 0).ToList();
            result[Line] = Summary(compared.Count, differing.Count) + (differing.Count > MaxElements ? " (the first " + MaxElements + " are shown)" : string.Empty);
            if (differing.Count == 0)
            {
                return;
            }

            var rows = (result["elements"] as IEnumerable ?? new List<object?>()).Cast<object?>().ToList();
            var byId = rows.OfType<WireObject>().Where(r => r["id"] != null).GroupBy(r => Convert.ToInt64(r["id"])).ToDictionary(g => g.Key, g => g.First());
            foreach (var (id, check) in differing.Take(MaxElements))
            {
                if (!byId.TryGetValue(id, out var row))
                {
                    byId[id] = row = new WireObject { { "id", id } };
                    rows.Add(row);
                }

                row[Differs] = check.Differs.Take(MaxPerElement).ToList();
            }

            result["elements"] = rows;
        }

        /// <summary>
        /// The notes of all items, each text once with the items it is for: "items[0-3, 7]: type not given: used 'Generic - 200mm'."
        /// A call that makes forty walls says the same default forty times otherwise.
        /// </summary>
        public static List<string> Grouped(IEnumerable<(int Item, string Note)> notes) =>
            notes.GroupBy(n => n.Note, n => n.Item).Select(g => "items[" + Numbers(g) + "]: " + g.Key).ToList();

        /// <summary>0, 1, 2, 5 as "0-2, 5".</summary>
        internal static string Numbers(IEnumerable<int> items)
        {
            var parts = new List<string>();
            var sorted = items.Distinct().OrderBy(i => i).ToList();
            for (var i = 0; i < sorted.Count; i++)
            {
                var last = i;
                while (last + 1 < sorted.Count && sorted[last + 1] == sorted[last] + 1)
                {
                    last++;
                }

                parts.Add(last - i > 1 ? sorted[i] + "-" + sorted[last] : string.Join(", ", sorted.Skip(i).Take(last - i + 1)));
                i = last;
            }

            return string.Join(", ", parts);
        }

        /// <summary>Tells for each of Revit's warnings which items of the call made the elements it names.</summary>
        public static void NameItems(WireObject result, Func<long, int?> itemOf)
        {
            foreach (var warning in (result["warnings"] as IEnumerable ?? new object[0]).OfType<WireObject>())
            {
                var items = (warning["element_ids"] as IEnumerable ?? new object[0]).Cast<object?>().Where(id => id != null)
                    .Select(id => itemOf(Convert.ToInt64(id))).Where(i => i.HasValue).Select(i => i!.Value).Distinct().OrderBy(i => i).ToList();
                if (items.Count > 0)
                {
                    warning["items"] = items;
                }
            }
        }

        /// <summary>Two lists of such elements as one: one that is in both has one row, with the changes of both. The first list is the more important one.</summary>
        public static List<WireObject> Together(IReadOnlyList<WireObject> first, IReadOnlyList<WireObject> second)
        {
            var all = first.ToList();
            foreach (var row in second)
            {
                if (first.FirstOrDefault(r => Convert.ToInt64(r["id"]) == Convert.ToInt64(row["id"])) is not { } same)
                {
                    all.Add(row);
                    continue;
                }

                foreach (var key in row.Keys.ToList())
                {
                    same[key] = key == Changes && same[key] is IEnumerable known && row[key] is IEnumerable more ? known.Cast<object?>().Concat(more.Cast<object?>()).ToList() : row[key];
                }
            }

            return all;
        }

        /// <summary>Elements that were in the model before and changed with the call, though nobody asked for it.</summary>
        public static void AddOthers(WireObject result, IReadOnlyList<WireObject> others)
        {
            if (others.Count == 0)
            {
                return;
            }

            result["also_changed"] = others.Take(MaxOthers).ToList();
            if (others.Count > MaxOthers)
            {
                result["also_changed_total"] = others.Count;
            }
        }
    }
}
