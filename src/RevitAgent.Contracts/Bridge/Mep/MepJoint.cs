namespace RevitAgent.Contracts.Bridge.Mep
{
    using System.Collections.Generic;
    using System.Linq;

    /// <summary>The words for a fitting, in the arguments, the messages and the report.</summary>
    internal static class MepFitting
    {
        public const string Elbow = "elbow";
        public const string Tee = "tee";
        public const string Cross = "cross";
        public const string Transition = "transition";
        public const string Union = "union";
        public const string Takeoff = "takeoff";

        /// <summary>Two connectors that touch, face each other and have one size: joined without a fitting.</summary>
        public const string Direct = "connection";
    }

    /// <summary>One place where ends meet, and the fitting that fits there.</summary>
    internal sealed class MepJoint
    {
        /// <summary>Two points closer than this are one point: a connector on it needs no run to get there.</summary>
        public const double Touch = 0.5 / 304.8;

        public MepJoint(string fitting, Vec at, IReadOnlyList<MepEnd> ends, IReadOnlyList<long> through, double angle, double apart = 0)
        {
            Fitting = fitting;
            At = at;
            Ends = ends;
            Through = through;
            Angle = angle;
            Apart = apart;
        }

        public string Fitting { get; }

        /// <summary>Where the axes meet. Every end of a run goes there before the fitting is made, unless they are <see cref="Apart"/>.</summary>
        public Vec At { get; }

        /// <summary>
        /// The free ends in the order in which Revit wants them: of a tee the two in line first and the branch last, of a cross one line after
        /// the other, of a transition a run first. The two ends that breaking a run in <see cref="Through"/> gives come before them.
        /// </summary>
        public IReadOnlyList<MepEnd> Ends { get; }

        /// <summary>The runs that go through this place: broken there, or for a takeoff left whole.</summary>
        public IReadOnlyList<long> Through { get; }

        /// <summary>Degrees: the turn of an elbow; the angle of a branch to its main (90 = square); 0 for ends in line.</summary>
        public double Angle { get; }

        /// <summary>How far the axes of two parallel runs are apart that an offset transition joins; both ends stay where they are. 0: they meet.</summary>
        public double Apart { get; }

        /// <summary>Connectors that cannot move and look at this place from a distance: a new straight run goes from each of them to it.</summary>
        public IEnumerable<MepEnd> Risers => Ends.Where(e => !e.IsRun && e.At.To(At) > Touch);

        /// <summary>The elements that take part.</summary>
        public IEnumerable<long> Elements => Through.Concat(Ends.Select(e => e.Element)).Distinct();

        public string Text(MepUnits units) =>
            Fitting + " at " + units.Point(At) + " of " + string.Join(", ", Elements) + (Angle > 0 ? " (" + MepUnits.Degrees(Angle) + " degrees)" : Apart > 0 ? " (axes " + units.Num(Apart) + " apart)" : string.Empty);
    }

    /// <summary>What <see cref="MepJoints.Plan"/> found: the joints to make, and why other ends that come near each other are not joined.</summary>
    internal sealed class MepPlan
    {
        public List<MepJoint> Joints { get; } = new List<MepJoint>();

        public List<string> Problems { get; } = new List<string>();

        /// <summary>What the caller should know about the joints that are made.</summary>
        public List<string> Notes { get; } = new List<string>();
    }
}
