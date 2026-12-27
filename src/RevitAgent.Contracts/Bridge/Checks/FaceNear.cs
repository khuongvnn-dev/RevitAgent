namespace RevitAgent.Contracts.Bridge.Checks
{
    using System;
    using System.Collections.Generic;
    using System.Linq;

    /// <summary>The nearest face of one element beside the point where a family without 'element' is to stand. Lengths are feet.</summary>
    internal sealed class FaceNear
    {
        /// <summary>A point farther from a face than this does not mean that face: it is more than plaster, tiles or a rounded number.</summary>
        public const double Reach = 100 / 304.8;

        private const double Same = 1 / 304.8; // two faces this close are as near

        /// <param name="off">How far the point lies in front of the face; negative when it is behind it, so inside the element.</param>
        /// <param name="thickness">Of a wall; 0 for something else. A point anywhere in a wall means that wall, as for a window.</param>
        /// <param name="looksUp">The top of a floor or a roof.</param>
        public FaceNear(bool isWall, double off, double thickness = 0, bool looksUp = false) => (IsWall, Off, Thickness, LooksUp) = (isWall, off, thickness, looksUp);

        public bool IsWall { get; }

        public bool LooksUp { get; }

        public double Off { get; }

        public double Thickness { get; }

        public bool IsNear => Off >= 0 ? Off <= Reach : -Off <= Math.Max(Reach, Thickness);

        /// <summary>The point is in the middle of a wall, so it says nothing about the side.</summary>
        public bool HasNoSide => IsWall && Off < 0 && Math.Abs(-Off - (Thickness / 2)) < Same;

        /// <summary>
        /// True when a floor or roof need not be read at all: a wall is in reach, and it lies wholly under the points, so that only its upper side
        /// could be meant, which <see cref="Choose"/> would leave out.
        /// </summary>
        /// <param name="faces">What was found up to now, the walls first.</param>
        /// <param name="top">The highest point of the floor or roof.</param>
        /// <param name="lowest">The lowest of the points.</param>
        public static bool IsNeedless(IEnumerable<FaceNear> faces, bool noFloor, double top, double lowest) =>
            noFloor && lowest >= top - Same && faces.Any(f => f.IsWall && f.IsNear);

        /// <summary>
        /// The index of the face that is meant, or -1. The nearest one; of a wall and a floor that are as near the wall, because a point without
        /// a height lies on the level.
        /// </summary>
        /// <param name="noFloor">For sockets, switches and lamps: with a wall in reach no face that looks up is meant, also when it is nearer.</param>
        public static int Choose(IReadOnlyList<FaceNear> faces, bool noFloor)
        {
            var near = Enumerable.Range(0, faces.Count).Where(i => faces[i].IsNear).ToList();
            if (noFloor && near.Any(i => faces[i].IsWall))
            {
                near.RemoveAll(i => faces[i].LooksUp);
            }

            if (near.Count == 0)
            {
                return -1;
            }

            var best = near.Min(i => Math.Abs(faces[i].Off));
            return near.OrderBy(i => faces[i].IsWall && Math.Abs(faces[i].Off) <= best + Same ? 0 : 1).ThenBy(i => Math.Abs(faces[i].Off)).First();
        }
    }
}
