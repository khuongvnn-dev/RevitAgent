namespace RevitAgent.Contracts.Bridge.Checks
{
    using System;
    using System.Collections.Generic;
    using System.Globalization;
    using System.Linq;
    using System.Text.RegularExpressions;
    using RevitAgent.Contracts.Bridge.Wire;

    /// <summary>
    /// What the kinds of model_create_elements are in a model: their categories, which others can be mistaken for them, and the kinds that
    /// cannot be compared with one element. Plain C# for net48 and net8+.
    /// </summary>
    internal static class DesignKinds
    {
        /// <summary>The categories of the kinds that have always the same; those of families and solids come from the item.</summary>
        public static readonly IReadOnlyDictionary<string, string[]> Categories = new Dictionary<string, string[]>(StringComparer.Ordinal)
        {
            { "wall", new[] { "OST_Walls" } },
            { "pipe", new[] { "OST_PipeCurves" } },
            { "duct", new[] { "OST_DuctCurves" } },
            { "cable_tray", new[] { "OST_CableTray" } },
            { "conduit", new[] { "OST_Conduit" } },
            { "floor", new[] { "OST_Floors" } },
            { "ceiling", new[] { "OST_Ceilings" } },
            { "ground", new[] { "OST_Toposolid", "OST_Topography" } },
            { "roof", new[] { "OST_Roofs" } },
            { "stair", new[] { "OST_Stairs" } },
            { "room", new[] { "OST_Rooms" } },
            { "space", new[] { "OST_MEPSpaces" } },
            { "level", new[] { "OST_Levels" } },
            { "grid", new[] { "OST_Grids" } },
            { "railing", new[] { "OST_StairsRailing" } },
            { "room_separation", new[] { "OST_RoomSeparationLines" } },
        };

        /// <summary>Kinds that no element can be compared with, and what to ask instead.</summary>
        public static readonly IReadOnlyDictionary<string, string> NotCompared = new Dictionary<string, string>(StringComparer.Ordinal)
        {
            { "sleeve", "a sleeve finds its places by a rule, not by points: ask the check penetrations" },
            { "hanger", "a hanger finds its places by a rule, not by points: look at the hangers with model_query_elements" },
            { "fitting", "Revit puts a fitting where runs meet: ask the checks open_ends and joints" },
            { "cap", "a cap closes whatever end is open: ask the check open_ends" },
            { "opening", "an opening is a hole in the shape of its host and need not be an element: ask the check penetrations, or look with view_export_image" },
            { "view", Drawing },
            { "sheet", Drawing },
            { "viewport", Drawing },
            { "tag", Drawing },
            { "text", Drawing },
            { "dimension", Drawing },
            { "schedule", Drawing },
            { "distribution_system", "it is a setting of the document: read it with model_query_elements(class: \"DistributionSysType\", include_types: true)" },
            { "circuit", "a circuit has no place: ask the check open_ends, or read it with model_query_elements(class: \"ElectricalSystem\")" },
        };

        private const string Drawing = "it belongs to a drawing, not to the building";

        private static readonly string[] Room = { "points", "level", "elevation", "set", "top_level", "top_offset", "name", "number" };

        /// <summary>The properties of an item that are compared, for every kind that is.</summary>
        public static readonly IReadOnlyDictionary<string, string[]> Judged = new Dictionary<string, string[]>(StringComparer.Ordinal)
        {
            { "wall", With("location_line", "flip", "top_level", "top_offset") },
            { "pipe", With("sizes", "slope", "system", "element", "element_items") },
            { "duct", With("sizes", "slope", "system", "element", "element_items") },
            { "cable_tray", With("sizes", "slope", "element", "element_items") },
            { "conduit", With("sizes", "slope", "element", "element_items") },
            { "level", new[] { "elevation", "name", "set" } },
            { "grid", new[] { "points", "name", "set" } },
            { "family_instance", With("sizes", "element", "element_items", "opens_to", "hinge_at", "category", "rotation") },
            { "floor", With("holes") },
            { "ceiling", With("holes") },
            { "ground", With("holes") },
            { "roof", With("holes", "slope", "slope_edges", "overhang") },
            { "stair", With("top_level", "width", "risers") },
            { "solid", new[] { "points", "level", "elevation", "set", "parts", "rotation", "category", "name", "material" } },
            { "room", Room },
            { "space", Room },
            { "railing", With("element", "element_items") },
            { "room_separation", new[] { "points", "level", "set" } }, // its lines lie on the level, whatever height the points have
            { "inline_part", new[] { "points", "type", "set", "element", "element_items" } }, // the run it sits in gives the height
            { "insulation", new[] { "element", "element_items", "thickness", "type" } },
            { "material", new[] { "name", "color", "transparency", "set" } },
            { "layered_type", new[] { "name", "type", "layers", "set" } },
            { "family", new[] { "path", "name" } },
            { "family_type", new[] { "name", "type", "set" } },
            { "mep_type", new[] { "name", "type", "set" } },
        };

        /// <summary>They tell how something is made or where a value comes from, not what is there then.</summary>
        private static readonly string[] NoValues = { "kind", "source", "tolerance", "any_size", "units", "join", "beams_cut" };

        /// <summary>Categories of one group are built instead of each other by mistake.</summary>
        private static readonly string[][] Groups =
        {
            new[] { "OST_Doors", "OST_Windows", "OST_CurtainWallPanels" },
            new[] { "OST_Columns", "OST_StructuralColumns" },
            new[] { "OST_StructuralFraming", "OST_StructuralColumns", "OST_StructuralFoundation" },
            new[] { "OST_Floors", "OST_Ceilings", "OST_Roofs", "OST_StructuralFoundation", "OST_Toposolid", "OST_Topography", "OST_Ramps" },
            new[] { "OST_Walls", "OST_StairsRailing", "OST_Fascia", "OST_StructuralFraming" },
            new[] { "OST_Stairs", "OST_Ramps" },
            new[] { "OST_PipeCurves", "OST_FlexPipeCurves", "OST_DuctCurves", "OST_FlexDuctCurves", "OST_Conduit", "OST_CableTray" },
            new[] { "OST_PipeAccessory", "OST_PipeFitting", "OST_DuctAccessory", "OST_DuctFitting", "OST_MechanicalEquipment" },
            new[] { "OST_Rooms", "OST_MEPSpaces" },
            new[] { "OST_RoomSeparationLines", "OST_Walls" },
            Furnishing(),
        };

        /// <summary>Families whose height the host or the type decides: when an item names no height of its own, none can be told for it.</summary>
        public static bool HostDecidesHeight(string? category) => category is "OST_Windows" or "OST_LightingFixtures" or "OST_LightingDevices" or "OST_ElectricalFixtures" or "OST_DataDevices"
            or "OST_CommunicationDevices" or "OST_FireAlarmDevices" or "OST_SecurityDevices" or "OST_DuctTerminal" or "OST_Sprinklers";

        private static readonly string[] Shapeless = { "OST_GenericModel", "OST_Mass" };

        /// <summary>Families that stand somewhere, for an item whose family the model does not have.</summary>
        public static IEnumerable<string> AnyFamily => Furnishing().Concat(new[]
        {
            "OST_Doors", "OST_Windows", "OST_Columns", "OST_StructuralColumns", "OST_StructuralFraming", "OST_StructuralFoundation", "OST_GenericModel", "OST_PipeAccessory", "OST_DuctAccessory", "OST_StairsRailing",
        });

        /// <summary>The tolerances of a design: 5 mm for a place, 1 mm for a size, 0.1 degree.</summary>
        public static Comparison Compare(string? unit) => new Comparison(unit) { Places = 5 * DesignMatcher.Millimeter, Lengths = DesignMatcher.Millimeter, Angles = 0.1 };

        /// <summary>The properties of an item that this check does not compare.</summary>
        public static List<string> NotLookedAt(string kind, IEnumerable<string> names) =>
            names.Where(n => !NoValues.Contains(n) && !(Judged.TryGetValue(kind, out var judged) && judged.Contains(n))).OrderBy(n => n, StringComparer.Ordinal).ToList();

        /// <summary>What may stand where one of the <paramref name="categories"/> was asked, without these themselves.</summary>
        public static List<string> Related(IEnumerable<string> categories)
        {
            var own = new HashSet<string>(categories);
            var rooms = own.Count > 0 && own.All(c => c is "OST_Rooms" or "OST_MEPSpaces" or "OST_RoomSeparationLines");
            return Groups.Where(g => g.Any(own.Contains)).SelectMany(g => g).Concat(rooms ? new string[0] : Shapeless).Where(c => !own.Contains(c)).Distinct().ToList();
        }

        /// <summary>"OST_StructuralColumns" as "structural column": the same word in every language of Revit.</summary>
        public static string Word(string? category)
        {
            var name = (category ?? string.Empty).StartsWith("OST_", StringComparison.Ordinal) ? category!.Substring(4) : category ?? string.Empty;
            var words = Regex.Replace(name.Replace("MEP", "Mep"), "(?<=[a-z])(?=[A-Z])", " ").ToLowerInvariant();
            return words.EndsWith("s", StringComparison.Ordinal) && !words.EndsWith("ss", StringComparison.Ordinal) ? words.Substring(0, words.Length - 1) : words;
        }

        private static string[] With(params string[] more) => new[] { "points", "type", "level", "elevation", "set" }.Concat(more).ToArray();

        private static string[] Furnishing() => new[]
        {
            "OST_Furniture", "OST_FurnitureSystems", "OST_Casework", "OST_SpecialityEquipment", "OST_PlumbingFixtures", "OST_PlumbingEquipment", "OST_MechanicalEquipment", "OST_DuctTerminal",
            "OST_Sprinklers", "OST_ElectricalEquipment", "OST_ElectricalFixtures", "OST_LightingFixtures", "OST_LightingDevices", "OST_DataDevices", "OST_CommunicationDevices", "OST_FireAlarmDevices",
            "OST_SecurityDevices", "OST_Entourage", "OST_Planting", "OST_Site", "OST_Parking",
        };
    }

    /// <summary>Compares names and values of an item with those of an element, the way model_create_elements finds what an item names.</summary>
    internal static class DesignNames
    {
        /// <summary>Whether <paramref name="asked"/> names this type: by its id, "Family: Type", the type or the family alone.</summary>
        public static bool Answers(string? asked, string? family, string? type, long id)
        {
            var text = asked?.Trim() ?? string.Empty;
            return text.Length > 0 && (Same(text, family + ": " + type) || Same(text, type) || Same(text, family) || text == id.ToString(CultureInfo.InvariantCulture));
        }

        /// <summary>
        /// Whether a parameter that is no number has the asked value. <paramref name="raw"/> is what Revit stores (a text, a whole number, an id),
        /// <paramref name="shown"/> what it shows, <paramref name="names"/> the names of the element it refers to.
        /// </summary>
        public static bool SameValue(object? asked, bool yesNo, string? shown, object? raw, params string?[] names)
        {
            var (text, stored) = (WireValues.AsString(asked)?.Trim() ?? string.Empty, WireValues.AsString(raw)?.Trim() ?? string.Empty);
            if (yesNo && YesNo(text) is { } yes)
            {
                return (stored == "1") == yes;
            }

            if (text.Length == 0 || Same(text, "none"))
            {
                return stored.Length == 0 || stored == "-1" || Same(shown, text);
            }

            return Same(text, stored) || Same(text, shown) || names.Any(n => Same(text, n));
        }

        /// <summary>
        /// Where to look first for a copy whose source the model does not have any more: in the family that the source is written with
        /// ("Curtain Wall: Storefront"), then among loadable families, railings, and the rest.
        /// </summary>
        public static int CopyRank(string? source, string family, bool isLoadable, bool isRailing) =>
            source != null && source.Trim().StartsWith(family + ":", StringComparison.OrdinalIgnoreCase) ? 0 : isLoadable ? 1 : isRailing ? 2 : 3;

        internal static bool Same(string? a, string? b) => string.Equals(a?.Trim(), b?.Trim(), StringComparison.OrdinalIgnoreCase);

        private static bool? YesNo(string text)
        {
            switch (text.ToLowerInvariant())
            {
                case "true":
                case "yes":
                case "on":
                case "1":
                    return true;
                case "false":
                case "no":
                case "off":
                case "0":
                    return false;
                default:
                    return null;
            }
        }
    }
}
