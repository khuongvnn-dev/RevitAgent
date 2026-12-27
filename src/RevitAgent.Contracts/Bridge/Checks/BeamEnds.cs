namespace RevitAgent.Contracts.Bridge.Checks
{
    using System;
    using System.Collections.Generic;
    using System.Linq;

    /// <summary>
    /// What an automatic join does to the end of a beam in a wall: Revit draws its body up to the far face, and may move the end of its line too,
    /// or leave the line as it was asked. So the body is measured and not only the line. Lengths are feet.
    /// </summary>
    internal static class BeamEnds
    {
        /// <summary>What a steel beam leaves free before the flange or the web it is cut back at (1 inch).</summary>
        public const double Gap = 1 / 12.0;

        private const double Crosses = 0.26; // the sine of 15 degrees: below it two members run in one line and form no corner

        /// <summary>How far the body of a beam reaches past its asked start and end, along its line; negative when it ends before. Null without a body.</summary>
        /// <param name="corners">Points on the edges of the body.</param>
        /// <param name="slack">What the ends of a sloping beam that are cut upright reach past its line: no difference.</param>
        public static (double Start, double End)? Past(P3 from, P3 to, IEnumerable<P3> corners, out double slack)
        {
            var way = (to - from).Unit();
            var points = corners.ToList();
            slack = 0;
            if (points.Count == 0)
            {
                return null;
            }

            var level = Math.Sqrt(Math.Max(0, 1 - (way.Z * way.Z)));
            if (Math.Abs(way.Z) > 1e-6 && level > 1e-6)
            {
                var up = (new P3(0, 0, 1) - (way * way.Z)).Unit();
                slack = (points.Max(p => p.Dot(up)) - points.Min(p => p.Dot(up))) * Math.Abs(way.Z) / level;
            }

            return (-points.Min(p => (p - from).Dot(way)), points.Max(p => (p - to).Dot(way)));
        }

        /// <summary>How far the end of the line went along the beam: more than 0 makes it longer.</summary>
        public static double Longer(P3 asked, P3 other, P3 got) => (got - asked).Dot((asked - other).Unit());

        /// <summary>
        /// Compares one end of the body with the asked end. Too long is a difference, except in a corner of two beams, where one of them runs to
        /// the far side of the other. Too short is one only at a free end: a beam that Revit joined to a column or to another beam ends at its
        /// face, as it should.
        /// </summary>
        /// <param name="corner">The width of the beams this end meets in a corner (<see cref="Corner"/>); 0 when it is none, or joined to something else too.</param>
        /// <param name="held">How far a column or beam that stands at this end, but that Revit does not name, reaches back along the beam; 0 without one.</param>
        /// <returns>True when the body is as asked.</returns>
        public static bool Body(Comparison check, string end, double past, double slack, bool isJoined, double corner = 0, double held = 0)
        {
            var isSame = past > 0 ? past <= check.Places + Math.Max(slack, corner) : isJoined || -past <= check.Places + Math.Max(slack, held);
            return isSame || check.Length(past > 0 ? "body past the asked " + end : "body short of the asked " + end, 0, Math.Abs(past));
        }

        /// <summary>The width of another beam, measured along this one: more than its own width when they meet at an angle, 0 when they run in one line.</summary>
        /// <param name="corners">Points on the edges of the body of the other one.</param>
        public static double Across(P3 beam, P3 other, IReadOnlyCollection<P3> corners) =>
            Side(beam, other, out var sine) is { } side && corners.Count > 0 ? (corners.Max(p => p.Dot(side)) - corners.Min(p => p.Dot(side))) / sine : 0;

        /// <summary>
        /// The width over which a beam may run on in a corner. 0 when it is none: a joined beam passes the end or goes on in the same line, or two of
        /// them meet there in one line, which is a T joint, where a beam ends at the near face.
        /// </summary>
        /// <param name="end">The asked end.</param>
        /// <param name="others">The line and the body of every beam that is joined there.</param>
        public static double Corner(P3 end, P3 beam, IReadOnlyCollection<(P3 From, P3 To, IReadOnlyCollection<P3> Corners)> others)
        {
            double InPlan(P3 p) => Math.Sqrt(((p.X - end.X) * (p.X - end.X)) + ((p.Y - end.Y) * (p.Y - end.Y)));
            var (widest, ways) = (0.0, new List<P3>());
            foreach (var other in others)
            {
                var (near, far) = InPlan(other.From) <= InPlan(other.To) ? (other.From, other.To) : (other.To, other.From);
                var wide = Across(beam, other.To - other.From, other.Corners);
                if (wide <= 0 || InPlan(near) > wide)
                {
                    return 0;
                }

                widest = Math.Max(widest, wide);
                ways.Add((far - near).Unit());
            }

            return ways.Any(a => ways.Any(b => a.Dot(b) < 0 && a.Cross(b).Length < Crosses)) ? 0 : widest;
        }

        /// <summary>How far the body of a beam may stay short of an end that lies in the other beam; 0 when the end does not lie in it.</summary>
        public static double HeldByBeam(P3 end, P3 beam, P3 other, IReadOnlyCollection<P3> corners)
        {
            bool Holds(P3 way) => corners.Min(p => p.Dot(way)) - Comparison.LengthTolerance <= end.Dot(way) && end.Dot(way) <= corners.Max(p => p.Dot(way)) + Comparison.LengthTolerance;
            return corners.Count > 0 && Side(beam, other, out _) is { } side && Holds(side) && Holds(other.Unit()) ? Across(beam, other, corners) + Gap : 0;
        }

        /// <summary>The same for a column that stands at this end.</summary>
        /// <param name="outward">The way of the beam, out of this end.</param>
        public static double HeldByColumn(P3 end, P3 outward, IReadOnlyCollection<P3> corners)
        {
            var back = corners.Count == 0 ? 0 : corners.Max(p => (end - p).Dot(outward.Unit()));
            return back > 0 ? back + Gap : 0;
        }

        /// <summary>What is told about a corner that is right, although the body is longer than asked.</summary>
        public static string AtCorner(string end, double past, IEnumerable<string> joined, Func<double, string> text) =>
            "its " + end + " runs " + text(past) + " past the asked point, over the width of " + string.Join(", ", joined) + ", which it meets in a corner: no difference.";

        /// <summary>Across the other beam, in the plane of both; null when they run in one line.</summary>
        private static P3? Side(P3 beam, P3 other, out double sine)
        {
            var normal = beam.Unit().Cross(other.Unit());
            sine = normal.Length;
            return sine < Crosses ? (P3?)null : other.Cross(normal).Unit();
        }

        /// <summary>Why this end is not where it was asked; null when nothing is known that Revit joined it to.</summary>
        /// <param name="moved">How far the end of the line went along the beam (<see cref="Longer"/>).</param>
        /// <param name="past">How far the body reaches past the asked end.</param>
        /// <param name="joined">What Revit joined this end to: "wall 1234".</param>
        /// <param name="wall">The wall this end lies in, when Revit names nothing.</param>
        /// <param name="isOff">The call asked for no join, so this cannot be the advice.</param>
        /// <param name="text">A length in the unit of the call.</param>
        public static string? Why(double moved, double past, IReadOnlyCollection<string> joined, string? wall, bool isOff, Func<double, string> text)
        {
            if (joined.Count == 0 && wall == null)
            {
                return null;
            }

            var told = joined.Count > 0 ? "Revit joined this end to " + string.Join(", ", joined) : "this end lies in " + wall + (isOff ? string.Empty : ", and Revit joined it to that");
            if (Math.Abs(moved) > Comparison.LengthTolerance)
            {
                told += "; the end of its line moved by " + text(Math.Abs(moved)) + (moved > 0 ? " outward" : " inward");
            }

            if (past > Comparison.LengthTolerance)
            {
                told += "; its body reaches " + text(past) + " past the asked end";
            }

            return told + (isOff ? ", although its join is off." : ". \"join\": false keeps the asked ends.");
        }
    }
}
