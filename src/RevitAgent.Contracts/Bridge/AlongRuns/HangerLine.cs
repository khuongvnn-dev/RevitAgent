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
        private readonly List<(double From, double To)> _bare = new List<(double From, double To)>();

        private HangerLine(List<HangerRun> pieces, bool hasFittings = true)
        {
            var first = pieces[0].Body;
            Along = first.Along;
            var ends = pieces.SelectMany(p => new[] { p.Body.From, p.Body.To }).OrderBy(p => (p - first.From).Dot(Along)).ToList();
            From = first.From + (Along * (ends[0] - first.From).Dot(Along));
            Length = (ends[ends.Count - 1] - From).Dot(Along);
            Pieces = pieces.OrderBy(p => Math.Min(At(p.Body.From), At(p.Body.To))).ToList();
            for (var i = 1; hasFittings && i < Pieces.Count; i++)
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

        /// <summary>One line through pieces that follow each other on one axis without a fitting between them.</summary>
        internal static HangerLine Through(IEnumerable<HangerRun> pieces) => new HangerLine(pieces.ToList(), hasFittings: false);

        /// <summary>How far <paramref name="p"/> is along the line.</summary>
        public double At(P3 p) => (p - From).Dot(Along);

        /// <summary>The place <paramref name="at"/> along the line.</summary>
        public P3 Point(double at) => From + (Along * at);

        /// <summary>The piece at this place.</summary>
        public HangerRun PieceAt(double at) => Pieces.OrderBy(p => Lines.ToPiece(Point(at), p.Body.From, p.Body.To).Distance).First();

        /// <summary>A part of the line where no hanger may stand: inside a wall or a beam.</summary>
        public void Block(double from, double to) => _blocked.Add((Math.Min(from, to), Math.Max(from, to)));

        /// <summary>
        /// A part of the line with nothing above it to hang from (<see cref="Overhead.Bare"/>), between two rafters for example. The places of the rule
        /// go to the parts beside it.
        /// </summary>
        public void NothingAbove(double from, double to) => _bare.Add((from <= Same ? -Same : from, to >= Length - Same ? Length + Same : to)); // the very end of the line is no place either

        /// <summary>It hangs from single beams, joists or rafters, or from a slab that covers only a part of it.</summary>
        public bool HasBare => _bare.Count > 0;

        /// <summary>The nearest place with something above it.</summary>
        public double UnderStructure(double at) => _bare.Count > 0 && new HangerRow.FreeParts(0, Length, _bare) is { IsEmpty: false } carried ? carried.Nearest(at) : at;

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
            var row = Along(blocked.Concat(_bare).ToList());
            return row.Places.Count == 0 && _bare.Count > 0 && Along(blocked).Places.Count > 0 ? row.Because("nothing to hang from is above the part where the rule allows a hanger") : row;

            HangerRow Along(List<(double From, double To)> closed) =>
                _leftOut.Count == 0 ? HangerRow.Along(Length, closed, spacing, fromEnd, fromFitting) : HangerRow.Along(Hanging, closed, spacing, fromEnd, fromFitting);
        }

        /// <summary>The same for a line that hangers shared with other runs carry in part: only what lies between them and the ends gets hangers of its own.</summary>
        /// <param name="shared">Where the shared hangers stand. The part in which they do is blocked.</param>
        public HangerRow RowBeside(IEnumerable<double> shared, double spacing, double fromEnd, double fromFitting) =>
            HangerRow.Beside(Hanging, BlockedFor(fromFitting).Concat(_bare).ToList(), shared.ToList(), spacing, fromEnd, fromFitting);

        /// <summary>Whether the rule and the hosts allow a hanger at this place. What is above it is not looked at.</summary>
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

        /// <summary>
        /// The middle of the longest part without a fitting, tap or host, or the place nearest to it with something above; and how long that part is.
        /// Null when there is none.
        /// </summary>
        public (double At, double Length)? LongestFree()
        {
            var free = new HangerRow.FreeParts(0, Length, _blocked.Concat(Fittings).Concat(_leftOut));
            return _bare.Count == 0 ? free.Longest
                : free.Parts.OrderByDescending(p => p.To - p.From).Select(p => (Part: p, Carried: new HangerRow.FreeParts(p.From, p.To, _bare))).Where(p => !p.Carried.IsEmpty)
                    .Select(p => ((double At, double Length)?)(p.Carried.Nearest((p.Part.From + p.Part.To) / 2), p.Part.To - p.Part.From)).FirstOrDefault();
        }

        /// <summary>Where no hanger may stand, with the distance to fittings.</summary>
        internal IEnumerable<(double From, double To)> BlockedFor(double fromFitting) => _blocked.Concat(Fittings.Select(f => (f.From - fromFitting, f.To + fromFitting)));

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
        private const double Apart = 100 / 304.8; // two hangers closer than this are one too many

        private readonly Dictionary<double, double> _shifts = new Dictionary<double, double>();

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
            foreach (var (start, row) in parts)
            {
                foreach (var shift in row._shifts)
                {
                    _shifts[start + shift.Key] = shift.Value;
                }
            }

            LargestGap = parts.Select(p => p.Row.LargestGap).DefaultIfEmpty(0).Max();
            LargestSpacing = parts.Select(p => p.Row.LargestSpacing).DefaultIfEmpty(0).Max();
            IsWithin = parts.All(p => p.Row.IsWithin);
        }

        /// <param name="shared">The hangers of other rows that carry this line too.</param>
        private HangerRow(List<double> places, IReadOnlyCollection<double> shared, IReadOnlyList<(double From, double To)> parts, double spacing)
        {
            Places = places;
            foreach (var part in parts)
            {
                var stops = places.Concat(shared).Where(p => p >= part.From && p <= part.To).OrderBy(p => p).ToList();
                var ends = new[] { part.From }.Concat(stops).Concat(new[] { part.To }).ToList();
                LargestGap = Math.Max(LargestGap, ends.Skip(1).Zip(ends, (b, a) => b - a).Max());
                LargestSpacing = Math.Max(LargestSpacing, Widest(stops));
            }

            IsWithin = LargestGap <= spacing + Same;
            Why = IsWithin ? null : "fittings or hosts leave no free place within the spacing";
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
        public string? Why { get; private set; }

        /// <summary>How far this place is from the one that the rule alone wants: a fitting, a host or the lack of a beam above moved it.</summary>
        public double Shift(double place) => _shifts.TryGetValue(place, out var by) ? by : 0;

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
                return Judged(new List<double> { free.Nearest(length / 2) }, length, spacing).Shifted(free);
            }

            var (first, last) = (free.Nearest(fromEnd), free.Nearest(length - fromEnd));
            if (last - first < Same)
            {
                return Judged(new List<double> { first }, length, spacing).Shifted(free);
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

            return Judged(Thin(best ?? Step(free, first, last, spacing), free, length, spacing, fromEnd), length, spacing).Shifted(free);
        }

        /// <summary>
        /// Places for the parts of a line that shared hangers do not carry. They count as hangers of the line: from an end to the first of them, and
        /// from one to the next, the rule is kept with as few of its own as possible.
        /// </summary>
        /// <param name="blocked">The parts with shared hangers too.</param>
        internal static HangerRow Beside(
            IReadOnlyList<(double From, double To)> parts, IReadOnlyList<(double From, double To)> blocked, IReadOnlyCollection<double> shared, double spacing, double fromEnd, double fromFitting)
        {
            var places = new List<double>();
            var shifts = new Dictionary<double, double>();
            var hanging = parts.Where(p => p.To - p.From >= 2 * fromFitting).ToList();
            foreach (var (from, to) in hanging)
            {
                var stops = shared.Where(s => s >= from && s <= to).OrderBy(s => s).ToList();
                if (stops.Count == 0)
                {
                    var row = Along(to - from, blocked.Where(b => b.To > from && b.From < to).Select(b => (b.From - from, b.To - from)), spacing, fromEnd, fromFitting);
                    places.AddRange(row.Places.Select(p => from + p));
                    row.Places.ForEach(p => shifts[from + p] = row.Shift(p));
                    continue;
                }

                places.AddRange(FromEnd(from, stops[0]));
                for (var i = 1; i < stops.Count; i++)
                {
                    places.AddRange(Between(stops[i - 1], stops[i]));
                }

                places.AddRange(FromEnd(to, stops[stops.Count - 1]));
            }

            var beside = new HangerRow(places.OrderBy(p => p).ToList(), shared, hanging, spacing);
            foreach (var shift in shifts)
            {
                beside._shifts[shift.Key] = shift.Value;
            }

            return beside;

            // From an end of the line to the first shared hanger.
            IEnumerable<double> FromEnd(double end, double stop)
            {
                var (length, way) = (Math.Abs(stop - end), stop >= end ? 1 : -1);
                var isEnough = length <= (spacing / 2) + Same;
                var free = new FreeParts(fromFitting, length, blocked.Select(b => ((b.From - end) * way, (b.To - end) * way)).Select(b => (From: Math.Min(b.Item1, b.Item2), To: Math.Max(b.Item1, b.Item2))).Where(b => b.To > 0 && b.From < length));
                if ((isEnough && length <= 2 * fromEnd) || free.IsEmpty)
                {
                    return new double[0];
                }

                var first = free.Nearest(fromEnd);
                var own = end + (way * first);
                shifts[own] = way * free.ShiftOf(first);
                return isEnough && length - first < Math.Max(fromEnd, Apart) ? new double[0] : new[] { own }.Concat(Between(Math.Min(own, stop), Math.Max(own, stop)));
            }

            IEnumerable<double> Between(double from, double to)
            {
                if (to - from <= spacing + Same)
                {
                    return new double[0];
                }

                var free = new FreeParts(from, to, blocked.Where(b => b.To > from && b.From < to));
                if (free.IsEmpty)
                {
                    return new double[0];
                }

                var least = (int)Math.Ceiling((to - from - Same) / spacing);
                for (var n = least; n <= least + 2; n++)
                {
                    var tried = Enumerable.Range(1, n - 1).Select(i => free.Nearest(from + ((to - from) * i / n))).Distinct().OrderBy(p => p).ToList();
                    if (Widest(new[] { from }.Concat(tried).Concat(new[] { to }).ToList()) <= spacing + Same)
                    {
                        return Told(tried);
                    }
                }

                return Told(Step(free, from, to, spacing).Where(p => p > from + Same && p < to - Same && free.Contains(p)).ToList());

                List<double> Told(List<double> own)
                {
                    own.ForEach(p => shifts[p] = free.ShiftOf(p));
                    return own;
                }
            }
        }

        /// <summary>
        /// Two hangers that a wall or a fitting pushed towards each other, closer than an end is from its first hanger, or two on a line that is
        /// hardly longer than one needs: one between them does, when the spacing is kept and no end hangs out farther than half of it.
        /// </summary>
        private static List<double> Thin(List<double> places, FreeParts free, double length, double spacing, double fromEnd)
        {
            for (var i = 0; i + 1 < places.Count; i++)
            {
                var (a, b) = (places[i], places[i + 1]);
                if (b - a >= (free.IsPushed(a) || free.IsPushed(b) ? Math.Max(Apart, fromEnd) : Apart) - Same)
                {
                    continue;
                }

                var one = free.Nearest((a + b) / 2);
                if ((i == 0 ? one <= (spacing / 2) + Same : one - places[i - 1] <= spacing + Same) && (i + 2 == places.Count ? length - one <= (spacing / 2) + Same : places[i + 2] - one <= spacing + Same))
                {
                    places = places.Take(i).Concat(new[] { one }).Concat(places.Skip(i + 2)).ToList();
                    i--;
                }
            }

            return places;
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

        /// <summary>The same row with another reason.</summary>
        internal HangerRow Because(string why)
        {
            Why = why;
            return this;
        }

        private HangerRow Shifted(FreeParts free)
        {
            Places.ForEach(p => _shifts[p] = free.ShiftOf(p));
            return this;
        }

        /// <summary>From hanger to hanger, each as far as the spacing and the free parts allow.</summary>
        private static List<double> Step(FreeParts free, double first, double last, double spacing)
        {
            var places = new List<double> { first };
            while (last - places[places.Count - 1] > Same)
            {
                var from = places[places.Count - 1];
                var next = from + spacing >= last ? last : free.LastUpTo(from + spacing) is { } near && near > from + Same ? near : free.FirstFrom(from + spacing);
                places.Add(next > from + Same ? Math.Min(next, last) : last); // nothing is free up to the last one, which another row may have placed
            }

            return places;
        }

        private static double Widest(List<double> places) => places.Count < 2 ? 0 : places.Skip(1).Zip(places, (b, a) => b - a).Max();

        /// <summary>The parts of a line where a hanger may stand.</summary>
        internal sealed class FreeParts
        {
            private readonly List<(double From, double To)> _parts = new List<(double From, double To)>();
            private readonly Dictionary<double, double> _wanted = new Dictionary<double, double>(); // for a place that is not the wanted one
            private readonly double _from;
            private readonly double _to;

            public FreeParts(double from, double to, IEnumerable<(double From, double To)> blocked)
            {
                (_from, _to) = (from, to);
                var at = from;
                foreach (var b in blocked.Where(b => b.To > from && b.From < to).OrderBy(b => b.From)) // one beyond the end takes nothing from the last free part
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

            public IReadOnlyList<(double From, double To)> Parts => _parts;

            public (double At, double Length)? Longest =>
                _parts.OrderByDescending(p => p.To - p.From).Select(p => ((double At, double Length)?)((p.From + p.To) / 2, p.To - p.From)).FirstOrDefault();

            public bool Contains(double at) => _parts.Any(p => at >= p.From - 1e-9 && at <= p.To + 1e-9);

            /// <summary>The place is at the edge of something that is blocked, so it is not the one that was wanted.</summary>
            public bool IsPushed(double at) => _parts.Any(p => (Math.Abs(p.From - at) < 1e-9 && p.From > _from + 1e-9) || (Math.Abs(p.To - at) < 1e-9 && p.To < _to - 1e-9));

            /// <summary>How far a place that was given out is from the one that was asked for last.</summary>
            public double ShiftOf(double place) => _wanted.TryGetValue(place, out var wanted) ? place - wanted : 0;

            public double Nearest(double at) => Given(_parts.Select(p => Math.Max(p.From, Math.Min(p.To, at))).OrderBy(p => Math.Abs(p - at)).First(), at);

            public double? LastUpTo(double at) => _parts.Where(p => p.From <= at).Select(p => (double?)Math.Min(p.To, at)).LastOrDefault() is { } near ? Given(near, at) : (double?)null;

            public double FirstFrom(double at) => Given(_parts.Where(p => p.To >= at).Select(p => Math.Max(p.From, at)).DefaultIfEmpty(_parts[_parts.Count - 1].To).First(), at);

            private double Given(double place, double wanted)
            {
                if (Math.Abs(place - wanted) > Same) // the ends are asked for again at the place they have already
                {
                    _wanted[place] = wanted;
                }

                return place;
            }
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
