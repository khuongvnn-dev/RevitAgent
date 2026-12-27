namespace RevitAgent.Contracts.Bridge.Checks
{
    using System;
    using System.Collections.Generic;
    using System.Linq;

    /// <summary>A straight piece of the location line of a wall. Openings do not interrupt it. Lengths are feet.</summary>
    internal readonly struct PlanWall
    {
        public PlanWall(P3 from, P3 to, double low, double high, double half) => (From, To, Low, High, Half) = (from, to, low, high, half);

        public P3 From { get; }

        public P3 To { get; }

        public double Low { get; }

        public double High { get; }

        /// <summary>Half of the thickness of the wall.</summary>
        public double Half { get; }
    }

    /// <summary>
    /// Whether a thing that is in no room stands inside a building, for the rule in_room of model_check lod. A shutter on the facade and a downpipe
    /// under the eaves have a roof above them and no room, and that is right.
    /// </summary>
    internal static class LodPlaces
    {
        private const int Directions = 24;

        /// <summary>This many directions side by side without a wall are an open side: about 45 degrees. A gap between two walls is narrower.</summary>
        private const int OpenSide = 3;

        /// <summary>Walls or sloping roofs are around it on every side, and it does not stand in the thickness of a wall.</summary>
        /// <param name="at">A point near the top of the thing: what lies on low walls, such as a grate, is not between them.</param>
        /// <param name="walls">The walls under the same roof or slab.</param>
        /// <param name="covers">The roofs and slabs above it: under a roof that comes down to the floor no wall is needed.</param>
        public static bool IsInside(P3 at, IEnumerable<PlanWall> walls, IReadOnlyCollection<TriMesh> covers)
        {
            var level = walls.Where(w => w.Low <= at.Z && at.Z <= w.High).ToList();
            if (level.Any(w => Lines.Nearest(Flat(at), Flat(at), Flat(w.From), Flat(w.To)).Distance < w.Half))
            {
                return false;
            }

            var closed = Enumerable.Range(0, Directions).Select(i => ((i + 0.4) * 2 * Math.PI) / Directions).Select(a => new P3(Math.Cos(a), Math.Sin(a), 0))
                .Select(way => level.Any(w => Meets(at, way, w)) || covers.Any(c => Meets(at, way, c))).ToList();
            return !Enumerable.Range(0, Directions).Any(i => Enumerable.Range(i, OpenSide).All(k => !closed[k % Directions]));
        }

        private static P3 Flat(P3 p) => new P3(p.X, p.Y, 0);

        /// <summary>In plan.</summary>
        private static bool Meets(P3 at, P3 way, PlanWall wall)
        {
            double Side(P3 p) => (way.X * (p.Y - at.Y)) - (way.Y * (p.X - at.X));
            var (a, b) = (Side(wall.From), Side(wall.To));
            if ((a > 0) == (b > 0))
            {
                return false;
            }

            var hit = wall.From + ((wall.To - wall.From) * (a / (a - b)));
            return Flat(hit - at).Dot(way) > 0;
        }

        private static bool Meets(P3 at, P3 way, TriMesh cover) => Enumerable.Range(0, cover.Count).Any(i =>
        {
            var (a, b, c) = cover.Triangle(i);
            return MeshGap.Pierce(at, way, a, b, c) > 0;
        });
    }
}
