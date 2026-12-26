using System.Text.RegularExpressions;

namespace RevitAgent.Core.Families;

/// <summary>
/// The part type of a family (Revit's PartType): what a fitting does, the same in every language. The Bridge gives the name of the enum
/// value; a family file has it as a text in the language of the Revit that saved it, of which only English can be read.
/// </summary>
public static class PartTypes
{
    /// <summary>For tags, title blocks, profiles and the like, which have no part type at all.</summary>
    public const string None = "Undefined";

    private const string Normal = "Normal";

    private static readonly string[] Names =
    [
        None, Normal, "DuctMounted", "JunctionBox", "AttachesTo", "BreaksInto", "Elbow", "Tee", "Transition", "Cross", "Cap", "TapPerpendicular", "TapAdjustable", "Offset", "Union",
        "PanelBoard", "Transformer", "SwitchBoard", "OtherPanel", "EquipmentSwitch", "Switch", "ValveBreaksInto", "SpudPerpendicular", "SpudAdjustable", "Damper", "Wye", "LateralTee",
        "LateralCross", "Pants", "MultiPort", "ValveNormal", "JunctionBoxTee", "JunctionBoxCross", "PipeFlange", "JunctionBoxElbow", "ChannelCableTrayElbow", "ChannelCableTrayVerticalElbow",
        "ChannelCableTrayCross", "ChannelCableTrayTee", "ChannelCableTrayTransition", "ChannelCableTrayUnion", "ChannelCableTrayOffset", "ChannelCableTrayMultiPort", "LadderCableTrayElbow",
        "LadderCableTrayVerticalElbow", "LadderCableTrayCross", "LadderCableTrayTee", "LadderCableTrayTransition", "LadderCableTrayUnion", "LadderCableTrayOffset", "LadderCableTrayMultiPort",
        "InlineSensor", "Sensor", "EndCap", "HandrailBracketHardware", "PanelBracketHardware", "TerminationHardware", "Rails", "Handrails", "TopRails", "PipeMechanicalCoupling",
    ];

    /// <summary>Other words for the same parts.</summary>
    private static readonly Dictionary<string, string[]> Synonyms = new()
    {
        ["reducer"] = ["transition"],
        ["coupling"] = ["union", "coupling"],
        ["takeoff"] = ["tap", "spud"],
        ["take off"] = ["tap", "spud"],
        ["branch"] = ["tap", "spud", "tee"],
        ["bend"] = ["elbow"],
        ["y"] = ["wye"],
    };

    private static readonly HashSet<string> FittingWords = ["elbow", "tee", "cross", "transition", "tap", "spud", "wye"];

    /// <summary>"Part Type" and its value for everything that is no fitting, as the family files of Revit 2024 write them in 14 languages.</summary>
    private static readonly HashSet<string> Labels =
        ["Part Type", "Teiletyp", "Type d'élément", "Tipo di parte", "Tipo de pieza", "Tipo de parte", "Typ części", "Typ součásti", "Тип детали", "パーツ タイプ", "부품 유형", "零件类型", "組件類型", "組件类型"];

    private static readonly HashSet<string> NormalWords = ["Normal", "Normale", "Normalny", "Normální", "Нормальный", "標準", "보통", "标准", "正常"];

    /// <summary>What to pass as <c>part</c>.</summary>
    public const string Examples = "elbow, tee, cross, transition (or reducer), union (or coupling), cap, tap, spud, takeoff, wye, offset, flange, valve, damper, sensor, multi port, junction box; " +
        "with cable tray, lateral, ladder, channel... to narrow it";

    /// <summary>The part types that <paramref name="part"/> means: "tee" is Tee and also LateralTee, "valve" both kinds of valves. Empty when it means none.</summary>
    public static IReadOnlySet<string> Meaning(string part)
    {
        var asked = Words(part);
        if (asked == "normal")
        {
            return new HashSet<string>(); // what is no fitting; not ValveNormal
        }

        var all = Synonyms.TryGetValue(asked, out var others) ? others : [asked];
        return Names.Skip(2).Where(name => all.Any(one => one.Length > 0 && (Letters(name) == Letters(one) || one.Split(' ').All(w => Words(name).Split(' ').Contains(w))))).ToHashSet();
    }

    public static bool IsLabel(string name) => Labels.Contains(name);

    /// <summary>The name of the enum value for the text in a family file, else the text itself ("Bogen").</summary>
    public static string FromFile(string text)
    {
        var letters = Letters(text);
        return NormalWords.Contains(text) ? Normal : Names.FirstOrDefault(n => Letters(n) == letters) ?? text;
    }

    public static bool IsKnown(string? part) => part is not null && Names.Contains(part);

    /// <summary>Joins pipes, ducts, trays or conduits, and gets its size from them. A valve, a sensor or a panel is made in its own sizes.</summary>
    public static bool IsFitting(string? part) => part is not null && IsKnown(part) &&
        (part is "Union" or "Cap" or "Offset" or "Pants" or "MultiPort" or "PipeFlange" or "PipeMechanicalCoupling"
            || part.Contains("CableTray", StringComparison.Ordinal)
            || (!part.StartsWith("JunctionBox", StringComparison.Ordinal) && FittingWords.Overlaps(Words(part).Split(' '))));

    /// <summary>False for a family that is no fitting, valve, panel or the like: nothing to tell.</summary>
    public static bool IsTelling(string? part) => part is not (null or Normal or None);

    /// <summary>"TapPerpendicular", "Tap - Perpendicular" and "tap_perpendicular" as "tap perpendicular".</summary>
    private static string Words(string text) =>
        Regex.Replace(Regex.Replace(text, "(?<=[a-z])(?=[A-Z])", " "), @"[^\p{L}]+", " ").Trim().ToLowerInvariant();

    private static string Letters(string text) => Words(text).Replace(" ", string.Empty);
}
