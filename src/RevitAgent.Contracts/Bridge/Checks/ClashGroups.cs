namespace RevitAgent.Contracts.Bridge.Checks
{
    using System;
    using System.Collections.Generic;
    using System.Linq;

    /// <summary>One place where two elements share space, or come closer than asked.</summary>
    public class ClashPlace
    {
        /// <param name="volume">What both fill, in cubic feet; null when they do not touch or it could not be computed.</param>
        /// <param name="gap">The free distance; 0 when they touch.</param>
        public ClashPlace(long a, long b, P3 at, double? volume, double gap, double? depth, bool onlyInsulation)
        {
            A = a;
            B = b;
            At = at;
            Volume = volume;
            Gap = gap;
            Depth = depth;
            OnlyInsulation = onlyInsulation;
        }

        public long A { get; }

        public long B { get; }

        public P3 At { get; }

        public double? Volume { get; }

        public double Gap { get; }

        /// <summary>How far two round runs have to move apart to be free; null for other shapes.</summary>
        public double? Depth { get; }

        /// <summary>The insulation is hit, the run itself is not.</summary>
        public bool OnlyInsulation { get; }

        /// <summary>null, or what happens in the space that has to stay free: <see cref="FreeZones.Blocked"/> or <see cref="FreeZones.Overlap"/>.</summary>
        public string? FreeZone { get; set; }

        public bool IsClash => Gap <= 0 && FreeZone == null;

        /// <summary>0 for a clash; then a free zone with something in it, what is too close, and free zones that share space.</summary>
        internal int Class => IsClash ? 0 : FreeZone == FreeZones.Blocked ? 1 : FreeZone == null ? 2 : 3;

        /// <summary>The length, depth and height of the body that both fill; null when there is none.</summary>
        public P3? Common { get; set; }
    }

    /// <summary>All places between the same two runs: one finding, not one for every piece and fitting.</summary>
    public sealed class ClashGroup
    {
        internal ClashGroup(string key, List<ClashPlace> places)
        {
            Key = key;
            Places = places.OrderBy(p => p.Class).ThenByDescending(p => p.Volume ?? 0).ThenBy(p => p.Gap).ThenBy(p => p.A).ThenBy(p => p.B).ToList();
        }

        /// <summary>The two sides, in the same order in every call.</summary>
        public string Key { get; }

        /// <summary>The worst first.</summary>
        public List<ClashPlace> Places { get; }

        public ClashPlace Worst => Places[0];

        public double Volume => Places.Sum(p => p.Volume ?? 0);

        public bool IsClash => Worst.IsClash;

        /// <summary>Clashes first, the biggest before the others; what is only too close by its gap.</summary>
        public double Rank => (Worst.Class * 1e9) + (Worst.Class == 2 ? Worst.Gap : -Volume);

        /// <param name="keys">What the two sides belong to: the run of a pipe, or the element itself. The order of the two does not matter.</param>
        public static List<ClashGroup> Of(IEnumerable<((string A, string B) Keys, ClashPlace Place)> all) =>
            all.GroupBy(p => string.CompareOrdinal(p.Keys.A, p.Keys.B) <= 0 ? (p.Keys.A, p.Keys.B) : (A: p.Keys.B, B: p.Keys.A))
                .Select(g => new ClashGroup(g.Key.A + "+" + g.Key.B, g.Select(p => p.Place).ToList()))
                .OrderBy(g => g.Rank).ThenBy(g => g.Key, System.StringComparer.Ordinal).ToList();
    }

    /// <summary>The numbers of the clash check.</summary>
    public static class Clashes
    {
        /// <summary>Less than 1 cm3 in common is touching, not a clash.</summary>
        public const double NoVolume = 1000 / (304.8 * 304.8 * 304.8);

        /// <summary>A body drawn as a full cylinder is a sleeve when no more than this is free around the run; a tank the run goes through is not.</summary>
        public const double SleeveRoom = 150 / 304.8;

        /// <summary>A body that is this much wider or higher than the run is no sleeve, though the run may go through a hole in it.</summary>
        public const double SleeveSize = 600 / 304.8;

        /// <summary>Two runs at the same equipment stand as close as its nozzles do; this near to the nozzles that is no finding.</summary>
        public const double AtNozzle = 300 / 304.8;

        /// <summary>
        /// The space at two nozzles that stand side by side, in which their runs may touch; null when the nozzles are too far apart for that, and
        /// then every place counts.
        /// </summary>
        /// <param name="halfA">From the middle of the nozzle to its side.</param>
        public static Box? BesideNozzles(P3 a, double halfA, P3 b, double halfB)
        {
            var reach = AtNozzle + halfA + halfB;
            var (x, y) = (new Box(a, a).Grown(reach), new Box(b, b).Grown(reach));
            return x.Contains(b)
                ? new Box(new P3(Math.Max(x.Min.X, y.Min.X), Math.Max(x.Min.Y, y.Min.Y), Math.Max(x.Min.Z, y.Min.Z)), new P3(Math.Min(x.Max.X, y.Max.X), Math.Min(x.Max.Y, y.Max.Y), Math.Min(x.Max.Z, y.Max.Z)))
                : (Box?)null;
        }

        /// <summary>The place lies wholly in the space at one pair of nozzles (<see cref="BesideNozzles"/>); one that goes on beyond it is a finding.</summary>
        public static bool IsAtNozzles(IEnumerable<Box> nozzles, Box place) => nozzles.Any(n => n.Contains(place.Min) && n.Contains(place.Max));

        /// <summary>Like <see cref="RoundGap"/>, but only outside the space at the nozzles; null when nothing of a run is outside.</summary>
        public static (double Gap, P3 At)? RoundGapBeyond(RunBody a, RunBody b, IReadOnlyList<Box> nozzles)
        {
            (double Gap, P3 At)? best = null;
            foreach (var s in Outside(a))
            {
                foreach (var t in Outside(b))
                {
                    var near = Lines.Nearest(s.From, s.To, t.From, t.To);
                    var gap = near.Distance - ((a.Width + b.Width) / 2);
                    if (best == null || gap < best.Value.Gap)
                    {
                        best = (gap, (near.OnFirst + near.OnSecond) * 0.5);
                    }
                }
            }

            return best;

            IEnumerable<(P3 From, P3 To)> Outside(RunBody run)
            {
                var pieces = new List<(double From, double To)> { (0, 1) };
                foreach (var nozzle in nozzles)
                {
                    if (nozzle.Inside(run.From, run.To) is { } cut)
                    {
                        pieces = pieces.SelectMany(p => new[] { (p.From, To: Math.Min(p.To, cut.From)), (From: Math.Max(p.From, cut.To), p.To) }).Where(p => p.To - p.From > 1e-9).ToList();
                    }
                }

                return pieces.Select(p => (run.From + ((run.To - run.From) * p.From), run.From + ((run.To - run.From) * p.To)));
            }
        }

        /// <summary>The free distance between two round runs with their insulation; below 0 they are this deep in each other.</summary>
        public static double RoundGap(RunBody a, RunBody b) => Lines.Nearest(a.From, a.To, b.From, b.To).Distance - ((a.Width + b.Width) / 2);

        /// <summary>The body is much wider or higher than the run (<see cref="SleeveSize"/>): a wall, a board, a tank.</summary>
        public static bool IsTooBigForASleeve(RunBody run, TriMesh body)
        {
            double Extent(P3 along) => body.Points.Max(p => p.Dot(along)) - body.Points.Min(p => p.Dot(along));
            return body.Points.Count > 0 && (Extent(run.Across) > run.Width + SleeveSize || Extent(run.Up) > run.Height + SleeveSize);
        }

        /// <summary>The body stands around the run like a sleeve: on every side, close to it, and the run goes in or through along it.</summary>
        /// <param name="named">The caller says that it is a sleeve: then it may be of any size.</param>
        public static bool IsSleeve(RunBody run, TriMesh body, bool named = false)
        {
            if (body.Points.Count == 0)
            {
                return false;
            }

            var (from, to) = (body.Points.Min(run.At), body.Points.Max(run.At));
            var middle = (from + to) / 2;
            return (named || !IsTooBigForASleeve(run, body)) && middle > 0 && middle < run.Length && Surround.OfMesh(body, run, run.From + (run.Along * middle)).Clearance(run) is { } free && free >= -Penetrations.Touch && (named || free <= SleeveRoom);
        }
    }
}
