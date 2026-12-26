namespace RevitAgent.Contracts.Bridge.Mep
{
    using System;
    using System.Collections.Generic;
    using System.Linq;

    /// <summary>
    /// What a fitting takes off the runs that it joins, measured on long copies of them: whether the real ones have room for it, and to which
    /// side the branch of a tee bends. Revit is asked only for what fits, because a fitting that turns a short run round can end in a native
    /// error of Revit. Ends are in the order of <see cref="MepJoint.Ends"/>, lengths are feet.
    /// </summary>
    internal static class MepFit
    {
        private const double Millimeter = 1 / 304.8;
        private const double OneSided = 2 * Millimeter; // a tee whose two sides differ by less is a symmetrical one with rounded sizes
        private const double Differs = 1 * Millimeter;

        /// <summary>0.2 percent: drains fall more, a run drawn by hand less.</summary>
        public const double Level = 0.002;

        private const double Square = 87; // a branch at an angle can only be put in one way

        /// <summary>
        /// Why the runs have no room for a fitting, or null. <paramref name="lengths"/> go from the far end of each run to where it meets the
        /// others, <paramref name="takes"/> is what the fitting takes of each, <paramref name="rest"/> what must be left.
        /// </summary>
        public static string? Short(string fitting, IReadOnlyList<long> runs, IReadOnlyList<double> lengths, IReadOnlyList<double> takes, double rest, MepUnits units)
        {
            var tight = runs.Select((run, i) => (Run: run, Length: lengths[i], Takes: takes[i])).Where(r => r.Length - r.Takes < rest)
                .Select(r => "run " + r.Run + " is " + units.Num(r.Length) + " long up to the meeting point and the " + fitting + " takes " + units.Num(r.Takes) + " of it").ToList();
            return tight.Count == 0 ? null : string.Join("; ", tight);
        }

        /// <summary>
        /// The end of the main (0 or 1) to which the branch of a tee bends; null when both sides are alike. That side is longer, the bend needs
        /// the room: so it is with all 17 one-sided drainage tees in the risers of the project that this was checked with.
        /// </summary>
        public static int? Bends(IReadOnlyList<double> takes) =>
            takes.Count != 3 || Math.Abs(takes[0] - takes[1]) < OneSided ? default(int?) : takes[0] > takes[1] ? 0 : 1;

        /// <summary>Whether a tee can be put in both ways round: a square branch, and a main of one size.</summary>
        public static bool Reversible(string fitting, double angle, MepProfile first, MepProfile second) => fitting == MepFitting.Tee && angle >= Square && first.Fits(second);

        /// <summary>
        /// The end of the main (0 or 1) to which the branch should bend, because the flow leaves there: where the caller says, else down, else
        /// where the network leads down, else where the system says. Null when nothing tells.
        /// </summary>
        /// <param name="at">Where the axes meet.</param>
        /// <param name="first">From there into run 0 of the main; run 1 lies opposite.</param>
        /// <param name="toward">A point on the side that the caller wants.</param>
        /// <param name="network">From <see cref="MepDownstream.Side"/>; asked only for a level main.</param>
        /// <param name="flow">From <see cref="Flow"/>.</param>
        public static int? Side(Vec at, Vec first, Vec? toward, Func<int?> network, Vec? flow)
        {
            var axis = first.Unit;
            return toward is { } point ? (point - at).Dot(axis) > 0 ? 0 : 1
                : Math.Abs(axis.Z) > Level ? (axis.Z < 0 ? 0 : 1)
                : network() is { } down ? down
                : flow is { } way && Math.Abs(way.Unit.Dot(axis)) > 0.5 ? (way.Dot(axis) > 0 ? 0 : 1)
                : default(int?);
        }

        /// <summary>Whether a point says nothing about the side: it is beside the meeting point, not along the main.</summary>
        public static bool Beside(Vec at, Vec first, Vec toward) => Math.Abs((toward - at).Dot(first.Unit)) < 10 * Millimeter;

        /// <summary>
        /// The direction that counts for the branch: that of the main when the branch flows into it; the opposite when the main feeds the
        /// branch, because then it bends to where the flow comes from.
        /// </summary>
        /// <param name="away">From the main into the branch.</param>
        public static Vec? Flow(Vec? main, Vec? branch, Vec away) => main is { } way && branch is { } fed && fed.Dot(away) > 0 ? -way : main;

        /// <summary>
        /// Whether the two ends of the main go to Revit in the other order, which turns the tee round: when its branch must bend to
        /// <paramref name="side"/> and does not, or, when nothing tells the side, when it only fits that way.
        /// </summary>
        public static bool Turned(IReadOnlyList<double> takes, IReadOnlyList<double> lengths, double rest, int? side)
        {
            bool Fits(int a, int b) => lengths[0] - takes[a] >= rest && lengths[1] - takes[b] >= rest;
            return Bends(takes) is { } bends && (side == null ? !Fits(0, 1) && Fits(1, 0) : side != bends);
        }

        /// <summary>
        /// The note of a call about tees whose side nothing decided, or null: each with the run that its branch bends to.
        /// </summary>
        public static string? NoReason(IReadOnlyList<(long Tee, long Run)> tees)
        {
            const int most = 50;
            return tees.Count == 0 ? null : "side chosen without a reason for " + tees.Count + " tee(s): the branch of " + string.Join(", ", tees.Take(most).Select(t => t.Tee + " bends to run " + t.Run))
                + (tees.Count > most ? " (+" + (tees.Count - most) + " more)" : string.Empty)
                + ". It must bend to where the flow leaves, and no fall, network or system tells that here. Where it is wrong, delete the tee and join its runs again with toward: the id of the run on the other side.";
        }

        /// <summary>
        /// Where a fitting that was made takes more or less of a run than on a long one, or null: Revit changed its length instead of moving the
        /// run. A fitting <paramref name="inLine"/> can lie anywhere between its runs, so only its whole length counts.
        /// </summary>
        public static string? Stretched(string fitting, IReadOnlyList<long> runs, IReadOnlyList<double> taken, IReadOnlyList<double> takes, bool inLine, MepUnits units)
        {
            string By(double more) => units.Num(Math.Abs(more)) + (more > 0 ? " longer" : " shorter");
            if (inLine)
            {
                var more = taken.Sum() - takes.Sum();
                return Math.Abs(more) < Differs ? null : "the " + fitting + " is " + By(more) + " than the same one between long runs: Revit changed its length.";
            }

            var changed = runs.Select((run, i) => (Run: run, More: taken[i] - takes[i])).Where(r => Math.Abs(r.More) >= Differs).Select(r => By(r.More) + " toward run " + r.Run).ToList();
            return changed.Count == 0 ? null : "the " + fitting + " is " + string.Join(" and ", changed) + " than the same one between long runs: Revit changed its length instead of the end of the run.";
        }
    }
}
