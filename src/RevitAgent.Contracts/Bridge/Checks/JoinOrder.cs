namespace RevitAgent.Contracts.Bridge.Checks
{
    using System;
    using System.Collections.Generic;
    using System.Linq;
    using RevitAgent.Contracts.Bridge.Wire;

    /// <summary>
    /// Which of two joined elements keeps the volume they share. Revit decides that by itself and says nothing: a wall drawn over a lintel takes all
    /// of its concrete, and the lintel stays without a body. Here are the decisions; the Bridge measures, and carries the plan out.
    /// </summary>
    internal static class JoinOrder
    {
        public const string Join = "join";
        public const string Unjoin = "unjoin";
        public const string Cut = "cut_joined";
        public const string OwnVolume = "own volume";

        /// <summary>
        /// Less than this share of its own volume is told. A beam loses its ends to the columns and a part of its height to a slab, which is right; one
        /// inside a wall loses nearly everything.
        /// </summary>
        public const double Share = 0.5;

        /// <summary>What two bodies have to share before they hold the same volume, in cubic feet: 28 cubic centimetres. Faces that only touch share nothing.</summary>
        public const double Shared = 0.001;

        /// <summary>The note of model_check for beams and columns without a body.</summary>
        public const string Swallowed = "without_own_solid: a join gave the whole volume of these beams and columns to the wall or beam around them. They were measured as they were placed; a quantity take-off finds no volume for them. "
            + "model_transform_elements, action " + Cut + ", with the wall as target lets them cut it instead; without a target they would cut the slabs and columns they are joined to as well.";

        private const double NoVolume = 1e-6; // cubic feet: 0.03 cubic centimetres
        private const int MaxNames = 5;

        public static bool IsNothing(double volume) => volume <= NoVolume;

        /// <param name="own">The volume of its own solids, in cubic feet.</param>
        /// <param name="whole">What it has without joins; null when that is not known, and then only an element without any body has lost it.</param>
        public static bool IsLost(double own, double? whole) => IsNothing(own) ? !(whole <= NoVolume) : own < whole * Share;

        /// <summary>
        /// The volume of a straight wall before joins; null when something else than a join shapes it as well, so that a small body is no loss: openings,
        /// an outline of its own, a roof it is attached to, a void that cuts it.
        /// </summary>
        public static double? OfWall(double length, double thickness, double? height, bool isShaped) => isShaped ? null : length * thickness * height;

        /// <summary>Compares an element that others cut in a join with its volume before that.</summary>
        /// <param name="holders">The elements that cut it; the name has the id in it.</param>
        public static void Compare(Comparison check, long id, double own, double? whole, IReadOnlyCollection<(long Id, string Name)> holders)
        {
            var isLost = IsLost(own, whole);
            if (whole is { } full)
            {
                check.Volume(OwnVolume, full, Math.Min(own, full), Share);
            }
            else
            {
                check.Value(OwnVolume, !isLost, "a body of its own", 0);
            }

            if (isLost)
            {
                // The target is always named: without one the element would cut everything it is joined to, also its columns and slabs.
                check.Because((IsNothing(own) ? "nothing is left of it: " : "less than half of it is left: ") + Some(holders.Select(h => h.Name).ToList()) + (holders.Count == 1 ? " holds" : " hold")
                    + " its volume (join order). model_transform_elements, action " + Cut + ", ids [" + id + "], target " + (holders.Count == 1
                        ? holders.First().Id + " gives it back"
                        : "one of them gives back what that one holds: a call for each that shall give way"));
            }
        }

        /// <summary>
        /// The changes of an element that stood there before the call. What it had then was not measured. When only new elements cut it, it had its whole
        /// volume; when an older one does too, a part or all of it may have been gone, so 'was' stays empty.
        /// </summary>
        /// <param name="older">The elements that cut it and stood there before the call too, by name.</param>
        public static List<WireObject> Changes(Comparison check, IReadOnlyCollection<string> older)
        {
            var changes = check.AsChanges();
            foreach (var change in changes.Where(_ => older.Count > 0))
            {
                change["without_joins"] = change["was"];
                change["was"] = null;
                change["because"] = change["because"] + ". Not measured before the call: " + Some(older) + " stood there too, so it may have been like this already";
            }

            return changes;
        }

        /// <summary>The line of the read-back when new elements cut others down: "4 of 4 as asked" alone would hide it.</summary>
        public static string? Line(string? line, int taken) => taken == 0 ? line
            : (line == null ? string.Empty : line + "; but ") + taken + (taken == 1 ? " element that stood there has" : " elements that stood there have") + " less than half of the volume left, cut by the new ones: see 'also_changed'";

        /// <summary>The note about beams that lie in a wall without a join: both have a body there. Null when there are none.</summary>
        /// <param name="unit">The unit of the call.</param>
        public static string? InTwo(IReadOnlyCollection<(long Beam, long Wall, double Volume)> pairs, string? unit) => pairs.Count == 0 ? null
            : (pairs.Count == 1 ? "a beam lies in a wall that it is not joined to" : pairs.Count + " times a beam lies in a wall that it is not joined to") + ", so both hold the same volume and a take-off counts it twice: "
                + Some(pairs.Select(p => "beam " + p.Beam + " in wall " + p.Wall + " (" + Comparison.VolumeText(unit, p.Volume) + ")").ToList())
                + ". To let the beam cut the wall: model_transform_elements, action " + Join + ", with the beam in ids and the wall as target, then " + Cut + " with the same";

        /// <summary>
        /// Whether another element stands at the same time as a new one, so that a join can be meant: not demolished, and in the main model or in the option
        /// of the new one. A new one of the main model stands with the primary options too.
        /// </summary>
        /// <param name="option">The design option of the other element; null in the main model.</param>
        /// <param name="mine">The design option of the new element.</param>
        public static bool StandsWith(bool isDemolished, long? option, bool isPrimary, long? mine) => !isDemolished && (option == null || option == mine || (mine == null && isPrimary));

        /// <summary>Reads the volume of each element until it is late; the rest is null, and counted.</summary>
        public static (Dictionary<long, double?> Volumes, int Left) Read(IEnumerable<long> ids, Func<long, double?> volume, Func<bool> isLate)
        {
            var (volumes, left) = (new Dictionary<long, double?>(), 0);
            foreach (var id in ids.Where(id => !volumes.ContainsKey(id)))
            {
                var late = left > 0 || isLate();
                left += late ? 1 : 0;
                volumes[id] = late ? null : volume(id);
            }

            return (volumes, left);
        }

        private static string Some(IReadOnlyCollection<string> names) => string.Join(", ", names.Take(MaxNames)) + (names.Count > MaxNames ? " (+" + (names.Count - MaxNames) + " more)" : string.Empty);

        /// <summary>What one of the three actions has to do to which pairs.</summary>
        /// <param name="joined">The elements an element is joined to.</param>
        /// <param name="cuts">Whether the first of two joined elements cuts the second.</param>
        /// <param name="target">The only other element that is meant; null for all that are joined.</param>
        public static JoinPlan Plan(string action, IReadOnlyCollection<long> ids, Func<long, IEnumerable<long>> joined, Func<long, long, bool> cuts, long? target)
        {
            var plan = new JoinPlan();
            var asked = new HashSet<long>(ids);
            var seen = new HashSet<(long, long)>();
            foreach (var id in ids)
            {
                var others = joined(id).Distinct().Where(o => target == null || o == target).ToList();
                if (action == Join)
                {
                    (others.Count > 0 ? plan.Done : plan.Pairs).Add((id, target ?? throw new ArgumentNullException(nameof(target))));
                    continue;
                }

                if (others.Count == 0)
                {
                    plan.Alone.Add(id);
                }

                foreach (var other in others)
                {
                    var isNew = seen.Add(id < other ? (id, other) : (other, id));
                    if (action == Unjoin)
                    {
                        if (isNew)
                        {
                            plan.Pairs.Add((id, other));
                        }
                    }
                    else if (asked.Contains(other))
                    {
                        if (isNew)
                        {
                            plan.Between.Add((id, other)); // both shall cut the other one
                        }
                    }
                    else
                    {
                        (cuts(id, other) ? plan.Done : plan.Pairs).Add((id, other));
                    }
                }
            }

            return plan;
        }

        /// <summary>
        /// For new beams and walls that ask for it: every beam cuts the walls it is joined to, also a beam that stood there before the wall. Revit does not
        /// join every beam to the wall it lies in; then both have a body in one place, and they are joined first.
        /// </summary>
        /// <param name="inside">The beams that lie in a wall, or the walls that a beam lies in, by their bodies; joined or not. IsAll is false when the time was over before all were looked at.</param>
        /// <returns><see cref="JoinPlan.Alone"/> has the beams without a wall and the walls without a beam, <see cref="JoinPlan.Unseen"/> those of which that is not known.</returns>
        public static JoinPlan BeamsOverWalls(
            IEnumerable<long> asked, Func<long, IEnumerable<long>> joined, Func<long, (IReadOnlyCollection<long> Found, bool IsAll)> inside, Func<long, bool> isBeam, Func<long, bool> isWall, Func<long, long, bool> cuts)
        {
            var plan = new JoinPlan();
            var seen = new HashSet<(long, long)>();
            foreach (var id in asked.Distinct())
            {
                var beam = isBeam(id);
                (long By, long Of) Pair(long other) => beam ? (id, other) : (other, id);
                var others = joined(id).Where(beam ? isWall : isBeam).ToList();
                var (found, isAll) = inside(id);
                var loose = found.Where(beam ? isWall : isBeam).Except(others).ToList();
                if (!isAll)
                {
                    plan.Unseen.Add(id);
                }
                else if (others.Count + loose.Count == 0)
                {
                    plan.Alone.Add(id);
                }

                foreach (var pair in others.Select(Pair).Where(seen.Add))
                {
                    (cuts(pair.By, pair.Of) ? plan.Done : plan.Pairs).Add(pair);
                }

                plan.Loose.AddRange(loose.Select(Pair).Where(seen.Add));
            }

            return plan;
        }
    }

    /// <summary>Pairs of elements: the first is, or shall be, the one that cuts.</summary>
    internal sealed class JoinPlan
    {
        /// <summary>To be joined, unjoined or turned round.</summary>
        public List<(long By, long Of)> Pairs { get; } = new List<(long By, long Of)>();

        /// <summary>Not joined, though the first lies in the second: to be joined, and then turned if Revit lets the second one cut.</summary>
        public List<(long By, long Of)> Loose { get; } = new List<(long By, long Of)>();

        /// <summary>As asked already.</summary>
        public List<(long By, long Of)> Done { get; } = new List<(long By, long Of)>();

        /// <summary>Both were given, so neither can come first: they stay as they are.</summary>
        public List<(long By, long Of)> Between { get; } = new List<(long By, long Of)>();

        /// <summary>Joined to nothing that is meant.</summary>
        public List<long> Alone { get; } = new List<long>();

        /// <summary>Not looked at in full, to save time: what was found is in the other lists, and there may be more.</summary>
        public List<long> Unseen { get; } = new List<long>();
    }
}
