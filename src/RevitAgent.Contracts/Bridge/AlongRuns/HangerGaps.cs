namespace RevitAgent.Contracts.Bridge.AlongRuns
{
    using System;
    using System.Collections.Generic;
    using System.Linq;
    using RevitAgent.Contracts.Bridge.Checks;

    /// <summary>One straight line of runs with the hangers that stand on it in the end, new or not.</summary>
    public sealed class HangerSpan
    {
        /// <param name="gap">The longest part without a hanger.</param>
        /// <param name="spacing">The largest distance the rule allows; null when it has none for this size.</param>
        /// <param name="why">Why hangers are missing, as in the row; null when nothing tells it.</param>
        public HangerSpan(IReadOnlyCollection<long> runs, double length, double gap, double? spacing, int stands, string? why) =>
            (Runs, Length, Gap, Spacing, Stands, Why) = (runs, length, gap, spacing, stands, why);

        public IReadOnlyCollection<long> Runs { get; }

        public double Length { get; }

        public double Gap { get; }

        public double? Spacing { get; }

        public int Stands { get; }

        public string? Why { get; }

        public bool IsBare => Stands == 0;

        /// <summary>It does not hang as the rule asks.</summary>
        public bool IsOpen => IsBare || Gap > Spacing + (1 / 304.8);
    }

    /// <summary>
    /// What the kind hanger tells at the top of its answer about runs that do not hang as asked. Rows are read late or never, and an item that
    /// placed nothing has no element that could differ.
    /// </summary>
    public static class HangerGaps
    {
        private const int MostWhys = 3;

        /// <summary>For the notes of the item; null when every line hangs.</summary>
        /// <param name="spans">The lines that need hangers.</param>
        public static string? Note(IReadOnlyCollection<HangerSpan> spans, CheckUnit unit)
        {
            var (bare, wide) = (spans.Where(s => s.IsBare).ToList(), spans.Where(s => s.IsOpen && !s.IsBare).ToList());
            if (bare.Count + wide.Count == 0)
            {
                return null;
            }

            var parts = new List<string>();
            if (bare.Count > 0)
            {
                parts.Add("no hanger at all on " + bare.Count + " of " + spans.Count + " straight line(s), " + unit.Text(bare.Sum(s => s.Length)) + " of runs, " + HangerNames.Ids(bare.SelectMany(s => s.Runs)) + Whys(bare));
            }

            if (wide.Count > 0)
            {
                var worst = wide.OrderByDescending(s => s.Gap - s.Spacing).First();
                parts.Add("a part longer than the spacing without a hanger on " + wide.Count + " of " + spans.Count + ", up to " + unit.Text(worst.Gap) + " where " + unit.Text(worst.Spacing!.Value) + " is asked, "
                    + HangerNames.Ids(wide.SelectMany(s => s.Runs)) + Whys(wide));
            }

            return "NOT HUNG AS ASKED: " + string.Join("; ", parts) + ". Each has its row first in 'rows'. Give them other hosts or a larger rule.reach, add beams or bearers above them, or support them from below.";
        }

        /// <summary>The line of the read-back with the items whose runs do not hang as asked: "6 of 6 as asked" would read as if they did.</summary>
        /// <param name="items">Per item how many of its lines are open, and of how many.</param>
        public static string? Line(string? line, IEnumerable<(int Item, int Open, int Lines)> items)
        {
            var open = items.Where(i => i.Open > 0).Select(i => "items[" + i.Item + "] " + i.Open + " of " + i.Lines + " straight line(s)").ToList();
            return open.Count == 0 ? line : (line == null ? string.Empty : line + "; ") + "NOT hung as asked: " + string.Join(", ", open) + ", see 'notes'";
        }

        private static string Whys(IEnumerable<HangerSpan> spans)
        {
            var whys = spans.Where(s => s.Why != null).GroupBy(s => s.Why!).OrderByDescending(g => g.Count()).ThenBy(g => g.Key, StringComparer.Ordinal).ToList();
            return whys.Count == 0 ? string.Empty : " (" + string.Join("; ", whys.Take(MostWhys).Select(g => g.Key)) + (whys.Count > MostWhys ? "; and " + (whys.Count - MostWhys) + " other reason(s)" : string.Empty) + ")";
        }
    }

    /// <summary>Whether each rod of a hanger ends at the structure, and not only the middle between them.</summary>
    public static class HangerRods
    {
        /// <param name="gaps">For each rod how far it ends below the structure over it, less than 0 when it goes into it; null when nothing is above it.</param>
        public static bool AnyInAir(IReadOnlyCollection<double?> gaps) => gaps.Any(g => g == null);

        /// <summary>What is wrong with the rods; null when they all end at the structure, or all miss it by the same: that is told as to_structure.</summary>
        public static string? Told(IReadOnlyCollection<double?> gaps, CheckUnit unit)
        {
            var missing = gaps.Count(g => g == null);
            if (missing > 0)
            {
                return missing + " of its " + gaps.Count + " rods have nothing above them: the beam is narrower than the hanger or lies along the run, so they need a piece across under it";
            }

            var (low, high) = (gaps.Min() ?? 0, gaps.Max() ?? 0);
            return high - low <= Overhead.Step ? null
                : "the structure slopes across the run: "
                    + string.Join(" and ", new[] { high > Overhead.Step / 2 ? "one rod ends " + unit.Text(high) + " below it" : null, low < -Overhead.Step / 2 ? "one goes " + unit.Text(-low) + " into it" : null }.Where(t => t != null))
                    + ", because the rods of this family have one length";
        }
    }
}
