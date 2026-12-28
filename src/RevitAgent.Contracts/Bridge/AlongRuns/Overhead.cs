namespace RevitAgent.Contracts.Bridge.AlongRuns
{
    using System;
    using System.Collections.Generic;
    using System.Linq;
    using RevitAgent.Contracts.Bridge.Checks;

    /// <summary>
    /// What stands above a straight line of runs, cut by an upright plane along each track on which rods go up: the axis, and for a bar the two
    /// rods beside it. A rod may meet nothing but the host it hangs from. Feet; places are distances along the line.
    /// </summary>
    public sealed class Overhead
    {
        /// <summary>Half the depth of a hanger along the run: it stands beside a host, not at its very edge.</summary>
        public const double Beside = 25 / 304.8;

        public const double Step = 10 / 304.8; // a host that is less than this lower than the one that carries is no obstacle: two slabs side by side
        private const double Same = 1e-6;
        private const double Level = 0.05; // faces steeper than this are met by no rod
        private const double Upright = 0.9;
        private const double Cover = 100 / 304.8; // boards under the rafters that a rod goes through; what hangs lower is a slab of its own
        private const double FromEdge = 50 / 304.8; // a rod goes into a beam at least this far from its side, or in the middle of a narrow one

        private readonly P3 _from;
        private readonly P3 _along; // seen from above, length 1
        private readonly double _level; // how far one foot of the line goes seen from above
        private readonly double _rise;
        private readonly double _length;
        private readonly double _reach;
        private readonly double[] _tracks;
        private readonly List<Stand> _stands = new List<Stand>();
        private List<Part>? _parts;

        /// <param name="rods">How far the rods stand beside the axis; 0 for one rod above it.</param>
        /// <param name="reach">How far up the structure may be.</param>
        public Overhead(HangerLine line, double rods, double reach)
        {
            _from = line.From;
            _along = new P3(line.Along.X, line.Along.Y, 0).Unit();
            _level = Math.Max(0.1, line.Along.Dot(_along)); // a riser has no hangers
            _rise = line.Along.Z;
            _length = line.Length;
            _reach = reach;
            _tracks = rods > 0 ? new[] { 0, rods, -rods } : new double[] { 0 };
        }

        /// <summary>The parts of the line where no hanger may stand, ascending and apart from each other.</summary>
        public List<(double From, double To)> Blocked
        {
            get
            {
                var blocked = new List<(double From, double To)>();
                foreach (var part in Parts)
                {
                    if (blocked.Count > 0 && part.From <= blocked[blocked.Count - 1].To + Same)
                    {
                        blocked[blocked.Count - 1] = (blocked[blocked.Count - 1].From, part.To);
                    }
                    else
                    {
                        blocked.Add((part.From, part.To));
                    }
                }

                return blocked;
            }
        }

        /// <summary>The parts of the line where the run itself lies inside a host, ascending.</summary>
        public List<(double From, double To, int Host)> InsideParts
        {
            get
            {
                var inside = new List<(double From, double To, int Host)>();
                foreach (var part in Parts.Where(p => p.Inside))
                {
                    if (inside.Count > 0 && inside[inside.Count - 1] is var last && last.Host == part.Host && part.From <= last.To + Same)
                    {
                        inside[inside.Count - 1] = (last.From, part.To, part.Host);
                    }
                    else
                    {
                        inside.Add((part.From, part.To, part.Host));
                    }
                }

                return inside;
            }
        }

        /// <summary>The parts of the line with something above the axis that a hanger may hang from, ascending and apart from each other.</summary>
        public List<(double From, double To)> Carried
        {
            get
            {
                var cuts = _stands.Where(s => s.Carries && s.Track == 0).SelectMany(s => s.Cuts).ToList();
                var stops = cuts.SelectMany(c => new[] { c.From, c.To }.Concat(c.Where(0, _from.Z, _rise)).Concat(c.Where(_reach, _from.Z, _rise))).Where(s => s > 0 && s < _length)
                    .Concat(new[] { 0, _length }).Distinct().OrderBy(s => s).ToList();
                var carried = new List<(double From, double To)>();
                for (var i = 1; i < stops.Count; i++)
                {
                    if (stops[i] - stops[i - 1] <= Same || Carrier((stops[i - 1] + stops[i]) / 2) == null)
                    {
                        continue;
                    }

                    if (carried.Count > 0 && stops[i - 1] <= carried[carried.Count - 1].To + (2 * Same))
                    {
                        carried[carried.Count - 1] = (carried[carried.Count - 1].From, stops[i]);
                    }
                    else
                    {
                        carried.Add((stops[i - 1], stops[i]));
                    }
                }

                return carried;
            }
        }

        /// <summary>
        /// The parts of the line where nothing is above to hang from, up to where a rod is well inside the beam beside it; of a narrow joist or rafter
        /// only the middle is left. Empty when nothing is above the whole line: then no other place is better.
        /// </summary>
        public List<(double From, double To)> Bare
        {
            get
            {
                var (bare, carried, at) = (new List<(double From, double To)>(), Carried, 0.0);
                foreach (var (from, to) in carried)
                {
                    var inside = Math.Min(FromEdge, (to - from) / 2);
                    if (from > Same)
                    {
                        bare.Add((at, inside < FromEdge ? (from + to) / 2 : from + inside));
                    }

                    at = to >= _length - Same ? _length : inside < FromEdge ? (from + to) / 2 : to - inside; // the same number on both sides of a middle
                }

                if (carried.Count > 0 && at < _length)
                {
                    bare.Add((at, _length));
                }

                return bare;
            }
        }

        private List<Part> Parts => _parts ??= FindParts();

        /// <param name="host">A number for it; the answers name it.</param>
        /// <param name="carries">Hangers may hang from it.</param>
        /// <param name="whole">
        /// Nothing hangs inside its outline, between the flanges of a beam for example. Not for slabs: one with a step in it has a face above and
        /// one below a run that is not in it.
        /// </param>
        public void Add(int host, IReadOnlyList<HostFace> faces, bool carries, bool whole)
        {
            foreach (var track in _tracks)
            {
                var from = _from + (_along.Cross(new P3(0, 0, 1)) * track);
                var cuts = faces.SelectMany(f => CutsOf(f, from)).ToList();
                if (cuts.Count > 0)
                {
                    _stands.Add(new Stand(host, track, carries, whole, cuts));
                    _parts = null;
                }
            }
        }

        /// <summary>
        /// The host that a hanger at this place would run into before it reaches the one it hangs from; null when its way is free, or when
        /// there is nothing it could hang from.
        /// </summary>
        public (int Host, bool Inside)? Obstacle(double at)
        {
            var carrier = Carrier(at);
            (double Over, int Host, bool Inside)? found = null;
            foreach (var stand in _stands)
            {
                var (over, isTop, below) = Look(stand, at, Beside - Same);
                if (over == double.MaxValue)
                {
                    continue;
                }

                // The slab that carries may slope, up to 45 degrees; a step in it is an obstacle like any other.
                var slack = stand.Host == carrier?.Host ? Math.Max(Step, Math.Abs(stand.Track) + Beside) : Step;
                if ((isTop || (below && stand.Whole) || over < (carrier?.Over ?? 0) - slack) && !(found?.Over <= (isTop ? 0 : over)) && CoverUnder(carrier, stand, at) == null)
                {
                    found = (isTop ? 0 : over, stand.Host, isTop && stand.Track == 0);
                }
            }

            return found is { } f ? (f.Host, f.Inside) : ((int Host, bool Inside)?)null;
        }

        /// <summary>
        /// The floors and roofs that a rod at this place goes through, and how far: the beam it hangs from lies in them, with only a thin cover below, as
        /// rafters do in a roof with boards under them.
        /// </summary>
        public List<(int Host, double Cover)> Linings(double at)
        {
            var carrier = Carrier(at);
            return _stands.Where(s => s.Track == 0).Select(s => (s.Host, Cover: CoverUnder(carrier, s, at))).Where(s => s.Cover != null).Select(s => (s.Host, s.Cover!.Value)).ToList();
        }

        /// <summary>The host that takes up most of the longest part without a hanger; null when only fittings do.</summary>
        /// <param name="places">Where hangers stand, ascending.</param>
        public (int Host, bool Inside)? Behind(IEnumerable<double> places)
        {
            var stops = new[] { 0.0 }.Concat(places).Concat(new[] { _length }).ToList();
            var (from, to) = stops.Skip(1).Zip(stops, (b, a) => (From: a, To: b)).OrderByDescending(g => g.To - g.From).First();
            return Parts.Select(p => (Part: p, Length: Math.Min(p.To, to) - Math.Max(p.From, from))).Where(p => p.Length > Same).GroupBy(p => p.Part.Host)
                .OrderByDescending(g => g.Sum(p => p.Length)).Select(g => ((int Host, bool Inside)?)(g.Key, g.All(p => p.Part.Inside))).FirstOrDefault();
        }

        /// <summary>
        /// In the longest part without a hanger: how long the run goes there with nothing above it to hang from; null when a host takes up more of it.
        /// </summary>
        /// <param name="places">Where hangers stand, ascending.</param>
        public double? BareBehind(IEnumerable<double> places)
        {
            var stops = new[] { 0.0 }.Concat(places).Concat(new[] { _length }).ToList();
            var (from, to) = stops.Skip(1).Zip(stops, (b, a) => (From: a, To: b)).OrderByDescending(g => g.To - g.From).First();
            double In(double a, double b) => Math.Max(0, Math.Min(b, to) - Math.Max(a, from));
            var carried = Carried;
            var ends = new[] { 0.0 }.Concat(carried.Select(c => c.To)).Zip(carried.Select(c => c.From).Concat(new[] { _length }), (a, b) => In(a, b)).ToList();
            var longest = ends.Max();
            return longest > Same && ends.Sum() > Blocked.Sum(b => In(b.From, b.To)) ? longest : (double?)null;
        }

        /// <summary>For an answer: "beam 123 stands between".</summary>
        /// <param name="category">Like OST_StructuralFraming.</param>
        /// <param name="link">The link the host is in; null for the model itself.</param>
        public static string Text(string category, long id, bool inside, string? link)
        {
            var word = HostKinds.Of(category, false) is var kind && kind == HostKinds.Other ? "element" : kind;
            return (inside ? "the run is inside " + word + " " + id + " here" : word + " " + id + " stands between") + (link == null ? string.Empty : " (link '" + link + "')");
        }

        private List<Part> FindParts()
        {
            var stops = _stands.SelectMany(s => s.Cuts).SelectMany(c => new[] { c.From - Beside, c.From, c.To, c.To + Beside }).Where(s => s > 0 && s < _length)
                .Concat(new[] { 0, _length }).Distinct().OrderBy(s => s).ToList();
            var parts = new List<Part>();
            for (var i = 1; i < stops.Count; i++)
            {
                if (Obstacle((stops[i - 1] + stops[i]) / 2) is { } by)
                {
                    parts.Add(new Part(stops[i - 1], stops[i], by.Host, by.Inside));
                }
            }

            return parts;
        }

        /// <summary>How much of this host is below the underside of the beam that carries and lies in it; null when it does not, or when that is more than a cover.</summary>
        private double? CoverUnder((double Over, int Host)? carrier, Stand stand, double at)
        {
            if (!(carrier is var (height, host)) || stand.Whole || stand.Carries || stand.Host == host)
            {
                return null;
            }

            if (_stands.FirstOrDefault(s => s.Host == host && s.Track == stand.Track) is { } same && Look(same, at, 0) is { IsTop: false, Over: < double.MaxValue } own)
            {
                height = own.Over; // under a slope the beam is lower at one rod than at the other one
            }

            var faces = stand.Cuts.Where(c => at >= c.From && at <= c.To).Select(c => (Over: c.Height(at) - (_from.Z + (_rise * at)), c.IsTop)).OrderBy(f => f.Over).ToList();
            var (below, above) = (faces.Where(f => f.Over <= height).ToList(), faces.Where(f => f.Over > height).ToList());
            return below.Count > 0 && above.Count > 0 && !below[below.Count - 1].IsTop && above[0].IsTop && height - below[below.Count - 1].Over <= Cover ? height - below[below.Count - 1].Over : (double?)null;
        }

        /// <summary>What a rod above the axis hangs from; null when there is nothing, or when the run is inside it.</summary>
        private (double Over, int Host)? Carrier(double at)
        {
            (double Over, int Host)? best = null;
            foreach (var stand in _stands.Where(s => s.Carries && s.Track == 0))
            {
                var (over, isTop, _) = Look(stand, at, 0);
                if (!isTop && over <= _reach && !(best?.Over <= over))
                {
                    best = (over, stand.Host);
                }
            }

            return best;
        }

        /// <summary>The next face of the host above the line, and whether there is one below it too.</summary>
        private (double Over, bool IsTop, bool Below) Look(Stand stand, double at, double beside)
        {
            var (over, isTop, below) = (double.MaxValue, false, false);
            foreach (var cut in stand.Cuts)
            {
                var near = Math.Max(cut.From, Math.Min(cut.To, at));
                if (Math.Abs(near - at) > beside)
                {
                    continue;
                }

                var z = cut.Height(near) - (_from.Z + (_rise * near));
                if (z <= 0)
                {
                    below = true;
                }
                else if (z < over)
                {
                    (over, isTop) = (z, cut.IsTop);
                }
            }

            return (over, isTop, below);
        }

        /// <summary>The parts of the track through <paramref name="from"/> that lie under or over the face.</summary>
        private IEnumerable<Cut> CutsOf(HostFace face, P3 from)
        {
            var side = _along.Cross(new P3(0, 0, 1));
            var steep = Math.Abs(face.Axis.Z);
            if (face.IsFlat ? steep < Level : steep > Upright)
            {
                yield break;
            }

            if (!face.IsFlat)
            {
                // A round beam or the bend of a slab: its outline from above at the height of its lowest edge, which is never too high.
                var corners = face.Corners.ToList();
                var ends = corners.SelectMany((a, i) => corners.Skip(i + 1).Select(b => Meet(a, b))).Where(m => m != null).Select(m => m!.Value.At).ToList();
                if (ends.Count > 0)
                {
                    var lowest = corners.Min(c => c.Z);
                    yield return new Cut((ends.Min(), lowest), (ends.Max(), lowest), false);
                }

                yield break;
            }

            var meets = new List<(double At, double Z)>();
            foreach (var loop in face.Loops)
            {
                for (int i = 0, j = loop.Count - 1; i < loop.Count; j = i++)
                {
                    if (Meet(loop[j], loop[i]) is { } meet)
                    {
                        meets.Add(meet);
                    }
                }
            }

            meets = meets.OrderBy(m => m.At).ToList();
            for (var i = 0; i + 1 < meets.Count; i += 2)
            {
                yield return new Cut(meets[i], meets[i + 1], face.Axis.Z > 0); // between two of them is the face, behind them a hole
            }

            (double At, double Z)? Meet(P3 a, P3 b)
            {
                var (first, second) = ((a - from).Dot(side), (b - from).Dot(side));
                if ((first > 0) == (second > 0))
                {
                    return null;
                }

                var p = a + ((b - a) * (first / (first - second)));
                return ((p - from).Dot(_along) / _level, p.Z);
            }
        }

        private readonly struct Cut
        {
            private readonly double _z;
            private readonly double _slope;

            public Cut((double At, double Z) from, (double At, double Z) to, bool isTop)
            {
                (From, To, IsTop) = (from.At, to.At, isTop);
                _z = from.Z;
                _slope = to.At - from.At > Same ? (to.Z - from.Z) / (to.At - from.At) : 0;
            }

            public double From { get; }

            public double To { get; }

            /// <summary>The material is below the face.</summary>
            public bool IsTop { get; }

            public double Height(double at) => _z + (_slope * (at - From));

            /// <summary>Where the face is this far over a line that begins at <paramref name="z"/>; none for one that goes along with it.</summary>
            public IEnumerable<double> Where(double over, double z, double rise)
            {
                var at = Math.Abs(_slope - rise) < Same ? double.NaN : (over + z - _z + (_slope * From)) / (_slope - rise);
                return at > From && at < To ? new[] { at } : new double[0];
            }
        }

        private readonly struct Part
        {
            public Part(double from, double to, int host, bool inside) => (From, To, Host, Inside) = (from, to, host, inside);

            public double From { get; }

            public double To { get; }

            public int Host { get; }

            public bool Inside { get; }
        }

        /// <summary>One host along one track.</summary>
        private sealed class Stand
        {
            public Stand(int host, double track, bool carries, bool whole, List<Cut> cuts) => (Host, Track, Carries, Whole, Cuts) = (host, track, carries, whole, cuts);

            public int Host { get; }

            public double Track { get; }

            public bool Carries { get; }

            public bool Whole { get; }

            public List<Cut> Cuts { get; }
        }
    }
}
