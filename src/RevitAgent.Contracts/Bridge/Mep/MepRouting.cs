namespace RevitAgent.Contracts.Bridge.Mep
{
    using System;
    using System.Collections.Generic;
    using System.Linq;

    /// <summary>One part of the routing preferences of a pipe, duct, tray or conduit type, by the word used for it in the property routing of kind mep_type.</summary>
    public sealed class MepRoutingWord
    {
        public MepRoutingWord(string word, string group, string parameters, params string[] partTypes)
        {
            Word = word;
            Group = group;
            Parameters = parameters.Split(new[] { ' ' }, StringSplitOptions.RemoveEmptyEntries);
            PartTypes = partTypes;
        }

        public string Word { get; }

        /// <summary>The RoutingPreferenceRuleGroupType of pipe and duct types.</summary>
        public string Group { get; }

        /// <summary>The BuiltInParameters that can hold this fitting in a tray or conduit type, which has no routing preferences; the first that the type has counts.</summary>
        public IReadOnlyList<string> Parameters { get; }

        /// <summary>The PartType names of the families that may be set; none for a segment.</summary>
        public IReadOnlyList<string> PartTypes { get; }
    }

    /// <summary>The routing preferences of a type, and what to do when they lack the fitting that a joint needs.</summary>
    public static class MepRouting
    {
        public const string Segment = "segment";
        public const string Cap = "cap";

        private const int MaxNames = 10;

        public static readonly IReadOnlyList<MepRoutingWord> Words = new[]
        {
            new MepRoutingWord(Segment, "Segments", string.Empty),
            new MepRoutingWord(MepFitting.Elbow, "Elbows", "RBS_CURVETYPE_DEFAULT_HORIZONTAL_BEND_PARAM RBS_CURVETYPE_DEFAULT_BEND_PARAM RBS_CURVETYPE_DEFAULT_ELBOW_PARAM", "Elbow", "JunctionBoxElbow", "ChannelCableTrayElbow", "LadderCableTrayElbow"),
            new MepRoutingWord(MepFitting.Tee, "Junctions", "RBS_CURVETYPE_DEFAULT_TEE_PARAM", "Tee", "LateralTee", "Wye", "JunctionBoxTee", "ChannelCableTrayTee", "LadderCableTrayTee"),
            new MepRoutingWord(MepFitting.Takeoff, "Junctions", "RBS_CURVETYPE_DEFAULT_TAKEOFF_PARAM", "TapPerpendicular", "TapAdjustable", "SpudPerpendicular", "SpudAdjustable"),
            new MepRoutingWord(MepFitting.Cross, "Crosses", "RBS_CURVETYPE_DEFAULT_CROSS_PARAM", "Cross", "LateralCross", "JunctionBoxCross", "ChannelCableTrayCross", "LadderCableTrayCross"),
            new MepRoutingWord(MepFitting.Transition, "Transitions", "RBS_CURVETYPE_DEFAULT_TRANSITION_PARAM", "Transition", "ChannelCableTrayTransition", "LadderCableTrayTransition"),
            new MepRoutingWord(MepFitting.Union, "Unions", "RBS_CURVETYPE_DEFAULT_UNION_PARAM", "Union", "PipeMechanicalCoupling", "ChannelCableTrayUnion", "LadderCableTrayUnion"),
            new MepRoutingWord(Cap, "Caps", "RBS_CURVETYPE_DEFAULT_CAP_PARAM", "Cap", "EndCap"),
        };

        public static MepRoutingWord? Find(string? word) => Words.FirstOrDefault(w => string.Equals(w.Word, word?.Trim(), StringComparison.OrdinalIgnoreCase));

        /// <summary>The group of rules that Revit asks for a joint of these shapes: a change of the shape has groups of its own.</summary>
        public static string Group(MepRoutingWord word, IEnumerable<string> shapes)
        {
            var all = new HashSet<string>(shapes);
            var (round, rectangular, oval) = (all.Contains(MepProfile.RoundShape), all.Contains(MepProfile.RectangularShape), all.Contains(MepProfile.OvalShape));
            return word.Word != MepFitting.Transition ? word.Group
                : rectangular && round ? "TransitionsRectangularToRound"
                : rectangular && oval ? "TransitionsRectangularToOval"
                : oval && round ? "TransitionsOvalToRound"
                : word.Group;
        }

        /// <summary>Why every family failed that was tried for a joint: the reason of the first one, then the others.</summary>
        public static string Tried(IReadOnlyList<(string Name, string Reason)> failed)
        {
            const int most = 5;
            return failed[0].Reason.Trim().TrimEnd('.') + (failed.Count == 1 ? string.Empty : ". Also tried: "
                + string.Join(", ", failed.Skip(1).Take(most).Select(f => "'" + f.Name + "' (" + f.Reason.Trim().TrimEnd('.') + ")")) + (failed.Count > most + 1 ? " (+" + (failed.Count - most - 1) + " more)" : string.Empty));
        }

        /// <summary>What is wrong with the keys of routing, or null.</summary>
        public static string? Problem(IEnumerable<string> keys)
        {
            var all = keys.ToList();
            var unknown = all.Where(k => Find(k) == null).ToList();
            return unknown.Count == 0 && all.Count > 0
                ? null
                : "routing " + (all.Count == 0 ? "is empty" : "has unknown " + string.Join(", ", unknown)) + "; it is {part: type name or id} with the parts " + string.Join(", ", Words.Select(w => w.Word));
        }

        /// <summary>
        /// Why a fitting is missing and what to do about it. Revit's own reason is mostly "failed to insert tee"; the usual causes are that the
        /// type names no such fitting, or one that does not take this angle.
        /// </summary>
        /// <param name="type">Name of the pipe, duct, tray or conduit type that chooses the fitting.</param>
        /// <param name="inType">The fittings of this sort in its routing preferences.</param>
        /// <param name="loaded">The families of this sort that the model has.</param>
        /// <param name="reason">What Revit said, or what a check found.</param>
        public static string Advice(string fitting, double angle, string type, IReadOnlyList<string> inType, IReadOnlyList<string> loaded, string reason)
        {
            var said = reason.Trim().TrimEnd('.') + ". ";
            if (Find(fitting) == null)
            {
                return said.TrimEnd();
            }

            if (inType.Count == 0)
            {
                return said + "Type '" + type + "' has no " + fitting + " in its routing preferences" + (loaded.Count == 0
                    ? ", and the model has no family for one: find one with family_search, load it with kind family, then make a type with it"
                    : ": make a type with one") + ", kind mep_type with type '" + type + "', a name and routing {\"" + fitting + "\": \"" + (loaded.Count == 0 ? "Family: Type" : loaded[0]) + "\"}"
                    + (loaded.Count > 1 ? " (loaded: " + Names(loaded) + ")" : string.Empty) + ", and use it for the run.";
            }

            var skew = fitting == MepFitting.Elbow ? (angle > 90.5 ? "sharper than most elbows go" : null) : angle > 0 && angle < 89.5 ? "many families take only 90" : null;
            return said + "Type '" + type + "' uses " + Names(inType) + (skew == null ? string.Empty : "; the angle here is " + MepUnits.Degrees(angle) + " degrees, and " + skew)
                + ". Usual causes: a run is shorter than the fitting, or the family has no such size" + (fitting == MepFitting.Elbow || fitting == MepFitting.Transition || fitting == MepFitting.Union ? "." : " or angle.")
                + (loaded.Count > inType.Count ? " Also loaded: " + Names(loaded.Except(inType).ToList()) + " (set with kind mep_type, routing)." : string.Empty);
        }

        private static string Names(IReadOnlyList<string> names) =>
            "'" + string.Join("', '", names.Take(MaxNames)) + "'" + (names.Count > MaxNames ? " (+" + (names.Count - MaxNames) + " more)" : string.Empty);
    }
}
