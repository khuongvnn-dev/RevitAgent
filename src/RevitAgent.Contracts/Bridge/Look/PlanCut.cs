namespace RevitAgent.Contracts.Bridge.Look
{
    using System;
    using System.Collections.Generic;
    using System.Linq;

    /// <summary>
    /// The heights of a plan that shows the asked elements: cut as in a floor plan through doors, windows, walls and columns, or just above
    /// the elements when they lie higher or are looked at from above (a duct under the ceiling is above the cut of a floor plan, so no such
    /// plan shows it). Feet from the origin of the model. Compiled into the Bridge as linked source; plain C# for net48 and net8+.
    /// </summary>
    public sealed class PlanCut
    {
        private const double Millimeter = 1 / 304.8;
        private const double Usual = 1200 * Millimeter;
        private const double Above = 100 * Millimeter;
        private const double Storey = 500 * Millimeter;

        private PlanCut(double cut, double top, double bottom)
        {
            Cut = cut;
            Top = top;
            Bottom = bottom;
        }

        public double Cut { get; }

        public double Top { get; }

        public double Bottom { get; }

        /// <summary>One asked element: its lowest and highest point, and whether a plan shows it cut.</summary>
        public readonly struct Part
        {
            public Part(double low, double high, bool isCut)
            {
                Low = low;
                High = high;
                IsCut = isCut;
            }

            public double Low { get; }

            public double High { get; }

            public bool IsCut { get; }
        }

        /// <param name="floor">The elevation of the level of the plan.</param>
        public static PlanCut Of(double floor, IReadOnlyList<Part> asked)
        {
            var low = asked.Min(p => p.Low);
            var high = asked.Max(p => p.High);
            var cuts = asked.Where(p => p.IsCut && p.High - p.Low > Above).ToList();
            var cut = high + Above;
            if (cuts.Count > 0)
            {
                // The usual height when it meets as many of them as any other one; else the middle of the part they share (a high window).
                var heights = new[] { floor + Usual }.Concat(cuts.Select(p => (p.Low + p.High) / 2)).ToList();
                cut = heights.OrderByDescending(h => cuts.Count(p => p.Low < h && h < p.High)).ThenBy(h => heights.IndexOf(h)).First();
            }

            return new PlanCut(cut, Math.Max(cut, high) + Above, Math.Min(Math.Min(low, floor), cut) - Above);
        }

        /// <summary>
        /// The index of the level under the elements: the highest one not above <paramref name="low"/>. A slab hangs under its own level, so
        /// half a meter does not count. The lowest level when all are above; -1 when there is none.
        /// </summary>
        public static int LevelUnder(IReadOnlyList<double> levels, double low)
        {
            var order = Enumerable.Range(0, levels.Count).OrderBy(i => levels[i]).ToList();
            return order.Count == 0 ? -1 : order.Where(i => levels[i] <= low + Storey).DefaultIfEmpty(order[0]).Last();
        }
    }
}
