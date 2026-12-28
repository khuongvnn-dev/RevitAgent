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
        private const double Sideways = 10 / 304.8;

        /// <param name="off">How far the point lies in front of the face; negative when it is behind it, so inside the element.</param>
        /// <param name="thickness">Of a wall; 0 for something else. A point anywhere in a wall means that wall, as for a window.</param>
        /// <param name="looksUp">The top of a floor or a roof.</param>
        /// <param name="isCeiling">Nothing stands on the upper side of a ceiling.</param>
        public FaceNear(bool isWall, double off, double thickness = 0, bool looksUp = false, bool isCeiling = false) =>
            (IsWall, Off, Thickness, LooksUp, IsCeiling) = (isWall, off, thickness, looksUp, isCeiling);

        public bool IsWall { get; }

        public bool LooksUp { get; }

        public bool IsCeiling { get; }

        public double Off { get; }

        public double Thickness { get; }

        public bool IsNear => Off >= 0 ? Off <= Reach : -Off <= Math.Max(Reach, Thickness);

        /// <summary>
        /// Whether the way from the point to this face is explained by the face. Out of or into the broad side of a wall, or up and down to a floor,
        /// a point may be as far off as <see cref="IsNear"/> says. The end of a wall, the side of a hole or the edge of a slab moves the
        /// family sideways, away from its place: 10 mm.
        /// </summary>
        /// <param name="isBroad">The broad side of a wall, or the upper or lower side of a floor, ceiling or roof.</param>
        public bool Explains(bool isBroad) => isBroad ? IsNear : Math.Abs(Off) <= Sideways;

        /// <summary>
        /// Whether an element of a finished model stands where the design has it, whatever face is there now: its own hole in the wall is no other place.
        /// </summary>
        /// <param name="hasHeight">False when the item names no height: only the place in plan counts.</param>
        public static bool StandsThere(P3 asked, P3 got, bool hasHeight) => (hasHeight ? got - asked : new P3(got.X - asked.X, got.Y - asked.Y, 0)).Length <= Sideways;

        /// <summary>
        /// The point on the plane of a face, with its way in front of it, also where the face is cut away; null when it lies beside the outline of the face.
        /// </summary>
        /// <param name="x">The first axis of the face, a unit vector; <paramref name="y"/> is the second one.</param>
        /// <param name="min">The outline of the face from its origin along both axes.</param>
        public static (double Off, P3 Foot)? OnPlane(P3 point, P3 origin, P3 normal, P3 x, P3 y, (double X, double Y) min, (double X, double Y) max)
        {
            var way = point - origin;
            var (off, alongX, alongY) = (way.Dot(normal), way.Dot(x), way.Dot(y));
            return alongX < min.X - Same || alongX > max.X + Same || alongY < min.Y - Same || alongY > max.Y + Same ? ((double, P3)?)null : (off, point - (normal * off));
        }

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
        /// Families that go upright on a wall by themselves when their point is at one: sockets, switches, panels and lamps. A sink, a basin or
        /// a mirror made for a face can be meant to lie on a counter just as well, so it hangs on a wall only when the item names the wall.
        /// </summary>
        public static bool SeeksWall(string? category) => IsSocket(category) || category == "OST_LightingFixtures";

        /// <summary>Families that belong in a ceiling: one that finds none within reach is not where it was meant to be.</summary>
        public static bool Hangs(string? category) => category is "OST_DuctTerminal" or "OST_Sprinklers";

        /// <summary>
        /// The broad side of a wall and not its end or the side of a hole; the upper or lower side of a floor, ceiling or roof and not its edge. A column
        /// or a solid has no edge in this sense: each side is a place to stand.
        /// </summary>
        /// <param name="isSlab">A floor, a ceiling or a roof.</param>
        /// <param name="normalAlong">The part of the normal that runs along the axis of the wall; 0 when it has none.</param>
        public static bool IsBroad(bool isWall, bool isSlab, double normalZ, double normalAlong) =>
            isWall ? Math.Abs(normalZ) < 0.5 && Math.Abs(normalAlong) < 0.5 : !isSlab || Math.Abs(normalZ) > 0.1;

        public static bool IsSocket(string? category) => category is "OST_ElectricalFixtures" or "OST_ElectricalEquipment" or "OST_LightingDevices" or "OST_DataDevices"
            or "OST_CommunicationDevices" or "OST_FireAlarmDevices" or "OST_SecurityDevices" or "OST_NurseCallDevices" or "OST_TelephoneDevices";

        /// <summary>
        /// The index of the level face on which a family that seeks no wall lies, or -1 for the plane of its level: the top of a floor or a roof in
        /// reach, or an underside when the point is just below it. The nearest one.
        /// </summary>
        /// <param name="faces">Level or sloping faces only.</param>
        /// <param name="hangs">For <see cref="Hangs"/>: an underside counts also when the point is above it, in the ceiling.</param>
        public static int ChooseLevel(IReadOnlyList<FaceNear> faces, bool hangs = false) => Enumerable.Range(0, faces.Count)
            .Where(i => Math.Abs(faces[i].Off) <= Reach && (faces[i].LooksUp ? !faces[i].IsCeiling : hangs || faces[i].Off >= -Same))
            .OrderBy(i => Math.Abs(faces[i].Off)).DefaultIfEmpty(-1).First();

        /// <summary>What is told when such a family lies beside a wall.</summary>
        /// <param name="away">How far the wall is; null when the point lies in it.</param>
        public static string LiesFlat(string z, long wall, string? away) =>
            "it lies flat at z " + z + "; " + (away == null ? "the point is in wall " + wall : "wall " + wall + " is " + away + " away") + ": pass it as 'element' if the family hangs there.";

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
