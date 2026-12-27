namespace RevitAgent.Contracts.Bridge.Checks
{
    using System;
    using System.Collections.Generic;
    using System.Linq;

    /// <summary>
    /// Which new walls with an outline have their ends joined. Revit draws a joined end to the middle line of the other wall and the outline goes along, so
    /// an end is joined only where that line is already, and only when no outline has moved after it. Plain C# for net48 and net8+.
    /// </summary>
    internal static class OutlineJoins
    {
        private const double Parallel = 0.01;

        /// <summary>Why the ends of a wall stay free that Revit moved, or would move.</summary>
        /// <param name="others">The walls that stand at its ends; null when only the result is known.</param>
        public static string Moves(string? others = null) =>
            "Revit would draw them to the middle lines of the walls that stand there" + (others == null ? string.Empty : " (" + others + ")") + ", now or when one of them changes, and move the whole outline along. "
            + "Where it reaches into those walls now, end the outline at their faces; an outline that ends on their middle lines is joined.";

        /// <summary>
        /// Whether a join to another wall would draw this end along its own wall: the two touch there, and the middle line of the other one runs beside the
        /// end. A wall that goes on in the same direction has no such line.
        /// </summary>
        /// <param name="end">The end of the middle line in plan, { x, y }.</param>
        /// <param name="way">The direction of the wall in plan, of length 1.</param>
        /// <param name="other">The middle line of the other wall and its thickness.</param>
        public static bool Draws(double[] end, double[] way, double width, (double[] From, double[] To, double Width) other)
        {
            const double Tolerance = Comparison.LengthTolerance;
            var length = PlanGeometry.Distance(other.From, other.To);
            if (length < Tolerance)
            {
                return false;
            }

            var (x, y) = ((other.To[0] - other.From[0]) / length, (other.To[1] - other.From[1]) / length);
            double[] FromOther(double side)
            {
                var (dx, dy) = (end[0] - (way[1] * side) - other.From[0], end[1] + (way[0] * side) - other.From[1]);
                return new[] { (dx * x) + (dy * y), (dy * x) - (dx * y) }; // along the other wall, and beside its middle line
            }

            var (angle, half) = (Math.Abs((way[0] * y) - (way[1] * x)), (other.Width / 2) + Tolerance);
            return angle > Parallel && Math.Abs(FromOther(0)[1]) / angle > Tolerance
                && PlanGeometry.Inside(FromOther(-width / 2), FromOther(width / 2), new[] { -Tolerance, -half }, new[] { length + Tolerance, half }) != null;
        }

        /// <summary>
        /// Tries to join the walls: all at once, and when that does not hold one after the other. Every trial has to leave the walls joined before it where
        /// they are too: the end of the next one can draw them along in the corner where they meet.
        /// </summary>
        /// <param name="barred">Why a wall is not even tried; null when it is.</param>
        /// <param name="join">Joins the first walls and keeps that only when all of the second stay; else says why not.</param>
        /// <param name="clock">Each trial is a step of its own in Revit. Those that it leaves no time for stay free.</param>
        /// <returns>The walls whose ends stay free, and why.</returns>
        public static List<(T Wall, string Why)> Try<T>(IEnumerable<T> walls, Func<T, string?> barred, Func<IReadOnlyList<T>, IReadOnlyList<T>, string?> join, CheckClock clock)
        {
            string Late() => "this call had no time left to try it (" + clock.Seconds + " s). The walls are made, so do not repeat the call; next time make fewer walls with an outline in one call.";
            var (free, tried, joined) = (new List<(T Wall, string Why)>(), new List<T>(), new List<T>());
            void Note(T wall, string? why, List<T> good)
            {
                if (why == null)
                {
                    good.Add(wall);
                }
                else
                {
                    free.Add((wall, why));
                }
            }

            foreach (var wall in walls)
            {
                Note(wall, clock.IsOver ? Late() : barred(wall), tried);
            }

            if (tried.Count == 0)
            {
                return free;
            }

            var all = clock.IsOver ? Late() : join(tried, tried);
            foreach (var wall in all == null ? new List<T>() : tried)
            {
                Note(wall, tried.Count == 1 ? all : clock.IsOver ? Late() : join(new[] { wall }, joined.Concat(new[] { wall }).ToList()), joined);
            }

            return free;
        }
    }
}
