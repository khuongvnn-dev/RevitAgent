using System.Text.Json;
using System.Text.Json.Nodes;
using RevitAgent.Contracts.Bridge;
using RevitAgent.Contracts.Bridge.Checks;
using RevitAgent.Core.Tools;

namespace RevitAgent.Core.Bridge;

/// <summary>
/// Gateway side of model_check: its argument schema and the mistakes that can be answered without Revit. The checks themselves are plain
/// C# in Contracts/Bridge/Checks; the Bridge reads the model for them.
/// </summary>
public static class ModelCheckSupport
{
    /// <summary>The gateway waits a little longer than the longest check may take, which stops by itself.</summary>
    public const int TimeoutSeconds = CheckVocabulary.MaxSeconds + 30;

    private const string Example = """{"checks":["clash"],"categories":["OST_DuctCurves"],"against":["OST_StructuralFraming"]}""";

    /// <summary>Arguments that are lists, and habits of weaker models: one value for a list, a list sent as JSON text.</summary>
    private static readonly string[] Lists = ["checks", "ids", "categories", "against", "sleeves", "rules"];

    // The tool is in the core profile, where every character counts: what a finding holds is seen in the answer and told in tool-catalog.md.
    internal const string Description =
        "Measure a model and its links: counts, worst findings, what could not be checked. lod: 200-350 by own rules.";

    internal static Schema Arguments(Schema s) => s
        .Raw("document", Plain("string"))
        .Raw("checks", List(null, new JsonObject { ["type"] = "string", ["enum"] = new JsonArray([.. CheckVocabulary.All.Select(c => (JsonNode)c)]) }), required: true)
        .Raw("ids", List("Scope, like categories, view_id, level.", new JsonObject { ["type"] = "integer" }))
        .Raw("categories", Names(null))
        .Raw("view_id", Plain("integer"))
        .Raw("level", Plain("string"))
        .Raw("against", Names("For clash, penetrations."))
        .Raw("clearance", Plain("number"))
        .Raw("sleeves", Names("Families."))
        .Raw("rules", List("{category, filters, parameter, op, value, unit, name}; op as in model_query_elements, one_of, between.", Plain("object")))
        .Raw("items", List("For design: as in model_create_elements.", Plain("object")))
        .Raw("units", Plain("string"))
        .Raw("limit", Plain("integer"))
        .Raw("offset", Plain("integer"))
        .Raw("max_seconds", Plain("integer"));

    /// <summary>
    /// Whether an item asks to which side a door or window opens. Mostly no plan of the project shows it, so the check may have to make one for a
    /// moment; that is allowed in a sandbox copy only, as for the close look of view_export_image.
    /// </summary>
    internal static bool AsksForASwing(JsonObject args) =>
        args["checks"] is JsonArray checks && checks.Any(c => c?.ToString() == CheckVocabulary.Design)
        && args["items"] is JsonArray items && items.OfType<JsonObject>().Any(i => i["opens_to"] is not null || i["hinge_at"] is not null);

    public static JsonObject Prepare(ToolCall call, JsonObject args, BridgeToolServices services)
    {
        var problems = new List<string>();
        args.Remove(CheckVocabulary.OnCopy); // only the gateway says so
        args.Remove(CheckVocabulary.NoPlanBecause);
        foreach (var name in Lists)
        {
            if (EditToolSupport.Parsed(args[name]) is { } given)
            {
                args[name] = given is JsonArray list ? list.DeepClone() : new JsonArray(given.DeepClone());
            }
        }

        var checks = new List<string>();
        foreach (var word in args["checks"] as JsonArray ?? [])
        {
            if (CheckVocabulary.Check(word?.ToString()) is { } check)
            {
                checks.Add(check);
            }
            else
            {
                problems.Add($"checks has no '{word}'; use one or more of: {string.Join(", ", CheckVocabulary.All)}");
            }
        }

        if (checks.Count == 0 && problems.Count == 0)
        {
            problems.Add($"checks must name one or more of: {string.Join(", ", CheckVocabulary.All)}");
        }

        args["checks"] = new JsonArray([.. checks.Distinct().Select(c => (JsonNode)c)]);
        var hasRules = args["rules"] is JsonArray { Count: > 0 };
        if (hasRules)
        {
            problems.AddRange(Requirement.Problems(args["rules"]!.ToJsonString()));
        }
        else if (checks.Contains(CheckVocabulary.Rules))
        {
            problems.Add("the check rules needs 'rules', e.g. [{\"category\":\"OST_PipeCurves\",\"parameter\":\"Diameter\",\"op\":\"gte\",\"value\":50,\"unit\":\"mm\"}]");
        }

        OnlyFor("rules", CheckVocabulary.Rules, CheckVocabulary.Lod);
        OnlyFor("items", CheckVocabulary.Design);
        if (checks.Contains(CheckVocabulary.Design) && !Given("items"))
        {
            problems.Add("the check design needs 'items', the list that model_create_elements takes, e.g. [{\"kind\":\"wall\",\"level\":\"Level 1\",\"points\":[[0,0],[8000,0]]}] with units");
        }

        OnlyFor("against", CheckVocabulary.Clash, CheckVocabulary.Penetrations);
        OnlyFor("clearance", CheckVocabulary.Clash, CheckVocabulary.Penetrations);
        OnlyFor("sleeves", CheckVocabulary.Clash, CheckVocabulary.Penetrations);
        if (Given("units") && EditVocabulary.FeetPer(args["units"]!.ToString().Trim().ToLowerInvariant()) is null)
        {
            problems.Add($"units must be one of {string.Join(", ", EditVocabulary.LengthUnits)}");
        }

        if (Given("clearance") && !Given("units"))
        {
            problems.Add($"units is required with clearance ({string.Join(", ", EditVocabulary.LengthUnits)})");
        }

        if (call.GetInt("max_seconds") is { } seconds && seconds is < 1 or > CheckVocabulary.MaxSeconds)
        {
            problems.Add($"max_seconds must be 1 to {CheckVocabulary.MaxSeconds}");
        }

        if (problems.Count > 0)
        {
            throw GatewayException.Validation($"{string.Join("; ", problems.Distinct().Take(10))}. Nothing was checked. Example: {Example}");
        }

        if (checks.Contains(CheckVocabulary.Design))
        {
            args = EditToolSupport.PrepareItems(args, design: true); // an item that could not be made cannot be compared either
            if (args["items"] is JsonArray { Count: > CheckVocabulary.MaxItems } many)
            {
                throw GatewayException.Validation($"'items' has {many.Count} entries; pass at most {CheckVocabulary.MaxItems} in one call, for example level by level.");
            }
        }

        return args;

        bool Given(string name) => args[name] is { } node && node is not JsonArray { Count: 0 } && node.ToString().Length > 0;

        void OnlyFor(string name, params string[] users)
        {
            if (checks.Count > 0 && Given(name) && !users.Any(checks.Contains))
            {
                problems.Add($"'{name}' is only used by the checks {string.Join(" and ", users)}; add one of them or leave it out");
            }
        }
    }

    private static JsonObject Plain(string type) => new() { ["type"] = type };

    private static JsonObject Names(string? description) => List(description, Plain("string"));

    private static JsonObject List(string? description, JsonObject items)
    {
        var list = Plain("array");
        if (description is not null)
        {
            list["description"] = description;
        }

        list["items"] = items;
        return list;
    }
}
