namespace RevitAgent.Contracts.Bridge.AlongRuns
{
    using System;
    using System.Collections.Generic;
    using System.Linq;
    using RevitAgent.Contracts.Bridge.Checks;

    /// <summary>
    /// Short pieces between fittings that follow each other. The rule leaves no place for a hanger on any of them. That is right for one
    /// piece, but many of them together are longer than the spacing and would hang nowhere. Feet.
    /// </summary>
    public sealed class HangerChain
    {
        private const double LeastPart = 50 / 304.8; // a clamp needs this much of the pipe

        private HangerChain(List<HangerLine> lines, double length)
        {
            Lines = lines;
            Length = length;
            var ends = lines.SelectMany(l => new[] { l.From, l.Point(l.Length) }).ToList();
            Ends = ends.SelectMany(a => ends.Select(b => (From: a, To: b))).OrderByDescending(p => p.From.DistanceTo(p.To)).First();
            foreach (var line in lines)
            {
                if (line.LongestFree() is { } free && free.Length >= LeastPart && !(free.Length <= Free))
                {
                    (Holder, At, Free) = (line, free.At, free.Length);
                }
            }
        }

        public List<HangerLine> Lines { get; }

        /// <summary>All pieces with the fittings between them.</summary>
        public double Length { get; }

        /// <summary>The two ends that are farthest from each other.</summary>
        public (P3 From, P3 To) Ends { get; }

        /// <summary>The line with the longest free part, for one hanger closer to the fittings than the rule wants; null when no part is free.</summary>
        public HangerLine? Holder { get; }

        /// <summary>The place on <see cref="Holder"/>.</summary>
        public double At { get; }

        private double? Free { get; }

        /// <summary>The next hangers before and behind the chain stand <paramref name="fromEnd"/> away from it; from one to the other is more than the spacing.</summary>
        public bool NeedsHanger(double spacing, double fromEnd) => Length + (2 * fromEnd) > spacing + UpToTable.Same;

        /// <summary>One hanger in the middle would leave more than the spacing on one side.</summary>
        public bool NeedsMore(double spacing, double fromEnd) => Length + (2 * fromEnd) > (2 * spacing) + UpToTable.Same;

        /// <param name="bare">The lines on which the rule leaves no place.</param>
        /// <param name="joined">Whether two pieces are connected directly or by one fitting (<see cref="RunGraph.AreJoined"/>).</param>
        public static List<HangerChain> Of(IEnumerable<HangerLine> bare, Func<long, long, bool> joined)
        {
            var chains = new List<HangerChain>();
            var left = bare.ToList();
            while (left.Count > 0)
            {
                var lines = new List<HangerLine> { left[0] };
                var length = left[0].Length;
                left.RemoveAt(0);
                for (var i = 0; i < lines.Count; i++)
                {
                    foreach (var next in left.Where(l => l.Pieces.Any(p => lines[i].Pieces.Any(q => joined(p.Id, q.Id)))).ToList())
                    {
                        lines.Add(next);
                        left.Remove(next);
                        length += next.Length + Apart(lines[i], next);
                    }
                }

                chains.Add(new HangerChain(lines, length));
            }

            return chains;
        }

        /// <summary>The way through the fitting between two lines; a branch starts somewhere along the other line.</summary>
        private static double Apart(HangerLine a, HangerLine b)
        {
            double FromEnds(HangerLine end, HangerLine line) =>
                new[] { end.From, end.Point(end.Length) }.Min(p => Checks.Lines.ToPiece(p, line.From, line.Point(line.Length)).Distance);
            return Math.Min(FromEnds(a, b), FromEnds(b, a));
        }
    }
}
