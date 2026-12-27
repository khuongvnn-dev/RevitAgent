namespace RevitAgent.Contracts.Bridge.Mep
{
    using System;
    using System.Collections.Generic;
    using System.Linq;

    /// <summary>One element of a pipe network as a walk through it needs it: where its ends are and what each is connected to.</summary>
    internal sealed class MepStep
    {
        public MepStep(long id, bool isRun, IReadOnlyList<(Vec At, long? To)> ends)
        {
            Id = id;
            IsRun = isRun;
            Ends = ends;
        }

        public long Id { get; }

        /// <summary>A pipe; else a fitting, valve or other part that the water only passes.</summary>
        public bool IsRun { get; }

        public IReadOnlyList<(Vec At, long? To)> Ends { get; }
    }

    /// <summary>
    /// Finds where the water of a level drain leaves: the side of a tee from which the network goes down first. A pipe that goes up is
    /// not followed, because what is behind it flows to the tee.
    /// </summary>
    internal static class MepDownstream
    {
        /// <summary>The most elements that are looked at on each side.</summary>
        public const int Most = 200;

        private static readonly string[] GravityClasses = { "Sanitary", "Vent", "Storm", "CondensateDrain" };

        // The class OtherPipe is refrigerant as well as condensate, so the name of the system decides.
        private static readonly string[] DrainWords =
        {
            "drain", "condensat", "sewage", "sewer", "waste", "storm", "rainwater", "sanitary",
            "ドレン", "排水", "汚水", "雨水", "通気",
            "thoát", "nước ngưng", "nước mưa",
            "abwasser", "kondensat", "regenwasser",
        };

        private static readonly string[] PumpWords = { "pump", "pressur", "ポンプ", "圧送", "bơm", "druck" };

        private enum Way
        {
            NotDown,
            Down,
            Unknown,
        }

        /// <summary>Whether the pipes of a system empty themselves by their fall. A pumped drain does not.</summary>
        public static bool IsGravity(string classification, string name)
        {
            bool Has(string[] words) => words.Any(w => name.IndexOf(w, StringComparison.OrdinalIgnoreCase) >= 0);
            return (GravityClasses.Contains(classification) || (classification == "OtherPipe" && Has(DrainWords))) && !Has(PumpWords);
        }

        /// <summary>The side (0 or 1) that leads down when exactly one does; null when both do, none does, or a side is too large to tell.</summary>
        /// <param name="read">Reads an element; null for one where the network ends, such as a fixture or a pump.</param>
        /// <param name="first">The pipe on side 0 and where its end at the tee is; <paramref name="second"/> the other one.</param>
        public static int? Side(Func<long, MepStep?> read, (long Run, Vec At) first, (long Run, Vec At) second)
        {
            var (a, b) = (Walk(read, first, second.Run), Walk(read, second, first.Run));
            return a == Way.Down && b == Way.NotDown ? 0 : a == Way.NotDown && b == Way.Down ? 1 : default(int?);
        }

        private static Way Walk(Func<long, MepStep?> read, (long Run, Vec At) start, long other)
        {
            var seen = new HashSet<long> { start.Run, other };
            var next = new Queue<(long Id, Vec At)>();
            next.Enqueue((start.Run, start.At));
            for (var looked = 0; next.Count > 0; looked++)
            {
                if (looked == Most)
                {
                    return Way.Unknown;
                }

                var (id, at) = next.Dequeue();
                if (!(read(id) is { } step))
                {
                    continue;
                }

                // A tap enters a main in its middle: then both ends of the main are ways out.
                foreach (var end in step.Ends.Where(e => e.At.To(at) > MepJoint.Touch))
                {
                    var fall = (at.Z - end.At.Z) / at.To(end.At);
                    if (step.IsRun && fall > MepFit.Level)
                    {
                        return Way.Down;
                    }

                    if (end.To is { } to && !(step.IsRun && fall < -MepFit.Level) && seen.Add(to))
                    {
                        next.Enqueue((to, end.At));
                    }
                }
            }

            return Way.NotDown;
        }
    }
}
