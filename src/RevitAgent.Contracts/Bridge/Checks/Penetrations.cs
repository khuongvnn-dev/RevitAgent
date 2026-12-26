namespace RevitAgent.Contracts.Bridge.Checks
{
    using System;
    using System.Collections.Generic;
    using System.Linq;

    /// <summary>One way of a run through a host: where its axis goes in and out, and the hole it goes through, if there is one.</summary>
    public sealed class Crossing
    {
        internal Crossing(FaceHit enter, FaceHit exit, bool hole, Surround? cut = null)
        {
            (Enter, Exit, From, To) = (enter.Point, exit.Point, enter.At, exit.At);
            var straightest = Math.Max(Math.Abs(enter.Cosine), Math.Abs(exit.Cosine)); // a slanting run can go in through the side of a hole
            Angle = Math.Acos(Math.Min(1, straightest)) * 180 / Math.PI;
            Thickness = (exit.At - enter.At) * straightest;
            Normal = Math.Abs(enter.Cosine) >= Math.Abs(exit.Cosine) ? enter.Normal : exit.Normal;
            Holes = hole ? new[] { enter.Hole!, exit.Hole! } : new IReadOnlyList<P3>[0];
            Cut = cut;
        }

        /// <summary>Where the axis goes into the host, and where it comes out.</summary>
        public P3 Enter { get; }

        public P3 Exit { get; }

        public P3 Middle => (Enter + Exit) * 0.5;

        /// <summary>The same two places as distances from the start of the run; the run need not reach them (see <see cref="IsThrough"/>).</summary>
        public double From { get; }

        public double To { get; }

        /// <summary>Between the axis of the run and the straight way through, in degrees: 0 is square to the face.</summary>
        public double Angle { get; }

        /// <summary>Of the host, square to its face.</summary>
        public double Thickness { get; }

        /// <summary>Of the face that the axis meets most squarely, out of the host.</summary>
        public P3 Normal { get; }

        /// <summary>The edges of the hole on both faces; empty when the run goes through the material.</summary>
        public IReadOnlyList<IReadOnlyList<P3>> Holes { get; }

        /// <summary>
        /// The hole as the middle of the host shows it, when its edge is open on the faces (<see cref="Holes"/> is empty then): a hole in the web of a
        /// steel beam that cuts into the flange, or one where two solids of the beam meet. Null for every other crossing.
        /// </summary>
        public Surround? Cut { get; }

        /// <summary>The run reaches both faces. If not, it ends inside the host.</summary>
        public bool IsThrough(RunBody run) => From >= -Penetrations.Touch && To <= run.Length + Penetrations.Touch;
    }

    /// <summary>One crossing of one piece of a run, before the pieces of the same run are put together.</summary>
    public sealed class RunCrossing
    {
        /// <param name="chain">The run the piece belongs to (<see cref="RunGraph"/>): a pipe cut in two inside a wall is still one run.</param>
        /// <param name="host">Names the host; the same element in two placed links is two hosts.</param>
        public RunCrossing(long run, long chain, string host, RunBody body, Crossing crossing)
        {
            Runs = new List<long> { run };
            Chain = chain;
            Host = host;
            Body = body;
            Crossing = crossing;
            Through = crossing.IsThrough(body);
        }

        public List<long> Runs { get; }

        public long Chain { get; }

        public string Host { get; }

        public RunBody Body { get; }

        public Crossing Crossing { get; }

        /// <summary>The run, all its pieces together, reaches both faces.</summary>
        public bool Through { get; internal set; }
    }

    /// <summary>
    /// What a sleeve (any body around the run) does for a crossing. No name and no parameter is read: a sleeve is what stands around the
    /// run, or on its axis, inside the host.
    /// </summary>
    public sealed class SleeveFit
    {
        internal SleeveFit(bool encloses, double? clearance, double width, double height, bool round, double missing)
        {
            Encloses = encloses;
            Clearance = clearance;
            Width = width;
            Height = height;
            Round = round;
            Missing = missing;
        }

        /// <summary>It stands around the run; otherwise it only lies on its axis.</summary>
        public bool Encloses { get; }

        /// <summary>From the outside of the run (with insulation) to the inside of the sleeve; below 0 the run does not fit. Null when it does not enclose the run.</summary>
        public double? Clearance { get; }

        /// <summary>The free opening of the sleeve; the diameter of a round one.</summary>
        public double Width { get; }

        public double Height { get; }

        public bool Round { get; }

        /// <summary>The length of the way through the host that the sleeve does not cover.</summary>
        public double Missing { get; }
    }

    /// <summary>
    /// Follows the axes of runs through the faces of hosts, and measures what is around the run there. All in feet and in the coordinates of
    /// the model; the hosts may come from a link.
    /// </summary>
    public static class Penetrations
    {
        /// <summary>Places closer than this are the same place.</summary>
        public const double Touch = 1 / 304.8;

        /// <summary>A run that is less than this too big only touches the edge: a hole cut to the size of the pipe, or a size that was rounded.</summary>
        public const double Grazes = 0.5 / 304.8;

        /// <summary>What is wrong with the free distance around a run; null when nothing is. Never "0 mm too big", and never less than asked by nothing that shows.</summary>
        /// <param name="asked">The clearance the caller wants; 0 when he named none.</param>
        /// <param name="opening">"hole" or "sleeve".</param>
        public static string? FitProblem(double free, double asked, string opening, CheckUnit unit)
        {
            const double Noise = 1e-6;
            return free < -Grazes ? "the run does not fit: it is " + unit.Text(-free) + " too big"
                : free < Noise ? "the run touches the edge of the " + opening + (asked > 0 ? ", clearance asked: " + unit.Text(asked) : string.Empty)
                : unit.Length(free) < unit.Length(asked) ? "clearance " + unit.Text(free) + ", asked: " + unit.Text(asked)
                : null;
        }

        /// <summary>
        /// Where <paramref name="run"/> goes through or into a host. <paramref name="unclear"/>: the run goes into the host and never comes out of it, or the
        /// other way round, so some face could not be read.
        /// </summary>
        /// <param name="shape">The surface of the host, asked for only when the run may go through a hole that is open at the edge of a face; null: such holes are not looked for.</param>
        public static List<Crossing> Find(RunBody run, IEnumerable<HostFace> faces, out bool unclear, Func<TriMesh>? shape = null)
        {
            var met = faces.SelectMany(f => f.Meetings(run.From, run.Along)).OrderBy(h => h.At).ToList();
            var hits = met.Where(h => !h.Beside).ToList();
            var inMaterial = Ways(hits.Where(h => h.Hole == null).ToList(), out var lost);
            var inHoles = Ways(hits.Where(h => h.Hole != null).ToList(), out _);
            unclear = lost.Any(h => h.At > Touch && h.At < run.Length - Touch);
            return inMaterial.Select(w => new Crossing(w.Enter, w.Exit, hole: false))
                .Concat(inHoles
                    .Where(h => !inMaterial.Any(w => w.Enter.At < h.Exit.At - Touch && w.Exit.At > h.Enter.At + Touch)) // it cuts the side of the hole
                    .Select(h => new Crossing(h.Enter, h.Exit, hole: true)))
                .Concat(shape == null ? Enumerable.Empty<Crossing>() : OpenHoles(run, met, inMaterial.Concat(inHoles).ToList(), shape))
                .Where(c => c.To > Touch && c.From < run.Length - Touch)
                .OrderBy(c => c.From)
                .ToList();
        }

        /// <summary>
        /// Puts the pieces of one run together that go into the same host from both sides (a coupling or a tee stands inside the wall).
        /// </summary>
        public static List<RunCrossing> Joined(IEnumerable<RunCrossing> all)
        {
            var result = new List<RunCrossing>();
            foreach (var c in all)
            {
                var same = c.Through ? null : result.FirstOrDefault(o => !o.Through && o.Chain == c.Chain && o.Host == c.Host && SamePlace(o.Crossing, c.Crossing));
                if (same == null)
                {
                    result.Add(c);
                    continue;
                }

                same.Runs.AddRange(c.Runs);
                same.Through = same.Through || (Reaches(same, same.Crossing.Enter) || Reaches(c, same.Crossing.Enter)) && (Reaches(same, same.Crossing.Exit) || Reaches(c, same.Crossing.Exit));
            }

            return result;
        }

        /// <summary>The free distance around the run in the hole of the host; null without a hole.</summary>
        public static Surround? HoleAround(RunBody run, Crossing crossing) =>
            crossing.Cut ?? crossing.Holes.Select(h => Surround.OfLoop(h, run)).OrderBy(s => s.Clearance(run) ?? double.MaxValue).FirstOrDefault();

        /// <summary>Whether <paramref name="body"/> is a sleeve of this crossing: it encloses the run inside the host, or lies on its axis there. Null when it is neither.</summary>
        /// <param name="named">The caller named the family: then its size does not matter. Else a full body that is much bigger than the run is what the run goes through.</param>
        public static SleeveFit? Fit(RunBody run, Crossing crossing, TriMesh body, bool named = false)
        {
            if (!(body.Around is { } box))
            {
                return null;
            }

            double from = double.MaxValue, to = double.MinValue;
            foreach (var p in body.Points)
            {
                from = Math.Min(from, run.At(p));
                to = Math.Max(to, run.At(p));
            }

            if (to <= crossing.From + Touch || from >= crossing.To - Touch)
            {
                return null; // beside the host
            }

            var missing = Math.Max(0, from - crossing.From) + Math.Max(0, crossing.To - to);
            var around = new[] { 0.5, 0.25, 0.75 }
                .Select(k => crossing.From + ((crossing.To - crossing.From) * k))
                .Where(at => at > from && at < to)
                .DefaultIfEmpty((Math.Max(from, crossing.From) + Math.Min(to, crossing.To)) / 2)
                .Select(at => run.From + (run.Along * at))
                .Select(at => (At: at, Cut: Surround.OfMesh(body, run, at)))
                .Where(s => s.Cut.Encloses)
                .OrderBy(s => s.Cut.Clearance(run))
                .Select(s => ((P3 At, Surround Cut)?)s)
                .FirstOrDefault();
            if (!named && around is { } full && Clashes.IsTooBigForASleeve(run, body) && body.Contains(full.At))
            {
                return null;
            }

            if (around?.Cut is { } cut)
            {
                return new SleeveFit(true, cut.Clearance(run), cut.Width, cut.Height, cut.Round, missing);
            }

            var middle = run.At(box.Middle);
            return run.SideGap(box.Middle) < 0 && middle > crossing.From && middle < crossing.To ? new SleeveFit(false, null, 0, 0, false, missing) : null;
        }

        /// <summary>The better sleeve of two: one around the run before one on its axis, one the run fits into before one too small, then the tighter one.</summary>
        public static bool IsBetter(SleeveFit a, SleeveFit? b)
        {
            if (b == null || a.Encloses != b.Encloses)
            {
                return b == null || a.Encloses;
            }

            var (x, y) = (a.Clearance ?? 0, b.Clearance ?? 0);
            return x >= 0 != y >= 0 ? x >= 0 : x >= 0 ? x < y : x > y;
        }

        /// <summary>
        /// The ways through holes whose edge is open on the faces, so that no face has a loop around the run. The planes of the faces give the place,
        /// the host cut in the middle between them says whether it stands on every side of the run.
        /// </summary>
        private static IEnumerable<Crossing> OpenHoles(RunBody run, List<FaceHit> met, List<(FaceHit Enter, FaceHit Exit)> known, Func<TriMesh> shape)
        {
            FaceHit? open = null;
            foreach (var hit in met)
            {
                if (hit.Cosine < 0)
                {
                    open = hit;
                    continue;
                }

                if (!(open is { } enter))
                {
                    continue;
                }

                open = null;
                var free = (enter.Beside || hit.Beside) && (enter.Beside || enter.Hole != null) && (hit.Beside || hit.Hole != null);
                if (free && hit.At - enter.At > Touch && hit.At > Touch && enter.At < run.Length - Touch && !known.Any(w => w.Enter.At < hit.At - Touch && w.Exit.At > enter.At + Touch))
                {
                    var cut = Surround.OfMesh(shape(), run, run.From + (run.Along * ((enter.At + hit.At) / 2)));
                    if (cut.Encloses)
                    {
                        yield return new Crossing(enter, hit, hole: false, cut);
                    }
                }
            }
        }

        /// <summary>Pairs every way in with the next way out. Solids that lie face to face count as one host.</summary>
        private static List<(FaceHit Enter, FaceHit Exit)> Ways(List<FaceHit> hits, out List<FaceHit> lost)
        {
            var ways = new List<(FaceHit Enter, FaceHit Exit)>();
            lost = new List<FaceHit>();
            FaceHit? open = null;
            foreach (var hit in hits)
            {
                if (hit.Cosine < 0)
                {
                    if (open is { } before && hit.At - before.At > Touch)
                    {
                        lost.Add(before);
                    }

                    open = open is { } same && hit.At - same.At <= Touch ? same : hit;
                }
                else if (open is { } enter)
                {
                    ways.Add((enter, hit));
                    open = null;
                }
                else if (ways.Count == 0 || hit.At - ways[ways.Count - 1].Exit.At > Touch)
                {
                    lost.Add(hit);
                }
            }

            if (open is { } last)
            {
                lost.Add(last);
            }

            for (var i = ways.Count - 1; i > 0; i--)
            {
                if (ways[i].Enter.At - ways[i - 1].Exit.At <= Touch)
                {
                    ways[i - 1] = (ways[i - 1].Enter, ways[i].Exit);
                    ways.RemoveAt(i);
                }
            }

            return ways;
        }

        private static bool SamePlace(Crossing a, Crossing b)
        {
            const double Near = 10 * Touch;
            return (a.Enter.DistanceTo(b.Enter) < Near && a.Exit.DistanceTo(b.Exit) < Near) || (a.Enter.DistanceTo(b.Exit) < Near && a.Exit.DistanceTo(b.Enter) < Near);
        }

        private static bool Reaches(RunCrossing c, P3 face)
        {
            var at = c.Body.At(face);
            return at >= -Touch && at <= c.Body.Length + Touch;
        }
    }
}
