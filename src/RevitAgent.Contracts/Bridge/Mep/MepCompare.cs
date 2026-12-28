namespace RevitAgent.Contracts.Bridge.Mep
{
    using System;
    using System.Collections.Generic;
    using System.Linq;

    /// <summary>A route as it was drawn: its corners with the slope in them, and what the caller said about size and slope.</summary>
    internal sealed class MepAsked
    {
        /// <param name="sizes">One per segment; null when the caller gave none in the property sizes.</param>
        /// <param name="percent">The fall from the first corner to the last; 0 when the points alone decide the heights.</param>
        public MepAsked(IReadOnlyList<Vec> corners, IReadOnlyList<MepProfile>? sizes, double percent)
        {
            Corners = corners;
            Sizes = sizes;
            Percent = percent;
        }

        public IReadOnlyList<Vec> Corners { get; }

        public IReadOnlyList<MepProfile>? Sizes { get; }

        public double Percent { get; }

        public int Segments => Corners.Count - 1;

        /// <summary>The size asked for the segment behind or before another one; null at the free end of a route. A closed route has none.</summary>
        internal MepProfile? SizeBeside(int segment, int step)
        {
            var closed = Segments > 2 && Corners[0].To(Corners[Segments]) < Comparison.LengthTolerance;
            var other = closed ? (segment + step + Segments) % Segments : segment + step;
            return Sizes == null || other < 0 || other >= Segments ? null : Sizes[other];
        }
    }

    /// <summary>A straight run as it is in the model after the call. Joined: something is connected to that end.</summary>
    internal sealed class MepPiece
    {
        public MepPiece(long id, Vec start, Vec end, bool startJoined, bool endJoined, MepProfile size)
        {
            Id = id;
            Start = start;
            End = end;
            StartJoined = startJoined;
            EndJoined = endJoined;
            Size = size;
        }

        public long Id { get; }

        public Vec Start { get; }

        public Vec End { get; }

        public bool StartJoined { get; }

        public bool EndJoined { get; }

        public MepProfile Size { get; }

        /// <summary>The same piece with its ends in the order of the route: Revit may keep them the other way round.</summary>
        public MepPiece Along(Vec way) => (End - Start).Dot(way) >= 0 ? this : new MepPiece(Id, End, Start, EndJoined, StartJoined, Size);
    }

    /// <summary>
    /// Compares a segment of a route with the run, or the pieces of it, that is in the model when the call is done. Making a joint changes a
    /// run on purpose: a fitting takes a piece off its end, a tee or a valve breaks it in two, and an end goes to the connector or the axis
    /// that it meets, up to the tolerance of the call. None of that is a difference. An open end anywhere else than asked is one, and so are
    /// a run beside its line, a wrong size and a wrong slope.
    /// </summary>
    internal static class MepCompare
    {
        private const double Vertical = 1 / 304.8; // a shorter way in plan has no slope
        private const double SlopeTolerance = 0.01; // percent

        /// <param name="index">The number of the segment; it runs from corner <paramref name="index"/> to the next one.</param>
        /// <param name="pieces">The run and what was cut off it, in any order.</param>
        /// <param name="tolerance">How far the call allowed an end to move to what it is joined to.</param>
        /// <param name="heights">False when a value in 'set' decides the height or the slope: then the places are compared in plan.</param>
        /// <param name="check">The comparison of a piece by its id.</param>
        public static void Segment(MepAsked asked, int index, IReadOnlyList<MepPiece> pieces, double tolerance, bool heights, MepUnits units, Func<long, Comparison> check)
        {
            var (from, to) = (asked.Corners[index], asked.Corners[index + 1]);
            var way = (to - from).Unit; // the order of the pieces
            var inward = way;
            if (!heights)
            {
                (from, to) = (InPlan(from), InPlan(to));
                inward = from.To(to) < Vertical ? default : (to - from).Unit; // a riser is a point in plan
                way = inward.Length > 0 ? inward : way;
            }

            var sorted = pieces.Select(p => p.Along(way)).OrderBy(p => (p.Start + p.End - from - from).Dot(way)).ToList();
            for (var i = 0; i < sorted.Count; i++)
            {
                var piece = sorted[i];
                var c = check(piece.Id);
                var (start, end) = heights ? (piece.Start, piece.End) : (InPlan(piece.Start), InPlan(piece.End));
                var straight = End(c, "start", i == 0, from, inward, start, piece.StartJoined, piece.EndJoined, tolerance, heights)
                    & End(c, "end", i == sorted.Count - 1, to, -inward, end, piece.EndJoined, piece.StartJoined, tolerance, heights);
                if (heights)
                {
                    Slope(c, asked.Percent, piece, straight);
                }

                if (asked.Sizes != null)
                {
                    Size(c, asked, index, sorted, i, units);
                }
            }
        }

        /// <param name="outer">True for the end at the corner; false where the run was broken: there it has to lie on the line and to be joined.</param>
        /// <param name="corner">The corner of the route on this side, where the outer end was asked.</param>
        /// <param name="inward">From that corner along the segment, length 1.</param>
        private static bool End(Comparison check, string what, bool outer, Vec corner, Vec inward, Vec got, bool joined, bool otherJoined, double tolerance, bool heights)
        {
            double[] Numbers(Vec p) => heights ? new[] { p.X, p.Y, p.Z } : new[] { p.X, p.Y };
            bool same;
            var allowed = Math.Max(tolerance, Comparison.LengthTolerance);
            if (!joined)
            {
                same = outer
                    ? check.Point(what, Numbers(corner), Numbers(got))
                    : check.Text(what + ", where the run was broken", "connected", "open");
                if (!same && outer && otherJoined && got.To(corner) <= allowed)
                {
                    check.Because("the run moved with its other end, which went to what it is connected to");
                }

                return same;
            }

            var along = (got - corner).Dot(inward);
            var line = corner + (inward * along);
            same = along < -allowed ? check.Point(what, Numbers(corner), Numbers(got))
                : check.Point(what + " (beside its line)", Numbers(got.To(line) <= allowed ? got : line), Numbers(got));
            if (!same)
            {
                check.Because("it was moved to what it is connected to, farther than the tolerance of the call");
            }

            return same;
        }

        /// <summary>The fall of a piece. Both ends may be off by the tolerance of a length, so a short piece may differ more.</summary>
        private static void Slope(Comparison check, double percent, MepPiece piece, bool straight)
        {
            var way = piece.End - piece.Start;
            var plan = new Vec(way.X, way.Y, 0).Length;
            if (percent == 0 || plan < Vertical || !straight)
            {
                return; // an end that is told already makes another slope too
            }

            if (!check.Quantity("slope", percent, -way.Z / plan * 100, Math.Max(SlopeTolerance * check.Angles / Comparison.AngleTolerance, 200 * check.Places / plan), "%") && (piece.StartJoined || piece.EndJoined))
            {
                check.Because("an end was moved to what it is connected to, within the tolerance of the call");
            }
        }

        /// <summary>
        /// The size of a piece. An elbow has one size only: where two sizes meet at one, the piece of the smaller run at the elbow gets the size
        /// of the larger one and a transition follows.
        /// </summary>
        private static void Size(Comparison check, MepAsked asked, int index, List<MepPiece> sorted, int i, MepUnits units)
        {
            var (size, got) = (asked.Sizes![index], sorted[i].Size);
            var others = sorted.Where((p, n) => n != i).Any(p => p.Size.Fits(size));
            bool OfElbow(bool atElbow, bool joined, int step) => others && atElbow && joined && (asked.SizeBeside(index, step)?.Fits(got) ?? true);
            var same = got.Fits(size) || OfElbow(i == 0, sorted[i].StartJoined, -1) || OfElbow(i == sorted.Count - 1, sorted[i].EndJoined, 1);
            check.Text("size", size.Text(units), same ? size.Text(units) : got.Text(units));
        }

        private static Vec InPlan(Vec p) => new Vec(p.X, p.Y, 0);
    }
}
