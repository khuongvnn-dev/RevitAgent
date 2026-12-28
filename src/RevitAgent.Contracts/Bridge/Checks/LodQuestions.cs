namespace RevitAgent.Contracts.Bridge.Checks
{
    using System;
    using System.Collections.Generic;
    using System.Linq;
    using System.Text;
    using System.Text.RegularExpressions;
    using RevitAgent.Contracts.Bridge.AlongRuns;
    using RevitAgent.Contracts.Bridge.Mep;

    /// <summary>
    /// Which rules of 350 are asked of which kind of element. LOD 350 is 300 plus "interfaces with adjacent or dependent Model Elements" (AIA and
    /// BIMForum); the parts of the specification say which these are for each kind. A rule that is asked and cannot be measured is unknown, so no
    /// element gets 350 because nothing was looked at.
    /// </summary>
    internal static class LodQuestions
    {
        public const string EndsBear = "ends_bear";
        public const string StandsOn = "stands_on";
        public const string Carries = "carries";
        public const string Carried = "carried";
        public const string Suspension = "suspension";
        public const string Openings = "openings";
        public const string Dowels = "dowels";
        public const string SteelConnections = "steel_connections";
        public const string StairEnds = "stair_ends";
        public const string StairOpening = "stair_opening";
        public const string StairRailing = "stair_railing";
        public const string HoldsRun = "holds_run";
        public const string HangsOn = "hangs_on";
        public const string SleeveFits = "sleeve_fits";
        public const string Supported = "supported";
        public const string ServiceConnector = "service_connector";
        public const string Circuit = "circuit";
        public const string InRoom = "in_room";
        public const string ClashFree = "clash_free";
        public const string BarInHost = "bar_in_host";
        public const string RunSupport = "run_support";

        public const string Undefined = "This check defines no 350 for these kinds: what LOD 350 asks of them (clear zones, stakes, points of the ground) no rule here measures, or nothing says what the thing is. They stay at 300 and are not passed.";

        private static readonly string[] Nothing = { };
        private static readonly string[] Furnishing = { Supported, ClashFree, InRoom };
        private static readonly string[] Outside = { Supported, ClashFree };
        private static readonly string[] Fixture = { Supported, ServiceConnector, Circuit, ClashFree };
        private static readonly string[] Stair = { StairEnds, StairOpening, StairRailing, ClashFree };

        /// <summary>Their other rules of 350 (connected, joints, in_wall) are measured for all kinds alike.</summary>
        private static readonly string[] Coordinated = { ClashFree };
        private static readonly string[] Run = { RunSupport, ClashFree };

        private static readonly Dictionary<string, string[]> Asked = new Dictionary<string, string[]>
        {
            { "OST_StructuralFraming", new[] { EndsBear, Openings, Dowels, SteelConnections, ClashFree } },
            { "OST_StructuralColumns", new[] { StandsOn, Carries, Dowels, SteelConnections, ClashFree } },
            { "OST_Columns", new[] { StandsOn, Carries, ClashFree } },
            { "OST_StructuralFoundation", new[] { Carries, Dowels, ClashFree } },
            { "OST_Walls", new[] { Openings, ClashFree } },
            { "OST_Floors", new[] { Carried, Openings, ClashFree } },
            { "OST_Roofs", new[] { Carried, Openings, ClashFree } },
            { "OST_Ceilings", new[] { Suspension, Openings, ClashFree } },
            { "OST_Doors", Coordinated }, { "OST_Windows", Coordinated },
            { "OST_PipeCurves", Run }, { "OST_FlexPipeCurves", Run }, { "OST_PipeFitting", Coordinated }, { "OST_PipeAccessory", Coordinated },
            { "OST_DuctCurves", Run }, { "OST_FlexDuctCurves", Run }, { "OST_DuctFitting", Coordinated }, { "OST_DuctAccessory", Coordinated },
            { "OST_CableTray", Run }, { "OST_CableTrayFitting", Coordinated }, { "OST_Conduit", Run }, { "OST_ConduitFitting", Coordinated },
            { "OST_FabricationPipework", Run }, { "OST_FabricationDuctwork", Run }, { "OST_FabricationContainment", Run },
            { "OST_Stairs", Stair }, { "OST_StairsRuns", Stair }, { "OST_StairsLandings", Stair }, { "OST_StairsSupports", Stair }, { "OST_StairsStringerCarriage", Stair },
            { "OST_StairsRailing", new[] { Supported } }, { "OST_RailingTopRail", new[] { Supported } }, { "OST_RailingHandRail", new[] { Supported } }, { "OST_RailingSupport", new[] { Supported } },
            { "OST_Rebar", new[] { BarInHost } },
            { "OST_MechanicalEquipment", Fixture }, { "OST_PlumbingFixtures", Fixture }, { "OST_PlumbingEquipment", Fixture }, { "OST_ElectricalEquipment", Fixture }, { "OST_ElectricalFixtures", Fixture },
            { "OST_LightingFixtures", Fixture }, { "OST_LightingDevices", Fixture }, { "OST_DuctTerminal", Fixture }, { "OST_Sprinklers", Fixture }, { "OST_DataDevices", Fixture },
            { "OST_CommunicationDevices", Fixture }, { "OST_FireAlarmDevices", Fixture }, { "OST_SecurityDevices", Fixture }, { "OST_NurseCallDevices", Fixture }, { "OST_TelephoneDevices", Fixture },
            { "OST_Furniture", Furnishing }, { "OST_FurnitureSystems", Furnishing }, { "OST_Casework", Furnishing }, { "OST_SpecialityEquipment", Furnishing },
            { "OST_FoodServiceEquipment", Furnishing }, { "OST_MedicalEquipment", Furnishing },
            { "OST_Site", Outside },
        };

        /// <summary>Kinds that are not built, or of which the specification asks things that nothing here measures.</summary>
        private static readonly HashSet<string> NoMeaning = new HashSet<string>
        {
            "OST_Planting", "OST_Entourage", "OST_Topography", "OST_Toposolid", "OST_BuildingPad", "OST_Parking", "OST_Roads", "OST_Hardscape", "OST_Mass",
        };

        /// <summary>Where families of hangers and sleeves are; elsewhere such a word in a name means something else.</summary>
        private static readonly HashSet<string> OfRuns = new HashSet<string>
        {
            "OST_SpecialityEquipment", "OST_PipeAccessory", "OST_DuctAccessory", "OST_GenericModel", "OST_StructConnections", "OST_MechanicalEquipment", "OST_CableTrayFitting", "OST_ConduitFitting", "OST_PipeFitting", "OST_DuctFitting",
        };

        public static bool IsHanger(string? category, string? family, string? type, bool hasEnds) => !hasEnds && category != null && OfRuns.Contains(category) && HangerNames.IsHanger(family, type);

        /// <param name="hasEnds">It has a connector for pipes, ducts, trays or conduits: then it is a part of a run.</param>
        /// <param name="isHosted">It is placed on another element.</param>
        public static IReadOnlyList<string> Of(string? category, string? family, string? type, bool hasEnds, bool isHosted)
        {
            if (category == null)
            {
                return Nothing;
            }

            if (!hasEnds && OfRuns.Contains(category))
            {
                if (HangerNames.IsHanger(family, type))
                {
                    return new[] { HoldsRun, HangsOn, ClashFree };
                }

                if (HangerNames.IsSleeve(family, type))
                {
                    return new[] { SleeveFits, ClashFree };
                }
            }

            // A trim or a cover on a wall is a part of that; a loose generic model can be anything.
            return category == "OST_GenericModel" ? isHosted ? new[] { Supported, ClashFree } : Nothing
                : Asked.TryGetValue(category, out var rules) ? rules : Nothing;
        }

        /// <summary>The kinds that a rule is asked of.</summary>
        public static IReadOnlyCollection<string> Asking(string rule) => Asked.Where(a => a.Value.Contains(rule)).Select(a => a.Key).ToList();

        /// <summary>No rule of 350 is meant for this kind; it is counted apart and never passes.</summary>
        public static bool IsUndefined(string? category, IReadOnlyCollection<string> asked) =>
            category != null && asked.Count == 0 && (NoMeaning.Contains(category) || category == "OST_GenericModel");
    }

    /// <summary>What a beam, column or foundation is made of: concrete needs dowels at 350, steel its connections, timber only its contact.</summary>
    internal static class LodMaterials
    {
        public const string Concrete = "concrete";
        public const string Steel = "steel";
        public const string Other = "other";

        private static readonly Regex WoodWords = new Regex(
            @"wood|timber|lumber|glulam|plywood|\b(clt|lvl|osb|pine|spruce|larch|oak|bois|hout|legno|madera|madeira|trä|drewno|dřevo)\b|holz|(?<!\p{L})gỗ(?!\p{L})|дерев|древес|木|목재", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);

        private static readonly Regex SteelWords = new Regex(@"steel|stahl|acier|\bacero\b|acciaio|(?<!\p{L})thép(?!\p{L})|сталь|鋼|鉄骨|강재", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);

        /// <summary>The material decides before the family: rafters are often drawn with a family made for concrete.</summary>
        /// <param name="name">Of its material: one that a script made has no class, and then only its name says what it is.</param>
        /// <param name="isConcrete">Of its material (<see cref="OuterFaces.IsConcrete"/>).</param>
        /// <param name="assetClass">StructuralAssetClass of the material.</param>
        /// <param name="behaves">StructuralMaterialType of the family.</param>
        /// <returns>Null when nothing tells it.</returns>
        public static string? Of(bool? isConcrete, string? materialClass, string? assetClass, string? name, string? behaves)
        {
            var called = (name ?? string.Empty).Normalize(NormalizationForm.FormC);
            bool Is(string? a, params string[] words) => words.Contains((a ?? string.Empty).Trim(), StringComparer.OrdinalIgnoreCase);
            return isConcrete == true ? Concrete
                : Is(assetClass, "Metal") || Is(materialClass, "Metal", "Steel") ? Steel
                : isConcrete == false || WoodWords.IsMatch(called) ? Other
                : SteelWords.IsMatch(called) ? Steel
                : Is(behaves, "Concrete", "PrecastConcrete") ? Concrete
                : Is(behaves, "Steel") ? Steel
                : Is(behaves, "Wood", "Aluminum") ? Other : null;
        }
    }

    /// <summary>The rule circuit of model_check lod.</summary>
    internal static class LodSupply
    {
        /// <param name="isFed">It is on a circuit of a panel that is not itself.</param>
        /// <param name="feeds">It is a board that circuits hang on.</param>
        /// <param name="isSwitched">It is a switch in a switch system.</param>
        /// <param name="hasCircuit">It is on a circuit, with a panel or without.</param>
        /// <param name="others">The other boards that feed circuits and are fed by none. The first board of a building has its supply from outside the model, but only one of them can be it.</param>
        /// <param name="unread">The other boards that Revit could not read: each may be the first one. Only the answer for a board that feeds and is not fed depends on them.</param>
        /// <param name="why">For no and for unknown.</param>
        public static LodAnswer Circuit(bool isFed, bool feeds, bool isSwitched, bool hasCircuit, IReadOnlyCollection<long> others, IReadOnlyCollection<long> unread, out string why)
        {
            why = string.Empty;
            if (isFed || isSwitched || (feeds && others.Count == 0 && unread.Count == 0))
            {
                return LodAnswer.Yes;
            }

            why = feeds && others.Count == 0 ? "no circuit feeds this board. " + CircuitRules.UnreadNote(unread)
                : feeds ? "no circuit feeds this board, and none feeds board " + string.Join(", ", others.Take(5)) + ": only one of them can be the first board of the building"
                : hasCircuit ? "its circuit has no panel" : string.Empty;
            return feeds ? LodAnswer.Unknown : LodAnswer.No;
        }
    }

    /// <summary>
    /// How long each rule of a check may take. One that needs a large part of the time is not asked any more for the elements that are left, and
    /// these have it as not measured; the rules that cost nothing are always asked.
    /// </summary>
    internal sealed class RuleClock
    {
        /// <summary>No rule may use more than this share of the time.</summary>
        public const double Share = 0.4;

        /// <summary>This share stays free for what costs nothing.</summary>
        public const double Kept = 0.1;

        private readonly CheckClock _clock;
        private readonly double _all;
        private readonly Dictionary<string, double> _used = new Dictionary<string, double>();

        public RuleClock(CheckClock clock) => (_clock, _all) = (clock, clock.Left);

        /// <summary>Seconds by rule.</summary>
        public IReadOnlyDictionary<string, double> Used => _used;

        public double Left(string rule) => Math.Max(0, Math.Min((_all * Share) - (_used.TryGetValue(rule, out var used) ? used : 0), _clock.Left - (_all * Kept)));

        /// <summary>The answer of <paramref name="work"/>; null when the time of the rule is over, and then nothing is measured.</summary>
        public LodAnswer? Measure(string rule, Func<LodAnswer> work)
        {
            if (Left(rule) <= 0)
            {
                return null;
            }

            var start = _clock.Elapsed;
            try
            {
                return work();
            }
            finally
            {
                _used[rule] = (_used.TryGetValue(rule, out var before) ? before : 0) + _clock.Elapsed - start;
            }
        }
    }
}
