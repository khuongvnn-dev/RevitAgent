using System.Text.Json.Nodes;
using RevitAgent.Contracts.Bridge.Views;
using RevitAgent.Core.Tools;

namespace RevitAgent.Core.Bridge;

/// <summary>Gateway side of view_change: its schema and the checks that need no Revit (<see cref="ViewInput"/>).</summary>
public static partial class EditToolSupport
{
    internal const string ViewChangeDescription =
        "Change views in a sandbox copy (else SANDBOX_VIOLATION), also those on sheets and view templates, all or nothing: crop, section box, categories and elements hidden or shown, scale and other settings, " +
        "ends of grid and level lines, place and title on the sheet. Returns before/after, what 'differs' and what a view template locks.";

    internal static JsonObject ViewChangesSchema() => ListOf(
        "The same for all views of an entry.",
        new JsonObject
        {
            ["views"] = Texts("Names, sheet numbers or ids."),
            ["set"] = Values("{scale, detail_level, visual_style, template (none: off), apply_template (once, without lock), underlay (none: off), scope_box, name, or any parameter: value}."),
            ["crop"] = Any("on, off, fit, {min, max} (model points; section: [along, z]) or {fit: [ids or categories], margin}."),
            ["annotation_crop"] = Any("true, false or its offset on paper."),
            ["section_box"] = Any("3D view: as crop."),
            ["hide"] = Texts("Categories (OST_Grids or name), ids, or whole classes: annotations, imports, model."),
            ["show"] = Texts(null),
            ["datums"] = Any("Ends grid and level lines at the crop: true, or how far beyond."),
            ["place"] = Values("On its sheet: {at: [x,y] (middle), title: on|off|type, title_at, title_length}."),
        },
        "views");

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
        properties["fields"] = Texts("Schedule: its columns by name (Count too).");
        properties["filters"] = new JsonObject { ["type"] = "array", ["description"] = "As in model_query_elements.", ["items"] = new JsonObject { ["type"] = "object" } };
        properties["group_by"] = Texts(null);
        properties["sort_by"] = Texts("\"Mark\" or \"Mark desc\".");
        properties["totals"] = Texts("Of fields: summed per group and in all.");
        properties["itemized"] = Flag("false: one row per group.");
        return items;
    }

    private static JsonObject Texts(string? description)
    {
        var schema = description is null ? new JsonObject { ["type"] = "array" } : new JsonObject { ["type"] = "array", ["description"] = description };
        schema["items"] = new JsonObject { ["type"] = "string" };
        return schema;
    }

    private static JsonObject Any(string description) => new() { ["description"] = description };
}
