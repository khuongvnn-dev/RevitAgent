namespace RevitAgent.Contracts.Bridge.AlongRuns
{
    using System;
    using System.Collections.Generic;
    using System.Linq;
    using RevitAgent.Contracts.Bridge.Checks;

    /// <summary>A run on a shared hanger, measured from the middle of the upper face of its bar.</summary>
    public sealed class CarriedRun
    {
        public const string Bar = "bar";

        /// <summary>An upper bar between the same rods.</summary>
        public const string Tier = "tier";

        /// <summary>A block between the bar and a run that lies higher.</summary>
        public const string Packer = "packer";

        internal CarriedRun(HangerRun run, double low, double high, double under, double top) => (Run, Low, High, Under, Top) = (run, low, high, under, top);

        public HangerRun Run { get; }

        /// <summary>Its two sides, across the hanger.</summary>
        public double Low { get; private set; }

        public double High { get; private set; }

        /// <summary>Its underside over the bar; 0 when it lies on it.</summary>
        public double Under { get; private set; }

        public double Top { get; private set; }

        /// <summary><see cref="Bar"/>, <see cref="Tier"/> or <see cref="Packer"/>.</summary>
        public string On { get; internal set; } = Bar;

        /// <summary>The height of what a packer stands on.</summary>
        public double Base { get; internal set; }

        internal void MoveTo(double middle, double bar) => (Low, High, Under, Top) = (Low - middle, High - middle, Under - bar, Top - bar);
    }

    /// <summary>
    /// A stretch along which runs lie side by side and hang from the same hangers (trapezes): one bar under all of them on two rods outside them.
    /// The stretch is a line of its own; the runs keep hangers of their own only beside it. Feet.
    /// </summary>
    public sealed class SharedRuns
    {
        /// <summary>For rule.shared true.</summary>
        public const double Near = 300 / 304.8;

        private const double SameDirection = 3; // degrees
        private const double SameHeight = 2 / 304.8;
        private const double Touch = 1 / 304.8;
        private const double HighestPacker = 150 / 304.8;
        private const double HighestTier = 500 / 304.8;
        private const double Widest = 2000 / 304.8;
        private const double TierThick = 5 / 304.8;
        private const double PackerWide = 40 / 304.8;
        private const double RodRoom = 15 / 304.8; // the thinnest rod, and the gap that a hanger which went aside keeps to the run

        private readonly List<Track> _tracks;
        private readonly Frame _frame;
        private readonly double _from;
        private readonly double _to;
        private readonly bool _tiers;

        private SharedRuns(List<Track> tracks, Frame frame, double from, double to, bool tiers, List<HangerRun> pieces)
        {
            (_tracks, _frame, _from, _to, _tiers) = (tracks, frame, from, to, tiers);
            Lines = tracks.Select(t => t.Line).ToList();
            Spacing = tracks.Min(t => t.Spacing);
            Geometry = HangerLine.Through(pieces);
            Width = pieces.Max(p => p.Body.Width);
        }

        /// <summary>The lines with runs on the hangers.</summary>
        public List<HangerLine> Lines { get; }

        /// <summary>The middle between the outer sides, at the height of the axis of the lowest run. Its pieces have the outline of all runs.</summary>
        public HangerLine Geometry { get; }

        /// <summary>The ids of the runs in this stretch, from one side to the other.</summary>
        public List<long> Runs => _tracks.OrderBy(t => t.RunAt((_from + _to) / 2).Low).SelectMany(t => On(t.Line) is var (from, to) ? t.Line.Pieces.Where(p =>
            Math.Min(to, Math.Max(t.Line.At(p.Body.From), t.Line.At(p.Body.To))) - Math.Max(from, Math.Min(t.Line.At(p.Body.From), t.Line.At(p.Body.To))) > Touch).Select(p => p.Id) : new long[0]).ToList();

        /// <summary>The strictest of the runs.</summary>
        public double Spacing { get; }

        /// <summary>Over all runs with their insulation, where they are widest.</summary>
        public double Width { get; }

        /// <summary>Whether two runs with this free distance between them are to share hangers.</summary>
        /// <param name="asked">rule.shared.</param>
        /// <param name="wide">The width of the hanger family when it is always the same; null for a bar that is made for its run.</param>
        public static bool AreClose(HangerRun a, HangerRun b, double gap, double? asked, double? wide)
        {
            if (asked is { } limit)
            {
                return limit > 0 && gap <= limit + Touch;
            }

            double Beside(HangerRun run) => wide is { } w ? Math.Max(HangerShape.LeastMargin, (w - HangerShape.Level(run.Body)) / 2) : HangerShape.Margin;
            var (left, right) = (Beside(a), Beside(b));

            // Hangers of their own would share space. A family that is too narrow for both goes aside instead, unless it reaches into the next run.
            return gap < left + right - Touch && (wide == null || HangerShape.Level(a.Body) + gap + HangerShape.Level(b.Body) + (2 * HangerShape.LeastMargin) <= wide + Touch || gap < Math.Max(left, right) - Touch);
        }

        /// <summary>The stretches along which some of these lines share hangers.</summary>
        /// <param name="lines">Lines that hang, each with the largest distance between its hangers.</param>
        /// <param name="close"><see cref="AreClose"/>.</param>
        /// <param name="tiers">The hanger can have a second bar over the first one. Otherwise a higher run needs a packer, and runs one above the other share none.</param>
        /// <param name="shortest">Shorter stretches are none.</param>
        public static List<SharedRuns> Of(IReadOnlyList<(HangerLine Line, double Spacing)> lines, Func<HangerRun, HangerRun, double, bool> close, bool tiers, double shortest)
        {
            var found = new List<SharedRuns>();
            var level = lines.Where(l => !l.Line.IsRiser).ToList();
            foreach (var group in Groups(level, close, shortest))
            {
                var frame = new Frame(group.OrderByDescending(l => l.Line.Length).First().Line);
                found.AddRange(Stretches(group.Select(l => new Track(l.Line, l.Spacing, frame)).ToList(), frame, close, tiers, shortest));
            }

            return found;
        }

        /// <summary>The part of one of the lines that the shared hangers carry.</summary>
        public (double From, double To) On(HangerLine line)
        {
            var track = _tracks.First(t => t.Line == line);
            var (a, b) = (track.At(_from), track.At(_to));
            return (Math.Min(a, b), Math.Max(a, b));
        }

        /// <summary>What lies on the hanger at this place of <see cref="Geometry"/>, from one side to the other.</summary>
        public List<CarriedRun> At(double at)
        {
            var place = Geometry.Point(at);
            var runs = _tracks.Select(t => t.RunAt(_frame.Along(place))).ToList();
            var bar = place.Z - HangerShape.Below(Geometry.PieceAt(at).Body);
            runs.ForEach(r => r.MoveTo(_frame.Beside(place), bar));
            Stack(runs, _tiers);
            return runs.OrderBy(r => r.Low + r.High).ToList();
        }

        /// <summary>
        /// The parts of the hanger over its bar, for the runs that lie higher: upper bars from rod to rod, and packers. Measured like <see cref="CarriedRun"/>;
        /// along, across and up.
        /// </summary>
        /// <param name="rods">How far the rods stand beside the middle.</param>
        /// <param name="deep">The size of the bar along the runs.</param>
        public static List<(P3 Min, P3 Max)> Over(IReadOnlyCollection<CarriedRun> runs, double rods, double deep)
        {
            var parts = runs.Where(r => r.On == CarriedRun.Tier).Select(r => r.Under).OrderBy(z => z).Aggregate(new List<double>(), (all, z) => all.Count > 0 && z - all[all.Count - 1] <= SameHeight ? all : all.Concat(new[] { z }).ToList())
                .Select(z => (new P3(-deep / 2, -rods, z - TierThick), new P3(deep / 2, rods, z))).ToList();
            foreach (var run in runs.Where(r => r.On == CarriedRun.Packer))
            {
                var (middle, half) = ((run.Low + run.High) / 2, Math.Min(PackerWide, run.High - run.Low) / 2);
                parts.Add((new P3(-deep / 2, middle - half, run.Base), new P3(deep / 2, middle + half, run.Under)));
            }

            return parts;
        }

        /// <summary>
        /// Where along <see cref="Geometry"/> this hanger holds all runs; null when it does not. A bar that is long enough but has its middle under
        /// one run reaches under the next one too, with a rod in it: that is a hanger of one run.
        /// </summary>
        public double? PlaceOn(HangerShape hanger)
        {
            if (hanger.HasRing || !(hanger.PlaceOn(Geometry) is { } at))
            {
                return null;
            }

            var beside = Math.Abs(_frame.Beside(hanger.Middle) - _frame.Beside(Geometry.Point(at)));
            return beside + (HangerShape.Level(Geometry.PieceAt(at).Body) / 2) + RodRoom <= hanger.Across(_frame.Side) / 2 ? at : (double?)null;
        }

        /// <summary>A hanger that holds one of these runs in this stretch but not all of them: it stands where a shared one belongs.</summary>
        public bool IsAlone(HangerShape hanger) =>
            PlaceOn(hanger) == null && Lines.Any(l => hanger.PlaceOn(l) is { } at && On(l) is var (from, to) && at >= from && at <= to);

        /// <summary>Whether the finished hanger has this run over its bar, between the ends of it. The rods are looked at apart.</summary>
        public static bool Holds(HangerShape hanger, HangerRun run)
        {
            var side = new P3(run.Body.Along.X, run.Body.Along.Y, 0).Unit().Cross(new P3(0, 0, 1));
            var beside = Math.Abs((hanger.Middle - run.Body.From).Dot(side));
            return !hanger.HasRing && beside + (HangerShape.Level(run.Body) / 2) <= (hanger.Across(side) / 2) + Touch && HangerShape.UnderAt(run.Body, hanger.Middle) - hanger.HoldsAt is > -2 * SameHeight and < HighestTier + SameHeight;
        }

        /// <summary>Lines that are linked by pairs which lie close beside each other for long enough.</summary>
        private static List<List<(HangerLine Line, double Spacing)>> Groups(List<(HangerLine Line, double Spacing)> lines, Func<HangerRun, HangerRun, double, bool> close, double shortest)
        {
            var groups = new List<List<(HangerLine Line, double Spacing)>>();
            var left = lines.ToList();
            while (left.Count > 0)
            {
                var group = new List<(HangerLine Line, double Spacing)> { left[0] };
                left.RemoveAt(0);
                for (var i = 0; i < group.Count; i++)
                {
                    var next = left.Where(l => ArePair(group[i].Line, l.Line, close, shortest)).ToList();
                    group.AddRange(next);
                    left.RemoveAll(next.Contains);
                }

                if (group.Count > 1)
                {
                    groups.Add(group);
                }
            }

            return groups;
        }

        private static bool ArePair(HangerLine a, HangerLine b, Func<HangerRun, HangerRun, double, bool> close, double shortest)
        {
            var frame = new Frame(a);
            if (Math.Abs(new P3(b.Along.X, b.Along.Y, 0).Unit().Cross(frame.Way).Z) > Math.Sin(SameDirection * Math.PI / 180))
            {
                return false;
            }

            var (one, other) = (new Track(a, 0, frame), new Track(b, 0, frame));
            var (from, to) = (Math.Max(one.From, other.From), Math.Min(one.To, other.To));
            if (to - from < shortest)
            {
                return false;
            }

            return new[] { from, (from + to) / 2, to }.Any(at => one.RunAt(at) is var x && other.RunAt(at) is var y
                && Math.Abs(x.Under - y.Under) <= HighestTier && close(x.Run, y.Run, Math.Max(x.Low, y.Low) - Math.Min(x.High, y.High)));
        }

        private static IEnumerable<SharedRuns> Stretches(List<Track> tracks, Frame frame, Func<HangerRun, HangerRun, double, bool> close, bool tiers, double shortest)
        {
            var stops = tracks.SelectMany(t => t.Stops).OrderBy(s => s).ToList();
            var open = new List<(List<Track> Tracks, List<(double From, double To)> Parts)>();
            var done = new List<(List<Track> Tracks, List<(double From, double To)> Parts)>();
            for (var i = 1; i < stops.Count; i++)
            {
                var (from, to) = (stops[i - 1], stops[i]);
                if (to - from <= Touch)
                {
                    continue; // two pieces that end at the same place
                }

                var here = Clusters(tracks.Where(t => t.Hangs((from + to) / 2)).ToList(), (from + to) / 2, close, tiers);
                var goesOn = open.Where(o => here.Any(h => h.SequenceEqual(o.Tracks))).ToList();
                done.AddRange(open.Except(goesOn));
                goesOn.ForEach(o => o.Parts.Add((from, to)));
                open = goesOn.Concat(here.Where(h => !goesOn.Any(o => o.Tracks.SequenceEqual(h))).Select(h => (h, new List<(double From, double To)> { (from, to) }))).ToList();
            }

            return done.Concat(open).Where(z => z.Parts[z.Parts.Count - 1].To - z.Parts[0].From >= shortest).Select(z => Built(z.Tracks, z.Parts, frame, tiers)).Where(z => z != null).Select(z => z!);
        }

        /// <summary>Tracks that share a hanger at this place, each group in the order of the tracks.</summary>
        private static List<List<Track>> Clusters(List<Track> tracks, double at, Func<HangerRun, HangerRun, double, bool> close, bool tiers)
        {
            var runs = tracks.Select(t => (Track: t, Run: t.RunAt(at))).OrderBy(r => r.Run.Low).ToList();
            var clusters = new List<List<(Track Track, CarriedRun Run)>>();
            foreach (var next in runs)
            {
                var last = clusters.LastOrDefault();
                if (last != null && last.Any(r => close(r.Run.Run, next.Run.Run, next.Run.Low - r.Run.High))
                    && Math.Max(last.Max(r => r.Run.High), next.Run.High) - last.Min(r => r.Run.Low) <= Widest && Stack(last.Concat(new[] { next }).Select(r => r.Run).ToList(), tiers))
                {
                    last.Add(next);
                }
                else
                {
                    clusters.Add(new List<(Track Track, CarriedRun Run)> { next });
                }
            }

            return clusters.Where(c => c.Count > 1).Select(c => tracks.Where(t => c.Any(r => r.Track == t)).ToList()).ToList();
        }

        /// <summary>What each run lies on: the bar, an upper bar over everything that is lower, or a packer. False when none of them is possible.</summary>
        private static bool Stack(List<CarriedRun> runs, bool tiers)
        {
            var bar = runs.Min(r => r.Under);
            var upper = 0.0;
            foreach (var run in runs.OrderBy(r => r.Under))
            {
                var up = run.Under - bar;
                var lower = runs.Where(r => r.Under < run.Under - SameHeight).ToList();
                if (up <= SameHeight)
                {
                    (run.On, run.Base) = (CarriedRun.Bar, 0);
                }
                else if (tiers && up <= HighestTier && lower.All(l => l.Top + TierThick + Touch <= run.Under))
                {
                    (run.On, run.Base, upper) = (CarriedRun.Tier, 0, up);
                }
                else if (up - upper <= HighestPacker && lower.All(l => l.High <= run.Low + Touch || l.Low >= run.High - Touch))
                {
                    (run.On, run.Base) = (CarriedRun.Packer, upper);
                }
                else
                {
                    return false;
                }
            }

            return true;
        }

        /// <summary>Null when the runs fall so differently that no level bar carries them.</summary>
        private static SharedRuns? Built(List<Track> tracks, List<(double From, double To)> parts, Frame frame, bool tiers)
        {
            var (from, to) = (parts[0].From, parts[parts.Count - 1].To);
            var ends = parts.SelectMany(p => new[] { p.From + (Touch / 4), p.To - (Touch / 4) }).SelectMany(at => tracks.Select(t => t.RunAt(at))).ToList();
            var middle = (ends.Min(r => r.Low) + ends.Max(r => r.High)) / 2;
            var half = (from + to) / 2;
            var lead = tracks.OrderBy(t => t.RunAt(half).Under).First();
            P3 Axis(double at) => frame.Point(at, middle, lead.Height(at));
            var pieces = new List<HangerRun>();
            if (parts.SelectMany(p => new[] { p.From + (Touch / 4), p.To - (Touch / 4) }).Any(at => !Stack(tracks.Select(t => t.RunAt(at)).ToList(), tiers)))
            {
                return null; // it carries them in the middle, but one falls more than the others
            }

            foreach (var part in parts)
            {
                double Below(double at) => lead.Height(at) - tracks.Min(t => t.RunAt(at).Under);
                var (a, b) = (Below(part.From + (Touch / 4)), Below(part.To - (Touch / 4)));
                if (Math.Abs(a - b) > SameHeight)
                {
                    return null;
                }

                var runs = tracks.Select(t => t.RunAt((part.From + part.To) / 2)).ToList();
                var wide = new[] { part.From + (Touch / 4), part.To - (Touch / 4) }.SelectMany(at => tracks.Select(t => t.RunAt(at))).Max(r => Math.Max(middle - r.Low, r.High - middle));
                var (start, end) = (Axis(part.From), Axis(part.To));
                pieces.Add(new HangerRun(lead.RunAt((part.From + part.To) / 2).Run.Id, 0, new RunBody(start, end, false, 2 * wide, 2 * Math.Max(a, b) / Math.Max(0.5, frame.Level(end - start)), frame.Side), 0));
            }

            return new SharedRuns(tracks, frame, from, to, tiers, pieces);
        }

        /// <summary>The directions in which a group is measured: along the runs and across them, both level.</summary>
        private sealed class Frame
        {
            private readonly P3 _origin;

            public Frame(HangerLine line)
            {
                _origin = line.From;
                Way = new P3(line.Along.X, line.Along.Y, 0).Unit();
                Side = Way.Cross(new P3(0, 0, 1));
            }

            public P3 Way { get; }

            public P3 Side { get; }

            public double Along(P3 p) => (p - _origin).Dot(Way);

            public double Beside(P3 p) => (p - _origin).Dot(Side);

            public double Level(P3 way) => way.Unit().Dot(Way);

            public P3 Point(double along, double beside, double z)
            {
                var p = _origin + (Way * along) + (Side * beside);
                return new P3(p.X, p.Y, z);
            }
        }

        /// <summary>One line in the frame of its group.</summary>
        private sealed class Track
        {
            private readonly Frame _frame;
            private readonly double _start;
            private readonly double _level;

            public Track(HangerLine line, double spacing, Frame frame)
            {
                (Line, Spacing, _frame) = (line, spacing, frame);
                (_start, _level) = (frame.Along(line.From), line.Along.Dot(frame.Way));
                var ends = new[] { OnFrame(0), OnFrame(line.Length) };
                (From, To) = (ends.Min(), ends.Max());
            }

            public HangerLine Line { get; }

            public double Spacing { get; }

            public double From { get; }

            public double To { get; }

            public IEnumerable<double> Stops => Line.Hanging.SelectMany(h => new[] { h.From, h.To }).Concat(Line.Pieces.SelectMany(p => new[] { Line.At(p.Body.From), Line.At(p.Body.To) })).Select(OnFrame);

            /// <summary>The place on the line itself.</summary>
            public double At(double along) => (along - _start) / _level;

            public bool Hangs(double along) => At(along) is var at && Line.Hanging.Any(h => at >= h.From && at <= h.To);

            /// <summary>The height of its axis.</summary>
            public double Height(double along) => Line.Point(At(along)).Z;

            public CarriedRun RunAt(double along)
            {
                var (p, run) = (Line.Point(At(along)), Line.PieceAt(At(along)));
                var (beside, half, below) = (_frame.Beside(p), HangerShape.Level(run.Body) / 2, HangerShape.Below(run.Body));
                return new CarriedRun(run, beside - half, beside + half, p.Z - below, p.Z + below);
            }

            private double OnFrame(double at) => _start + (at * _level);
        }
    }
}
