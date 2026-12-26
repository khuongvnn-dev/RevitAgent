namespace RevitAgent.Contracts.Bridge
{
    using System;
    using System.Collections.Generic;
    using System.Globalization;
    using System.Linq;
    using System.Text.RegularExpressions;

    /// <summary>
    /// Joins the errors of a list so that each text is told once: "items[0-29] (wall) have unknown height". A list of 146 items that all have the
    /// same mistake would else be answered with 146 times the same names. Plain C# for net48 and net8+.
    /// </summary>
    public static class ItemErrors
    {
        private const int MaxRanges = 10;
        private const string Allowed = "; allowed: ";

        private static readonly Regex Entry = new Regex(@"^(\w+)\[(\d+)\](?=[ .:])(.*)$", RegexOptions.Singleline);

        /// <param name="errors">Texts that begin with the place of an entry, such as "items[3] (wall): ..."; others stay as they are.</param>
        /// <returns>In the order in which each text came first.</returns>
        public static List<string> Join(IEnumerable<string> errors)
        {
            var groups = errors.Select(e => (Text: e, Match: Entry.Match(e)))
                .GroupBy(e => e.Match.Success ? e.Match.Groups[1].Value + e.Match.Groups[3].Value : e.Text)
                .Select(g => g.First().Match is { Success: true } first && g.Count() > 1
                    ? first.Groups[1].Value + "[" + Ranges(g.Select(e => int.Parse(e.Match.Groups[2].Value, CultureInfo.InvariantCulture))) + "]" + Many(first.Groups[3].Value)
                    : g.First().Text);
            var lists = new HashSet<string>(StringComparer.Ordinal);
            return groups.Select(text => text.IndexOf(Allowed, StringComparison.Ordinal) is var at && at >= 0 && !lists.Add(text.Substring(at)) ? text.Substring(0, at) + Allowed + "the same" : text).ToList();
        }

        /// <summary>"0-29, 31"</summary>
        private static string Ranges(IEnumerable<int> numbers)
        {
            var ranges = new List<(int From, int To)>();
            foreach (var n in numbers.Distinct().OrderBy(n => n))
            {
                if (ranges.Count > 0 && ranges[ranges.Count - 1].To == n - 1)
                {
                    ranges[ranges.Count - 1] = (ranges[ranges.Count - 1].From, n);
                }
                else
                {
                    ranges.Add((n, n));
                }
            }

            return string.Join(", ", ranges.Take(MaxRanges).Select(r => r.From == r.To ? r.From.ToString(CultureInfo.InvariantCulture) : r.From + "-" + r.To))
                + (ranges.Count > MaxRanges ? " and " + ranges.Skip(MaxRanges).Sum(r => r.To - r.From + 1) + " more" : string.Empty);
        }

        private static string Many(string text) => Regex.Replace(text, @"^((?: \([^)]*\))? )(has|needs|is) ", m => m.Groups[1].Value + (m.Groups[2].Value == "has" ? "have" : m.Groups[2].Value == "is" ? "are" : "need") + " ");
    }
}
