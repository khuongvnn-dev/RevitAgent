namespace RevitAgent.Contracts.Bridge.Mep
{
    using System;
    using System.Collections.Generic;
    using System.Linq;

    /// <summary>
    /// A tee that Revit refuses because the runs do not meet square: a stack that drops into a main with 2 percent slope, a branch at 45
    /// degrees, a main whose two halves have different slopes. Revit makes it on square copies of the runs; then its family turns the branch, if
    /// it has an angle for that, and the finished tee is laid on the axes of the real runs, which stay where they are. This is the geometry of
    /// it. A tee has three connectors: 0 and 1 of the main, 2 of the branch. Lengths are feet, angles degrees.
    /// </summary>
    internal static class MepSkew
    {
        /// <summary>A run that leaves a connector within this angle is straight on it.</summary>
        public const double Straight = 0.1;

        /// <summary>The largest angle between a run and a connector that is still joined; Revit does it itself where a slope meets a square fitting.</summary>
        public const double Kink = 3;

        private const double Square = 0.05; // what is left of a right angle after the rounding of a drawing
        private const double Steep = 70; // see Long
        private const double Stays = 0.5 / 304.8;

        /// <summary>Whether a tee of round runs is one that Revit may refuse for its angles.</summary>
        public static bool Applies(MepJoint joint) =>
            joint.Fitting == MepFitting.Tee && joint.Apart <= 0 && joint.Ends.All(e => e.Profile.Shape == MepProfile.RoundShape)
            && (Math.Abs(90 - joint.Angle) > Square || (joint.Through.Count == 0 && joint.Ends[0].Out.AngleTo(-joint.Ends[1].Out) > Square));

        /// <summary>The directions of the square copies, away from the tee: the main between its two runs, the branch in the plane of the real one.</summary>
        public static (Vec Main, Vec Branch) Copies(IReadOnlyList<MepAxis> runs)
        {
            var main = (runs[0].Away - runs[1].Away).Unit;
            return (main, runs[2].Away.Beside(main).Unit);
        }

        /// <summary>How far the branch is from square to the main, 0 when it is square to one of its two runs.</summary>
        public static double Off(IReadOnlyList<MepAxis> runs) =>
            runs.Take(2).Any(r => Math.Abs(90 - r.Away.AngleTo(runs[2].Away)) < Square) ? 0 : Math.Abs(90 - Copies(runs).Main.AngleTo(runs[2].Away));

        /// <summary>
        /// The run (0 or 1) that gets the longer side of a one-sided tee. Near 90 degrees that is the side where the flow leaves, because the
        /// branch bends to it. A branch at 63 degrees or less leans so far over the main that the tee needs its long side there; so it is with
        /// all ten such tees of the project that this was checked with, and the one at 75 degrees has it downstream.
        /// </summary>
        public static int? Long(IReadOnlyList<MepAxis> runs, Func<int?> downstream)
        {
            var angle = runs[0].Away.AngleTo(runs[2].Away);
            return Math.Abs(90 - angle) <= 90 - Steep ? downstream() : angle < 90 ? 0 : 1;
        }

        /// <summary>What the tee takes of each run: from its connectors to the place where the axis of the branch meets the main.</summary>
        public static IReadOnlyList<double> Takes(IReadOnlyList<MepAxis> tee)
        {
            var main = (tee[0].At - tee[1].At).Unit;
            var branch = tee[2].Away.Unit;
            var across = branch.Beside(main);
            var from = tee[2].At - tee[1].At;
            var center = across.Length < 1e-6 ? tee[2].At : tee[2].At - (branch * (from.Beside(main).Dot(across) / across.Dot(across)));
            return tee.Select(c => c.At.To(center)).ToList();
        }

        /// <summary>
        /// Lays a tee on the axes of the runs without moving them: each connector gets to a point of its axis. Three points at fixed distances on
        /// three lines leave one place for it. What does not fit is then only the direction. Null when there is no such place.
        /// </summary>
        /// <param name="tee">Its connectors; <see cref="MepAxis.Away"/> is the direction in which a run leaves them.</param>
        /// <param name="runs">The axes of the runs, in the same order.</param>
        /// <param name="at">Where the axes meet.</param>
        public static MepSeat? Seat(IReadOnlyList<MepAxis> tee, IReadOnlyList<MepAxis> runs, Vec at)
        {
            var takes = Takes(tee);
            var along = runs.Select((r, i) => (at - r.At).Dot(r.Away) + takes[i]).ToArray();
            Vec Point(int i) => runs[i].At + (runs[i].Away * along[i]);
            var sides = new[] { (A: 0, B: 1), (A: 0, B: 2), (A: 1, B: 2) };
            for (var round = 0; round < 50; round++)
            {
                // Newton: how the square of each side of the triangle changes when its corners go along their axes.
                var rows = new Vec[3];
                var miss = new double[3];
                for (var s = 0; s < 3; s++)
                {
                    var (a, b) = sides[s];
                    var side = Point(a) - Point(b);
                    var (atA, atB) = (2 * side.Dot(runs[a].Away), -2 * side.Dot(runs[b].Away));
                    rows[s] = new Vec(a == 0 ? atA : 0, a == 1 ? atA : b == 1 ? atB : 0, b == 2 ? atB : 0);
                    var length = tee[a].At.To(tee[b].At);
                    miss[s] = (length * length) - side.Dot(side);
                }

                var area = rows[0].Dot(rows[1].Cross(rows[2]));
                if (Math.Abs(area) < 1e-12)
                {
                    return null;
                }

                var step = ((rows[1].Cross(rows[2]) * miss[0]) + (rows[2].Cross(rows[0]) * miss[1]) + (rows[0].Cross(rows[1]) * miss[2])) * (1 / area);
                along[0] += step.X;
                along[1] += step.Y;
                along[2] += step.Z;
                if (step.Length < 1e-9)
                {
                    return new MepSeat(tee, runs, new[] { Point(0), Point(1), Point(2) });
                }
            }

            return null;
        }

        /// <summary>
        /// The best way to put the tee in, or null: straight on all runs and with the longer side where it belongs. With
        /// <paramref name="kinks"/> also at a small angle to a run, and last with the longer side on the other run.
        /// </summary>
        public static T? Best<T>(IEnumerable<T> ways, Func<T, MepSeat> seat, Func<T, bool> right, bool kinks)
            where T : class
        {
            int Rank(T way) => (right(way) ? 0 : 2) + (seat(way).Kink <= Straight ? 0 : 1);
            return ways.Where(w => seat(w).Kink <= Kink && (kinks || Rank(w) == 0)).OrderBy(Rank).ThenBy(w => Math.Round(seat(w).Kink, 1)).FirstOrDefault();
        }

        /// <summary>How far the end of a run is from where it belongs, when that is more than half a millimetre.</summary>
        public static double? Moved(Vec end, Vec wanted) => end.To(wanted) > Stays ? end.To(wanted) : default(double?);
    }

    /// <summary>A point and the direction, length 1, in which a run leaves it.</summary>
    internal readonly struct MepAxis
    {
        public MepAxis(Vec at, Vec away)
        {
            At = at;
            Away = away.Unit;
        }

        public Vec At { get; }

        public Vec Away { get; }
    }

    /// <summary>Where a tee goes: the points of its connectors, and how it gets there by two turns about connector 0 and a move.</summary>
    internal sealed class MepSeat
    {
        public MepSeat(IReadOnlyList<MepAxis> tee, IReadOnlyList<MepAxis> runs, IReadOnlyList<Vec> points)
        {
            Points = points;
            Turn = MepInline.Turn(tee[1].At - tee[0].At, points[1] - points[0]);
            var main = (points[1] - points[0]).Unit;
            var (now, wanted) = (Turned(tee[2].At - tee[0].At, Turn).Beside(main), (points[2] - points[0]).Beside(main));
            Twist = (main, Math.Atan2(now.Cross(wanted).Dot(main), now.Dot(wanted)));
            Kinks = runs.Select((r, i) => Turned(Turned(tee[i].Away, Turn), Twist).AngleTo(r.Away)).ToList();
        }

        public IReadOnlyList<Vec> Points { get; }

        /// <summary>The first turn, about connector 0: an axis and radians.</summary>
        public (Vec Axis, double Angle) Turn { get; }

        /// <summary>The second one, about the main.</summary>
        public (Vec Axis, double Angle) Twist { get; }

        /// <summary>The angle between each connector and its run, in degrees.</summary>
        public IReadOnlyList<double> Kinks { get; }

        public double Kink => Kinks.Max();

        private static Vec Turned(Vec v, (Vec Axis, double Angle) turn) =>
            (v * Math.Cos(turn.Angle)) + (turn.Axis.Cross(v) * Math.Sin(turn.Angle)) + (turn.Axis * (turn.Axis.Dot(v) * (1 - Math.Cos(turn.Angle))));
    }
}
