namespace RevitAgent.Contracts.Bridge
{
    using System;
    using System.Collections.Generic;
    using System.Globalization;
    using System.Linq;
    using System.Text.RegularExpressions;
    using RevitAgent.Contracts.Bridge.Wire;

    /// <summary>
    /// What family_read tells about a family beyond the names of its types, as far as it needs no Revit type: the kinds of its values, the
    /// sizes in its lookup tables and its connectors in words. Shared (linked source) by the Bridge, the gateway and the tests. Plain C#
    /// for net48 and net8+.
    /// </summary>
    public static class FamilyFacts
    {
        /// <summary>Kind of a value in millimetres.</summary>
        public const string Length = "length";

        /// <summary>Kind of a value in degrees.</summary>
        public const string Angle = "angle";

        /// <summary>Kind of a value that is true or false.</summary>
        public const string YesNo = "yes_no";

        public const string Text = "text";

        /// <summary>Kind of a value without a unit the gateway knows.</summary>
        public const string Number = "number";

        /// <summary>For the messages about a family type or a parameter that is not there.</summary>
        public const string SearchHint = "family_search with values=true shows the parameters and sizes of each type, and families that are not loaded yet.";

        /// <summary>The columns at the start of a lookup table among which the sizes are that it is looked up by; texts can stand before them.</summary>
        public const int MaxColumns = 8;

        private const int MaxKeys = 4;
        private const int MaxInUse = 8;

        /// <summary>65, 65.000, 2.5", 2 1/2", 1/2": one number, maybe with a unit behind it.</summary>
        private static readonly Regex Cell = new Regex(@"^\s*(?:(-?\d+(?:[.,]\d+)?)(?![\d.,/]))?\s*(?:(\d+)/(\d+))?[^\d]*$");

        /// <summary>The number in a cell of a lookup table; null when it is a text.</summary>
        public static double? CellNumber(string? cell)
        {
            var match = Cell.Match(cell ?? string.Empty);
            if (!match.Success || (!match.Groups[1].Success && !match.Groups[2].Success))
            {
                return null;
            }

            double Part(int group) => match.Groups[group].Success ? double.Parse(match.Groups[group].Value.Replace(',', '.'), CultureInfo.InvariantCulture) : 0;
            var below = Part(3);
            return Part(1) + (below > 0 ? Part(2) / below : 0);
        }

        /// <summary>
        /// The sizes a fitting is made in, out of its lookup table. Revit does not tell which columns the family looks up by. A column without
        /// a heading or with texts names the row; behind it come the keys, before the values: they are the first columns that together are
        /// different in every row. (An elbow has one, a tee or a reducer two or more.) Rows with an empty key are left out. When no column
        /// looks like a size, <c>columns</c> has the headings.
        /// </summary>
        /// <param name="columns">Heading and kind of the first columns, at least <see cref="MaxColumns"/> when there are so many.</param>
        /// <param name="rows">Their cells, in the unit of the kind; null for a text.</param>
        /// <param name="rowCount">How many rows the table has; more than <paramref name="rows"/> when it was not read to its end.</param>
        internal static WireObject SizeTable(string name, IReadOnlyList<(string? Name, string Kind)> columns, IReadOnlyList<IReadOnlyList<double?>> rows, int rowCount)
        {
            bool IsSize(int column) => !string.IsNullOrWhiteSpace(columns[column].Name) && rows.Count(r => r[column].HasValue) * 2 > rows.Count;
            var first = FirstOr(Enumerable.Range(0, columns.Count), IsSize, -1);
            var count = 0;
            if (rows.Count > 0 && first >= 0)
            {
                var most = Enumerable.Range(first, Math.Min(MaxKeys, columns.Count - first)).TakeWhile(IsSize).Count();
                var different = Distinct(rows, first, most).Count;
                count = Enumerable.Range(1, most).First(n => Distinct(rows, first, n).Count == different);
            }

            var table = new WireObject
            {
                { "name", name },
                { "keys", Enumerable.Range(Math.Max(first, 0), count).Select(c => (object?)new WireObject { { "name", columns[c].Name!.Trim() }, { "kind", columns[c].Kind } }).ToList() },
                { "rows", count == 0 ? new List<object?>() : Distinct(rows, first, count).Where(r => r.All(v => v.HasValue)).Select(r => (object?)r.Select(v => (object?)v).ToList()).ToList() },
                { "row_count", rowCount },
            };
            if (count == 0)
            {
                table["columns"] = columns.Select(c => (object?)c.Name).ToList();
            }

            return table;
        }

        /// <summary>"5000 of 7200 rows read"; null when nothing was left out. A size that was not read must not count as one that is not there.</summary>
        public static string? Cut(string what, int read, int all) =>
            read >= all ? null : read.ToString(CultureInfo.InvariantCulture) + " of " + all.ToString(CultureInfo.InvariantCulture) + " " + what + " read";

        /// <summary>A parameter that each instance has for itself, with the values most instances use, in their order.</summary>
        internal static WireObject InUse(string name, string kind, IEnumerable<double> values)
        {
            var distinct = values.GroupBy(v => v).OrderByDescending(g => g.Count()).Select(g => g.Key).ToList();
            return new WireObject
            {
                { "name", name },
                { "kind", kind },
                { "values", distinct.Take(MaxInUse).OrderBy(v => v).Select(v => (object?)v).ToList() },
                { "distinct", distinct.Count },
            };
        }

        /// <summary>"3 x pipe round": the connectors of a family by what they connect to and their shape, as the enums of the API name them.</summary>
        public static List<string> Connectors(IEnumerable<(string Domain, string Shape)> connectors) =>
            connectors.GroupBy(c => (Domain(c.Domain) + " " + (c.Shape == "Invalid" ? string.Empty : c.Shape.ToLowerInvariant())).Trim())
                .Select(g => g.Count().ToString(CultureInfo.InvariantCulture) + " x " + g.Key).ToList();

        private static string Domain(string domain)
        {
            switch (domain)
            {
                case "DomainPiping": return "pipe";
                case "DomainHvac": return "duct";
                case "DomainCableTrayConduit": return "cable tray or conduit";
                default: return domain.Replace("Domain", string.Empty).ToLowerInvariant();
            }
        }

        private static List<double?[]> Distinct(IReadOnlyList<IReadOnlyList<double?>> rows, int first, int count)
        {
            var seen = new HashSet<string>();
            return rows.Select(r => Enumerable.Range(first, count).Select(c => r[c]).ToArray())
                .Where(r => seen.Add(string.Join("|", r.Select(v => v?.ToString("R", CultureInfo.InvariantCulture))))).ToList();
        }

        private static int FirstOr(IEnumerable<int> numbers, Func<int, bool> fits, int none)
        {
            foreach (var n in numbers)
            {
                if (fits(n))
                {
                    return n;
                }
            }

            return none;
        }
    }
}
