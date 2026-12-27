namespace RevitAgent.Contracts.Bridge.Checks
{
    using System;
    using System.Collections.Generic;
    using System.Linq;

    /// <summary>
    /// What the check clash and the rule clash_free of lod compare, and what may fill the same space by nature. Both use the same answers, so an
    /// element that clashes is never called coordinated. Categories are OST_ names, lengths are feet.
    /// </summary>
    internal static class ClashKinds
    {
        /// <summary>A body may reach this far into another one: a rounded number, plaster, a rebate. The hundredth is for a 10 that is a hair more in feet.</summary>
        public const double Into = 10.01 / 304.8;

        /// <summary>From this share on a thickness is the whole one: round bodies are measured on the corners of their edges.</summary>
        private const double Whole = 0.9;

        /// <summary>An anchor, or the plate it holds, goes this far into what a hanger hangs on.</summary>
        public const double Anchor = 150 / 304.8;

        /// <summary>A sleeve may end this much inside its wall, and the run is still in it.</summary>
        private const double ShortSleeve = 10 * Penetrations.Touch;

        /// <summary>Everything that is compared when the caller names nothing: whatever is built and has a body of its own.</summary>
        public static readonly string[] Solid = CheckVocabulary.MepCategories.Concat(CheckVocabulary.StructureCategories).Concat(new[]
        {
            "OST_Walls", "OST_Floors", "OST_Roofs", "OST_Ceilings", "OST_Doors", "OST_Windows", "OST_CurtainWallPanels", "OST_CurtainWallMullions", "OST_StructuralTruss", "OST_StructConnections", "OST_Ramps",
            "OST_Fascia", "OST_Gutter", "OST_EdgeSlab", "OST_Cornices",
            "OST_Furniture", "OST_FurnitureSystems", "OST_Casework", "OST_SpecialityEquipment", "OST_FoodServiceEquipment", "OST_MedicalEquipment", "OST_GenericModel", "OST_Site", "OST_PlumbingEquipment",
            "OST_LightingFixtures", "OST_LightingDevices", "OST_ElectricalFixtures", "OST_DataDevices", "OST_CommunicationDevices", "OST_FireAlarmDevices", "OST_SecurityDevices", "OST_NurseCallDevices", "OST_TelephoneDevices",
        }).ToArray();

        /// <summary>For the answer: a clean result is meant without these.</summary>
        public const string LeftOut = "reinforcement (it lies in its concrete), ground, roads, planting, people, vehicles, masses and railings (Revit counts no body for them)";

        private static readonly HashSet<string> Ground = new HashSet<string> { "OST_Topography", "OST_Toposolid", "OST_BuildingPad", "OST_Hardscape", "OST_Roads" };

        /// <summary>They stand on the ground; what is founded in it or laid in it is right to be there.</summary>
        private static readonly HashSet<string> OnTheGround = new HashSet<string>
        {
            "OST_Furniture", "OST_FurnitureSystems", "OST_Casework", "OST_SpecialityEquipment", "OST_FoodServiceEquipment", "OST_MedicalEquipment",
        };

        private static readonly HashSet<string> Joinable = new HashSet<string>
        {
            "OST_Walls", "OST_Floors", "OST_Roofs", "OST_Ceilings", "OST_StructuralFraming", "OST_StructuralColumns", "OST_Columns", "OST_StructuralFoundation",
        };

        private static readonly HashSet<string> All = new HashSet<string>(Solid) { "OST_StairsRuns", "OST_StairsLandings", "OST_StairsSupports", "OST_StairsStringerCarriage" };

        public static bool IsGround(string? category) => category != null && Ground.Contains(category);

        /// <summary>Whether the rule clash_free compares the two kinds.</summary>
        public static bool AreCompared(string? a, string? b) =>
            a != null && b != null && ((All.Contains(a) && All.Contains(b)) || (IsGround(a) && OnTheGround.Contains(b)) || (IsGround(b) && OnTheGround.Contains(a)));

        /// <summary>A run or fitting and a wall, floor or roof: a run has to go through them, and how it does is for the check penetrations.</summary>
        public static bool IsForPenetrations(string? a, string? b)
        {
            bool Is(string? run, string? host) => host is "OST_Walls" or "OST_Floors" or "OST_Roofs" && CheckVocabulary.IsRunOrFitting(run);
            return Is(a, b) || Is(b, a);
        }

        /// <summary>Two bodies that Revit can join: until they are, both fill the space, and a take-off counts it twice.</summary>
        public static bool CanBeJoined(string? a, string? b) => a != null && b != null && Joinable.Contains(a) && Joinable.Contains(b);

        /// <summary>
        /// Whether the shared space is a finding: it is deeper than <see cref="Into"/>, or half of the smaller body lies in the other one (a mirror
        /// that is wholly inside a wall is not even 10 mm thick).
        /// </summary>
        /// <param name="depth">Of the deepest shared body (<see cref="Depth"/>).</param>
        /// <param name="volume">Of all that is shared.</param>
        /// <param name="smaller">Volume of the smaller of the two bodies.</param>
        public static bool IsClash(double depth, double volume, double smaller) => depth > Into || volume > smaller / 2;

        /// <summary>How thick a body is where it is thinnest: along the axes of the model and square to its own flat faces.</summary>
        /// <param name="points">They hold all of it.</param>
        public static double Depth(IReadOnlyCollection<P3> points, IEnumerable<P3> normals) => points.Count == 0 ? 0 : BodyShape.WaysOf(normals).Min(w => BodyShape.Across(points, w));

        /// <summary>
        /// Whether a shared body that is no thicker than <see cref="Into"/> is thin only because a part of one of the two is: a rod, the foot plate of a
        /// stove, the flange or the web of a beam, the side of a tray. When one of its faces comes from each of the two, they only graze: moved by
        /// that little they are apart.
        /// </summary>
        /// <param name="common">What the two solids share.</param>
        public static bool GoesIn(BodyShape common, BodyShape one, BodyShape other)
        {
            bool IsThinThere(BodyShape part, P3 way, double shared)
            {
                var (to, back) = (way, way * -1);
                var (far, near) = (common.Far(to), common.Far(back));
                return common.HasFace(to, far) && common.HasFace(back, near)
                    ? part.HasFace(to, far) && part.HasFace(back, near)
                    : shared >= part.Across(way) * Whole; // round there: a rod with all of its thickness
            }

            return common.Points.Count > 0 && one.Points.Count > 0 && other.Points.Count > 0
                && common.Ways.All(w => common.Across(w) is var shared && (shared > Into || IsThinThere(one, w, shared) || IsThinThere(other, w, shared)));
        }

        /// <summary>Moved by no more than <see cref="Into"/>, all of the one is clear of all of the other: a face plate in the plaster, a cupboard with a thin back.</summary>
        /// <param name="a">All solids of the one.</param>
        /// <param name="b">All solids of the other.</param>
        public static bool OnlyTouch(IReadOnlyCollection<BodyShape> a, IReadOnlyCollection<BodyShape> b, IEnumerable<P3> ways)
        {
            var (one, other) = (a.Where(s => s.Points.Count > 0).ToList(), b.Where(s => s.Points.Count > 0).ToList());
            double Overlap(List<BodyShape> x, List<BodyShape> y, P3 way) => x.Max(s => s.Far(way)) + y.Max(s => s.Far(way * -1));
            return one.Count > 0 && other.Count > 0 && ways.Any(w => Math.Min(Overlap(one, other, w), Overlap(other, one, w)) <= Into);
        }

        /// <summary>Whether two things in these boxes can be a clash at all; for one that has no solid to compare. Boxes that only touch cannot.</summary>
        public static bool MayClash(Box a, Box b)
        {
            bool Deep(double a0, double a1, double b0, double b1) => Math.Min(a1, b1) - Math.Max(a0, b0) is var shared && shared > 0 && shared >= Math.Min(Into, Math.Min(a1 - a0, b1 - b0) / 2);
            return Deep(a.Min.X, a.Max.X, b.Min.X, b.Max.X) && Deep(a.Min.Y, a.Max.Y, b.Min.Y, b.Max.Y) && Deep(a.Min.Z, a.Max.Z, b.Min.Z, b.Max.Z);
        }

        /// <summary>A run in the material of a wall or slab, but inside its own sleeve all the way: the host is only not cut there.</summary>
        /// <param name="common">Around everything the run shares with the host.</param>
        /// <param name="sleeves">The sleeves that this run goes through.</param>
        public static bool IsInSleeve(Box common, IEnumerable<Box> sleeves) => sleeves.Select(s => s.Grown(ShortSleeve)).Any(s => s.Contains(common.Min) && s.Contains(common.Max));

        /// <summary>A run lies on its hanger or is held by it: the hanger is in the insulation and touches the run itself. A rod through the insulation of another run is a finding.</summary>
        public static bool IsHeld(bool isRun, bool onlyInsulation, bool touchesTheRun) => isRun && onlyInsulation && touchesTheRun;

        /// <summary>The upper end of a hanger in what it hangs on. A bar that goes through a wall is not at its top.</summary>
        public static bool IsAnchored(string? host, Box hanger, Box common) =>
            Array.IndexOf(CheckVocabulary.SleeveHosts, host) >= 0 && common.Max.Z >= hanger.Max.Z - Into && common.Max.Z - common.Min.Z <= Anchor;
    }

    /// <summary>What clash_free measured between an element and one near it.</summary>
    internal sealed class LodMeeting
    {
        public LodMeeting(object id, string category) => (Id, Category) = (id, category);

        public object Id { get; }

        public string Category { get; }

        /// <summary>Both fill the same space, more than <see cref="ClashKinds.IsClash"/> allows, and not by nature.</summary>
        public bool IsClash { get; set; }

        /// <summary>Revit could not compare the two.</summary>
        public bool IsUnclear { get; set; }

        /// <summary>Where, how large, and whether a join would mend it; for the answer.</summary>
        public string Text { get; set; } = string.Empty;
    }

    /// <summary>The rule clash_free of model_check lod.</summary>
    internal static class LodCoordination
    {
        private const int Named = 3;

        /// <param name="hasSolid">Without a body nothing was compared, and that is no pass.</param>
        /// <param name="why">For no and for unknown.</param>
        /// <param name="isLate">The time was over before everything near it was compared.</param>
        public static LodAnswer Judge(bool hasSolid, IReadOnlyCollection<LodMeeting> met, out string why, bool isLate = false)
        {
            string Names(IEnumerable<LodMeeting> those) => string.Join("; ", those.Take(Named).Select(m => m.Id + " (" + m.Category + ")" + m.Text)) + (those.Count() > Named ? "; and " + (those.Count() - Named) + " more" : string.Empty);
            var (clashes, unclear) = (met.Where(m => m.IsClash).ToList(), met.Where(m => m.IsUnclear).ToList());
            why = !hasSolid ? "it has no solid, so it was compared with nothing"
                : clashes.Count > 0 ? "it fills the same space as " + Names(clashes)
                : isLate ? "no time was left to compare it with everything near it"
                : unclear.Count > 0 ? "Revit could not compare its solids with those of " + Names(unclear) : string.Empty;
            return !hasSolid ? LodAnswer.Unknown : clashes.Count > 0 ? LodAnswer.No : isLate || unclear.Count > 0 ? LodAnswer.Unknown : LodAnswer.Yes;
        }
    }
}
