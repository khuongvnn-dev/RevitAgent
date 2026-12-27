namespace RevitAgent.Contracts.Bridge.Checks
{
    using System;
    using System.Collections.Generic;
    using System.Linq;

    /// <summary>
    /// A run that lies inside a host and goes along it: a water pipe in the build-up of a floor, a riser in the chase of a wall. It needs no
    /// opening there; where it leaves the host square to it, that is a crossing of its own.
    /// </summary>
    public sealed class LyingRun
    {
        internal LyingRun(double thickness, P3 normal, double depth)
        {
            Thickness = thickness;
            Normal = normal;
            Depth = depth;
        }

        /// <summary>Between the two faces of the host that the run lies between.</summary>
        public double Thickness { get; }

        /// <summary>Of one of these faces, out of the host.</summary>
        public P3 Normal { get; }

        /// <summary>From that face to the axis of the run.</summary>
        public double Depth { get; }
    }

    /// <summary>Tells a run that goes along inside a host from one that goes through it. Feet.</summary>
    public static class LyingRuns
    {
        private const double AlmostParallel = 0.26; // sine of 15 degrees
        private const double Opposite = -0.9;
        private const double Longer = 2; // a way through is as long as the host is thick, up to 60 degrees off square twice that

        /// <summary>
        /// Null when the run goes through the host: from one of its large faces to the other, in whatever direction, or through a hole. It lies along
        /// it when it is about parallel to the two faces around it and its way inside is more than twice as long as the host is thick.
        /// </summary>
        /// <param name="thickness">What the type says of a wall, floor or roof; 0 when it is not known.</param>
        /// <param name="axis">Of a beam or column: only a run in the direction of its axis lies along it, one from its top to its bottom goes through it.</param>
        public static LyingRun? Find(RunBody run, Crossing crossing, IReadOnlyList<HostFace> faces, double thickness = 0, P3? axis = null)
        {
            var way = crossing.To - crossing.From;
            if (crossing.Holes.Count > 0 || crossing.Cut != null || way <= Longer * thickness || (axis is { } a && a.Unit().Cross(run.Along).Length > AlmostParallel))
            {
                return null;
            }

            var found = new[] { 0.5, 0.25, 0.75, 0.1, 0.9 } // one place can lie under a hole or in a corner
                .Select(share => Between(crossing.Enter + (run.Along * (way * share)), run.Along, faces)).Where(l => l != null).OrderBy(l => l!.Thickness).FirstOrDefault();
            return found != null && Math.Abs(crossing.Normal.Dot(found.Normal)) < -Opposite && way > Longer * Math.Max(found.Thickness, thickness) ? found : null;
        }

        /// <summary>How much of a piece of a run is inside the host.</summary>
        public static double LengthInside(RunBody piece, Crossing crossing)
        {
            var (a, b) = (piece.At(crossing.Enter), piece.At(crossing.Exit));
            return Math.Max(0, Math.Min(piece.Length, Math.Max(a, b)) - Math.Max(0, Math.Min(a, b)));
        }

        /// <summary>How far the run reaches from its axis in this direction.</summary>
        public static double Half(RunBody run, P3 direction) =>
            run.Round ? run.Width / 2 : ((run.Width * Math.Abs(run.Across.Dot(direction))) + (run.Height * Math.Abs(run.Up.Dot(direction)))) / 2;

        /// <summary>The first and the last layer that the run touches; null when it is not between the faces of the layers.</summary>
        /// <param name="depth">From the outer face of the first layer to the axis.</param>
        /// <param name="half">Half the size of the run.</param>
        /// <param name="widths">From that face on.</param>
        public static (int First, int Last)? Layers(double depth, double half, IReadOnlyList<double> widths)
        {
            int first = -1, last = -1;
            var from = 0.0;
            for (var i = 0; i < widths.Count; i++)
            {
                var to = from + widths[i];
                if (widths[i] > 0 && depth + half > from + Penetrations.Touch && depth - half < to - Penetrations.Touch)
                {
                    (first, last) = (first < 0 ? i : first, i);
                }

                from = to;
            }

            return first < 0 ? ((int First, int Last)?)null : (first, last);
        }

        /// <summary>The nearest two faces on both sides of a point in the host that a run in this direction does not meet.</summary>
        private static LyingRun? Between(P3 at, P3 along, IReadOnlyList<HostFace> faces)
        {
            var around = faces.Select(f => f.Behind(at)).Where(b => b != null).Select(b => b!.Value).Where(b => Math.Abs(b.Normal.Dot(along)) < AlmostParallel).OrderBy(b => b.Distance).ToList();
            return around.SelectMany((b, i) => around.Skip(i + 1).Where(o => o.Normal.Dot(b.Normal) < Opposite).Select(o => new LyingRun(b.Distance + o.Distance, b.Normal, b.Distance)))
                .OrderBy(l => l.Thickness).FirstOrDefault();
        }
    }
}
