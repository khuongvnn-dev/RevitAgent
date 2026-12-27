namespace RevitAgent.Contracts.Bridge.Checks
{
    using System;
    using System.Collections.Generic;
    using System.Linq;

    /// <summary>A straight element on the line of a design item, or one of several that answer for it together. Lengths are feet.</summary>
    internal sealed class DesignPiece
    {
        /// <param name="giveFrom">How far this end may lie along the line from where it was asked: Revit joined it to something there and moved it.</param>
        public DesignPiece(P3 from, P3 to, double giveFrom = 0, double giveTo = 0) => (From, To, GiveFrom, GiveTo) = (from, to, giveFrom, giveTo);

        public P3 From { get; }

        public P3 To { get; }

        public double GiveFrom { get; }

        public double GiveTo { get; }

        internal DesignPiece Along(P3 way) => (To - From).Dot(way) >= 0 ? this : new DesignPiece(To, From, GiveTo, GiveFrom);
    }

    /// <summary>
    /// Compares the pieces on a line with the line as it was designed. In which direction an element was drawn does not count, and the line of
    /// a wall that was split by another one is still that line.
    /// </summary>
    internal static class DesignLine
    {
        /// <summary>Compares in plan.</summary>
        public static void Compare(Comparison check, P3 from, P3 to, IEnumerable<DesignPiece> pieces)
        {
            var (a, b) = (Flat(from), Flat(to));
            var way = (b - a).Unit();
            var length = (b - a).Length;
            var sorted = pieces.Select(p => new DesignPiece(Flat(p.From), Flat(p.To), p.GiveFrom, p.GiveTo).Along(way)).OrderBy(p => (p.From + p.To).Dot(way)).ToList();
            if (sorted.Count == 0)
            {
                return;
            }

            var (first, last) = (sorted[0], sorted.OrderBy(p => (p.To - a).Dot(way)).Last());
            var start = check.Point("start", Numbers(a), Numbers(Given(a, first.From, way, first.GiveFrom)));
            var end = check.Point("end", Numbers(b), Numbers(Given(b, last.To, way, last.GiveTo)));
            if ((!start || !end) && check.MovedBy() == null)
            {
                check.Length("length", length, (last.To - first.From).Dot(way));
            }

            for (var i = 1; i < sorted.Count; i++)
            {
                var (before, after) = (sorted[i - 1], sorted[i]);
                var gap = (after.From - before.To).Dot(way);
                var give = Math.Max(check.Places, before.GiveTo + after.GiveFrom);
                if (Math.Abs(gap) > give)
                {
                    check.Length(gap > 0 ? "gap between its pieces" : "overlap of its pieces", 0, Math.Abs(gap));
                }

                var beside = after.From - a - (way * (after.From - a).Dot(way));
                if (after != last && beside.Length > check.Places)
                {
                    check.Length("piece beside the line", 0, beside.Length);
                }
            }
        }

        /// <summary>
        /// Compares the two ends of one new wall in plan. Where Revit joins it to another wall it cuts or extends its location line, while the
        /// bodies meet as asked: an end that lies on the asked line and moved along it by no more than the join allows is as asked.
        /// </summary>
        /// <param name="giveStart">The thickness of the wall joined at this end; 0 when there is none.</param>
        /// <param name="why">What to tell about the start (0) or the end (1) when it is off.</param>
        /// <returns>How far a join moved an end that counts as asked.</returns>
        public static double Ends(Comparison check, P3 from, P3 to, P3 start, P3 end, double giveStart, double giveEnd, Func<int, string?> why)
        {
            var (a, b) = (Flat(from), Flat(to));
            var way = (b - a).Unit();
            var moved = 0.0;
            var first = Compare("start", 0, a, Flat(start), giveStart, out var startAt);
            var last = Compare("end", 1, b, Flat(end), giveEnd, out var endAt);
            if (!first || !last)
            {
                check.Length("length", (b - a).Length, startAt.DistanceTo(endAt));
            }

            return moved;

            bool Compare(string what, int number, P3 asked, P3 got, double give, out P3 counts)
            {
                counts = Given(asked, got, way, give);
                if (counts.DistanceTo(asked) > check.Places)
                {
                    counts = got; // beside the line: told as it is
                }

                if (!check.Point(what, Numbers(asked), Numbers(counts)))
                {
                    check.Because(why(number));
                    return false;
                }

                moved = Math.Max(moved, got.DistanceTo(counts));
                return true;
            }
        }

        /// <summary>
        /// The stretches of a run that nothing covers though its ends there are connected: a fitting takes a piece off a run, but no more than
        /// <paramref name="fitting"/>. Open ends are told by the comparison of the segment.
        /// </summary>
        public static void Uncovered(Comparison check, P3 from, P3 to, IEnumerable<(P3 From, P3 To, bool FromJoined, bool ToJoined)> pieces, double fitting)
        {
            var way = (to - from).Unit();
            var length = (to - from).Length;
            var sorted = pieces.Select(p => (p.To - p.From).Dot(way) >= 0 ? p : (From: p.To, To: p.From, FromJoined: p.ToJoined, ToJoined: p.FromJoined))
                .Select(p => (From: (p.From - from).Dot(way), To: (p.To - from).Dot(way), p.FromJoined, p.ToJoined)).OrderBy(p => p.From + p.To).ToList();
            if (sorted.Count == 0)
            {
                return;
            }

            Judge("start", sorted[0].From, sorted[0].FromJoined);
            for (var i = 1; i < sorted.Count; i++)
            {
                Judge("gap", sorted[i].From - sorted[i - 1].To, sorted[i].FromJoined && sorted[i - 1].ToJoined);
            }

            Judge("end", length - sorted[sorted.Count - 1].To, sorted[sorted.Count - 1].ToJoined);

            void Judge(string where, double stretch, bool joined)
            {
                if (joined && stretch > fitting)
                {
                    check.Length(where == "gap" ? "gap in the run" : "missing at its " + where, 0, stretch);
                }
            }
        }

        /// <summary>The end as it counts: on its asked place along the line when it is within what the joint may have moved it.</summary>
        private static P3 Given(P3 asked, P3 got, P3 way, double give)
        {
            var along = (got - asked).Dot(way);
            return Math.Abs(along) <= give ? got - (way * along) : got;
        }

        private static double[] Numbers(P3 p) => new[] { p.X, p.Y };

        private static P3 Flat(P3 p) => new P3(p.X, p.Y, 0);
    }
}
