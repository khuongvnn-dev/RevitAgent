using System.Text.Json;
using System.Text.Json.Nodes;
using RevitAgent.Contracts.Bridge;
using RevitAgent.Core.Policy;
using RevitAgent.Core.Tools;

namespace RevitAgent.Core.Bridge;

/// <summary>Services a <see cref="BridgeToolDefinition.Prepare"/> hook may use (policy, sandbox paths).</summary>
public sealed record BridgeToolServices(GatewayPolicy Policy, AgentPaths Paths, Sandbox.EvidenceService? Evidence = null, InputTargetGuard? Input = null, ActionGuard? Actions = null, ActiveModelGuard? Models = null);

/// <summary>
/// One gateway tool that forwards to the Bridge tool of the same name. Adding a Bridge tool to the gateway
/// is one entry in <see cref="BridgeToolCatalog.All"/> (plus its handler in the add-in).
/// </summary>
/// <param name="Name">Gateway and Bridge tool name.</param>
/// <param name="Permission">Honest side-effect class.</param>
/// <param name="Description">Written for the AI agent.</param>
/// <param name="Arguments">Adds the tool-specific arguments; <c>pid</c> is added automatically.</param>
/// <param name="TimeoutSeconds">Host budget; the Bridge gets a few seconds less.</param>
/// <param name="Prepare">Optional Host-side validation/normalization of the forwarded arguments (e.g. sandbox check).</param>
/// <param name="After">Optional Host-side step after a successful Bridge call (pid, Bridge result) → result returned to the agent.</param>
/// <param name="WatchDialogs">While the Bridge call waits on Revit, answer informational dialogs that match a rule and, in a
/// Revit the gateway launched, safe-dismiss harmless ones (<see cref="RevitAgent.Core.Revit.SafeDismissPolicy"/>); never forbidden
/// ones. They are listed as <c>handled_dialogs</c> in the result (or in the error details when the call fails).</param>
/// <param name="SandboxDocument">The tool changes the target document, so it must be a sandbox copy: while sandbox enforcement
/// is on, the gateway first asks the Bridge (doc_info) which file the <c>document</c> argument resolves to, refuses with
/// SANDBOX_VIOLATION unless that file is inside the sandbox, and forwards <c>document</c> pinned to that full path.</param>
/// <param name="Picture">The PNG that goes with an answer, for the agent to see; null when the answer has none.</param>
/// <param name="SandboxWhen">For a tool of permission Read: the calls (prepared arguments) for which its Bridge side starts a transaction, also one that
/// is rolled back. They need "Let AI act" in a Revit that the user started, and a sandbox copy whatever the owner's switch "Edit copies only" says.</param>
/// <param name="TellCopy">For the calls for which it is true the gateway looks whether both hold, and tells the Bridge
/// (<see cref="Contracts.Bridge.Checks.CheckVocabulary.OnCopy"/>), which can do more then. If not, that is no error: the call goes on without.</param>
public sealed record BridgeToolDefinition(
    string Name,
    ToolPermission Permission,
    string Description,
    Func<Schema, Schema> Arguments,
    int TimeoutSeconds = 60,
    Func<ToolCall, JsonObject, BridgeToolServices, JsonObject>? Prepare = null,
    Func<int, JsonElement, JsonElement>? After = null,
    bool WatchDialogs = false,
    bool SandboxDocument = false,
    Func<JsonElement, byte[]?>? Picture = null,
    Func<JsonObject, bool>? SandboxWhen = null,
    Func<JsonObject, bool>? TellCopy = null);

/// <summary>The Bridge-backed gateway tools (doc_*, model_*, schedule_*, ribbon/command/view/selection/dialog).</summary>
public static class BridgeToolCatalog
{
    // What DEPENDENCY_FAILED means (Bridge not loaded: bridge_install, restart Revit) is in the server instructions, once.
    private const string Requires = " Needs the RevitAgent Bridge in that Revit.";
    private const string DocArg = "Document title or path (default: active).";

    // The tools below that use it are in the core profile, where every character counts: the server instructions say what they need.
    private const string EditDocArg = "Title or path (default: active).";
    private const string LimitText = "Max items.";

    public static IReadOnlyList<BridgeToolDefinition> All { get; } = new[]
    {
        new BridgeToolDefinition(
            BridgeToolNames.DocInfo,
            ToolPermission.Read,
            "Describe a document open in Revit pid: title, path, is_workshared, is_modifiable/modified, active view (name, id, type), project info, display units (length/area/volume/angle) and the Revit version/build. Fast (<1 s)." + Requires,
            s => s.String("document", DocArg)),

        new BridgeToolDefinition(
            BridgeToolNames.DocListOpen,
            ToolPermission.Read,
            "List the documents open in Revit pid (title, path, active, linked, family, workshared, modified). Linked models are included with is_linked=true." + Requires,
            s => s),

        new BridgeToolDefinition(
            BridgeToolNames.DocOpen,
            ToolPermission.Write,
            "Open a model COPY in Revit pid: the path must be in the sandbox (sandbox_copy_model); originals get SANDBOX_VIOLATION. " +
            "Can take minutes; rule-matched info dialogs are answered and, in a gateway-launched Revit, " +
            "harmless ones get Close/Cancel/Later (handled_dialogs); forbidden ones never: if slow, check revit_list_dialogs and ask the user. An open path is activated.",
            s => s
                .String("path", "Absolute path of the copy in the sandbox.", required: true)
                .Boolean("detach_from_central", "Workshared: detach from central (worksets kept).", defaultValue: true)
                .Boolean("audit", "Run Revit audit (slower).", defaultValue: false)
                .Boolean("activate", "Open in the UI as active (false: background).", defaultValue: true)
                .String("worksets", "Workshared: worksets to open.", enumValues: new[] { "last_viewed", "open_all", "close_all" }, defaultValue: "last_viewed"),
            TimeoutSeconds: 600,
            Prepare: PrepareDocOpen,
            WatchDialogs: true),

        new BridgeToolDefinition(
            BridgeToolNames.DocClose,
            ToolPermission.Write,
            "Close an open sandbox copy (else SANDBOX_VIOLATION) in Revit pid WITHOUT saving (unsaved changes are discarded; to keep them call doc_save first). Revit cannot close the active document through the API: " +
            "if the target is the active document, pass activate_other=true to first switch to another ALREADY-open document (activate_document names which), " +
            "otherwise you get CONFLICT with guidance. When no other one has a file, a Revit that the gateway launched gets an empty helper project instead (with unsaved changes only when save=false is passed); in the user's own Revit it stays open. " +
            "Identify the document by path or title (doc_list_open); default is the active document. save=true is rejected (VALIDATION_FAILED)." + Requires,
            s => s
                .String("path", "Full path of the open document to close.")
                .String("title", "Title of the open document to close (doc_list_open).")
                .String("document", "Title or full path (alternative to path/title).")
                .Boolean("activate_other", "If the target is the active document, first make another already-open document (saved to a local file) active.", defaultValue: false)
                .String("activate_document", "With activate_other: title or path of the already-open document to make active (falls back to any other qualifying one).")
                .Boolean("save", "Never true: documents are closed without saving. An explicit false also closes the last model with its unsaved changes."),
            TimeoutSeconds: 120,
            Prepare: PrepareDocClose,
            SandboxDocument: true),

        new BridgeToolDefinition(
            BridgeToolNames.DocSave,
            ToolPermission.Write,
            "Save a sandbox copy in place, or as a new file (save_as). Never writes an original (SANDBOX_VIOLATION) or another existing file (CONFLICT).",
            s => s
                .String("document", EditDocArg)
                .String("save_as", "Absolute path of a new .rvt in the sandbox."),
            TimeoutSeconds: 600,
            Prepare: EditToolSupport.PrepareSave,
            WatchDialogs: true,
            SandboxDocument: true),

        new BridgeToolDefinition(
            BridgeToolNames.DocExport,
            ToolPermission.Read,
            "Export views and sheets to PDF or DWG, or a sandbox copy to IFC, as new files in the run folder. The model is not changed. Returns the paths.",
            s => s
                .String("document", EditDocArg)
                .String("format", "pdf and dwg need views.", required: true, enumValues: EditVocabulary.ExportFormats)
                .StringArray("views", "Sheet numbers, view names or ids; ifc: one 3D view as filter.")
                .String("name", "File name without extension.")
                .Boolean("combine", "pdf: one file.", defaultValue: true)
                .String("setup", "dwg: export setup name; ifc: version, e.g. IFC4RV.")
                .String("folder", "In runs or captures (default: the run's evidence)."),
            TimeoutSeconds: 900,
            Prepare: EditToolSupport.PrepareExport,
            WatchDialogs: true,
            SandboxWhen: EditToolSupport.IsIfc),

        new BridgeToolDefinition(
            BridgeToolNames.ModelListCategories,
            ToolPermission.Read,
            "List the categories of a model: name (localized), id, builtin (OST_* name, use it in model_query_elements), type (model/annotation/...), schedulable, subcategory_count. Sorted by name." + Requires,
            s => s
                .String("document", DocArg)
                .String("name_contains", "Case-insensitive filter on the category name.")
                .String("type", "Filter by category type.", enumValues: new[] { "model", "annotation", "analyticalmodel", "internal" })
                .Integer("limit", LimitText, defaultValue: 100, minimum: 1, maximum: 1000)),

        new BridgeToolDefinition(
            BridgeToolNames.ModelQueryElements,
            ToolPermission.Read,
            "Query elements by category and/or class with filters (parameter or BuiltInParameter name, of the element or its type). " +
            "Fields: use display_number in unit_id (value is raw feet, display is rounded). Quantities: totals and group_by give sum, min, max and count " +
            "over ALL matches, not the page, in project and metric units; elements without a value are counted apart. Many: format table.",
            s => s
                .String("document", EditDocArg)
                .String("category", "OST_ name (OST_Levels) or display name.")
                .String("class", "API class (Wall, Level...).")
                .Raw("filters", new JsonObject
                {
                    ["type"] = "array",
                    ["description"] = "All must match. Name @source: origin of sizes; exists false: elements without.",
                    ["items"] = new JsonObject
                    {
                        ["type"] = "object",
                        ["properties"] = new JsonObject
                        {
                            ["name"] = new JsonObject { ["type"] = "string" },
                            ["op"] = new JsonObject
                            {
                                ["type"] = "string",
                                ["enum"] = new JsonArray("equals", "not_equals", "contains", "gt", "gte", "lt", "lte", "exists"),
                            },
                            ["value"] = new JsonObject { ["description"] = "Text, number in project units, or \"300 mm\"." },
                            ["units"] = new JsonObject { ["type"] = "string", ["description"] = "Unit of value, e.g. mm." },
                        },
                        ["required"] = new JsonArray("name"),
                    },
                })
                .StringArray("fields", "Parameters ([Name, Elevation]) or @API members (@GetBoxCenter, @*).")
                .String("format", "Short rows, metric, or as in Length [m].", enumValues: new[] { "table" })
                .StringArray("group_by", "Parameters, @members, type, level, category, system.")
                .StringArray("totals", "Numeric parameters or @members. Alone they list no elements unless you pass limit.")
                .Integer("view_id", "Only visible in this view.")
                .Boolean("include_types", "Include element types.", defaultValue: false)
                .Integer("offset", "Skip (paging).", defaultValue: 0, minimum: 0)
                .Integer("limit", LimitText, defaultValue: 100, minimum: 1, maximum: 1000),
            TimeoutSeconds: 180),

        new BridgeToolDefinition(
            BridgeToolNames.ModelGetElement,
            ToolPermission.Read,
            "Read one element: name, category, class, type, level, workset, location, bounding box (feet) and all parameters.",
            s => s
                .String("document", EditDocArg)
                .Integer("id", "Element id.")
                .String("unique_id", "Or its UniqueId.")
                .Boolean("include_type_parameters", "Add the parameters of its type.", defaultValue: false)),

        new BridgeToolDefinition(
            BridgeToolNames.ModelListViews,
            ToolPermission.Read,
            "List the views of a model (id, name, kind, view_type, level, sheet_number, is_active). Templates are excluded unless include_templates=true. Use the id with view_activate or schedule_read." + Requires,
            s => s
                .String("document", DocArg)
                .String("type", "View kind filter.", enumValues: new[] { "floor_plan", "ceiling_plan", "structural_plan", "area_plan", "section", "detail", "elevation", "3d", "schedule", "sheet", "legend", "drafting", "walkthrough", "rendering", "report" })
                .String("name_contains", "Case-insensitive filter on the view name.")
                .Boolean("include_templates", "Include view templates.", defaultValue: false)
                .Integer("limit", LimitText, defaultValue: 100, minimum: 1, maximum: 1000)),

        new BridgeToolDefinition(
            BridgeToolNames.ModelGetWarnings,
            ToolPermission.Read,
            "List the model's Revit warnings (Manage > Warnings): description, severity, failing and additional element ids.",
            s => s
                .String("document", EditDocArg)
                .Integer("limit", LimitText, defaultValue: 100, minimum: 1, maximum: 1000)),

        new BridgeToolDefinition(
            BridgeToolNames.ModelSetValues,
            ToolPermission.Write,
            "Change parameters, name, type or Pinned of elements in a sandbox copy (else SANDBOX_VIOLATION). All or nothing: an error rolls everything back and lists each bad value with the valid ones. Returns before/after.",
            s => s
                .String("document", EditDocArg)
                .Raw("changes", EditToolSupport.ChangesSchema(), required: true),
            TimeoutSeconds: 180,
            Prepare: EditToolSupport.PrepareSetValues,
            SandboxDocument: true),

        new BridgeToolDefinition(
            BridgeToolNames.ModelCreateElements,
            ToolPermission.Write,
            "Create elements in a sandbox copy (else SANDBOX_VIOLATION), all or nothing. Returns the new ids, notes on defaults it chose and what 'differs' there. " +
            "Needs per kind: wall, pipe, duct, cable_tray, conduit: points (a route; MEP segments get elbows and transitions); level: elevation; grid: 2 points; family_instance: type, 1 point; " +
            "view: view_type; sheet: nothing; viewport: sheet, view; tag: view, element; text: view, text, 1 point; " +
            "floor, ceiling, ground, roof: points (outline); stair: 2 points, top_level (made last); material: name; layered_type (of walls, floors, roofs, ceilings): name, type to copy, layers (none = its own); family (loads one found by family_search): path; " +
            "family_type (of any family or system family): name, type to copy, set with its lengths in units; solid (an object of simple shapes, when no family fits): parts, 1 point; " +
            "fitting (elbow, tee, cross, transition, union, takeoff where ends meet, on runs and equipment): element (type); inline_part (valve, damper): type, element, 1 point; " +
            "insulation: element, thickness; cap (open ends): element; mep_type (pipe or duct type with its fittings): name, type to copy, routing. connections = fittings, open ends. " +
            "sleeve (where runs go through hosts), hanger (along runs, up to the slab; type stand-in: no family): type, rule, element or category; rows: what was placed or why not. " +
            "opening: 1 point, sizes (element = host), or for, rule; shaft: level, top_level; dimension (rows = what Revit measures): view, refs, 1 point; room, space: 1 point or all; " +
            "room_separation (lines for open plans): points; railing: points (path) or element (stair, ramp), type; " +
            "schedule (sheet, points: its top left corner; rows: count): category, fields; " +
            "circuit (sockets, lights, equipment on a board): element, panel; distribution_system (of a board): volts.",
            s => s
                .String("document", EditDocArg)
                .Units("points, elevation and other lengths")
                .Raw("items", EditToolSupport.ItemsSchema(), required: true),
            TimeoutSeconds: 300,
            Prepare: EditToolSupport.PrepareCreate,
            SandboxDocument: true),

        new BridgeToolDefinition(
            BridgeToolNames.ModelTransformElements,
            ToolPermission.Write,
            "Move, copy, rotate, flip or delete elements, or attach walls to a roof or floor (Revit 2026+), in a sandbox copy (else SANDBOX_VIOLATION), all or nothing. " +
            "Returns new ids and locations; delete counts what Revit deleted along.",
            s => s
                .String("document", EditDocArg)
                .String("action", "move, copy need vector, rotate angle, attach_* target. flip_*: doors, windows (walls: facing).", required: true, enumValues: EditVocabulary.TransformActions)
                .Raw("ids", EditToolSupport.IdsSchema("Element ids."), required: true)
                .Raw("vector", EditToolSupport.NumbersSchema("[dx,dy,dz]"))
                .Number("angle", "Degrees, counter-clockwise from above.")
                .Raw("center", EditToolSupport.NumbersSchema("[x,y] to rotate all around; default: each around itself."))
                .Integer("target", "Roof, floor, ceiling or wall; detach: default all.")
                .Units("vector and center"),
            TimeoutSeconds: 180,
            Prepare: EditToolSupport.PrepareTransform,
            SandboxDocument: true),

        new BridgeToolDefinition(
            BridgeToolNames.ProjectSetPosition,
            ToolPermission.Write,
            "Set True North or the shared coordinates of the project base point in a sandbox copy (else SANDBOX_VIOLATION); without values it only reads them. " +
            "Returns before/after. A plan turns only when its Orientation is True North (model_set_values).",
            s => s
                .String("document", EditDocArg)
                .Number("true_north_angle", "Angle to True North, degrees, as Revit shows it.")
                .Number("east_west", "E/W.")
                .Number("north_south", "N/S.")
                .Number("elevation", "Elev.")
                .Units("E/W, N/S, Elev"),
            TimeoutSeconds: 120,
            Prepare: EditToolSupport.PreparePosition,
            SandboxDocument: true),

        new BridgeToolDefinition(
            BridgeToolNames.ModelCheck,
            ToolPermission.Read,
            ModelCheckSupport.Description,
            ModelCheckSupport.Arguments,
            TimeoutSeconds: ModelCheckSupport.TimeoutSeconds,
            Prepare: ModelCheckSupport.Prepare,
            TellCopy: ModelCheckSupport.AsksForASwing),

        new BridgeToolDefinition(
            BridgeToolNames.ScheduleListSchedulableCategories,
            ToolPermission.Read,
            "List the categories Revit can build a schedule for (ViewSchedule.GetValidCategoriesForSchedule). Pass category to check one: " +
            "check.schedulable=false means Revit cannot schedule it (read its elements with model_query_elements instead); otherwise create one with schedule_create." + Requires,
            s => s
                .String("document", DocArg)
                .String("category", "Category to check (BuiltInCategory name or display name).")
                .String("name_contains", "Case-insensitive filter on the category name.")
                .Integer("limit", LimitText, defaultValue: 100, minimum: 1, maximum: 1000)),

        new BridgeToolDefinition(
            BridgeToolNames.ScheduleRead,
            ToolPermission.Read,
            "Read a schedule view as text exactly as Revit displays it: fields (name, heading, hidden), header (title rows) and body. " +
            "body.rows holds data rows only; the heading rows (grouped headers, column headings, the blank row under them) are in body.header_cells, counted by body.header_rows. " +
            "body.data_rows counts all rows below the headings, including grouping header/footer, blank and grand-total rows: it equals the element count only for an itemized schedule without those. " +
            "offset skips data rows, limit caps the page; truncated=true means more rows follow. Identify the schedule by view_id or exact name (model_query_elements class ViewSchedule)." + Requires,
            s => s
                .String("document", DocArg)
                .Integer("view_id", "Schedule view id.")
                .String("name", "Exact schedule name (case-insensitive).")
                .Integer("offset", "Data rows to skip (paging).", defaultValue: 0, minimum: 0)
                .Integer("limit", "Maximum data rows (default 100, max 1000).", defaultValue: 100, minimum: 1, maximum: 1000),
            TimeoutSeconds: 120),

        new BridgeToolDefinition(
            BridgeToolNames.ScheduleCreate,
            ToolPermission.Write,
            "Create a schedule view in a sandbox copy (else SANDBOX_VIOLATION) in one transaction; any error rolls it back. " +
            "Unknown field: VALIDATION_FAILED listing up to 30 valid names. Schedule name in use: CONFLICT. " +
            "Returns view_id, name, category, fields, sort, activated; read rows with schedule_read." + Requires,
            s => s
                .String("document", "Open document (title or path); default: active.")
                .String("category", "OST_* or display name; must be schedulable.", required: true)
                .StringArray("fields", "Field names (case-insensitive), in column order.", required: true)
                .StringArray("sort_by", "Fields to sort by, in order; each must be in fields.")
                .Boolean("sort_descending", "Sort descending.", defaultValue: false)
                .String("name", "Schedule name.")
                .Boolean("activate", "Make it the active view (active document only).", defaultValue: true),
            TimeoutSeconds: 120,
            Prepare: PrepareScheduleCreate,
            SandboxDocument: true),

        new BridgeToolDefinition(
            BridgeToolNames.RibbonListItems,
            ToolPermission.Read,
            "List the Revit ribbon as the user sees it, INCLUDING third-party add-in tabs: tabs (id, title, visible, contextual, item_count) and flattened items " +
            "(tab, panel, id, text, tooltip, kind, enabled, visible, command_id, postable). Pass an item's command_id to command_post to run it without clicking. " +
            "Hidden tabs/items are skipped unless include_hidden=true; filter with tab, panel, text_contains, postable_only." + Requires,
            s => s
                .String("tab", "Tab title or id (substring, case-insensitive).")
                .String("panel", "Panel title or id (substring).")
                .String("text_contains", "Substring of item text, id or tooltip.")
                .Boolean("include_hidden", "Include invisible tabs and items.", defaultValue: false)
                .Boolean("postable_only", "Only items with a postable command_id.", defaultValue: false)
                .Integer("offset", "Skip this many items (paging).", defaultValue: 0, minimum: 0)
                .Integer("limit", LimitText, defaultValue: 100, minimum: 1, maximum: 1000)),

        new BridgeToolDefinition(
            BridgeToolNames.CommandListPostable,
            ToolPermission.Read,
            "List Revit's PostableCommand names (built-in commands command_post can run, e.g. Wall, CloseInactiveViews, ScheduleOrQuantities). Works even while Revit is busy." + Requires,
            s => s
                .String("name_contains", "Case-insensitive filter on the command name.")
                .Integer("limit", LimitText, defaultValue: 100, minimum: 1, maximum: 1000)),

        new BridgeToolDefinition(
            BridgeToolNames.CommandPost,
            ToolPermission.Interact,
            "Post a Revit command, as if the user clicked it: a PostableCommand name (command_list_postable) or a ribbon command_id (ribbon_list_items, e.g. ID_OBJECTS_WALL or an add-in's CustomCtrl_%...). " +
            "Returns {posted:true, command_id, revit_activated} immediately; the command itself runs AFTER this call returns, when Revit is idle, and may open dialogs or wait for clicks. " +
            "Revit's main window is brought to the foreground (a posted command does not start while Revit sits idle behind other windows). " +
            "You must observe the UI next (ui_wait / ui_snapshot, revit_list_dialogs, dialog_list_events) to see what happened. CONFLICT if Revit cannot post it now." + Requires,
            s => s.String("command", "PostableCommand name or command id string.", required: true),
            SandboxDocument: true,
            Prepare: PrepareCommandPost,
            After: AfterCommandPost),

        new BridgeToolDefinition(
            BridgeToolNames.ViewActivate,
            ToolPermission.Interact,
            "Make a view, sheet or schedule the active view (view_id or name). Find views with model_query_elements (class View3D, ViewPlan, ViewSheet...).",
            s => s
                .String("document", "Must be the active document.")
                .Raw("view_id", new JsonObject { ["type"] = "integer" })
                .String("name", "Or its name or sheet number.")
                .String("type", "If a name is not unique: floor_plan, 3d, schedule, sheet...")),

        new BridgeToolDefinition(
            BridgeToolNames.ViewExportImage,
            ToolPermission.Read,
            ViewExportImageSupport.Description,
            ViewExportImageSupport.Arguments,
            TimeoutSeconds: 180,
            Prepare: ViewExportImageSupport.Prepare,
            After: ViewExportImageSupport.After,
            Picture: ViewExportImageSupport.Picture,
            SandboxWhen: ViewExportImageSupport.IsLook),

        new BridgeToolDefinition(
            BridgeToolNames.ViewChange,
            ToolPermission.Write,
            EditToolSupport.ViewChangeDescription,
            s => s
                .String("document", EditDocArg)
                .Raw("changes", EditToolSupport.ViewChangesSchema(), required: true)
                .String("units", "For lengths.", enumValues: EditVocabulary.LengthUnits),
            TimeoutSeconds: 180,
            Prepare: EditToolSupport.PrepareViewChange,
            SandboxDocument: true),

        new BridgeToolDefinition(
            BridgeToolNames.SelectionGet,
            ToolPermission.Read,
            "Return the elements currently selected in the active document (id, unique_id, name, category, class) and the total count." + Requires,
            s => s.Integer("limit", LimitText, defaultValue: 100, minimum: 1, maximum: 1000)),

        new BridgeToolDefinition(
            BridgeToolNames.SelectionSet,
            ToolPermission.Interact,
            "Replace the selection in the active document with the given element ids ([] clears it). NOT_FOUND (selection unchanged) if any id does not exist. The model is not modified." + Requires,
            s => s.Raw("ids", new JsonObject
            {
                ["type"] = "array",
                ["description"] = "Element ids to select.",
                ["items"] = new JsonObject { ["type"] = "integer" },
            }, required: true)),

        new BridgeToolDefinition(
            BridgeToolNames.DialogListEvents,
            ToolPermission.Read,
            "Recent dialogs Revit announced through its DialogBoxShowing event (time, dialog_id, kind, message, during_tool), oldest first; seq numbers allow polling with after_seq. " +
            "answered: the button the Bridge pressed itself, on a known harmless dialog of its own edit only. Works while Revit is busy. The API does not expose buttons: use revit_list_dialogs / ui_snapshot to inspect and revit_handle_dialog to answer." + Requires,
            s => s
                .Integer("after_seq", "Only events with seq greater than this (use last_seq from the previous call).", defaultValue: 0, minimum: 0)
                .Integer("limit", "Maximum events (default 50, max 200).", defaultValue: 50, minimum: 1, maximum: 200),
            TimeoutSeconds: 20),
    };

    private static JsonObject PrepareDocOpen(ToolCall call, JsonObject args, BridgeToolServices services)
    {
        var path = call.RequireString("path");
        string full;
        try
        {
            full = Path.GetFullPath(path);
        }
        catch (Exception ex) when (ex is ArgumentException or NotSupportedException or PathTooLongException)
        {
            throw GatewayException.Validation($"'path' is not a valid file path: {path}");
        }

        if (!Path.IsPathRooted(path))
        {
            throw GatewayException.Validation("'path' must be an absolute path (inside the sandbox runs folder).");
        }

        services.Policy.EnsureInSandbox(full, services.Paths, "Model");

        // A sandbox copy of a workshared model must not stay tied to the real central file (sync would write to it).
        if (services.Policy.CopiesOnly && !call.GetBool("detach_from_central", true))
        {
            throw new GatewayException(
                Contracts.Protocol.GatewayErrorCodes.SandboxViolation,
                "detach_from_central:false is refused while sandbox enforcement is on: a sandbox copy stays detached from its central model, so nothing can be synchronized to the real central file. Omit it (default true).");
        }

        args["path"] = full;
        return args;
    }

    /// <summary>Argument checks that need no Revit (the Bridge repeats them and matches the field names).</summary>
    private static JsonObject PrepareScheduleCreate(ToolCall call, JsonObject args, BridgeToolServices services)
    {
        call.RequireString("category");
        var fields = FieldNames(call, "fields");
        if (fields.Count == 0)
        {
            throw GatewayException.Validation("'fields' must list at least one field name of the category.");
        }

        if (fields.GroupBy(f => f, StringComparer.OrdinalIgnoreCase).FirstOrDefault(g => g.Count() > 1) is { } repeated)
        {
            throw GatewayException.Validation($"Field '{repeated.Key}' is listed twice in 'fields'.");
        }

        var sortBy = FieldNames(call, "sort_by");
        if (sortBy.FirstOrDefault(s => !fields.Contains(s, StringComparer.OrdinalIgnoreCase)) is { } missing)
        {
            throw GatewayException.Validation($"sort_by '{missing}' must also be listed in 'fields'.");
        }

        if (sortBy.GroupBy(s => s, StringComparer.OrdinalIgnoreCase).FirstOrDefault(g => g.Count() > 1) is { } twice)
        {
            throw GatewayException.Validation($"Field '{twice.Key}' is listed twice in 'sort_by'.");
        }

        call.GetBool("sort_descending");
        call.GetBool("activate", true);
        call.GetString("name");
        return args;
    }

    /// <summary>A string or an array of non-empty strings (trimmed); absent = empty.</summary>
    private static IReadOnlyList<string> FieldNames(ToolCall call, string name)
    {
        if (call.Raw(name) is not { } value)
        {
            return Array.Empty<string>();
        }

        var items = value.ValueKind == JsonValueKind.Array ? value.EnumerateArray().ToArray() : new[] { value };
        if (items.Any(i => i.ValueKind != JsonValueKind.String || string.IsNullOrWhiteSpace(i.GetString())))
        {
            throw GatewayException.Validation($"'{name}' must be an array of non-empty field names.");
        }

        return items.Select(i => i.GetString()!.Trim()).ToArray();
    }

    private static JsonObject PrepareCommandPost(ToolCall call, JsonObject args, BridgeToolServices services)
    {
        var reason = RevitAgent.Contracts.Bridge.CommandSafety.BlockReason(call.GetString("command"));
        if (reason is not null)
        {
            throw GatewayException.Denied(reason);
        }

        RevitAgent.Core.Policy.ScriptDoors.EnsureCommandAllowed(services.Policy, call.GetString("command"));
        args.Remove("document"); // not an argument of this tool: the active document is what the command works on, so that is the one to check
        args[RevitAgent.Contracts.Bridge.ScriptCommands.RefuseArgument] = services.Policy.Level == SafetyLevel.Safe; // the Bridge checks the id that Revit resolves
        return args;
    }

    /// <summary>
    /// A posted command runs from Revit's idle processing, which only turns over when a window message arrives: while its
    /// main window sits behind another application it can wait indefinitely (live findings 2026-11-25: New Schedule appeared
    /// only once Revit was activated; 2026-11-27: V/G opened only when a later UIA read touched Revit). So: wake Revit's
    /// message loop (WM_NULL, no side effect, works without focus), then try to bring the main window to the foreground and
    /// report whether that worked.
    /// </summary>
    private static JsonElement AfterCommandPost(int pid, JsonElement result)
    {
        var activated = StartPostedCommand(pid);
        if (JsonNode.Parse(result.GetRawText()) is not JsonObject obj)
        {
            return result;
        }

        obj["revit_activated"] = activated;
        if (!activated)
        {
            obj["activation_note"] = "Revit is not in the foreground; the gateway woke its message loop so the command can start. If nothing opens within a few seconds, a ui_snapshot of Revit (which also wakes it) or a ui_click on its status bar starts it.";
        }

        return JsonSerializer.SerializeToElement(obj);
    }

    /// <summary>Makes Revit start the command it was given, see <see cref="AfterCommandPost"/>. True when its main window came to the front.</summary>
    internal static bool StartPostedCommand(int pid)
    {
        bool activated = false;
        try
        {
            var main = RevitAgent.Core.Revit.Win32Windows.FindMainWindow(RevitAgent.Core.Revit.Win32Windows.TopLevelWindows(pid));
            if (main is not null)
            {
                RevitAgent.Core.Revit.Win32Windows.WakeMessageLoop(main.Hwnd);
            }

            activated = main is not null && RevitAgent.Core.Ui.InputSender.Activate(main.Hwnd, pid);
            if (main is not null && !activated)
            {
                RevitAgent.Core.Revit.Win32Windows.WakeMessageLoop(main.Hwnd, count: 2, spacingMs: 250);
            }
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            // Activation is best effort: the command is posted either way.
        }

        return activated;
    }

    private static JsonObject PrepareDocClose(ToolCall call, JsonObject args, BridgeToolServices services)
    {
        if (call.GetBool("save"))
        {
            throw GatewayException.Validation("doc_close never saves: pass save=false (or omit it). Changes are discarded; work on sandbox copies.");
        }

        var keys = new[] { call.GetString("path"), call.GetString("title"), call.GetString("document") }.Where(k => !string.IsNullOrWhiteSpace(k)).Distinct().ToArray();
        if (keys.Length > 1)
        {
            throw GatewayException.Validation("Pass only one of path, title or document to doc_close.");
        }

        args.Remove("save");
        args.Remove("path");
        args.Remove("title");
        args.Remove("document");
        if (keys.Length == 1)
        {
            args["document"] = keys[0];
        }

        args.Remove(RevitAgent.Contracts.Bridge.ClosePlan.HelperFolder); // both are no arguments of callers
        args.Remove(RevitAgent.Contracts.Bridge.ClosePlan.MayDiscard);
        if (call.Has("save"))
        {
            args[RevitAgent.Contracts.Bridge.ClosePlan.MayDiscard] = true; // save=false in so many words
        }

        // Also without activate_other: only then the refusal can say that it is the way out.
        if (services.Actions is { } actions && call.RequireInt("pid") is var pid && actions.IsRevit(pid) && !actions.IsRevitOfUser(pid))
        {
            args[RevitAgent.Contracts.Bridge.ClosePlan.HelperFolder] = EmptyProjects.Folder(services.Paths);
        }

        return args;
    }

    /// <summary>The forwarded argument object: everything except <c>pid</c>.</summary>
    internal static JsonObject ForwardedArgs(JsonElement arguments)
    {
        var obj = JsonNode.Parse(arguments.GetRawText()) as JsonObject ?? new JsonObject();
        obj.Remove("pid");
        return obj;
    }
}
