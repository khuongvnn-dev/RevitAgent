namespace RevitAgent.Contracts.Bridge.AlongRuns
{
    using System;
    using System.Collections.Generic;
    using System.Linq;
    using RevitAgent.Contracts.Bridge.Checks;

    /// <summary>One straight piece of a run for the hangers: its axis and the size by which the spacing is looked up.</summary>
    public sealed class HangerRun
    {
        /// <param name="chain">The run it belongs to (<see cref="RunGraph"/>).</param>
        /// <param name="size">Nominal, as spacing tables name it.</param>
        public HangerRun(long id, long chain, RunBody body, double size)
        {
            (Id, Chain, Body, Size) = (id, chain, body, size);
        }

        public long Id { get; }

        public long Chain { get; }

        public RunBody Body { get; }

        public double Size { get; }
    }

    /// <summary>
    /// Pieces of one run that lie on one axis with a coupling, tee or valve between them. Hangers are spaced along the whole line, not from
    /// coupling to coupling. Feet.
    /// </summary>
    public sealed class HangerLine
    {
        private const double SameDirection = 0.5; // degrees
        private const double Same = 1 / 304.8;

        private readonly List<(double From, double To)> _blocked = new List<(double From, double To)>();
        private readonly List<(double From, double To)> _leftOut = new List<(double From, double To)>();

        private HangerLine(List<HangerRun> pieces)
        {
            var first = pieces[0].Body;
            Along = first.Along;
            var ends = pieces.SelectMany(p => new[] { p.Body.From, p.Body.To }).OrderBy(p => (p - first.From).Dot(Along)).ToList();
            From = first.From + (Along * (ends[0] - first.From).Dot(Along));
            Length = (ends[ends.Count - 1] - From).Dot(Along);
            Pieces = pieces.OrderBy(p => Math.Min(At(p.Body.From), At(p.Body.To))).ToList();
            for (var i = 1; i < Pieces.Count; i++)
            {
                var (end, start) = (Pieces.Take(i).Max(p => Math.Max(At(p.Body.From), At(p.Body.To))), Math.Min(At(Pieces[i].Body.From), At(Pieces[i].Body.To)));
                Fittings.Add((Math.Min(end, start), Math.Max(end, start)));
            }
        }

        public List<HangerRun> Pieces { get; }

        public P3 From { get; }

        public P3 Along { get; }

        public double Length { get; }

        /// <summary>Where fittings stand in the line, from-to.</summary>
        public List<(double From, double To)> Fittings { get; } = new List<(double From, double To)>();

        /// <summary>More than 30 degrees up: such a line stands on supports, it does not hang.</summary>
        public bool IsRiser => Math.Abs(Along.Z) > 0.5;

        /// <param name="joined">Whether two pieces are connected directly or by one fitting (<see cref="RunGraph.AreNeighbours"/>).</param>
        public static List<HangerLine> Of(IEnumerable<HangerRun> runs, Func<long, long, bool> joined)
        {
            var lines = new List<HangerLine>();
            foreach (var chain in runs.GroupBy(r => r.Chain))
            {
                var left = chain.ToList();
                while (left.Count > 0)
                {
                    var line = new List<HangerRun> { left[0] };
                    left.RemoveAt(0);
                    for (var i = 0; i < line.Count; i++)
                    {
                        var next = left.Where(r => GoesOn(line[i], r) && joined(line[i].Id, r.Id)).ToList();
                        line.AddRange(next);
                        left.RemoveAll(next.Contains);
                    }

                    lines.Add(new HangerLine(line));
                }
            }

            return lines;
        }

        /// <summary>How far <paramref name="p"/> is along the line.</summary>
        public double At(P3 p) => (p - From).Dot(Along);

        /// <summary>The place <paramref name="at"/> along the line.</summary>
        public P3 Point(double at) => From + (Along * at);

        /// <summary>The piece at this place.</summary>
        public HangerRun PieceAt(double at) => Pieces.OrderBy(p => Lines.ToPiece(Point(at), p.Body.From, p.Body.To).Distance).First();

        /// <summary>A part of the line where no hanger may stand: inside a wall or a beam.</summary>
        public void Block(double from, double to) => _blocked.Add((Math.Min(from, to), Math.Max(from, to)));

        /// <summary>A part of the line that needs no hanger, because it lies in the ground or in a floor.</summary>
        public void LeaveOut(double from, double to) => _leftOut.Add((Math.Max(0, Math.Min(from, to)), Math.Min(Length, Math.Max(from, to))));

        /// <summary>The parts that have to hang, ascending: the whole line without what is left out.</summary>
        public List<(double From, double To)> Hanging
        {
            get
            {
                var parts = new List<(double From, double To)>();
                double at = 0;
                foreach (var part in _leftOut.OrderBy(p => p.From))
                {
                    if (part.From > at + Same)
                    {
                        parts.Add((at, part.From));
                    }

                    at = Math.Max(at, part.To);
                }

                if (at < Length - Same || _leftOut.Count == 0)
                {
                    parts.Add((at, Length));
                }

                return parts;
            }
        }

        public HangerRow Row(double spacing, double fromEnd, double fromFitting)
        {
            var blocked = BlockedFor(fromFitting).ToList();
            return _leftOut.Count == 0 ? HangerRow.Along(Length, blocked, spacing, fromEnd, fromFitting) : HangerRow.Along(Hanging, blocked, spacing, fromEnd, fromFitting);
        }

        /// <summary>Whether the rule and the hosts allow a hanger at this place.</summary>
        public bool CanStand(double at, double fromFitting) =>
            at >= fromFitting && at <= Length - fromFitting && Hanging.Any(h => at >= h.From && at <= h.To) && !BlockedFor(fromFitting).Any(b => at > b.From + 1e-9 && at < b.To - 1e-9);

        /// <summary>The longest part that has to hang and has no hanger.</summary>
        /// <param name="places">Where hangers stand.</param>
        public double LargestGap(IEnumerable<double> places)
        {
            var all = places.OrderBy(p => p).ToList();
            return Hanging.Select(h =>
            {
                var stops = new[] { h.From }.Concat(all.Where(p => p > h.From && p < h.To)).Concat(new[] { h.To }).ToList();
                return stops.Skip(1).Zip(stops, (b, a) => b - a).Max();
            }).DefaultIfEmpty(0).Max();
        }

        /// <summary>The middle of the longest part without a fitting, tap or host, and how long that part is; null when there is none.</summary>
        public (double At, double Length)? LongestFree() => new HangerRow.FreeParts(0, Length, _blocked.Concat(Fittings).Concat(_leftOut)).Longest;

        private IEnumerable<(double From, double To)> BlockedFor(double fromFitting) => _blocked.Concat(Fittings.Select(f => (f.From - fromFitting, f.To + fromFitting)));

        private static bool GoesOn(HangerRun a, HangerRun b) =>
            Math.Abs(a.Size - b.Size) < UpToTable.Same
            && a.Body.Along.Cross(b.Body.Along).Length < Math.Sin(SameDirection * Math.PI / 180)
            && Math.Max(OffAxis(a.Body, b.Body.From), OffAxis(a.Body, b.Body.To)) < Same;

        private static double OffAxis(RunBody run, P3 p) => (p - (run.From + (run.Along * run.At(p)))).Length;
    }

    /// <summary>The hangers along one straight line, by the rule of the caller.</summary>
    public sealed class HangerRow
    {
        private const double Same = 0.5 / 304.8;

        private HangerRow(List<double> places, double length, double spacing, string? why)
        {
            Places = places;
            Why = why;
            var stops = places.Count == 0 ? new List<double> { 0, length } : new List<double> { 0 }.Concat(places).Concat(new[] { length }).ToList();
            LargestGap = stops.Skip(1).Zip(stops, (b, a) => b - a).Max();
            LargestSpacing = places.Count < 2 ? 0 : places.Skip(1).Zip(places, (b, a) => b - a).Max();
            IsWithin = places.Count > 0 && LargestGap <= spacing + Same;
        }

        private HangerRow(IReadOnlyList<(double Start, HangerRow Row)> parts)
        {
            Places = parts.SelectMany(p => p.Row.Places.Select(x => p.Start + x)).ToList();
            Why = parts.Select(p => p.Row.Why).FirstOrDefault(w => w != null);
            LargestGap = parts.Select(p => p.Row.LargestGap).DefaultIfEmpty(0).Max();
            LargestSpacing = parts.Select(p => p.Row.LargestSpacing).DefaultIfEmpty(0).Max();
            IsWithin = parts.All(p => p.Row.IsWithin);
        }

        /// <summary>Distances from the start of the line, ascending.</summary>
        public List<double> Places { get; }

        /// <summary>The longest part without a hanger, also from an end to the first one.</summary>
        public double LargestGap { get; }

        /// <summary>The largest distance between two hangers; 0 for a single one.</summary>
        public double LargestSpacing { get; }

        /// <summary>No part without a hanger is longer than the spacing asked for.</summary>
        public bool IsWithin { get; }

        /// <summary>Why the line has no hanger, or not all of them; null when the rule is kept.</summary>
        public string? Why { get; }

        /// <summary>
        /// The first and the last hanger stand <paramref name="fromEnd"/> from the ends, the others evenly between them, as few as the spacing
        /// allows. A place that is blocked is moved to the nearest free one, and hangers are added until the spacing is kept again. Where
        /// that cannot be done the largest gap says so.
        /// </summary>
        /// <param name="blocked">From-to, with the distance to fittings already in them.</param>
        public static HangerRow Along(double length, IEnumerable<(double From, double To)> blocked, double spacing, double fromEnd, double fromFitting)
        {
            var free = new FreeParts(fromFitting, length - fromFitting, blocked);
            if (free.IsEmpty)
            {
                return new HangerRow(new List<double>(), length, spacing, length < 2 * fromFitting ? "shorter than twice from_fitting" : "fittings or hosts take up its whole length");
            }

            if (length <= 2 * fromEnd)
            {
                return Judged(new List<double> { free.Nearest(length / 2) }, length, spacing);
            }

            var (first, last) = (free.Nearest(fromEnd), free.Nearest(length - fromEnd));
            if (last - first < Same)
            {
                return Judged(new List<double> { first }, length, spacing);
            }

            var parts = Math.Max(1, (int)Math.Ceiling((last - first - Same) / spacing));
            List<double>? best = null;
            for (var n = parts; n <= parts + 2; n++)
            {
                var places = Enumerable.Range(0, n + 1).Select(i => free.Nearest(first + ((last - first) * i / n))).Distinct().OrderBy(p => p).ToList();
                if (Widest(places) <= spacing + Same)
                {
                    best = places;
                    break;
                }
            }

            return Judged(best ?? Step(free, first, last, spacing), length, spacing);
        }

        /// <summary>
        /// The same for the parts of a line that have to hang, from its start. Each part has ends of its own; one that is shorter than twice
        /// <paramref name="fromFitting"/> needs nothing, what it comes out of carries it.
        /// </summary>
        public static HangerRow Along(IEnumerable<(double From, double To)> parts, IReadOnlyList<(double From, double To)> blocked, double spacing, double fromEnd, double fromFitting) =>
            new HangerRow(parts.Where(p => p.To - p.From >= 2 * fromFitting).Select(p => (p.From, Along(
                p.To - p.From, blocked.Where(b => b.To > p.From && b.From < p.To).Select(b => (b.From - p.From, b.To - p.From)), spacing, fromEnd, fromFitting))).ToList());

        private static HangerRow Judged(List<double> places, double length, double spacing) => new HangerRow(
            places, length, spacing, Widest(places) > spacing + Same ? "fittings or hosts leave no free place within the spacing"
                : Math.Max(places[0], length - places[places.Count - 1]) > spacing + Same ? "from an end of the line to its next hanger is more than the spacing"
                : null);

        /// <summary>From hanger to hanger, each as far as the spacing and the free parts allow.</summary>
        private static List<double> Step(FreeParts free, double first, double last, double spacing)
        {
            var places = new List<double> { first };
            while (last - places[places.Count - 1] > Same)
            {
                var from = places[places.Count - 1];
                var next = from + spacing >= last ? last : free.LastUpTo(from + spacing) is { } near && near > from + Same ? near : free.FirstFrom(from + spacing);
                places.Add(Math.Min(next, last));
            }

            return places;
        }

        private static double Widest(List<double> places) => places.Count < 2 ? 0 : places.Skip(1).Zip(places, (b, a) => b - a).Max();

        /// <summary>The parts of a line where a hanger may stand.</summary>
        internal sealed class FreeParts
        {
            private readonly List<(double From, double To)> _parts = new List<(double From, double To)>();

            public FreeParts(double from, double to, IEnumerable<(double From, double To)> blocked)
            {
                var at = from;
                foreach (var b in blocked.OrderBy(b => b.From))
                {
                    if (b.From >= at && b.From <= to)
                    {
                        _parts.Add((at, b.From));
                    }

                    at = Math.Max(at, b.To);
                }

                if (at <= to)
                {
                    _parts.Add((at, to));
                }
            }

            public bool IsEmpty => _parts.Count == 0;

            public (double At, double Length)? Longest =>
                _parts.OrderByDescending(p => p.To - p.From).Select(p => ((double At, double Length)?)((p.From + p.To) / 2, p.To - p.From)).FirstOrDefault();

            public double Nearest(double at) => _parts.Select(p => Math.Max(p.From, Math.Min(p.To, at))).OrderBy(p => Math.Abs(p - at)).First();

            public double? LastUpTo(double at) => _parts.Where(p => p.From <= at).Select(p => (double?)Math.Min(p.To, at)).LastOrDefault();

            public double FirstFrom(double at) => _parts.Where(p => p.To >= at).Select(p => Math.Max(p.From, at)).DefaultIfEmpty(_parts[_parts.Count - 1].To).First();
        }
    }

    /// <summary>Looks straight up from a run to the structure it hangs from.</summary>
    public static class StructureAbove
    {
        /// <summary>
        /// The height of the lowest underside above <paramref name="from"/>, at most <paramref name="reach"/> away, and the number of its host;
        /// null when there is none. A point inside a host (<paramref name="inside"/>) has no structure above it that a rod could reach.
        /// </summary>
        /// <param name="hosts">The faces of each host.</param>
        public static (double Z, int Host)? Underside(P3 from, IEnumerable<IReadOnlyList<HostFace>> hosts, double reach, out bool inside)
        {
            var up = new P3(0, 0, 1);
            (double At, int Host)? best = null;
            var number = -1;
            inside = false;
            foreach (var host in hosts)
            {
                number++;
                var hits = host.SelectMany(f => f.Hits(from, up)).Where(h => h.Hole == null && h.At > 0).OrderBy(h => h.At).ToList();
                if (hits.Count > 0 && hits[0].Cosine > 0)
                {
                    inside = true; // the first face above is the top of the host
                }
                else if (hits.Count > 0 && hits[0].At <= reach && !(best?.At <= hits[0].At))
                {
                    best = (hits[0].At, number);
                }
            }

            return inside || best == null ? ((double Z, int Host)?)null : (from.Z + best.Value.At, best.Value.Host);
        }
    }
}
