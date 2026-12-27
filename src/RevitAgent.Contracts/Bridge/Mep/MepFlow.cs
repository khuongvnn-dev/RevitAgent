namespace RevitAgent.Contracts.Bridge.Mep
{
    using System;
    using System.Collections.Generic;
    using System.Linq;

    /// <summary>What a connector of equipment or of a terminal does to the network that it is on.</summary>
    internal enum MepRole
    {
        Unknown,

        /// <summary>The flow comes from it: the supply of an air handler, a return grille, a fixture on a drain.</summary>
        Source,

        /// <summary>The flow goes into it: a diffuser, the return of an air handler.</summary>
        Sink,
    }

    /// <summary>One connector of a run or fitting: where it is, what it is joined to (null when it is open), and the id of the connector on the other side.</summary>
    internal readonly struct MepLink
    {
        public MepLink(Vec at, long? to = null, int by = 0)
        {
            At = at;
            To = to;
            By = by;
        }

        public Vec At { get; }

        public long? To { get; }

        public int By { get; }
    }

    /// <summary>
    /// Finds from what is connected, without a value that Revit calculates, to which side the branch of a tee bends: to where the flow comes
    /// from when the branch is fed, to where it leaves when the branch flows into the main. Both are the side of the head of the system, such
    /// as the air handler. Says nothing as long as another answer is possible.
    /// </summary>
    internal static class MepFlow
    {
        /// <summary>The most elements that are looked at behind each run of the tee.</summary>
        public const int Most = 200;

        private static readonly string[] FromTheHead =
        {
            "SupplyAir", "SupplyHydronic", "DomesticColdWater", "DomesticHotWater", "FireProtectWet", "FireProtectDry", "FireProtectPreaction", "FireProtectOther",
        };

        private static readonly string[] ToTheHead = { "ReturnAir", "ExhaustAir", "ReturnHydronic", "Recirculation" };

        /// <summary>Whether a system carries the flow away from its equipment (true) or to it (false); null when its classification does not tell.</summary>
        public static bool? Supplies(string? classification, string name = "") =>
            FromTheHead.Contains(classification) ? true
            : ToTheHead.Contains(classification) || (classification is { } known && known != Vent && MepDownstream.IsGravity(known, name)) ? false
            : default(bool?);

        private const string Vent = "Vent"; // the air in it goes either way

        /// <summary>The role of a connector: what its family says, else what equipment and terminals do in such a system.</summary>
        /// <param name="assigned">The flow direction of the family: In, Out or Bidirectional; null when it has none.</param>
        /// <param name="isHead">Whether it is the base equipment of its system.</param>
        /// <param name="isTerminal">An air terminal, a sprinkler or a plumbing fixture.</param>
        /// <param name="supplies">From <see cref="Supplies"/>.</param>
        public static MepRole Role(string? assigned, bool isHead, bool isTerminal, bool? supplies)
        {
            var expected = supplies is { } away && isHead != isTerminal ? (away == isHead ? MepRole.Source : MepRole.Sink) : MepRole.Unknown;
            var said = assigned == "Out" ? MepRole.Source : assigned == "In" ? MepRole.Sink : MepRole.Unknown;
            return said == MepRole.Unknown ? expected
                : expected == MepRole.Unknown || expected == said ? said
                : MepRole.Unknown; // the family and the system contradict each other
        }

        /// <summary>The side (0 or 1) to which the branch bends; null when the network does not tell.</summary>
        /// <param name="read">The connectors of a run, fitting or accessory; null for an element where the network ends.</param>
        /// <param name="role">The role of such an element, by the id of the connector that is reached.</param>
        /// <param name="supplies">From <see cref="Supplies"/>.</param>
        /// <param name="first">The run on side 0 and where its end at the tee is; then the run on side 1 and the branch.</param>
        public static int? Side(Func<long, IReadOnlyList<MepLink>?> read, Func<long, int, MepRole> role, bool? supplies, (long Run, Vec At) first, (long Run, Vec At) second, (long Run, Vec At) branch)
        {
            Behind Look((long Run, Vec At) run) => Walk(read, role, run, new[] { first.Run, second.Run, branch.Run }.Where(id => id != run.Run));
            var third = Look(branch);
            if (third.Unknown || (third.Source && third.Sink))
            {
                return null;
            }

            var told = third.Sink ? true : third.Source ? false : default(bool?);
            if (told != null && supplies != null && told != supplies)
            {
                return null; // the head is on the branch: the flow divides, or comes together, in both directions of the main
            }

            if (!((told ?? supplies) is { } fed))
            {
                return null;
            }

            bool IsHead(Behind b) => fed ? b.Source : b.Sink;
            var (a, b) = (Look(first), Look(second));
            if (IsHead(a) != IsHead(b))
            {
                return (IsHead(a) ? b : a).Unknown ? default(int?) : IsHead(a) ? 0 : 1;
            }

            // No head is connected yet. It can only come where an end is still open.
            return told == null || IsHead(a) || a.Unknown || b.Unknown || third.Open || a.Open == b.Open ? default(int?) : a.Open ? 0 : 1;
        }

        private static Behind Walk(Func<long, IReadOnlyList<MepLink>?> read, Func<long, int, MepRole> role, (long Run, Vec At) start, IEnumerable<long> others)
        {
            var found = new Behind();
            var seen = new HashSet<long>(others);
            var next = new Queue<(long Id, int By)>();
            next.Enqueue((start.Run, 0));
            for (var looked = 0; next.Count > 0;)
            {
                var (id, by) = next.Dequeue();
                if (seen.Contains(id))
                {
                    continue;
                }

                if (looked++ == Most)
                {
                    found.Unknown = true;
                    break;
                }

                if (!(read(id) is { } links))
                {
                    found.Add(role(id, by));
                    continue;
                }

                seen.Add(id);
                foreach (var link in links.Where(l => id != start.Run || l.At.To(start.At) > MepJoint.Touch))
                {
                    if (link.To is { } to)
                    {
                        next.Enqueue((to, link.By));
                    }
                    else
                    {
                        found.Open = true;
                    }
                }
            }

            return found;
        }

        /// <summary>What is behind one run of the tee.</summary>
        private sealed class Behind
        {
            public bool Source { get; private set; }

            public bool Sink { get; private set; }

            /// <summary>An end that nothing is joined to yet.</summary>
            public bool Open { get; set; }

            /// <summary>Something of which nobody knows what it does, or more than is looked at.</summary>
            public bool Unknown { get; set; }

            public void Add(MepRole role)
            {
                Source |= role == MepRole.Source;
                Sink |= role == MepRole.Sink;
                Unknown |= role == MepRole.Unknown;
            }
        }
    }
}
