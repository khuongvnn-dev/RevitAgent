namespace RevitAgent.Contracts.Bridge.Checks
{
    using System;
    using System.Collections.Generic;
    using System.Linq;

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

        private const double NoVolume = 1e-6; // cubic feet: 0.03 cubic centimetres
        private const int MaxNames = 5;

        public static bool IsNothing(double volume) => volume <= NoVolume;

        /// <param name="own">The volume of its own solids, in cubic feet.</param>
        /// <param name="whole">What it has without joins; null when that is not known, and then only an element without any body has lost it.</param>
        public static bool IsLost(double own, double? whole) => IsNothing(own) ? !(whole <= NoVolume) : own < whole * Share;

        /// <summary>Compares an element that others cut in a join with its volume before that.</summary>
        /// <param name="holders">The elements that cut it, by name.</param>
        public static void Compare(Comparison check, double own, double? whole, IReadOnlyCollection<string> holders)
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
                check.Because((IsNothing(own) ? "nothing is left of it: " : "less than half of it is left: ") + string.Join(", ", holders.Take(MaxNames))
                    + (holders.Count > MaxNames ? " (+" + (holders.Count - MaxNames) + " more)" : string.Empty) + (holders.Count == 1 ? " holds" : " hold")
                    + " its volume (join order). model_transform_elements, action " + Cut + ", with the id of this element gives it back");
            }
        }

        /// <summary>The line of the read-back when new elements took the volume of others: "4 of 4 as asked" alone would hide it.</summary>
        public static string? Line(string? line, int taken) => taken == 0 ? line
            : (line == null ? string.Empty : line + "; but ") + taken + (taken == 1 ? " element that stood there has lost its volume" : " elements that stood there have lost their volume") + " to the new ones, all or most of it: see 'also_changed'";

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

        /// <summary>For new beams and walls that ask for it: every beam cuts the walls it is joined to, also a beam that stood there before the wall.</summary>
        /// <returns><see cref="JoinPlan.Alone"/> has the beams that no wall is joined to.</returns>
        public static JoinPlan BeamsOverWalls(IEnumerable<long> asked, Func<long, IEnumerable<long>> joined, Func<long, bool> isBeam, Func<long, bool> isWall, Func<long, long, bool> cuts)
        {
            var plan = new JoinPlan();
            var seen = new HashSet<(long, long)>();
            foreach (var id in asked.Distinct())
            {
                var beam = isBeam(id);
                var others = joined(id).Where(beam ? isWall : isBeam).ToList();
                if (beam && others.Count == 0)
                {
                    plan.Alone.Add(id);
                }

                foreach (var pair in others.Select(o => beam ? (By: id, Of: o) : (By: o, Of: id)).Where(seen.Add))
                {
                    (cuts(pair.By, pair.Of) ? plan.Done : plan.Pairs).Add(pair);
                }
            }

            return plan;
        }
    }

    /// <summary>Pairs of elements: the first is, or shall be, the one that cuts.</summary>
    internal sealed class JoinPlan
    {
        /// <summary>To be joined, unjoined or turned round.</summary>
        public List<(long By, long Of)> Pairs { get; } = new List<(long By, long Of)>();

        /// <summary>As asked already.</summary>
        public List<(long By, long Of)> Done { get; } = new List<(long By, long Of)>();

        /// <summary>Both were given, so neither can come first: they stay as they are.</summary>
        public List<(long By, long Of)> Between { get; } = new List<(long By, long Of)>();

        /// <summary>Joined to nothing that is meant.</summary>
        public List<long> Alone { get; } = new List<long>();
    }
}
