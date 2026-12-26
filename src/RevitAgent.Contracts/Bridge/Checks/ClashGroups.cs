namespace RevitAgent.Contracts.Bridge.Checks
{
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

        /// <summary>The free distance between two round runs with their insulation; below 0 they are this deep in each other.</summary>
        public static double RoundGap(RunBody a, RunBody b) => Lines.Nearest(a.From, a.To, b.From, b.To).Distance - ((a.Width + b.Width) / 2);

        /// <summary>The body stands around the run like a sleeve: on every side, close to it, and the run goes in or through along it.</summary>
        public static bool IsSleeve(RunBody run, TriMesh body)
        {
            if (body.Points.Count == 0)
            {
                return false;
            }

            var (from, to) = (body.Points.Min(run.At), body.Points.Max(run.At));
            var middle = (from + to) / 2;
            double Extent(P3 along) => body.Points.Max(p => p.Dot(along)) - body.Points.Min(p => p.Dot(along));
            if (Extent(run.Across) > run.Width + SleeveSize || Extent(run.Up) > run.Height + SleeveSize)
            {
                return false;
            }

            return middle > 0 && middle < run.Length && Surround.OfMesh(body, run, run.From + (run.Along * middle)).Clearance(run) is { } free && free >= -Penetrations.Touch && free <= SleeveRoom;
        }
    }
}
