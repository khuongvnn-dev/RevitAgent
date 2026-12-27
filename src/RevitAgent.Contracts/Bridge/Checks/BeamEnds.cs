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
        /// Compares one end of the body with the asked end. Too long is always a difference. Too short is one only at a free end: a beam that Revit
        /// joined to a column or to another beam ends at its face, as it should.
        /// </summary>
        /// <returns>True when the body is as asked.</returns>
        public static bool Body(Comparison check, string end, double past, double slack, bool isJoined)
        {
            var isSame = past > 0 ? past <= check.Places + slack : isJoined || -past <= check.Places + slack;
            return isSame || check.Length(past > 0 ? "body past the asked " + end : "body short of the asked " + end, 0, Math.Abs(past));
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
