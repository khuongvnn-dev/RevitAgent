namespace RevitAgent.Contracts.Bridge.Mep
{
    using System;
    using System.Collections.Generic;
    using System.Linq;

    /// <summary>How a valve, damper, meter or cap is put on a run: which of its connectors go in line, how it is turned, and whether there is room. Angles are radians here, as Revit takes them.</summary>
    internal static class MepInline
    {
        private const double Millimeter = 1 / 304.8;
        private const double OffLine = 2 * Millimeter; // a modelled part is never exact

        /// <summary>The two connectors of a part that look away from each other in one line, the largest such pair; null when it has none (an angle valve).</summary>
        public static (MepEnd First, MepEnd Second)? Pair(IReadOnlyList<MepEnd> ends)
        {
            var pairs = ends.SelectMany((a, i) => ends.Skip(i + 1).Select(b => (First: a, Second: b)))
                .Where(p => p.First.Out.AngleTo(-p.Second.Out) < MepJoints.InLine && (p.Second.At - p.First.At).Beside(p.First.Out).Length < OffLine)
                .OrderByDescending(p => p.First.Profile.Width * p.First.Profile.Height)
                .ToList();
            return pairs.Count == 0 ? null : pairs[0];
        }

        /// <summary>The rotation that brings one direction onto another. Opposite ones turn around the vertical when they can, so that a part stays upright.</summary>
        public static (Vec Axis, double Angle) Turn(Vec from, Vec to)
        {
            var (a, b) = (from.Unit, to.Unit);
            var axis = a.Cross(b);
            if (axis.Length > 1e-6)
            {
                return (axis.Unit, Math.Atan2(axis.Length, a.Dot(b)));
            }

            if (a.Dot(b) > 0)
            {
                return (new Vec(0, 0, 1), 0);
            }

            var up = Math.Abs(a.Z) < 0.99 ? new Vec(0, 0, 1) : new Vec(1, 0, 0);
            return (up.Beside(a).Unit, Math.PI);
        }

        /// <summary>
        /// How far a part with a rectangular connector must turn around the run (<paramref name="axis"/>) so that its width lies along the width
        /// of the run: -90 to 90 degrees, because a profile looks the same after half a turn.
        /// </summary>
        public static double Twist(Vec width, Vec wanted, Vec axis)
        {
            var (a, b) = (width.Beside(axis).Unit, wanted.Beside(axis).Unit);
            var angle = Math.Atan2(a.Cross(b).Dot(axis), a.Dot(b));
            return angle > (Math.PI / 2) + 1e-9 ? angle - Math.PI : angle < (-Math.PI / 2) - 1e-9 ? angle + Math.PI : angle;
        }

        /// <summary>
        /// The place on the axis of a run nearest to a point, as the distance from its start, and how far the point is beside it. A point without
        /// a height is compared in plan; then a vertical run has no such place (null).
        /// </summary>
        public static (double Along, double Beside)? Project(Vec start, Vec end, Vec point, bool hasHeight)
        {
            var axis = (end - start).Unit;
            var length = start.To(end);
            if (hasHeight)
            {
                var s = Math.Max(0, Math.Min(length, (point - start).Dot(axis)));
                return (s, point.To(start + (axis * s)));
            }

            var plan = new Vec(axis.X, axis.Y, 0);
            if (plan.Length < 0.02)
            {
                return null;
            }

            var flat = new Vec(point.X - start.X, point.Y - start.Y, 0);
            var along = Math.Max(0, Math.Min(length, flat.Dot(plan.Unit) / plan.Length));
            return (along, flat.To(plan * along));
        }

        /// <summary>Which of two runs in line keeps its end when a transition or union joins them: the larger one, of two equal ones the first (0 or 1).</summary>
        public static int Kept(MepProfile first, MepProfile second)
        {
            var (a, b) = (first.Width * first.Height, second.Width * second.Height);
            return b > a * 1.001 ? 1 : 0;
        }

        /// <summary>
        /// How far a transition or union must go along the axis so that the run that keeps its end gets it back, as far as both runs still have
        /// a length; null when they have no room for it. All places are measured along the axis, in the direction from the kept run to the
        /// other one.
        /// </summary>
        /// <param name="end">Where the kept run ended before the fitting was made.</param>
        /// <param name="atKept">Where the fitting meets the kept run now, and <paramref name="atOther"/> the other one.</param>
        /// <param name="keptFar">The far end of the kept run, and <paramref name="otherFar"/> of the other one.</param>
        /// <param name="rest">What must be left of a run.</param>
        public static double? Slide(double end, double atKept, double atOther, double keptFar, double otherFar, double rest)
        {
            var way = Math.Min(end - atKept, otherFar - rest - atOther);
            return atKept + way < keptFar + rest - 1e-9 ? default(double?) : way;
        }

        /// <summary>
        /// Why a part does not fit on a run, or null. <paramref name="before"/> and <paramref name="after"/> are its lengths on both sides of the
        /// place <paramref name="along"/> the run.
        /// </summary>
        public static string? NoRoom(string part, double length, double along, double before, double after, MepUnits units)
        {
            const double rest = 5 * Millimeter; // what must be left of the run on each side
            if (before + after + (2 * rest) > length)
            {
                return part + " is " + units.Num(before + after) + " long, the run only " + units.Num(length) + ". Take a longer run or a shorter part.";
            }

            return along - before >= rest && length - along - after >= rest
                ? null
                : part + " does not fit there: it reaches " + units.Num(before) + " and " + units.Num(after) + " to its two sides. On this run its point must be " + units.Num(before + rest)
                    + " to " + units.Num(length - after - rest) + " from the start of the run; it is at " + units.Num(along) + ".";
        }
    }
}
