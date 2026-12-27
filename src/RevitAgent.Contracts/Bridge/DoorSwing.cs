namespace RevitAgent.Contracts.Bridge
{
    using System;
    using System.Collections.Generic;
    using System.Linq;

    /// <summary>
    /// To which side a door or a casement window opens and where its hinge is, read from the arcs that its family draws in plan. Revit itself
    /// only knows the "facing" and the "hand" of a family, and families differ in what they mean by them. Points and directions are { x, y } in
    /// feet. Compiled into the Bridge as linked source; plain C# for net48 and net8+.
    /// </summary>
    internal sealed class DoorSwing
    {
        private const double SmallestLeaf = 0.4; // feet: an arc of a handle or a hinge is smaller
        private const double BesideWall = 0.5; // feet a hinge may stand in front of the wall
        private const double InTheMiddle = 0.1; // of the leaf: a hinge nearer to the middle than this has no side

        private readonly double _across; // of the hinge from the middle of the wall, to where the family faces
        private readonly double _along; // and to where its hand points

        private DoorSwing(int side, int hinge, double[]? hingePoint, int leaves, double across = 0, double along = 0)
        {
            (_across, _along) = (across, along);
            Side = side;
            Hinge = hinge;
            HingePoint = hingePoint;
            Leaves = leaves;
        }

        /// <summary>1: the leaf opens to where the family faces, -1: to the other side, 0: to both sides or nothing is drawn.</summary>
        public int Side { get; }

        /// <summary>1: the hinge is where the hand of the family points, -1: at the other end, 0: at both ends or nothing is drawn.</summary>
        public int Hinge { get; }

        /// <summary>The hinge of the only leaf; null for two leaves or none.</summary>
        public double[]? HingePoint { get; }

        /// <summary>How many leaves are drawn; 0 when the family draws no swing: a sliding or a fixed one, or one that opens around a level axis.</summary>
        public int Leaves { get; }

        /// <param name="at">The point of the instance on the axis of the wall.</param>
        /// <param name="facing">Unit vector across the wall.</param>
        /// <param name="hand">Unit vector along the wall.</param>
        /// <param name="wall">The thickness of the wall.</param>
        /// <param name="arcs">Every arc the instance draws in plan, in model coordinates.</param>
        public static DoorSwing Read(double[] at, double[] facing, double[] hand, double wall, IEnumerable<Arc> arcs)
        {
            var possible = arcs.Where(a => a.Radius >= SmallestLeaf && a.Points.Length > 1 && a.Sweep is > 10 and < 200
                && Math.Abs(PlanGeometry.Along(a.Center, at, facing)) <= (wall / 2) + BesideWall).ToList();
            var largest = possible.Select(a => a.Radius).DefaultIfEmpty(0).Max();
            var swings = possible.Where(a => a.Radius > 0.6 * largest).ToList();
            if (swings.Count == 0)
            {
                return new DoorSwing(0, 0, null, 0);
            }

            // The end of an open leaf stands farthest from the wall. A swing door that opens both ways has arcs on both sides.
            var reach = swings.SelectMany(a => a.Points.Select(p => PlanGeometry.Along(p, a.Center, facing))).ToList();
            var (front, back) = (reach.Max() > 0.3 * largest, reach.Min() < -0.3 * largest);
            var hinges = swings.Select(a => a.Center).Aggregate(new List<double[]>(), (known, c) =>
            {
                if (known.All(k => PlanGeometry.Distance(k, c) > 0.2 * largest))
                {
                    known.Add(c);
                }

                return known;
            });
            var ends = hinges.Select(h => PlanGeometry.Along(h, at, hand)).Select(d => Math.Abs(d) < InTheMiddle * largest ? 0 : Math.Sign(d)).Distinct().ToList();
            var only = hinges.Count == 1 ? hinges[0] : null;
            return new DoorSwing(
                front == back ? 0 : front ? 1 : -1,
                ends.Count == 1 ? ends[0] : 0,
                only,
                hinges.Count,
                only == null ? 0 : PlanGeometry.Along(only, at, facing),
                only == null ? 0 : PlanGeometry.Along(only, at, hand));
        }

        /// <summary>
        /// The same swing at another instance of the same type. The family draws it once, so its side and hinge are the same to the facing and
        /// the hand of every instance, turned or flipped; only the point of the hinge is another one.
        /// </summary>
        public DoorSwing For(double[] at, double[] facing, double[] hand) => new DoorSwing(
            Side,
            Hinge,
            HingePoint == null ? null : new[] { at[0] + (facing[0] * _across) + (hand[0] * _along), at[1] + (facing[1] * _across) + (hand[1] * _along) },
            Leaves,
            _across,
            _along);

        /// <summary>
        /// Which of the two sides that an item can ask cannot be compared with a door that is in the model, and why; empty when both can. Where nothing
        /// is drawn, the side that the family faces is no answer: there are families that open to the other one.
        /// </summary>
        /// <param name="noSwing">Why no swing was found, as <see cref="NoPlanShowsIt"/> or <see cref="NoPlanMayBeMade"/>.</param>
        public IEnumerable<(string Why, string[] Properties)> NotSeen(string noSwing)
        {
            if (Leaves == 0)
            {
                yield return (noSwing, new[] { OpensTo, HingeAt });
                yield break;
            }

            if (Hinge == 0)
            {
                yield return ("the family has hinges at both ends", new[] { HingeAt });
            }

            if (Side == 0)
            {
                yield return ("the family opens to both sides", new[] { OpensTo });
            }
        }

        public const string OpensTo = "opens_to";
        public const string HingeAt = "hinge_at";

        /// <summary>Many families draw their swing at detail level Fine alone, and the plans of a project are mostly coarser.</summary>
        public static string NoPlanShowsIt(string level) =>
            "no plan of level '" + level + "' shows a swing of this family. Look at it with view_export_image (ids, from plan), or make a floor plan with detail level Fine and check again";

        /// <summary>Of a family that is there and was not in the plan: nothing is known about how it is drawn.</summary>
        public static string NotInOwnPlan(string level) =>
            "a plan made for level '" + level + "' does not show this element either: its workset, phase or design option can be hidden there. Look at it in a view that shows it";

        /// <summary>
        /// The same where not even a temporary plan may be made, with what is missing: one of <see cref="Checks.CheckVocabulary.NoGrant"/>,
        /// <see cref="Checks.CheckVocabulary.Original"/> and <see cref="Checks.CheckVocabulary.NotNow"/>; null when nobody said which.
        /// </summary>
        public static string NoPlanMayBeMade(string level, string? because = null) =>
            "no plan of level '" + level + "' shows a swing of this family, and no temporary one was made: " + (because switch
            {
                Checks.CheckVocabulary.NoGrant => "the user started this Revit, and \"Let AI act\" is off for it. Check again when the owner has turned it on",
                Checks.CheckVocabulary.Original => "this document is no sandbox copy, and an original gets no transaction. Check again in a copy (sandbox_copy_model, doc_open)",
                Checks.CheckVocabulary.NotNow => "this copy cannot be changed now (it is read-only, a link, or something else changes it). Check again later",
                _ => "that takes a sandbox copy that can be changed now, in a Revit that the gateway launched or that has \"Let AI act\" on. Check again there",
            });

        public const string DrawsNone = "this family draws no swing, also not in a plan made for it at detail level Fine: a fixed or sliding one, or one that turns around a level axis";

        /// <summary>
        /// On which side of a line through <paramref name="at"/> the point lies: 1 where <paramref name="direction"/> points, -1 on the other
        /// side, 0 when it is nearer to the line than <paramref name="nearest"/>.
        /// </summary>
        public static int SideOf(double[] point, double[] at, double[] direction, double nearest)
        {
            var along = PlanGeometry.Along(point, at, direction);
            return Math.Abs(along) < nearest ? 0 : Math.Sign(along);
        }

        /// <summary>
        /// What to flip so that the leaf opens to <paramref name="side"/> and has its hinge at <paramref name="hinge"/> (1 or -1 as in
        /// <see cref="Side"/> and <see cref="Hinge"/>, 0 when the caller did not ask). Without a drawn swing the leaf is taken to open to
        /// where the family faces, and the hinge is left alone: nothing tells where it is.
        /// </summary>
        public (bool Facing, bool Hand) Flips(int side, int hinge) => (side != 0 && side != (Leaves == 0 ? 1 : Side == 0 ? side : Side), hinge != 0 && Hinge != 0 && hinge != Hinge);

        /// <summary>An arc in plan.</summary>
        internal sealed class Arc
        {
            /// <param name="points">Points along the arc, both ends included.</param>
            /// <param name="sweep">Its angle in degrees.</param>
            public Arc(double[] center, double radius, double sweep, params double[][] points)
            {
                Center = center;
                Radius = radius;
                Sweep = sweep;
                Points = points;
            }

            public double[] Center { get; }

            public double Radius { get; }

            public double Sweep { get; }

            public double[][] Points { get; }
        }
    }
}
