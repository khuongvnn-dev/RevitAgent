namespace RevitAgent.Contracts.Bridge.Mep
{
    using System.Collections.Generic;
    using System.Linq;
    using RevitAgent.Contracts.Bridge.Checks;

    /// <summary>
    /// Whether a fitting stands the right way round. Revit can put the large end of a reducing tee on the small run, and says nothing. The
    /// sizes are compared by <see cref="Joints.Differences"/>, as model_check joints does, so that both always say the same; a fitting that
    /// does not fit is made again with its ends in another order.
    /// </summary>
    internal static class MepTurn
    {
        private static readonly int[][] Tee = { new[] { 0, 1, 2 }, new[] { 1, 0, 2 } };
        private static readonly int[][] Line = { new[] { 0, 1 }, new[] { 1, 0 } };

        private static readonly int[][] Cross =
        {
            new[] { 0, 1, 2, 3 }, new[] { 1, 0, 2, 3 }, new[] { 0, 1, 3, 2 }, new[] { 1, 0, 3, 2 }, new[] { 2, 3, 0, 1 }, new[] { 3, 2, 0, 1 }, new[] { 2, 3, 1, 0 }, new[] { 3, 2, 1, 0 },
        };

        /// <summary>
        /// The orders in which the ends of a joint can go to Revit: first as they are, then those that bring other sizes to its places. With
        /// equal sizes there is only the first; which way such a tee looks is for <see cref="MepFit.Side"/> to say.
        /// </summary>
        /// <param name="sizes">Of the ends in the order of <see cref="MepJoint.Ends"/>, with the two of a broken run before them.</param>
        /// <param name="runs">Whether all of them are ends of runs: Revit wants one as the first of a transition.</param>
        public static IReadOnlyList<int[]> Orders(string fitting, IReadOnlyList<MepProfile> sizes, bool runs)
        {
            var all = fitting == MepFitting.Tee && sizes.Count == 3 ? Tee : fitting == MepFitting.Cross && sizes.Count == 4 ? Cross : fitting == MepFitting.Transition && sizes.Count == 2 && runs ? Line : null;
            if (all == null)
            {
                return new[] { Enumerable.Range(0, sizes.Count).ToArray() };
            }

            var orders = new List<int[]>();
            foreach (var order in all.Where(o => !orders.Any(known => known.Zip(o, (a, b) => sizes[a].Fits(sizes[b])).All(same => same))))
            {
                orders.Add(order);
            }

            return orders;
        }

        /// <summary>
        /// The same for a tee that is made already and can be laid on its runs both ways: the orders in which its connectors have the sizes of
        /// the runs. When they have them in none, the first, and both when the main has one size.
        /// </summary>
        public static IReadOnlyList<int[]> Ways(IReadOnlyList<MepProfile> tee, IReadOnlyList<MepProfile> runs)
        {
            var right = Tee.Where(o => o.Select((c, i) => Same(tee[c], runs[i])).All(same => same)).ToList();
            return right.Count > 0 ? right : runs[0].Fits(runs[1]) ? Tee : Tee.Take(1).ToList();
        }

        /// <summary>Why a fitting is the wrong one or stands the wrong way round, by the sizes and shapes where it is joined; null when they agree.</summary>
        /// <param name="joints">Each with the element on the other side, the end of the fitting and that of the element.</param>
        public static string? Misfit(IEnumerable<(long Other, JointEnd Own, JointEnd Its)> joints, MepUnits units)
        {
            var wrong = joints.Where(j => Joints.Differences(j.Own, j.Its).Any(d => d.What is "size" or "shape")).Select(j => "its end of " + Size(j.Own, units) + " is at " + j.Other + ", which has " + Size(j.Its, units)).ToList();
            return wrong.Count == 0 ? null : string.Join("; ", wrong);
        }

        /// <summary>Tells for the answer of a call what does not agree at a joint of a new fitting or part.</summary>
        public static void Compare(Comparison check, long other, JointEnd own, JointEnd its, MepUnits units)
        {
            var differences = Joints.Differences(own, its);
            if (differences.Count == 0)
            {
                check.Value("joint with " + other, true, null, null);
                return;
            }

            foreach (var d in differences)
            {
                var what = d.What + " at the joint with " + other;
                if (d.What is "size" or "shape")
                {
                    check.Value(what, false, Size(its, units), Size(own, units));
                    check.Because("the fitting has another " + d.What + " there than what it is connected to: it is the wrong one or stands the wrong way round. Delete it and join its runs again, with another 'type'; model_check joints compares in the same way");
                }
                else if (d.IsAngle)
                {
                    check.Quantity(what, 0, System.Math.Round(d.By, 2), 0, "degrees");
                }
                else
                {
                    check.Length(what, 0, d.By);
                }
            }
        }

        private static bool Same(MepProfile a, MepProfile b) => a.Fits(b) || MepNominal.IsPair(a, b);

        private static string Size(JointEnd end, MepUnits units) => new MepProfile(end.Shape, end.Width, end.Shape == MepProfile.RoundShape ? end.Width : end.Height).Text(units) + (end.Shape == MepProfile.OvalShape ? " oval" : string.Empty);
    }
}
