namespace RevitAgent.Contracts.Bridge.Checks
{
    using System;
    using System.Collections.Generic;
    using System.Linq;

    /// <summary>
    /// The opening that a door or window cuts into its wall, for a family without a body of its own to measure. Points are in the coordinates of
    /// the family: x along the wall, 0 in the opening, z up. Lengths are feet.
    /// </summary>
    internal static class HostHole
    {
        private const double Millimeter = 1 / 304.8;
        private const double Straight = Millimeter;
        private const double AtBottom = 100 * Millimeter;
        private const double About = 300 * Millimeter; // a rough opening is larger, another opening much more

        /// <param name="edges">The straight edges of the wall.</param>
        /// <param name="bottom">Where the opening begins: the sill.</param>
        /// <param name="width">What it should be about; the space between two neighbours is something else.</param>
        /// <returns>Null when the wall shows no such opening, or one that goes up to its top.</returns>
        public static Box? Around(IEnumerable<(P3 From, P3 To)> edges, double bottom, double width)
        {
            var all = edges.ToList();
            var top = all.Count == 0 ? 0 : all.Max(e => Math.Max(e.From.Z, e.To.Z));
            var jambs = all.Where(e => Math.Abs(e.From.X - e.To.X) < Straight && Math.Abs(e.From.Y - e.To.Y) < Straight)
                .Select(e => (e.From.X, e.From.Y, Low: Math.Min(e.From.Z, e.To.Z), High: Math.Max(e.From.Z, e.To.Z)))
                .Where(e => Math.Abs(e.Low - bottom) <= AtBottom && e.High - e.Low > AtBottom && e.High < top - Straight).ToList();
            var pairs = jambs.Where(l => l.X < 0).SelectMany(l => jambs.Where(r => r.X > 0 && Math.Abs(l.Low - r.Low) < Straight && Math.Abs(l.High - r.High) < Straight).Select(r => (Left: l, Right: r)))
                .Where(p => Math.Abs(p.Right.X - p.Left.X - width) <= About).OrderBy(p => p.Right.X - p.Left.X).Take(1).ToList();
            return pairs.Count == 0 ? (Box?)null
                : new Box(new P3(pairs[0].Left.X, Math.Min(pairs[0].Left.Y, pairs[0].Right.Y), pairs[0].Left.Low), new P3(pairs[0].Right.X, Math.Max(pairs[0].Left.Y, pairs[0].Right.Y), pairs[0].Left.High));
        }
    }
}
