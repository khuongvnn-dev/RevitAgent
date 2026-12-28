using System.Text.Json.Nodes;
using RevitAgent.Contracts.Bridge.Views;
using RevitAgent.Core.Tools;

namespace RevitAgent.Core.Bridge;

/// <summary>Gateway side of view_change: its schema and the checks that need no Revit (<see cref="ViewInput"/>).</summary>
public static partial class EditToolSupport
{
    internal const string ViewChangeDescription =
        "Change views and view templates (crop, visibility, settings) of a sandbox copy, all or nothing. Returns before/after and what a template locks.";

    /// <summary>Kept short, every agent pays for it: the rare forms are in the errors of <see cref="ViewInput"/> and in the tool catalog.</summary>
    internal static JsonObject ViewChangesSchema()
    {
        var properties = new JsonObject
        {
            ["views"] = Any("[names or ids]"),
            ["set"] = Any("{scale, detail_level, visual_style, template, apply_template (once), underlay, scope_box, name or any parameter: value}; none: off"),
            ["crop"] = Any("on, off, fit, {min, max} (section: [along, z]) or {fit: [ids, categories], margin}"),
            ["annotation_crop"] = Any("on, off or paper offset"),
            ["section_box"] = Any("As crop"),
            ["hide"] = Any("[categories, ids, annotations, imports, model]"),
            ["show"] = Any("As hide"),
            ["datums"] = Any("Grid and level ends at the crop: true or distance beyond"),
            ["place"] = Any("On its sheet: {at, title: on|off|type, title_at, title_length}"),
        };
        return new JsonObject
        {
            ["type"] = "array",
            ["items"] = new JsonObject { ["type"] = "object", ["properties"] = properties, ["required"] = new JsonArray("views") },
        };
    }

    public static JsonObject PrepareViewChange(ToolCall call, JsonObject args, BridgeToolServices services)
    {
        foreach (var change in Objects(args, "changes", ViewInput.ChangeExample))
        {
            foreach (var (name, value) in change.ToArray())
            {
                change[name] = Parsed(value)?.DeepClone(); // some models send a list or an object as text
            }
        }

        var problems = ViewInput.ChangeProblems(args["changes"]!.ToJsonString(), out var lengths);
        CheckUnits(args, lengths, "crop, section_box, datums and place", problems);
        return Checked(args, problems, ViewInput.ChangeExample);
    }

    /// <summary>Adds the properties of the kind schedule that no other kind has to the schema of the items.</summary>
    private static JsonObject WithSchedule(JsonObject items)
    {
        var properties = items["items"]!["properties"]!.AsObject();
        properties["fields"] = Texts("Columns, also Count.");
        properties["filters"] = new JsonObject { ["type"] = "array", ["description"] = "As model_query_elements.", ["items"] = new JsonObject { ["type"] = "object" } };
        properties["group_by"] = Any("[fields]");
        properties["sort_by"] = Any("[Mark, Mark desc]");
        properties["totals"] = Any("[fields to sum]");
        properties["itemized"] = Flag("false: one row per group.");
        return items;
    }

    private static JsonObject Texts(string description) => new() { ["type"] = "array", ["description"] = description, ["items"] = new JsonObject { ["type"] = "string" } };

    private static JsonObject Any(string description) => new() { ["description"] = description };
}
