namespace RevitAgent.Contracts.Bridge
{
    using System;
    using System.Collections.Generic;
    using System.Linq;
    using RevitAgent.Contracts.Bridge.Wire;

    /// <summary>
    /// How an answer lists the elements a call has made. The caller needs the id of every one, but the gateway cuts an answer of more than
    /// 120,000 characters in the middle. So only the first ones are described, the others come with their id, and an answer that still
    /// leaves some out says so and how to get them. Compiled into the Bridge as linked source; plain C# for net48 and net8+.
    /// </summary>
    internal static class NewElements
    {
        public const int MaxDescribed = 100;
        public const int MaxRows = 2000;
        public const int MaxIds = 5000;
        public const int MaxNotes = 100;
        public const int MaxPlaces = 250;

        /// <summary>The answer of model_create_elements: <c>created</c> (all of <paramref name="made"/>), <c>elements</c> and <c>notes</c>.</summary>
        /// <param name="row">The row of an element: its item and id.</param>
        /// <param name="describe">Adds to a row what the element is.</param>
        public static WireObject Created<T>(IReadOnlyList<T> made, Func<T, WireObject> row, Action<T, WireObject> describe, IReadOnlyList<string> notes)
        {
            var rows = made.Take(MaxRows).Select(row).ToList();
            for (var i = 0; i < Math.Min(rows.Count, MaxDescribed); i++)
            {
                describe(made[i], rows[i]);
            }

            var result = new WireObject { { "created", made.Count }, { "elements", rows } };
            var told = new List<string>();
            MarkCut(result, told, "elements", made.Count, MaxRows, "Give all items a common value with 'set' (Comments) and find them with model_query_elements, or create fewer items per call.");
            told.AddRange(notes.Take(MaxNotes));
            if (notes.Count > MaxNotes)
            {
                told.Add((notes.Count - MaxNotes) + " more notes are left out; create fewer items per call to see them.");
            }

            return WithNotes(result, told);
        }

        /// <summary>
        /// Adds what kinds that find their places themselves (sleeve, hanger) did at each place as <c>rows</c>, each with its item. They come
        /// with what needs attention first, so the end of a long list can be left out.
        /// </summary>
        public static WireObject WithRows(IEnumerable<(int Item, List<object?> Rows)> items, WireObject result)
        {
            var all = items.SelectMany(i => i.Rows.OfType<WireObject>().Select((r, n) => (i.Item, Row: r, Number: n))).ToList();
            if (all.Count == 0)
            {
                return result;
            }

            var shown = all.OrderBy(r => r.Number).Take(MaxPlaces).OrderBy(r => r.Item).ThenBy(r => r.Number).ToList(); // each item keeps its first ones
            foreach (var (item, row, _) in shown)
            {
                row["item"] = item;
            }

            result["rows"] = shown.Select(r => (object?)r.Row).ToList();
            if (shown.Count < all.Count)
            {
                result["rows_left_out"] = all.Count - shown.Count;
            }

            return result;
        }

        /// <summary>Adds the ids of copies as <c>new_ids</c>.</summary>
        public static void AddCopies(WireObject result, List<string> notes, IReadOnlyList<long> ids)
        {
            result["new_ids"] = ids.Take(MaxIds).ToList();
            MarkCut(result, notes, "new_ids", ids.Count, MaxIds, "Copy fewer elements per call to get every id.");
        }

        public static WireObject WithNotes(WireObject result, List<string> notes)
        {
            if (notes.Count > 0)
            {
                result["notes"] = notes;
            }

            return result;
        }

        private static void MarkCut(WireObject result, List<string> notes, string list, int total, int max, string rest)
        {
            if (total > max)
            {
                result["truncated"] = true;
                notes.Add("'" + list + "' has only the first " + max + " of " + total + " new elements. " + rest);
            }
        }
    }
}
