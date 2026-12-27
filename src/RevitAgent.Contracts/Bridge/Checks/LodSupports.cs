namespace RevitAgent.Contracts.Bridge.Checks
{
    using System;
    using System.Collections.Generic;
    using System.Linq;
    using RevitAgent.Contracts.Bridge.AlongRuns;

    /// <summary>
    /// The rule run_support of model_check lod: a horizontal run needs one thing that carries it. LOD 350 asks for all hangers and supports that
    /// the layout of a run uses; how many it needs is not judged here. Lengths are feet.
    /// </summary>
    internal static class LodSupports
    {
        /// <summary>A run that lies free over less than this needs no support of its own.</summary>
        public const double Long = 1500 / 304.8;

        /// <summary>A support this near to an end, on the next part of the same run, carries it too.</summary>
        public const double NextTo = 500 / 304.8;

        /// <summary>How far below a run its cellar floor is looked for.</summary>
        public const double Storey = 4000 / 304.8;

        public const string Upright = "mostly_vertical";
        public const string Short = "shorter_than_1500_mm";
        public const string Flexible = "flexible";
        public const string Embedded = "inside_wall_slab_or_ground";

        public const string Note = "run_support was asked only of rigid runs that are mostly horizontal and lie free over 1500 mm or more; not_asked counts the others. One support is enough for a yes: how many a run needs, and what they bear, is not judged.";

        /// <summary>What the end butts against does not carry it.</summary>
        private const double End = 10 / 304.8;

        private static readonly P3 Up = new P3(0, 0, 1);

        /// <summary>Structure, equipment, the kinds that brackets and posts are drawn in, and the ground or a bed of sand under a buried run. A ceiling, a cupboard or a door carries no run.</summary>
        private static readonly HashSet<string> Carriers = new HashSet<string>
        {
            "OST_Walls", "OST_Floors", "OST_Roofs", "OST_StructuralColumns", "OST_Columns", "OST_StructuralFraming", "OST_StructuralTruss", "OST_StructuralFoundation", "OST_StructConnections", "OST_Stairs", "OST_Ramps",
            "OST_MechanicalEquipment", "OST_ElectricalEquipment", "OST_SpecialityEquipment", "OST_GenericModel", "OST_FabricationHangers",
            "OST_Toposolid", "OST_Topography", "OST_BuildingPad", "OST_Hardscape", "OST_Roads",
        };

        public static bool MayCarry(string category, string? family, string? type, bool isHanger) => isHanger || (Carriers.Contains(category) && !HangerNames.IsSleeve(family, type));

        /// <summary>Why a run is not asked; null when it is.</summary>
        public static string? NotAsked(bool isRigid, P3 from, P3 to) =>
            !isRigid ? Flexible : IsUpright(to - from) ? Upright : (to - from).Length < Long - Contacts.Touch ? Short : null;

        /// <summary>The longest stretch of the axis that lies in no wall, slab or roof.</summary>
        public static double Free(P3 from, P3 to, IEnumerable<Neighbour> hosts)
        {
            var inside = new List<(double From, double To)>();
            foreach (var host in hosts)
            {
                var cuts = Cuts(host.Mesh, from, to).Concat(new[] { 0.0, 1.0 }).OrderBy(k => k).ToList();
                inside.AddRange(cuts.Skip(1).Select((k, i) => (From: cuts[i], To: k)).Where(c => c.To - c.From > 1e-9 && host.Mesh.Contains(from + ((to - from) * ((c.From + c.To) / 2)))));
            }

            var (free, at) = (0.0, 0.0);
            foreach (var (start, end) in inside.OrderBy(c => c.From))
            {
                (free, at) = (Math.Max(free, start - at), Math.Max(at, end));
            }

            return Math.Max(free, 1 - at) * (to - from).Length;
        }

        /// <summary>The axis lies below the surface of the ground, and not in a cellar, which has a slab below it; a higher one has a slab below and above.</summary>
        public static bool IsInGround(P3 from, P3 to, IReadOnlyCollection<Neighbour> ground, IReadOnlyCollection<Neighbour> slabs) =>
            ground.Count > 0 && new[] { 0.1, 0.5, 0.9 }.Select(k => from + ((to - from) * k)).All(p =>
                ground.Any(g => Contacts.TopAt(g.Mesh, p.X, p.Y) > p.Z) && !(slabs.Select(s => Contacts.FirstBelow(s.Mesh, p)).Max() is { } floor && (p.Z - floor <= Storey || slabs.Any(s => Contacts.FirstAbove(s.Mesh, p) != null))));

        /// <summary>The part of the axis of the next run that is near the end of this one; null when there is none.</summary>
        public static (P3 From, P3 To)? Within(P3 from, P3 to, P3 end)
        {
            var way = (to - from).Unit();
            var (length, at) = ((to - from).Length, (end - from).Dot(way));
            var (low, high) = (Math.Max(0, at - NextTo), Math.Min(length, at + NextTo));
            return high - low <= 2 * End ? ((P3 From, P3 To)?)null : (from + (way * low), from + (way * high));
        }

        /// <summary>
        /// What carries a run between two points of its axis: it touches the middle of the underside, or both sides like a clamp. A rod or a wall that
        /// only stands beside it carries nothing, and what the axis goes through is a clash or a wall without an opening.
        /// </summary>
        /// <param name="surfaces">The run and each layer around it: a hanger may hold the pipe inside its insulation.</param>
        /// <param name="width">For a fitting, which has no axis of its own: how wide the run before it is.</param>
        public static Contact Held(IEnumerable<TriMesh> surfaces, P3 from, P3 to, IReadOnlyCollection<Neighbour> near, double? width = null)
        {
            var way = (to - from).Unit();
            var best = new Contact();
            foreach (var surface in surfaces)
            {
                var body = Contacts.Slice(surface, way, from.Dot(way) + End, to.Dot(way) - End);
                if (!(body.Around is { } around))
                {
                    continue;
                }

                var holders = near.Where(n => n.Box.Overlaps(around.Grown(Contacts.Look)) && !Cuts(n.Mesh, from, to).Any()).ToList();
                var up = LodBearing.Upward(way) ?? way.Cross(Math.Abs(way.X) < 0.5 ? new P3(1, 0, 0) : new P3(0, 1, 0)).Unit();
                var side = way.Cross(up).Unit();
                var found = IsUpright(way) ? Nearer(Gripped(body, side, up, holders), Gripped(body, up, side, holders))
                    : Nearer(Contacts.Nearest(Underside(body, side, up, from, width), holders), Gripped(body, side, up, holders));
                best = Nearer(best, found);
                if (best.Gap <= Contacts.Touch)
                {
                    return best;
                }
            }

            return best;
        }

        private static bool IsUpright(P3 way) => Math.Abs(way.Unit().Z) > Math.Sqrt(0.5);

        private static IEnumerable<double> Cuts(TriMesh mesh, P3 from, P3 to) =>
            Enumerable.Range(0, mesh.Count).Select(mesh.Triangle).Select(t => MeshGap.Pierce(from, to - from, t.A, t.B, t.C)).Where(k => k >= 0 && k <= 1).Select(k => k!.Value);

        /// <summary>The lower half of the middle strip: a wall flush with the side of a duct does not reach it.</summary>
        private static TriMesh Underside(TriMesh body, P3 side, P3 up, P3 from, double? width)
        {
            var (left, right) = Contacts.Extent(body, side);
            var (middle, quarter) = width is { } w ? (from.Dot(side), w / 4) : ((left + right) / 2, (right - left) / 4);
            var strip = Contacts.Slice(body, side, middle - quarter, middle + quarter);
            var (low, high) = Contacts.Extent(strip, up);
            return strip.Count == 0 ? strip : Contacts.Slice(strip, up, low, (low + high) / 2);
        }

        /// <summary>One thing touches both sides.</summary>
        private static Contact Gripped(TriMesh body, P3 side, P3 up, IEnumerable<Neighbour> holders)
        {
            var (left, right) = Contacts.Extent(body, side);
            var (low, high) = Contacts.Extent(body, up);
            var (wide, tall) = ((right - left) / 4, (high - low) / 4);
            var middle = Contacts.Slice(body, up, low + tall, high - tall);
            var (one, other) = (Contacts.Slice(middle, side, left, left + wide), Contacts.Slice(middle, side, right - wide, right));
            foreach (var holder in holders)
            {
                var contact = Contacts.Nearest(one, new[] { holder });
                if (contact.Gap <= Contacts.Touch && Contacts.Nearest(other, new[] { holder }).Gap <= Contacts.Touch)
                {
                    return contact;
                }
            }

            return new Contact();
        }

        private static Contact Nearer(Contact a, Contact b)
        {
            var nearer = b.Gap < a.Gap ? b : a;
            nearer.Unclear ??= a.Unclear ?? b.Unclear;
            return nearer;
        }
    }
}
