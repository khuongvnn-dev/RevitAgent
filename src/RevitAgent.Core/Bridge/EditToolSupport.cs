using System.Globalization;
using System.Text.Json;
using System.Text.Json.Nodes;
using RevitAgent.Contracts.Bridge;
using RevitAgent.Contracts.Bridge.AlongRuns;
using RevitAgent.Contracts.Bridge.Mep;
using RevitAgent.Contracts.Bridge.ShopDrawing;
using RevitAgent.Contracts.Bridge.Views;
using RevitAgent.Contracts.Protocol;
using RevitAgent.Core.Tools;
using RevitAgent.Core.Ui;

namespace RevitAgent.Core.Bridge;

/// <summary>
/// Gateway side of the tools that change, save or export a model: their nested argument schemas and the checks that need no
/// Revit. Any AI model must be able to call them, or to correct itself from one error: the checks name the item and what to pass
/// instead, report every bad item at once, and accept two habits of weaker models (a JSON list sent as text, one object instead of
/// a list). Names, types and values are checked by the Bridge, which knows the model.
/// </summary>
public static partial class EditToolSupport
{
    private const int MaxReported = 10;

    private const string ChangesExample = "[{\"ids\":[123],\"set\":{\"Comments\":\"A\"}}]";
    private const string ItemsExample = "[{\"kind\":\"pipe\",\"points\":[[0,0,3000],[5000,0,3000]],\"level\":\"Level 1\"}]";

    /// <summary>The properties each kind of model_create_elements cannot do without.</summary>
    public static readonly IReadOnlyDictionary<string, string[]> RequiredByKind = new Dictionary<string, string[]>(StringComparer.Ordinal)
    {
        ["wall"] = ["points"],
        ["pipe"] = ["points"],
        ["duct"] = ["points"],
        ["cable_tray"] = ["points"],
        ["conduit"] = ["points"],
        ["level"] = ["elevation"],
        ["grid"] = ["points"],
        ["family_instance"] = ["type", "points"],
        ["view"] = ["view_type"],
        ["sheet"] = [],
        ["viewport"] = ["sheet", "view"],
        ["tag"] = ["view", "element"],
        ["text"] = ["view", "text", "points"],
        ["floor"] = ["points"],
        ["ceiling"] = ["points"],
        ["ground"] = ["points"],
        ["roof"] = ["points"],
        ["stair"] = ["points", "top_level"],
        ["material"] = ["name"],
        ["layered_type"] = ["name", "type"],
        ["family"] = ["path"],
        ["family_type"] = ["name", "type"],
        ["solid"] = ["parts"],
        ["fitting"] = ["element"],
        ["inline_part"] = ["type", "element", "points"],
        ["insulation"] = ["element", "thickness"],
        ["cap"] = ["element"],
        ["mep_type"] = ["type", "name"],
        ["sleeve"] = ["type", "rule"],
        ["hanger"] = ["type", "rule"],
        ["opening"] = [],
        ["dimension"] = ["view", "refs", "points"],
        ["room"] = [],
        ["space"] = [],
        ["room_separation"] = ["points"],
        ["railing"] = [],
        ["schedule"] = ["category", "fields"],
        ["circuit"] = [],
        ["distribution_system"] = ["volts"],
    };

    // ---- schemas ----

    internal static JsonObject IdsSchema(string description) => new()
    {
        ["type"] = "array",
        ["description"] = description,
        ["items"] = new JsonObject { ["type"] = "integer" },
    };

    internal static JsonObject NumbersSchema(string description) => new()
    {
        ["type"] = "array",
        ["description"] = description,
        ["items"] = new JsonObject { ["type"] = "number" },
    };

    internal static JsonObject ChangesSchema() => ListOf(
        "The same values for all ids of an entry.",
        new JsonObject
        {
            ["ids"] = IdsSchema("Element or type ids."),
            ["set"] = Values("{key: value}. Key: parameter (name in Revit or BuiltInParameter), Name, Type, Pinned. Value: number in project units, text with unit (2.8 m), " +
                             "true/false, choice (True North), element name or id."),
            ["source"] = Text("As in model_create_elements."),
        },
        "ids");

    internal static JsonObject ItemsSchema() => WithSchedule(ListOf(
        "Later entries may use earlier ones by name.",
        new JsonObject
        {
            ["kind"] = Enum(EditVocabulary.CreateKinds),
            ["points"] = new JsonObject
            {
                ["type"] = "array",
                ["description"] = "[[x,y,z],...] from the internal origin; no z: level + elevation. Wall: points of unequal z outline its face (gable).",
                ["items"] = new JsonObject { ["type"] = "array", ["items"] = new JsonObject { ["type"] = "number" } },
            },
            ["type"] = Text("Type name, \"Family: Type\" or id (sheet: title block)."),
            ["level"] = Text("Name or id."),
            ["elevation"] = Number("Of a new level; else above level (floor: top; ceiling: underside, default 2400 mm)."),
            ["system"] = Text("Pipe or duct system type; circuit: power, data... (default: by its elements)."),
            ["name"] = Text("Of the new element; circuit: its load."),
            ["number"] = Text("Sheet number."),
            ["view"] = Text("Name or id: to draw in, place or duplicate."),
            ["sheet"] = Text("Number or id."),
            ["element"] = IdsSchema("Ids to tag, join, insulate, cap; host or runs; what the ends of a route connect to."),
            ["element_items"] = IdsSchema("Same, by index of earlier items (from 0)."),
            ["for"] = IdsSchema("Opening: runs it is made around."),
            ["refs"] = new JsonObject
            {
                ["type"] = "array",
                ["description"] = "Dimension: id or id:face, face: " + string.Join(", ", DimensionWords.Faces) + ".",
                ["items"] = new JsonObject { ["type"] = "string" },
            },
            ["all"] = Flag("Room: every closed region of level."),
            ["view_type"] = Enum(EditVocabulary.CreateViewTypes),
            ["text"] = Text(null),
            ["holes"] = new JsonObject
            {
                ["type"] = "array",
                ["description"] = "In a floor, ceiling, ground or roof, each like points.",
                ["items"] = new JsonObject { ["type"] = "array", ["items"] = new JsonObject { ["type"] = "array", ["items"] = new JsonObject { ["type"] = "number" } } },
            },
            ["slope"] = Number("Roof: degrees, default 30. Route: % fall, points[0] high (negative: low)."),
            ["sizes"] = new JsonObject
            {
                ["type"] = "array",
                ["description"] = "[diameter] or [width, height] per segment; opening: [[diameter]] is round, also in a wall. Door, window: always pass [[width, height]]; a missing type is made.",
                ["items"] = new JsonObject { ["type"] = "array", ["items"] = new JsonObject { ["type"] = "number" } },
            },
            ["any_size"] = new JsonObject { ["type"] = "boolean" }, // the error about a wrong size explains it
            ["junction"] = Enum(EditVocabulary.Junctions),
            ["tolerance"] = Number("Gap to close, default 10 mm."),
            ["toward"] = new JsonObject { ["description"] = "Tee: id or [x,y,z] downstream." },
            ["thickness"] = new JsonObject { ["type"] = "number" },
            ["routing"] = Values("{segment|elbow|tee|takeoff|cross|transition|union|cap: type}."),
            ["slope_edges"] = NumbersSchema("Roof: 0 = points[0] to [1]; default all, [] = flat."),
            ["overhang"] = Number("Roof."),
            ["top_level"] = Text("Stair, wall, room, shaft."),
            ["top_offset"] = Number("From top_level; not stair."),
            ["location_line"] = Enum(EditVocabulary.LocationLines),
            ["flip"] = Flag("Wall: outer face right of its route; default: outside of a closed outline."),
            ["opens_to"] = NumbersSchema("Door, window: [x,y] it opens toward."),
            ["hinge_at"] = NumbersSchema("[x,y] at its hinge."),
            ["join"] = Flag("Beam, wall: false keeps their ends."),
            ["beams_cut"] = Flag("Beam, wall: where joined, the beam cuts."),
            ["width"] = Number("Stair."),
            ["risers"] = Number("Stair: count."),
            ["color"] = NumbersSchema("[r,g,b], 0-255."),
            ["transparency"] = Number("0-100."),
            ["layers"] = new JsonObject
            {
                ["type"] = "array",
                ["description"] = "{material, thickness, function}, outside or top first. function: structure (default), substrate, insulation, finish1, finish2, membrane.",
                ["items"] = new JsonObject { ["type"] = "object" },
            },
            ["path"] = Text("Full path of an .rfa, or of an .rvt with name = the family in it."),
            ["category"] = Text("Solid: name or OST_*; default Generic Models. Sleeve, hanger: runs, with level, view. Door, window: instead of type."),
            ["material"] = Text("Solid: name or id."),
            ["rotation"] = Number("Degrees, counter-clockwise from above; inline_part: around the run."),
            ["parts"] = new JsonObject
            {
                ["type"] = "array",
                ["description"] = "Solid, from its point: {shape: box|cylinder|cone|sphere|extrusion, center or base (middle of the underside) or corner [x,y,z], size [x,y,z] or radius, " +
                                  "top_radius, height, axis x|y|z, rotation, tilt (lifts +x), both about its own middle, material}; extrusion: points [[x,y],...], z, height.",
                ["items"] = new JsonObject { ["type"] = "object" },
            },
            ["hosts"] = new JsonObject
            {
                ["type"] = "array",
                ["description"] = "Categories sleeves go through, hangers hang from, also in links.",
                ["items"] = new JsonObject { ["type"] = "string" },
            },
            ["rule"] = Values("Sleeve: {clearance, sizes: [100,150] or [[run up to,sleeve],...], or step, lengths: [300,600]}; hanger: {spacing: 2000 or [[size up to,spacing],...], from_end, from_fitting, replace: true, shared: false}. " +
                              "params: {diameter|width|height|length|rod: its name}, else found. Opening with for: {clearance, step or sizes, shape: rect|round, gap}."),
            ["panel"] = Text("Circuit: id or Panel Name of the board."),
            ["circuit"] = new JsonObject { ["type"] = "integer", ["description"] = "Id of one to add to." },
            ["rating"] = Number("Its breaker, A."),
            ["wire_type"] = Text(null),
            ["distribution_system"] = Text("For a panel without one."),
            ["volts"] = NumbersSchema("[to ground, line to line]: [230,400]."),
            ["set"] = Values("Like model_set_values, lengths in units: {Diameter: 100}."),
            ["source"] = Text("Where the sizes come from: door schedule row 4."),
        },
        "kind"));

    internal static Schema Units(this Schema schema, string of) =>
        schema.String("units", $"Required with {of}; ft for what model_get_element gives.", enumValues: EditVocabulary.LengthUnits);

    private static JsonObject ListOf(string description, JsonObject properties, params string[] required) => new()
    {
        ["type"] = "array",
        ["description"] = description,
        ["items"] = new JsonObject
        {
            ["type"] = "object",
            ["properties"] = properties,
            ["required"] = new JsonArray(required.Select(r => (JsonNode)r).ToArray()),
        },
    };

    private static JsonObject Text(string? description) => description is null ? new() { ["type"] = "string" } : new() { ["type"] = "string", ["description"] = description };

    private static JsonObject Number(string description) => new() { ["type"] = "number", ["description"] = description };

    private static JsonObject Flag(string description) => new() { ["type"] = "boolean", ["description"] = description };

    private static JsonObject Values(string description) => new() { ["type"] = "object", ["description"] = description, ["additionalProperties"] = true };

    private static JsonObject Enum(string[] values) => new()
    {
        ["type"] = "string",
        ["enum"] = new JsonArray(values.Select(v => (JsonNode)v).ToArray()),
    };

    // ---- argument checks ----

    public static JsonObject PrepareSetValues(ToolCall call, JsonObject args, BridgeToolServices services)
    {
        var problems = new List<string>();
        var changes = Objects(args, "changes", ChangesExample);
        for (var i = 0; i < changes.Count; i++)
        {
            var change = changes[i];
            if (!change.ContainsKey("ids") && change["id"] is { } id)
            {
                change["ids"] = id.DeepClone();
                change.Remove("id");
            }

            UnknownKeys(change, ["ids", "set", "source"], $"changes[{i}]", problems);
            CheckIds(change, "ids", $"changes[{i}].ids", problems);
            CheckSource(change, $"changes[{i}]", problems);
            if (!NormalizeValues(change, "set") || (change["set"] is not JsonObject { Count: > 0 } && change["source"] is null))
            {
                problems.Add($"changes[{i}].set must be an object {{\"parameter\": value}}");
            }
        }

        return Checked(args, problems, ChangesExample);
    }

    public static JsonObject PrepareCreate(ToolCall call, JsonObject args, BridgeToolServices services) => PrepareItems(args, design: false);

    /// <param name="design">The items are only compared with a model: what a drawing does not say, such as the family of a door, may be left out.</param>
    public static JsonObject PrepareItems(JsonObject args, bool design)
    {
        var problems = new List<string>();
        var allowed = ItemsSchema()["items"]!["properties"]!.AsObject().Select(p => p.Key).ToArray();
        var items = Objects(args, "items", ItemsExample);
        var lengths = false;
        for (var i = 0; i < items.Count; i++)
        {
            var item = items[i];
            var kind = Word(item["kind"]);
            var what = $"items[{i}]";
            if (kind is null || !RequiredByKind.TryGetValue(kind, out var required))
            {
                problems.Add($"{what}.kind must be one of {string.Join(", ", EditVocabulary.CreateKinds)}" + (kind is null ? string.Empty : $" (got '{kind}')"));
                continue;
            }

            item["kind"] = kind;
            what += $" ({kind})";
            if (item["units"] is { } own)
            {
                // Some models put the unit into every item: accepted as long as the whole call has one unit.
                args["units"] ??= own.DeepClone();
                item.Remove("units");
                if (Word(own) != Word(args["units"]))
                {
                    problems.Add($"{what}.units is not the unit of the call: use one unit for all items and pass it beside them");
                }
            }

            UnknownKeys(item, allowed, what, problems);
            var missing = required.Where(r => item[r] is null && (r != "element" || item["element_items"] is null) && !(r == "type" && NeedsNoType(kind, item, design))).ToArray();
            if (missing.Length > 0)
            {
                problems.Add($"{what} needs {string.Join(", ", missing.Select(m => m == "type" && kind == "family_instance" ? $"type (or category{(design ? string.Empty : " and sizes")}: OST_Doors, OST_Windows...)" : m))}");
            }

            if (kind == "family_instance" && item["sizes"] is { } size && OpeningSizes.Problem((Parsed(size) ?? size).ToJsonString()) is { } noSize)
            {
                problems.Add($"{what}: {noSize}");
            }

            if (kind == "family" && string.IsNullOrWhiteSpace((item["name"] as JsonValue)?.ToString()) && item["path"] is { } from && Families.FamilyFolders.IsModel(from.ToString().Trim()))
            {
                problems.Add($"{what} needs name: the family to take out of that model file");
            }

            if (kind == "view" && item["view_type"] is { } viewType)
            {
                var type = Word(viewType);
                item["view_type"] = type;
                if (type is null || !EditVocabulary.CreateViewTypes.Contains(type))
                {
                    problems.Add($"{what}.view_type must be one of {string.Join(", ", EditVocabulary.CreateViewTypes)}");
                }
            }

            if (item["points"] is { } points)
            {
                item["points"] = Parsed(points)?.DeepClone();
            }

            foreach (var list in new[] { "holes", "layers", "slope_edges", "color", "parts", "sizes", "element", "element_items", "hosts", "rule", "opens_to", "hinge_at", "toward", "for", "refs", "fields", "filters", "group_by", "sort_by", "totals", "volts" })
            {
                if (item[list] is { } sent)
                {
                    item[list] = Parsed(sent)?.DeepClone(); // some models send a list as text
                }
            }

            if (kind == "mep_type" && item["routing"] is not null && (!NormalizeValues(item, "routing") ? "routing must be an object" : MepRouting.Problem(item["routing"]!.AsObject().Select(p => p.Key))) is { } wrong)
            {
                problems.Add($"{what}: {wrong}");
            }

            if (item["junction"] is { } junction)
            {
                item["junction"] = Word(junction);
                if (!EditVocabulary.Junctions.Contains(Word(junction)))
                {
                    problems.Add($"{what}.junction must be one of {string.Join(", ", EditVocabulary.Junctions)}");
                }
            }

            if (item["toward"] is { } toward && !IsPlace(toward))
            {
                problems.Add($"{what}.toward must be the id of one element, or a point [x, y, z], on the side that the flow of the tee leaves to");
            }

            if (kind == "solid" && item["parts"] is { } parts)
            {
                problems.AddRange(SolidPart.Problems(parts.ToJsonString(), Word(args["units"])).Select(p => $"{what}: {p}"));
            }

            if (kind == "wall" && item["top_level"] is null && item["top_offset"] is { } offset && offset.ToString() is not ("0" or "0.0"))
            {
                problems.Add($"{what}: top_offset counts from top_level, which is missing: pass top_level too, or for a height of its own leave out top_offset and pass set {{\"WALL_USER_HEIGHT_PARAM\": {offset}}}");
            }

            if (kind is "sleeve" or "hanger")
            {
                problems.AddRange(RunKindProblems(kind, item, Word(args["units"])).Select(p => $"{what}: {p}"));
            }

            if (ShopDrawingItems.Has(kind))
            {
                problems.AddRange(ShopDrawingItems.Problems(kind, item, Word(args["units"])).Select(p => $"{what}: {p}"));
                lengths = true; // the rows are in the units of the call
            }

            if (kind == "schedule")
            {
                problems.AddRange(ViewInput.ScheduleProblems(item.ToJsonString()).Select(p => $"{what}: {p}"));
            }

            if (kind == "circuit")
            {
                problems.AddRange(CircuitInput.Problems(item.ToJsonString()).Select(p => $"{what}: {p}"));
            }

            if (kind == "distribution_system" && item["volts"] is not null)
            {
                problems.AddRange(CircuitInput.SystemProblems(item.ToJsonString()).Select(p => $"{what}: {p}"));
            }

            if (!NormalizeValues(item, "set"))
            {
                problems.Add($"{what}.set must be an object {{\"parameter\": value}}");
            }

            CheckSource(item, what, problems);
            if (item["location_line"] is { } line)
            {
                item["location_line"] = Word(line);
                if (!EditVocabulary.LocationLines.Contains(Word(line)))
                {
                    problems.Add($"{what}.location_line must be one of {string.Join(", ", EditVocabulary.LocationLines)}");
                }
            }

            lengths |= new[] { "points", "elevation", "holes", "overhang", "width", "layers", "parts", "sizes", "tolerance", "thickness", "top_offset", "rule", "opens_to", "hinge_at" }.Any(p => item[p] is not null) || item["toward"] is JsonArray { Count: > 1 };
        }

        CheckUnits(args, lengths, "points, elevation and other lengths", problems);
        return Checked(args, problems, items.All(i => Word(i["kind"]) is "circuit" or "distribution_system") ? CircuitInput.Example : ItemsExample);
    }

    /// <summary>A design can say a category instead of a family; for a door to make that is enough when the size decides which type it is.</summary>
    private static bool NeedsNoType(string kind, JsonObject item, bool design) =>
        kind == "family_instance" ? item["category"] is not null && (design || item["sizes"] is not null) : design;

    /// <summary>An element id, also as text or alone in a list, or a point of two or three numbers.</summary>
    private static bool IsPlace(JsonNode node) => node switch
    {
        JsonArray { Count: 1 } one => one[0] is JsonValue && IsPlace(one[0]!),
        JsonArray { Count: 2 or 3 } point => point.All(c => c is JsonValue number && number.TryGetValue<double>(out _)),
        JsonValue value => long.TryParse(value.ToString(), NumberStyles.None, CultureInfo.InvariantCulture, out _),
        _ => false,
    };

    /// <summary>What is wrong with an item that finds its places along runs: which runs, and the rule.</summary>
    private static IEnumerable<string> RunKindProblems(string kind, JsonObject item, string? units)
    {
        if (item["element"] is null or JsonArray { Count: 0 } && item["category"] is null)
        {
            yield return "needs the runs: element [ids] or category (OST_PipeCurves, OST_DuctCurves, OST_CableTray, OST_Conduit)";
        }

        if (item["points"] is not null)
        {
            yield return "takes no points, the rule finds the places; for one instance at a point use family_instance";
        }

        if (item["rule"] is { } rule)
        {
            foreach (var problem in kind == "sleeve" ? SleeveRule.Problems(rule.ToJsonString(), units) : HangerRule.Problems(rule.ToJsonString(), units))
            {
                yield return problem;
            }
        }
    }

    public static JsonObject PrepareTransform(ToolCall call, JsonObject args, BridgeToolServices services)
    {
        var problems = new List<string>();
        var action = Word(args["action"]);
        args["action"] = action;
        CheckIds(args, "ids", "ids", problems);
        foreach (var name in new[] { "vector", "center" })
        {
            if (args[name] is { } point)
            {
                args[name] = Parsed(point)?.DeepClone();
            }
        }

        if (action is null || !EditVocabulary.TransformActions.Contains(action))
        {
            problems.Add($"action must be one of {string.Join(", ", EditVocabulary.TransformActions)}");
        }
        else if (action is "move" or "copy" && args["vector"] is null)
        {
            problems.Add($"{action} needs vector [dx,dy,dz]");
        }
        else if (action is "flip_facing" or "flip_hand" && (args["vector"] ?? args["angle"] ?? args["center"] ?? args["target"]) is not null)
        {
            problems.Add($"{action} takes ids only");
        }
        else if (action == "rotate" && call.GetDouble("angle") is null)
        {
            problems.Add("rotate needs angle (degrees)");
        }
        else if (action is "attach_top" or "attach_base" && args["target"] is null)
        {
            problems.Add($"{action} needs target, the id of a roof, floor, ceiling or wall");
        }
        else if (action is "join" or "unjoin" or "cut_joined" && (args["vector"] ?? args["angle"] ?? args["center"]) is not null)
        {
            problems.Add($"{action} takes ids and target only");
        }
        else if (action == "join" && args["target"] is null)
        {
            problems.Add("join needs target, the id of the element that ids are joined to");
        }

        if (args["target"] is { } target && !IsInteger(target))
        {
            problems.Add("target must be the id of one element");
        }

        CheckUnits(args, args["vector"] is not null || args["center"] is not null, "vector and center", problems);
        return Checked(args, problems, "{\"action\":\"move\",\"ids\":[123],\"vector\":[0,0,300],\"units\":\"mm\"}");
    }

    public static JsonObject PreparePosition(ToolCall call, JsonObject args, BridgeToolServices services)
    {
        call.GetDouble("true_north_angle");
        var lengths = false;
        foreach (var name in new[] { "east_west", "north_south", "elevation" })
        {
            lengths |= call.GetDouble(name) is not null;
        }

        var problems = new List<string>();
        CheckUnits(args, lengths, "east_west, north_south and elevation", problems);
        return Checked(args, problems, "{\"true_north_angle\":30}");
    }

    /// <summary><c>save_as</c>: a new model file inside the sandbox (the document itself is checked by <see cref="BridgeToolDefinition.SandboxDocument"/>).</summary>
    public static JsonObject PrepareSave(ToolCall call, JsonObject args, BridgeToolServices services)
    {
        if (call.GetString("save_as") is not { } target || string.IsNullOrWhiteSpace(target))
        {
            args.Remove("save_as");
            return args;
        }

        var full = FullPath(target, "save_as");
        UiPaths.RefuseDevice(full, target);
        if (Path.GetExtension(full).ToLowerInvariant() is not (".rvt" or ".rfa"))
        {
            throw GatewayException.Validation($"'save_as' must end in .rvt (or .rfa for a family): {target}");
        }

        services.Policy.EnsureInSandbox(full, services.Paths, "save_as");
        if (File.Exists(full) || Directory.Exists(full))
        {
            throw new GatewayException(GatewayErrorCodes.Conflict, $"'{full}' already exists; save_as only writes a new file. Omit save_as to save the copy in place.");
        }

        args["save_as"] = full;
        return args;
    }

    /// <summary>Whether the export starts a transaction (<see cref="EditVocabulary.Ifc"/>).</summary>
    internal static bool IsIfc(JsonObject prepared) => prepared["format"]?.ToString() == EditVocabulary.Ifc;

    /// <summary>The export folder: <c>folder</c> inside the runs or captures folder, else <c>evidence\exports</c> of the current run, else <c>captures\exports</c>.</summary>
    public static JsonObject PrepareExport(ToolCall call, JsonObject args, BridgeToolServices services)
    {
        var format = Word(args["format"]);
        if (format is null || !EditVocabulary.ExportFormats.Contains(format))
        {
            throw GatewayException.Validation($"'format' must be one of {string.Join(", ", EditVocabulary.ExportFormats)}.");
        }

        args["format"] = format;
        if (args["views"] is { } views)
        {
            args["views"] = Parsed(views)?.DeepClone();
        }

        if (format != "ifc" && args["views"] is null or JsonArray { Count: 0 })
        {
            throw GatewayException.Validation($"{format} needs 'views': sheet numbers, view names or ids (model_query_elements class ViewSheet or ViewPlan lists them).");
        }

        call.GetBool("combine", true);
        string folder;
        if (call.GetString("folder") is { } requested && !string.IsNullOrWhiteSpace(requested))
        {
            try
            {
                folder = UiPaths.Evidence(services.Paths, requested, services.Paths.CapturesDir);
            }
            catch (GatewayException ex) when (ex.Code == GatewayErrorCodes.PermissionDenied)
            {
                throw new GatewayException(GatewayErrorCodes.SandboxViolation, ex.Message, ex.Details);
            }
        }
        else
        {
            folder = Path.Combine(services.Evidence?.EvidenceDirFor(call.SessionId, call.GetInt("pid")) ?? services.Paths.CapturesDir, "exports");
        }

        args["folder"] = Directory.CreateDirectory(folder).FullName;
        return args;
    }

    // ---- helpers ----

    /// <summary>The non-empty list of objects in <paramref name="name"/>; it replaces the argument, so changes to the objects reach the Bridge.</summary>
    private static List<JsonObject> Objects(JsonObject args, string name, string example)
    {
        var node = Parsed(args[name]);
        var entries = node switch
        {
            JsonArray list => list.Select(Parsed).ToList(),
            JsonObject single => [single],
            _ => [],
        };
        if (entries.Count == 0 || entries.Any(e => e is not JsonObject))
        {
            throw GatewayException.Validation($"'{name}' must be a list of objects, e.g. {example}");
        }

        var objects = entries.Select(e => (JsonObject)e!.DeepClone()).ToList();
        args[name] = new JsonArray(objects.ToArray<JsonNode?>());
        return objects;
    }

    /// <summary>A list or object that was sent as JSON text; anything else unchanged.</summary>
    internal static JsonNode? Parsed(JsonNode? node)
    {
        if (node is JsonValue value && value.TryGetValue<string>(out var text) && text.TrimStart() is ['[' or '{', ..])
        {
            try
            {
                return JsonNode.Parse(text);
            }
            catch (JsonException)
            {
            }
        }

        return node;
    }

    /// <summary>False when the property is present but not an object.</summary>
    private static bool NormalizeValues(JsonObject owner, string name)
    {
        if (owner[name] is not { } node)
        {
            return true;
        }

        if (Parsed(node) is not JsonObject values)
        {
            return false;
        }

        owner[name] = values.DeepClone();
        return true;
    }

    private static void CheckIds(JsonObject owner, string name, string what, List<string> problems)
    {
        var node = Parsed(owner[name]);
        var ids = node switch { JsonArray list => list.ToArray(), null => [], _ => [node] };
        if (ids.Length == 0 || ids.Any(i => !IsInteger(i)))
        {
            problems.Add($"{what} must list integer element ids");
            return;
        }

        owner[name] = new JsonArray(ids.Select(i => i!.DeepClone()).ToArray());
    }

    private static void CheckSource(JsonObject owner, string what, List<string> problems)
    {
        if (owner["source"] is { } source && ElementSource.Problem((source as JsonValue)?.TryGetValue<string>(out var text) == true ? text : null) is { } problem)
        {
            problems.Add($"{what}: {problem}");
        }
    }

    private static bool IsInteger(JsonNode? node) =>
        node is JsonValue v && (v.TryGetValue<long>(out _) || (v.TryGetValue<string>(out var s) && long.TryParse(s, out _)));

    private static void UnknownKeys(JsonObject owner, string[] allowed, string what, List<string> problems)
    {
        var unknown = owner.Select(p => p.Key).Where(k => !allowed.Contains(k, StringComparer.Ordinal)).ToArray();
        if (unknown.Length > 0)
        {
            problems.Add($"{what} has unknown {string.Join(", ", unknown)}; allowed: {string.Join(", ", allowed)}");
        }
    }

    private static void CheckUnits(JsonObject args, bool needed, string of, List<string> problems)
    {
        var units = Word(args["units"]);
        if (units is null ? needed : EditVocabulary.FeetPer(units) is null)
        {
            problems.Add($"units must say the unit of {of}: {string.Join(", ", EditVocabulary.LengthUnits)} (ft for values read with model_get_element)");
        }
        else if (units is not null)
        {
            args["units"] = units;
        }
    }

    private static JsonObject Checked(JsonObject args, List<string> problems, string example)
    {
        if (problems.Count == 0)
        {
            return args;
        }

        var told = ItemErrors.Join(problems);
        var more = told.Count > MaxReported ? $" (+{told.Count - MaxReported} more)" : string.Empty;
        throw GatewayException.Validation($"{string.Join("; ", told.Take(MaxReported))}{more}. Example: {example}");
    }

    /// <summary>A fixed word as the schema spells it: "Cable Tray" and "cable-tray" are cable_tray.</summary>
    private static string? Word(JsonNode? node) =>
        node is JsonValue v && v.TryGetValue<string>(out var s) && s.Trim() is { Length: > 0 } word
            ? word.ToLowerInvariant().Replace(' ', '_').Replace('-', '_')
            : null;

    private static string FullPath(string path, string argument)
    {
        try
        {
            if (Path.IsPathRooted(path))
            {
                return Path.GetFullPath(path);
            }
        }
        catch (Exception ex) when (ex is ArgumentException or NotSupportedException or PathTooLongException)
        {
        }

        throw GatewayException.Validation($"'{argument}' must be an absolute file path inside the sandbox: {path}");
    }
}
