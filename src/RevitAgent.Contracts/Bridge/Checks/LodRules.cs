namespace RevitAgent.Contracts.Bridge.Checks
{
    using System;
    using System.Collections.Generic;
    using System.Linq;
    using System.Text.RegularExpressions;

    /// <summary>The answer of one grading rule for one element.</summary>
    public enum LodAnswer
    {
        /// <summary>The rule says nothing about this kind of element.</summary>
        NotForThis,
        Yes,
        No,

        /// <summary>It should have been measured and could not be: the grade then stays below the one that needs it.</summary>
        Unknown,
    }

    /// <summary>What the Bridge measured of one element; null where something does not exist for that kind of element.</summary>
    public sealed class LodFacts
    {
        /// <summary>One of the words of <see cref="LodRules.GroupOf"/>.</summary>
        public string Group { get; set; } = LodRules.Object;

        public string? Family { get; set; }

        public string? Type { get; set; }

        /// <summary>A placeholder pipe or duct.</summary>
        public bool IsPlaceholder { get; set; }

        /// <summary>A body without a family or system type (kind solid of model_create_elements, an imported shape).</summary>
        public bool IsSolid { get; set; }

        /// <summary>The category is Generic Models, which does not say what the thing is.</summary>
        public bool NoCategoryMeaning { get; set; }

        /// <summary>Layers of a wall, floor, roof or ceiling; 0 when the type has none (a curtain wall).</summary>
        public int Layers { get; set; }

        /// <summary>Layers of thickness 0 that are not a membrane.</summary>
        public int ZeroLayers { get; set; }

        public int LayersWithoutMaterial { get; set; }

        public bool HasMaterial { get; set; }

        /// <summary>
        /// Render content (RPC): the file it names carries its look, there is no solid that a material could be on, and Revit lists none. Asking it for a
        /// material would be a question that no such element can ever answer.
        /// </summary>
        public bool CarriesItsOwnLook { get; set; }

        /// <summary>Of a run: its size is a row of its size table. Null: the table could not be read.</summary>
        public bool? SizeInTable { get; set; }

        public bool HasLevelOrHost { get; set; }

        /// <summary>Ends that can be connected, and those that are not.</summary>
        public int Ends { get; set; }

        public int OpenEnds { get; set; }

        /// <summary>Shape, size, place and direction agree at every joint; null without a joint.</summary>
        public bool? JointsAgree { get; set; }

        /// <summary>A door or window stands inside its wall; null for anything else.</summary>
        public LodAnswer InWall { get; set; }

        /// <summary>A wall reaches the level it names, or is attached to something.</summary>
        public LodAnswer ReachesTop { get; set; }

        /// <summary>Names of the caller's requirements that the element does not meet, and how many it meets.</summary>
        public List<string> RequirementsFailed { get; } = new List<string>();

        public int RequirementsMet { get; set; }

        /// <summary>The element is as its item of the design asks (check design in the same call); NotForThis when it was not compared with one.</summary>
        public LodAnswer AsDesigned { get; set; }

        /// <summary>The answers of the rules of <see cref="LodQuestions"/> that are asked of this kind. A rule that is not in here is not asked.</summary>
        internal Dictionary<string, LodAnswer> Measured { get; } = new Dictionary<string, LodAnswer>();

        /// <summary>This check defines no 350 for this kind (<see cref="LodQuestions.IsUndefined"/>).</summary>
        public bool Has350Undefined { get; set; }
    }

    /// <summary>One row of the grading table.</summary>
    public sealed class LodRule
    {
        internal LodRule(string id, int level, string missing, Func<LodFacts, LodAnswer> answer, bool proves = true)
        {
            Id = id;
            Level = level;
            Missing = missing;
            Answer = answer;
            Proves = proves;
        }

        public string Id { get; }

        /// <summary>The grade that needs it.</summary>
        public int Level { get; }

        /// <summary>What is missing when the answer is no.</summary>
        public string Missing { get; }

        public Func<LodFacts, LodAnswer> Answer { get; }

        /// <summary>False: it can only hold a grade back. A requirement of the caller may be anything, and that nothing is in the way is no interface with anything.</summary>
        public bool Proves { get; }
    }

    /// <summary>The grade of one element and why it is not higher.</summary>
    public sealed class LodGrade
    {
        internal LodGrade(int level, List<LodRule> missing, List<LodRule> unknown, bool noHigherRule, bool isUndefined)
        {
            IsUndefined = isUndefined;
            Level = level;
            Missing = missing;
            Unknown = unknown;
            NoHigherRule = noHigherRule;
        }

        /// <summary>200, 300 or 350.</summary>
        public int Level { get; }

        public List<LodRule> Missing { get; }

        /// <summary>Rules that could not be measured.</summary>
        public List<LodRule> Unknown { get; }

        /// <summary>Elements with the same answers are told together. What fails and what could not be measured stay apart, else a clash is told as "not measured".</summary>
        public string Key => string.Join("|", Level, string.Join(",", Missing.Select(r => r.Id)), string.Join(",", Unknown.Select(r => r.Id)));

        /// <summary>The element passes everything, but no rule for 350 exists for its kind, so 350 is not claimed.</summary>
        public bool NoHigherRule { get; }

        /// <summary>No 350 is defined for its kind (planting, people, cars, the ground): never passed, and no gap in the rules either.</summary>
        public bool IsUndefined { get; }
    }

    /// <summary>
    /// The grading table of model_check lod. Every rule can be answered by measuring the model; nothing here is an opinion, and nothing here
    /// is a certificate. An element has 300 when no rule of 300 says no, and 350 when besides that at least one rule of 350 says yes and
    /// none says no. The same table is in docs/agent-guide/tool-catalog.md; a test compares them.
    /// </summary>
    public static class LodRules
    {
        public const string Basis = "The grades follow model_check's own machine-checkable rules (tool-catalog.md, model_check). They are no certificate and do not replace the LOD specification of a contract.";

        public const string NoDesign = "These grades do not say whether the model matches the design: ask the check design with the items.";

        public const string DesignInPart = "as_designed holds only as far as it was compared: the item of this element asks for more, see the notes of the check design";

        public const string Run = "run";
        public const string Fitting = "fitting";
        public const string Equipment = "equipment";
        public const string Layered = "layered";
        public const string Insert = "insert";
        public const string Structure = "structure";
        public const string Object = "object";

        public static readonly IReadOnlyList<LodRule> Table = new[]
        {
            new LodRule("own_family", 300, "is a plain solid standing in for a family or a system type", f => f.IsSolid ? LodAnswer.No : LodAnswer.Yes),
            new LodRule("category", 300, "is a solid in Generic Models: nothing says what it is", f => !f.IsSolid ? LodAnswer.NotForThis : f.NoCategoryMeaning ? LodAnswer.No : LodAnswer.Yes),
            new LodRule("real_type", 300, "has a generic or placeholder type", f => f.IsSolid ? LodAnswer.NotForThis : f.IsPlaceholder || IsGeneric(f.Family) || IsGeneric(f.Type) ? LodAnswer.No : LodAnswer.Yes),
            new LodRule("layers", 300, "has a layer without thickness that is no membrane", f => f.Layers == 0 ? LodAnswer.NotForThis : f.ZeroLayers > 0 ? LodAnswer.No : LodAnswer.Yes),
            new LodRule("material", 300, "has no material, or a layer without one", Material),
            new LodRule("size_in_table", 300, "has a size that its size table does not have", f => f.Group != Run ? LodAnswer.NotForThis : f.SizeInTable == null ? LodAnswer.Unknown : f.SizeInTable.Value ? LodAnswer.Yes : LodAnswer.No),
            new LodRule("level", 300, "belongs to no level and no host", f => f.HasLevelOrHost ? LodAnswer.Yes : LodAnswer.No),
            new LodRule("as_designed", 300, "differs from its item of the design", f => f.AsDesigned),

            // "Size has a source" belongs HERE once elements store where their size comes from: add SizeSource to LodFacts, read it in
            // LodCheck.FactsOf (Bridge), add the row
            //   new LodRule("size_source", 300, "has a size that nobody can trace", f => ...),
            // and the same row to the table in tool-catalog.md.

            new LodRule("connected", 350, "has an end that is not connected", f => f.Ends == 0 ? LodAnswer.NotForThis : f.OpenEnds > 0 ? LodAnswer.No : LodAnswer.Yes),
            new LodRule("joints", 350, "is joined to something of another shape, size, place or direction", f => f.JointsAgree == null ? LodAnswer.NotForThis : f.JointsAgree.Value ? LodAnswer.Yes : LodAnswer.No),
            new LodRule("in_wall", 350, "has no wall, or is not inside it", f => f.InWall),
            new LodRule("reaches_top", 350, "is not tied to a level or a roof at its top, or does not reach it", f => f.ReachesTop),
            Asked(LodQuestions.EndsBear, "has an end that touches nothing that holds it (LOD 350: its interface with what it bears on)"),
            Asked(LodQuestions.StandsOn, "touches nothing below its foot (LOD 350: its interface with what it stands on)"),
            Asked(LodQuestions.Carries, "touches nothing that it carries (LOD 350: its interface with what it supports)"),
            Asked(LodQuestions.Carried, "touches no wall, beam, column or slab below it (LOD 350: its interface with its supports)"),
            Asked(LodQuestions.Suspension, "hangs on nothing: its framing, bracing or hangers are not modelled (LOD 350: framing and bracing elements of a ceiling)"),
            Asked(LodQuestions.Openings, "a run goes through it without an opening, or through one that is too small (LOD 350: all penetrations at rough opening size)"),
            Asked(LodQuestions.Dowels, "is concrete without a bar that ties it to its neighbours (LOD 350: dowels and embeds; the other reinforcement is LOD 400)"),
            Asked(LodQuestions.SteelConnections, "is steel without a connection (LOD 350: base plates, gusset plates, anchor rods, stiffeners)"),
            Asked(LodQuestions.StairEnds, "does not reach a floor at its foot or at its head (LOD 350: its interface with what holds it)"),
            Asked(LodQuestions.StairOpening, "has a slab, roof or ceiling less than 1800 mm above its treads (LOD 350: openings in structural elements)"),
            Asked(LodQuestions.StairRailing, "has an open side without a railing (LOD 350: railing support locations)"),
            Asked(LodQuestions.HoldsRun, "touches no pipe, duct, tray or conduit (LOD 350: actual size and place of all hangers and supports)"),
            Asked(LodQuestions.HangsOn, "does not reach a slab, roof, beam, wall or column (LOD 350: what holds the support)"),
            Asked(LodQuestions.RunSupport, "is a horizontal run that nothing carries (LOD 350: all hangers and supports that are used in the layout)"),
            Asked(LodQuestions.SleeveFits, "stands around no run inside a wall, slab or beam, does not fit it, or ends inside it (LOD 350: actual floor and wall penetration elements)"),
            Asked(LodQuestions.Supported, "touches nothing that holds it, or stops just above the floor (LOD 350: its support and its interface with it)"),
            Asked(LodQuestions.ServiceConnector, "has no connector, so nothing shows what it is connected to (LOD 350: location of service connections)"),
            Asked(LodQuestions.Circuit, "is on no circuit with a panel (LOD 350: connections of equipment and devices)"),
            Asked(LodQuestions.InRoom, "stands under a roof or slab but in no room (LOD 350: its place among its neighbours)"),
            Asked(LodQuestions.ClashFree, "fills the same space as a neighbour that it is not joined to, hosted by or connected with (LOD 350: coordinated with its neighbours)", proves: false),
            Asked(LodQuestions.BarInHost, "has no concrete host, or does not lie in it (LOD 350: its interface with its host)"),
            new LodRule("requirements", 350, "does not meet a requirement of the caller", f => f.RequirementsFailed.Count > 0 ? LodAnswer.No : f.RequirementsMet > 0 ? LodAnswer.Yes : LodAnswer.NotForThis, proves: false),
        };

        private static readonly Dictionary<string, string> Groups = new Dictionary<string, string>
        {
            { "OST_PipeCurves", Run }, { "OST_FlexPipeCurves", Run }, { "OST_DuctCurves", Run }, { "OST_FlexDuctCurves", Run }, { "OST_CableTray", Run }, { "OST_Conduit", Run },
            { "OST_PipeFitting", Fitting }, { "OST_DuctFitting", Fitting }, { "OST_CableTrayFitting", Fitting }, { "OST_ConduitFitting", Fitting }, { "OST_PipeAccessory", Fitting }, { "OST_DuctAccessory", Fitting },
            { "OST_FabricationPipework", Fitting }, { "OST_FabricationDuctwork", Fitting }, { "OST_FabricationContainment", Fitting },
            { "OST_MechanicalEquipment", Equipment }, { "OST_PlumbingFixtures", Equipment }, { "OST_PlumbingEquipment", Equipment }, { "OST_DuctTerminal", Equipment }, { "OST_Sprinklers", Equipment },
            { "OST_ElectricalEquipment", Equipment }, { "OST_ElectricalFixtures", Equipment }, { "OST_LightingFixtures", Equipment }, { "OST_LightingDevices", Equipment },
            { "OST_Walls", Layered }, { "OST_Floors", Layered }, { "OST_Roofs", Layered }, { "OST_Ceilings", Layered },
            { "OST_Doors", Insert }, { "OST_Windows", Insert },
            { "OST_StructuralColumns", Structure }, { "OST_StructuralFraming", Structure }, { "OST_StructuralFoundation", Structure }, { "OST_Columns", Structure },
        };

        private static readonly Regex GenericName = new Regex(@"\b(generic|placeholder|dummy|temporary|temp|tbd)\b|^\s*default\s*$", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);

        /// <summary>The group of rules for a category (OST_ name); everything that is not listed is an object, such as furniture.</summary>
        public static string GroupOf(string? category) => category != null && Groups.TryGetValue(category, out var group) ? group : Object;

        /// <summary>The name says that the type stands for something that was not chosen yet.</summary>
        public static bool IsGeneric(string? name) => name != null && GenericName.IsMatch(name.Replace('_', ' '));

        public static LodGrade Grade(LodFacts facts)
        {
            var answers = Table.Select(r => (Rule: r, Answer: r.Answer(facts))).ToList();
            List<LodRule> Those(LodAnswer answer) => answers.Where(a => a.Answer == answer).Select(a => a.Rule).ToList();
            var (no, unknown) = (Those(LodAnswer.No), Those(LodAnswer.Unknown));
            bool Holds(int level) => no.Concat(unknown).All(r => r.Level != level);
            var proven = !facts.Has350Undefined && answers.Any(a => a.Rule.Level == 350 && a.Rule.Proves && a.Answer == LodAnswer.Yes);
            return new LodGrade(!Holds(300) ? 200 : Holds(350) && proven ? 350 : 300, no, unknown, !facts.Has350Undefined && Holds(300) && Holds(350) && !proven, facts.Has350Undefined);
        }

        /// <summary>Why a rule has no answer, in words, when the measuring itself said nothing more.</summary>
        public static string WhyNotMeasured(string rule) => rule switch
        {
            "size_in_table" => "its type has no size table that could be read",
            "reaches_top" => "Revit gave no surface above it, or no height of its own, to measure this with",
            _ => "it could not be measured; not_checked names what Revit said",
        };

        /// <summary>A rule that only some kinds are asked; the Bridge measured its answer.</summary>
        private static LodRule Asked(string id, string missing, bool proves = true) =>
            new LodRule(id, 350, missing, f => f.Measured.TryGetValue(id, out var answer) ? answer : LodAnswer.NotForThis, proves);

        private static LodAnswer Material(LodFacts f)
        {
            if (f.Layers > 0)
            {
                return f.LayersWithoutMaterial > 0 ? LodAnswer.No : LodAnswer.Yes;
            }

            if (f.CarriesItsOwnLook && !f.HasMaterial)
            {
                return LodAnswer.NotForThis;
            }

            // Pipes and ducts take theirs from the type, and Revit does not list it; a curtain wall is made of its panels.
            return !f.IsSolid && f.Group != Insert && f.Group != Structure && f.Group != Object ? LodAnswer.NotForThis : f.HasMaterial ? LodAnswer.Yes : LodAnswer.No;
        }
    }
}
