# RevitAgent Bridge v2 (in-Revit add-in)

The Bridge is the part of RevitAgent that runs **inside** Revit. It gives the gateway read access to
the Revit API (documents, elements, parameters, views, schedules, warnings, the ribbon), a few
user-level actions (post a command, activate a view, set the selection, open/close sandbox copies)
and general edits of a sandbox copy (set values, create, transform, project position, save, export).
It never changes Revit's own behaviour: failure processing, and the answer to a known harmless dialog,
only inside its own transactions (Revit's save reminder: while any call runs). Every other `DialogBoxShowing` is only **recorded**. (Saves outside the sandbox and every
synchronize are cancelled in a Revit the gateway launched, see `SaveGuardEvents`.)

## Components

| Path | What |
| --- | --- |
| `src/RevitAgent.Bridge/` | The add-in (`RevitAgent.Bridge.BridgeApplication`, `IExternalApplication`). |
| `src/RevitAgent.Contracts/Bridge/BridgeWire.cs`, `BridgePipeNames.cs` | Shared constants (AddInId, pipe names, tool names). Pure BCL. |
| `src/RevitAgent.Contracts/Bridge/Wire/` | Dependency-free JSON reader/writer, framing and the pipe server core (BUSY guard, timeouts). Compiled into Contracts (tests) **and linked as source** into the Bridge. |
| `src/RevitAgent.Core/Bridge/` | Host side: `BridgeClient`, `BridgeToolCatalog` (table of forwarded tools), `bridge_status`. |
| `src/RevitAgent.Core/Install/` | Installer + `bridge_list_installs`, `bridge_install`, `bridge_uninstall`. |
| `scripts/build-bridge.ps1` | Builds every Revit year and checks the output folders. |

## Multi-version build

One source tree, one build per Revit year:

```powershell
dotnet build src/RevitAgent.Bridge/RevitAgent.Bridge.csproj -c Release -p:RevitVersion=2022
powershell -File scripts\build-bridge.ps1                 # all years, Release
powershell -File scripts\build-bridge.ps1 -Years 2024 -Configuration Debug
```

| Year | TFM | Revit API package (Nice3point, reference-only) |
| --- | --- | --- |
| 2022 | net48 | 2022.1.80 |
| 2023 | net48 | 2023.1.90 |
| 2024 | net48 | 2024.3.60 |
| 2025 | net8.0-windows | 2025.0.2 (GA, see below) |
| 2026 | net8.0-windows | 2026.0.4 (GA) |

* Output: `src/RevitAgent.Bridge/bin/<Configuration>/R<yy>/RevitAgent.Bridge.dll` (+ `.pdb`) **and nothing
  else**; intermediate files live in `obj/R<yy>/`. `dotnet build RevitAgent.slnx` builds 2024 only.
* Symbols: `REVIT<year>` and `REVIT2023_OR_GREATER` … `REVIT2026_OR_GREATER`. API differences are
  isolated in `Tools/RevitCompat.cs` (`ElementId.Value` vs `IntegerValue`, `new ElementId(long)`) and
  `ParameterReader` (`GetGroupTypeId` 2024+).
* .NET Framework ignores versions of the (not strong-named) Revit assemblies; .NET 8 refuses a reference
  to a *higher* version than the loaded one, so 2025/2026 compile against the first release packages
  and therefore load on every update of that year.
* **Zero third-party DLLs**: the Bridge references only the BCL and the Revit API (compile time). It does
  not reference Contracts or System.Text.Json; other add-ins in the same Revit ship their own versions and
  conflicts break loading. The wire code is linked as source instead.

## Runtime

* `OnStartup` (fast, never throws, always returns `Succeeded`): creates one `ExternalEvent`, subscribes
  `DialogBoxShowing` (recorded; answered only as described under [Tools that change the model](#tools-that-change-the-model)), and starts the pipe server
  `\\.\pipe\revitagent-bridge-<pid>`: explicit DACL, current user full control, network logons denied
  (`PipeSecurity` on net48, `NamedPipeServerStreamAcl.Create` on net8).
* Wire format: 4-byte little-endian length + UTF-8 JSON. Request `{id, tool, args, timeout_sec}` →
  response `{id, ok, result}` or `{id, ok:false, error:{code, message, details?}}`; codes are
  `GatewayErrorCodes`.
* Several connections and several requests per connection are accepted. **Immediate** tools (`ping`,
  `dialog_list_events`, `command_list_postable`, `window_tree`) run on the pipe thread and answer even while Revit is
  busy (`window_tree` waits at most two seconds for Revit's thread). **Revit** tools run one at a time on the UI thread through the ExternalEvent; a second Revit call
  while one is in flight gets `BUSY` immediately (with `running_tool`, `running_sec`). The gateway waits and
  asks again for up to 15 s, because the caller of the running one may have left.
* A caller that cancels or disconnects is noticed within half a second (`PeekNamedPipe`): a call that Revit has not started yet is cancelled and
  never runs. One that has started runs to its end. The gateway does not leave it to that: before it gives a call up, it sends the internal
  request `cancel` with the `id` on a second connection. The answer `{cancelled, started}` says for sure whether the call can still run. It does
  the same when the owner takes a right back while the call waits (ADR-007, decision 6). A Bridge from before `cancel` (RevitAgent was updated
  while Revit runs) answers `NOT_FOUND`: the gateway then waits for the real answer, because the call may have begun and runs in any case.
* A modal dialog keeps Revit from starting any call. When one and the same dialog stands in the way of a waiting call for
  10 s without a break, the call is cancelled and never runs: `MODAL_BLOCKED` with `details.started=false` and the title of
  the dialog (`ModalDialogs`: Revit's main window is disabled; a window with a progress bar does not count). The Bridge does
  not see the progress bar of a WPF window. So the gateway looks for one with UI Automation when a call comes back, and
  sends the call again within the time of the tool. After that time the answer is `TIMEOUT` with `details.started=false`.
* Timeouts never block the UI thread. If Revit has not *started* the call when `timeout_sec` elapses
  (running command), the call is cancelled and never runs: `TIMEOUT` with
  `details.started=false`. If it started, `TIMEOUT` says it "may still be running" and further calls get
  `BUSY` until it ends.
* The SynchronizationContext is cleared while a tool runs; results are serialized on the UI thread.
* Log: `%LOCALAPPDATA%\RevitAgent\logs\bridge-<pid>.log` (or `REVITAGENT_HOME\logs`), 2 MB then rotated
  to `.1.log`, lines clipped to 2 KB (payloads are never logged in full), logs older than 14 days deleted.

## Tools

Every gateway tool below takes a required `pid` and forwards to the Bridge tool of the same name.
Permissions: Read unless noted.

| Tool | Notes |
| --- | --- |
| `doc_info` | title, path ("" when unsaved), workshared/modifiable/modified, active view, project info, units, Revit version/build. `opened_from`: for a copy doc_open detached from central (no path until saved), the file it was opened from. |
| `doc_list_open` | title, path, active, linked, family, workshared, detached, modified. |
| `doc_open` (Write) | `path` must be inside the sandbox (Host calls `GatewayPolicy.EnsureInSandbox` before forwarding). `detach_from_central` default true (workshared only), `audit` false, `activate` true, `worksets`. Returns `opened, title, path, is_active, saved_in_version, upgraded, elapsed_ms, dialogs_during_open`. |
| `doc_close` (Write) | `path` / `title` / `document`, default active. Never saves; `save:true` → VALIDATION_FAILED. The API cannot close the active document: with `activate_other` another open document that has a file becomes active first. When there is none (the last model, or only a "Project1" that was never saved beside it), a Revit that the gateway launched gets an empty helper project (`Contracts/Bridge/ClosePlan.cs`; file in `runs\helper`, metric, no template), which closes by itself when `doc_open` has made the next model active. The last model with unsaved changes closes this way only with an explicit `save: false`. In a Revit of the user, and without `activate_other`: CONFLICT that says what to do. The helper file carries a fixed old time stamp; once somebody saves in it, it is neither used as the empty one nor deleted. |
| `doc_new` (Write) | Not a Bridge tool of its own: the gateway tool (`Core/Sandbox/Tools/DocNewTool.cs`) calls the internal Bridge tool `doc_new` twice, first only for the template (default: `Application.DefaultProjectTemplate`; a wrong one is refused with the file names of at most 40 that are there, before a run is made; subfolders are searched only in a folder `Templates`), then to make and save the file, and then `doc_open`. Refused: anything but .rte, workshared files, files of a newer Revit. |
| `doc_save` (Write) | in place, or `save_as` a **new** `.rvt`/`.rfa` in the sandbox (existing file → CONFLICT). The empty helper project of `doc_close` is saved only with `save_as` (else CONFLICT). No unsaved changes and no `save_as` → `saved: false`. A detached copy without a file is written next to the file it was opened from. Returns `saved, path, title, bytes, save_as, is_modified, elapsed_ms`. |
| `doc_export` | `format` pdf / dwg / ifc, `views` (sheet numbers, names, ids), `name`, `combine` (pdf), `setup` (DWG or PDF setup of the model; IFC version), `folder` (default: the run's `evidence\exports`). Written to a temporary folder first, then moved: an existing file is never replaced (CONFLICT). A picture next to a DWG has the same name in every export of the model: one with the same bytes is shared, another one is a CONFLICT too. In a deep folder names are shorter: `name` is cut first, number and name of the sheet stay. Each file of the answer has `path`, `bytes` and, when it shows one sheet or view, `view`. IFC runs in a transaction that is rolled back, so it takes a sandbox copy (`SandboxWhen`). Read permission: the model does not change. |
| `model_list_categories` | name, id, `builtin` (OST_*), type, schedulable. |
| `model_query_elements` | `category` (OST_* or display name) and/or `class`; `filters` `[{name, op, value, units}]` (`equals, not_equals, contains, gt, gte, lt, lte, exists`; `exists` with the value false: elements that have no value; numbers in the project's unit or in the one named); `fields` → `{value, display, storage, display_number, unit, unit_id, metric, metric_unit, yes_no, has_value, from}`; entries starting with `@` are read-only member paths → `{value, type}` (see [Member paths](#member-paths), ADR-008); `group_by` and `totals` → `summary` over all matches (see [Groups and totals](#groups-and-totals)); `format` `table` → `columns`, `rows`, `errors` instead of `elements` (`QueryTable.cs` in Contracts); `view_id`, `include_types`, `offset`, `limit` (100/1000); returns `total`, `notes`. |
| `model_get_element` | by `id` or `unique_id`; all parameters (storage, value, display, read_only, builtin, group, shared_guid), type, level, workset, location, bounding box. |
| `model_set_values` (Write) | `changes: [{ids, set: {key: value}}]`; a key is `Type`, `Name`, `Pinned`, a parameter's display name or a `BuiltInParameter` name. Numbers are in the project's display unit, texts may carry a unit; when a length, area, volume or angle came without one, `notes`, or the message of the error, says once how it was read (`1300 read as 1300 m, the project unit; ...`, `Contracts/Bridge/BareNumbers.cs`; also for `set` of `model_create_elements` without `units`). Choices, levels, materials... by the text Revit shows or by id. `Visual Style` of a view goes through `View.DisplayStyle` with the words of Revit's interface (`EditVocabulary.VisualStyles`). Returns `before` / `after` per value as Revit shows it; a number that the project's rounding hides follows in a metric unit: `1 (780 mm)` (`Contracts/Bridge/ExactNumber.cs`). An entry may carry `source` (see below), with or without `set`. |
| `model_create_elements` (Write) | `items: [{kind, ...}]`, kinds in `EditVocabulary.CreateKinds`: wall (a route, or with points of different z the corners of one face, read by `Contracts/Bridge/WallOutline.cs`), pipe, duct, cable_tray, conduit (routes with elbows, transitions where `sizes` change, a `slope` in percent, ends joined to `element`), fitting (joins ends that meet: elbow, tee, cross, transition, union, takeoff or directly), inline_part, insulation, cap (which type of a family that is named alone: `Contracts/Bridge/Mep/TypeChoice.cs`), mep_type (a pipe or duct type with its routing preferences), level, grid, family_instance, view, sheet, viewport, tag, text, floor, ceiling, ground, roof, stair, material, layered_type, family, family_type (a copy of a type of a loaded family or of a railing type), solid (one DirectShape of up to 200 simple shapes, read by `Contracts/Bridge/SolidPart.cs` on both sides), sleeve and hanger (they find their places along runs by a rule: the arithmetic is in `Contracts/Bridge/AlongRuns`, `Tools/FamilyPlacer.cs` tries the parameters of the family on a probe that is undone and moves every instance until its measured body is right; `rows` has one row per place), opening, dimension, room and space (what is arithmetic is in `Contracts/Bridge/ShopDrawing`: `OpeningPlan` sizes and joins the holes around runs, `OpeningCheck` measures a finished hole on the faces of its host, `DimensionPlan` orders the chain and compares it with the coordinates, `RoomGaps` names the gap in the walls of a refused room; `Tools/HoleCutter.cs` cuts and takes away what is not as asked, `Tools/DimensionReferences.cs` finds the references of Revit), room_separation (`Tools/CreateRoomLineKind.cs`, drawn in a plan of the level; new walls and lines are committed before the rooms that follow them in the call, `RoomSteps`, inside the one group that is undone as a whole) railing (`Tools/CreateRailingKind.cs`; the path is checked by `RailingPath`) and schedule (`Tools/CreateScheduleKind.cs`, read by `Contracts/Bridge/Views/ScheduleSpec.cs`: columns, filters, groups, totals; `rows` has the number of elements and data rows, the first rows and the place on the sheet) and circuit (`Tools/CreateCircuitKind.cs`: `ElectricalSystem.Create`, `AddToCircuit` and `SelectPanel`; who can go on one circuit and what a distribution system feeds is decided before that by `Contracts/Bridge/Mep/CircuitRules.cs`, because Revit only says that a panel cannot be selected; `Tools/ElectricReader.cs` reads the connectors, also for `model_check` and the fields `circuit` and `panel` of `model_query_elements`) and distribution_system (`Tools/CreateDistributionKind.cs`: `ElectricalSetting.AddVoltageType` and `AddDistributionSysType`; phases and wires follow from the voltages, `Contracts/Bridge/Mep/DistributionSpec.cs`). `set` writes values of the new elements. `notes` tell every default the tool chose, every joint it could not make and every argument it ignored. `element_items` names earlier items of the call by index. `connections` lists per item the fittings with the elements they join, pairs joined without a fitting, and the open ends with position, direction and size in the units of the call. Which fitting belongs where is decided without Revit in `Contracts/Bridge/Mep` (`MepJoints.Plan`); `MepJoiner` in the Bridge carries it out and reads the connections back. A joint that fails is tried again with the next fitting of the routing preferences: that rule goes to the front (`Tools/MepFront.cs`), stays there for the joints of the call that want the same fitting, because every change makes Revit compute all runs of the type again, and goes back to its place before the commit. Before each attempt the fitting is made once on long copies of the runs and undone; `Contracts/Bridge/Mep/MepFit.cs` then decides from what it takes whether the runs have room and which way round a one-sided tee goes (`toward`, the fall, the side from which a drain leads down by `Contracts/Bridge/Mep/MepDownstream.cs`, the flow of the system). A tee that Revit refuses because the runs do not meet square is made by `Tools/MepSkewTee.cs` on square copies, turned by whatever angle of its family turns the branch (found by measuring), and laid on the axes of the real runs by `Contracts/Bridge/Mep/MepSkew.cs`; the Bridge log has every way that was measured. A native error of Revit (SEHException) ends the call at that item; its stack trace, like that of every other unexpected error of an item, is in the Bridge log. `elements` has the id of every new element, the first 100 with category, name and type (`Contracts/Bridge/NewElements.cs`); above 2000 the answer is `truncated` and `notes` tell how to get the rest. A wall also takes `location_line` (the line that `points` follow, `EditVocabulary.LocationLines`), `flip`, `top_level` and `top_offset` (`Tools/WallPlacement.cs`); without `flip` the walls of the call and those that stand at the same height are laid out as a plan (`Tools/WallSides.cs`), and `Contracts/Bridge/Checks/WallPlan.cs` says for each wall on which side the outside is; a door or window in a wall `opens_to` and `hinge_at` (`Tools/DoorLeaf.cs`, `Contracts/Bridge/DoorSwing.cs`): the swing is read from the arcs of the plan symbol, and the row of the element has `facing`, `hand`, `opens_toward` and `hinge_at`. |
| `family_read` (internal, no gateway tool) | the loadable families of an open document, or of a model file opened in the background (detached, worksets closed, never saved, always closed); `export` + `folder` save families of that file as .rfa. Every family has its part type (`part`, name of the `PartType`); `values: true` adds the type parameters that are a length (mm), an angle (degrees) or yes/no, the maker's texts, the sizes in the lookup tables (`FamilySizeTableManager`) and, when instances are placed, their number, the connectors and the writable instance parameters with the values in use; `ids` limits it to these families. What needs no Revit is in `Contracts/Bridge/FamilyFacts.cs`. Used by `Core/Families/FamilyFiles.cs`, which only ever passes a copy inside the runs folder. |
| `window_tree` (internal, no gateway tool) | the elements of Revit's main window for `ui_snapshot`, `ui_find` and `id=` selectors: `Runtime/WindowTreeReader.cs` asks the WPF automation peers on Revit's own thread, in one go (`Contracts/Bridge/WindowTreeWire.cs` has the format). From outside, each property of each element is a message of its own, and Revit runs one round of idle work (2 to 4 ms with a model open) after each; a window is some thousand of them. `from` limits it to one element, which the gateway names by the last number of its runtime id, and `raw` gives the raw view; so a snapshot with a `ref` or a `selector` in the main window goes this way too. It reads only, uses no Revit API, takes no turn in the queue, never tells the value of a password field. Windows in it that are not WPF are named (`h`), and the gateway reads them with UI Automation. Without an answer (old Bridge, busy Revit) the gateway walks the window with UI Automation. Dialogs, readiness and safety checks never use it: they must work when Revit does not answer. |
| `model_transform_elements` (Write) | `action` move / copy / rotate / delete, `ids`, `vector`, `angle` (degrees), `center`; flip_facing / flip_hand: what the flip arrows of a door, a window or another family do (`flip_facing` of a wall changes its outer side; `Tools/WallTurn.cs` turns it about the middle of its body or core, measures both and names the inserts that turned along), with `flipped` read back; attach_top / attach_base / detach: walls to or from `target` (`Wall.AddAttachment`, Revit 2026 and later; VALIDATION_FAILED before); join / unjoin / cut_joined (`Tools/TransformJoins.cs`): geometry joins with `target`, or with all that is joined, and which of two joined elements cuts (`JoinGeometryUtils.SwitchJoinOrder`; which pairs: `Contracts/Bridge/Checks/JoinOrder.cs`), with `volume_before`, `volume_after`, `cuts` and `cut_by` read from the solids. Pinned elements → CONFLICT with the call that unpins them; elements Revit held back are named in `notes`; `delete` counts what went along by category. `new_ids` has every copy (`truncated` above 5000), `elements` the first 50 positions. |
| `view_change` (Write) | `changes: [{views, set, crop, annotation_crop, section_box, hide, show, datums, place}]` in one transaction (`Tools/ViewChangeTool.cs`; `Tools/ViewJob.cs` for one view, `Tools/ViewBoxes.cs` for boxes and reach). What needs no Revit is in `Contracts/Bridge/Views` and checked by the gateway too: `ViewChange` reads an entry, `ViewPlane` turns model points into the plane of the view and cuts grid lines at the crop, `ViewWords` has the short words for parameters. `set` goes through `ParameterWriter`, as in `model_set_values`. Locks of a view template and a scope box are checked before the change, because Revit takes some of these calls without an effect. Everything is read again after the commit (`read_back`). |
| `project_set_position` (Write) | `true_north_angle` (degrees, as Revit shows it), `east_west`, `north_south`, `elevation` of the project base point; without values it only reads. Checked against the base point after the change. |
| `model_list_views` | `type` (floor_plan, ceiling_plan, section, elevation, 3d, schedule, sheet, legend, drafting, …), `name_contains`, `include_templates`. |
| `model_get_warnings` | description, severity, failing/additional ids (read only, never resolved). |
| `model_check` | `checks` out of open_ends, joints, duplicates, clash, penetrations, hosts_levels, rules, lod. The decisions are plain C# in `Contracts/Bridge/Checks` (unit-tested), `Bridge/Tools/Checks` only reads Revit. Every loop asks `CheckClock`, because the main thread cannot be interrupted; links are read through `ModelSource` with their transform. `hosts_levels` also finds walls that are inside out (`Checks/OuterSideCheck.cs`): the plan of each storey is a net of wall lines, and `WallPlan` says which side of a wall is open. |
| `schedule_list_schedulable_categories` | `ViewSchedule.GetValidCategoriesForSchedule`; `category` → `check.schedulable` (false: read the elements with `model_query_elements`; true: `schedule_create`). |
| `schedule_read` | `view_id` or `name`; fields, header (title) rows and body as text (`GetCellText`). The body is split by `ScheduleHeader.CountHeaderRows` (shared source in Contracts): `header_rows` + `header_cells` (grouped-header rows, the column headings matched to the visible fields' `ColumnHeading`, the blank row under them; none when `ShowHeaders` is off), then `data_rows` / `rows` (everything below, including grouping and total rows). `limit` and `truncated` refer to data rows; `header_note` appears when headings are shown but no leading row matched them. |
| `schedule_create` (Write) | `category` (must pass `ViewSchedule.IsValidCategoryForSchedule`), `fields` (matched case-insensitively to `SchedulableField.GetName`; unknown → VALIDATION_FAILED listing up to 30), `sort_by` (each also in `fields`) + `sort_descending`, `name` (schedule name in use → CONFLICT), `activate` (default true, active document only; `UIDocument.ActiveView` after the commit). One transaction `RevitAgent: schedule_create`, rolled back on any error. Returns `view_id, name, category, fields[{name, heading}], sort[{field, descending}], activated`. Sandbox: see below. |
| `ribbon_list_items` | all tabs incl. third-party; items with `command_id` + `postable`. |
| `command_list_postable` | `PostableCommand` names. |
| `command_post` (Interact) | PostableCommand name or command id (`ID_…`, `CustomCtrl_%…`); returns immediately, the command runs afterwards. |
| `view_activate` (Interact) | by `view_id` or `name` (+`type`). |
| `view_export_image` | `ExportImage` of a view (`view_id`, `name`, active). With `ids` or `points` (sandbox copies only: `SandboxWhen`): `LookTool` makes a plan, section or 3D view inside a transaction that is always rolled back (if Revit refuses to export it uncommitted: committed inside a group that is rolled back) and compares "modified" and the number of views before and after. Directions, frame, plan cut and scale are plain C# in `Contracts/Bridge/Look`; the gateway finds the crop border in the PNG (`PictureFrame`) for `mm_per_pixel` and looks for the colour of the highlight. |
| `selection_get` / `selection_set` (Interact) | ids; `selection_set` is all-or-nothing. |
| `dialog_list_events` | DialogBoxShowing records (`seq, time, kind, dialog_id, message, during_tool`, `answered` when the Bridge pressed a button itself); poll with `after_seq`. |
| `bridge_status` | per Revit pid: pipe_present, reachable, ping (version, protocol, busy). No pid → every Revit. |

Adding a Bridge tool = one handler in `BridgeToolRegistry` (add-in) + one `BridgeToolDefinition` in
`BridgeToolCatalog` (name, permission, description, schema, timeout, optional Host-side `Prepare`).

### Tools that change the model

`model_*`, `project_set_position`: one transaction per call (`ModelEdit.Run`). Every bad item is collected (up to 10)
and any error rolls the whole call back. An `IFailuresPreprocessor` keeps Revit's failure dialogs away: warnings are
dismissed and returned as `warnings`, errors roll back with Revit's text and the ids of the elements. Results are read back after the commit.

**Asked, made, compared.** After the commit `Tools/ReadBack.cs` (new elements), `Tools/AskedValue.cs` (values of `set`) and
`Tools/TransformCheck.cs` (moved, turned, copied) read the elements again and `Contracts/Bridge/Comparison.cs` compares them with the call:
ends, heights, outline and area, slope, host, level, names. The commit is when Revit joins walls and cleans up, so a comparison before it
would miss that. `read_back` says "37 of 37 as asked" or "2 of 37 differ..."; the row of such an element has
`differs: [{what, asked, got, unit, off_by, because}]`, lengths in the `units` of the call. Smaller differences than 0.5 mm or 0.01 degrees do
not count. Neither does what a join takes from the location line of a wall or adds to it: up to the thickness of the joined wall, along the line, it is a note (`DesignLine.Ends`). Of a wall made from the corners of its face the whole outline is compared, by the edges of its solids in the plane of the wall (`Contracts/Bridge/Checks/OutlineMatch.cs`): a join drags such an outline along the wall while all its heights and its ends look right. A missing piece of an edge is a note only as far as the box of an opening or of a joined element reaches it. A value of `set` is remembered as it was stored (yes/no, whole number, element id, text: `Contracts/Bridge/StoredValue.cs`), never as the text Revit
shows right after writing: a placed family instance reads its old value until the model is regenerated. A value in `set` that moves an element (offset, elevation, level) takes the direction it moves in out of the comparison, up or square to
the host face, and nothing else. A property that an item gives and nothing uses is a difference too (`Contracts/Bridge/Checks/LeftOut.cs`), unless what it says is true of every new element that can tell (`Checks/Extras.cs`; `Tools/ExtraReader.cs` knows name, number, type, path, category, level, elevation, system, view, sheet, element, material, thickness and width): a handler that reads one and cannot use it calls `CreateItem.Leave`, not only `Notes.Add`. `also_changed` names elements nearby that the call did not name and that moved, changed their length or are gone, with `was` and
`now`. Each entry of `warnings` names the `items` that made its elements. Whatever fails here becomes a note: the change is made by then.

**Family instances.** `Tools/InstanceTurner.cs` turns by `rotation` until the measured heading of the x axis is the asked one, or refuses (`Contracts/Bridge/Checks/InstanceTurn.cs`).
`Tools/InstanceHost.cs` finds the wall, floor, ceiling or roof for a family made for a face or a host when `element` is missing (`FaceNear.cs`: within 100 mm, or in the wall), and turns a
family in a wall over when its body stands on the other side than its point. Of the families that are only based on a work plane
just sockets, switches and the like look for a wall; the others stay on their plane. Of those made for a face only these and lamps go on a wall by themselves
(`FaceNear.SeeksWall`); the rest lies on a level face in reach or on the plane of its level. `Tools/BeamJoins.cs` measures the body of a beam
beside its asked ends, because Revit can lengthen the body and leave the location line as it was; `join`: false disallows the join at both ends (`BeamEnds.cs`). `Tools/WallJoins.cs` does that for the ends of a route of walls, and always for a wall with an outline: after the commit of the call it allows the joins in a transaction group of their own, because Revit joins walls when it commits, measures the outlines joined so far again and rolls that group back when one moved, together with what the join did to the walls around. `Contracts/Bridge/Checks/OutlineJoins.cs` decides which walls are tried and in what order: none with an end in or at a wall whose middle line it does not lie on, because Revit can leave such an end alone at first and draw it there when that wall changes, and none after the time of the call is over. The note of the item gives the reason. A corner of beams alone may be as long as
the other beam is wide, and an end at a column or in another beam may be short by what that one holds back. `HostFaces.cs` reads the faces of a
host once per item, in `model_check` once for all items. `Tools/JoinOrders.cs` measures what the automatic joins of Revit left of an element: for new walls, floors, beams, columns and
foundations that another element cuts in a join, and for those that stood there and are cut by a new one (`also_changed`, with a count in `read_back`), the volume of the own solids is compared
with the one before joins (`GetOriginalGeometry` of a family, length x height x thickness of a straight wall without openings, outline x thickness of a new floor). No body, or less than half,
is a difference that names who holds it (`Contracts/Bridge/Checks/JoinOrder.cs`). What openings and slopes cut off is no join and is not looked at; neither is a beam that only columns cut, unless
nothing is left, nor a wall that is attached or cut by a void. What an element that stood there had before the call is not measured: `was` is its volume without joins when only new elements cut it, else empty (`without_joins`).
`beams_cut` on a wall or beam turns those joins in a transaction after the commit of the call, inside its group; a beam that lies in a wall without a join (`Tools/BeamsInWalls.cs` intersects the bodies) is joined first,
and a join that Revit refuses is a difference of its item. Without `beams_cut` such pairs are a note. Only what stands at the same time as the new element counts
(`JoinOrder.StandsWith`: not demolished, main model or the same design option). The clock is asked before each neighbour, and the looking stops after 10 s: a note counts the elements left, and with `beams_cut` it is a difference of the item.

Joints change runs on purpose, so `Tools/MepReadBack.cs` and `Contracts/Bridge/Mep/MepCompare.cs` compare a segment of a route with all pieces that
are left of it. No difference: a piece that a fitting took off an end, a run that a tee or a valve broke, an end that went to a connector or an axis
within `tolerance`. A difference: an open end elsewhere than asked, a run beside its line, another size than in `sizes`, another `slope` (also when
joining an end within the tolerance changed it), an end that was connected when its item was done and is open after the commit. Runs named in
`element` are not in `also_changed`: `notes` and `connections` tell what became of them.

A new fitting is compared with everything it is joined to by `Joints.Differences`, the comparison of `model_check` `joints`, so both always agree. `MepJoiner` asks it
right after Revit made the fitting: when sizes or shapes differ, the attempt is undone and made again with the ends in another order (`Contracts/Bridge/Mep/MepTurn.cs`),
then with the next fitting of the type; the first one stays only when none fits. `MepReadBack.Joints` asks it once more after the commit and writes `differs`.
`MepNominal.cs` has the pairs of inch and metric pipe sizes that count as one size (1" and DN 25). `MepLeftoverSystems.cs` looks for systems that only the connection of a
tap still has after two networks were joined. `MEPSystem.Elements` names terminals only, so it deletes one only when neither `PipingNetwork`/`DuctNetwork` nor any
run, insulation, fitting or equipment connector of the document has that system; in doubt, and when 10 s are not enough to read them all, the system stays and a note says why.

**What Revit calculates for a pipe or duct network.** `Connector.Direction`, `Flow` and `PressureDrop`, the flow of a system and parameters such as
`RBS_DUCT_FLOW_PARAM` or `RBS_VELOCITY` are results (`Contracts/Bridge/Mep/MepCalculated.cs` has the list). Asked for one while it calculates, Revit 2024
waited for itself for ever: no CPU, no answer, everything unsaved lost. It calculates in the background after a change, 22 s after 834 deleted fittings, while
its main thread is idle. An edit that starts meanwhile can hang it in the same way at the next read. Revit tells it itself: `Document.IsBackgroundCalculationInProgress()`
answers at once, on the main thread only. So:

- **Calls wait for the end.** `Contracts/Bridge/Mep/QuietRules.cs` has the rule of each tool, `QuietWork.cs` the wait: the call asks on Revit's thread, gives
  the thread back and asks again every 400 ms, 90 s at most and never more than two thirds of its `timeout_sec`; the gateway gives these tools 90 s more. It
  counts as not started meanwhile and can be cancelled. An edit (`Must`) that sees no end is answered with BUSY and does not start. `doc_save`, `doc_close`,
  `doc_export`, `view_activate`, `view_export_image` and `selection_set` (`Before`) go on then; only IFC, which needs a transaction, is BUSY. A read (`OnDemand`) is not delayed unless it comes to a calculated
  value; then it ends, waits and runs again from its start. The log has every wait, the answer those over 3 s: `waited`.
  A call stays with the document that it found first (`CallTarget.cs`): when another one is active or in its place later, it ends with CONFLICT and did not run.
  A value of any other document, a link or a file that `family_read` opened, is never waited for.
- **Nobody asks too early.** No code of the Bridge names a result (`CalculatedFlowGuardTests` scans the source), and when a caller does,
  `Tools/NetworkCalculation.cs` decides: not inside a transaction, not after a change of the same call, not while Revit calculates. That matters when the wait
  saw no end. It is decided by the name: `get_Parameter` already waits, before anybody asks for the value. So `ParameterReader` then neither looks up a display
  name nor goes through all parameters on an element of a network, but takes the list that Revit has for the category (`Tools/QuietParameters.cs`), without the
  results and without what only the family has. Such a field is null and a note says so; the other fields of the call are there. A filter, `group_by` or
  total on it and `schedule_read` of a schedule with such a column end with BUSY.
- **A change ends in one place.** `ModelEdit.End` commits, rolls back and assimilates for every transaction of the Bridge; what has to happen before or after
  that goes there.

The side of a tee comes from what is connected (`Contracts/Bridge/Mep/MepFlow.cs`: roles of equipment and terminals, read once by `Tools/MepFlowReader.cs` before
the first change, and the system classification).

**Source of sizes.** `source` of an item or a change is kept on the element in Extensible Storage (`Tools/SourceStore.cs`, schema id in
`Contracts/Bridge/ElementSource.cs`; everybody reads, vendor RVAG writes). `model_get_element` returns it (null: none);
`model_query_elements` has it under the name `@source` in `fields`, `filters` and `group_by` (`Tools/QueryReader.cs`), a filter on it also without
`category` and `class`. A piece that a joint cuts off a run keeps the source of that run.

A few dialogs are no failures, so the call would hang until somebody presses a button. While a transaction of the tool runs, the Bridge answers
the ones listed in `Contracts/Bridge/OwnDialogs.cs` and says so in `notes` (or in the error); every other dialog is shown and stays for the user:

| Dialog | Answer | Tells |
| --- | --- | --- |
| `TaskDialog_Confirm_Level_Rename`, `TaskDialog_Confirm_Plan_View_Rename` ("rename corresponding views?") | No, Revit's own default: only the named element is renamed | `notes` |
| The message "Failed to open document.", which has no id: by its exact text in the 13 languages of Revit 2022 and 2024 that have one | Close, its only button | the error of the item (family file) |
| `TaskDialog_Project_Not_Saved_Recently`, while any call runs, also without a transaction | Cancel: nothing is saved, no setting changes | `answered` in `dialog_list_events` |

A new entry must be harmless and known by its id. Never answer by a part of a text, and never "everything".

`family_read` opens a file and the editors of its families without a transaction of its own, so Revit's warnings about them would open a window. `Tools/BackgroundWarnings.cs`
listens to `Application.FailuresProcessing` for that time and dismisses warnings (never errors, never a resolution) of documents that were not open before; the texts are in
`warnings` of the result. `SafeDismissPolicy` of the gateway knows the same window, should it open all the same.

Coordinates and lengths need `units` (mm, cm, m, in, ft): there is no default, because a wrong guess would put geometry
at 1/304.8 of its place. Numbers in `set` are in the project's display unit, except lengths of kind `family_type`: these are in `units`. The words of the schema (kinds, actions, formats, units) are in `Contracts/Bridge/EditVocabulary.cs`,
compiled into both sides.

A tool that changes the model or saves it sets `SandboxDocument: true`; a tool of permission Read that starts a transaction for some calls sets `SandboxWhen` for these (`view_export_image` with `ids` or `points`, `doc_export` to ifc; in a Revit launched by the gateway they also ask `SandboxSaveGuard`). In such a Revit every other transaction asks it too (`ModelEdit.NeedsCopy`), so a
tool whose flag was forgotten changes no original there; tests hold the flags, the permissions and the places that start a transaction to fixed lists. An error after the commit becomes a note (`AfterCommit`), never a failed call. In a Revit of the user the Bridge does not know the
sandbox root, so `BridgeForwardingTool` first calls `doc_info` with the agent's `document` key, takes `path` (or
`opened_from` for a detached copy), refuses with SANDBOX_VIOLATION unless `GatewayPolicy.IsInSandbox` accepts it, and
forwards `document` pinned to that full path; the Bridge resolves a path key exactly (never by title, because a sandbox
copy keeps the original's file name). Skipped only for `SandboxDocument`, in level Auto with the owner's switch *Edit copies only* off (`GatewayPolicy.CopiesOnly`): a Read tool never starts a
transaction in an original. Both kinds are also subject to `ActionGuard` (a Revit the gateway did not launch needs the owner's dashboard grant); for `SandboxWhen`
`BridgeForwardingTool` asks it itself, before the first question to the Bridge and again right before the call goes out. `model_check` works without a transaction too, so
it is not refused where they are missing: `TellCopy` adds `on_copy` when grant and copy are there, and without it the check makes no temporary plan and says so.
`ReadToolTransactionTests` lists every place in the Bridge that starts a transaction.

### Member paths

`model_query_elements` `fields` entries that start with `@` read Revit API members by reflection, read-only
([ADR-008](../architecture/decisions/adr-008-read-only-member-paths.md); syntax and value formats in the
[tool catalog](../agent-guide/tool-catalog.md#member-paths-)).

* Policy (allowlist): public instance members declared on `Autodesk.Revit.DB` (or sub-namespace) types: properties with a
  public getter and no index parameters, and zero-parameter, non-void, non-generic methods named `Get`/`Is`/`Has`/`Can` +
  an uppercase letter or the end. `System.Object` members, `ApplicationServices`/`UI` types and `[Obsolete]` members are
  refused. On top: a word-boundary deny of write verbs (Close, Save, Delete, Set, Start, Create, …) and of geometry return
  types. `@BoundingBox`, `@BoundingBox(owner)`, `@BoundingBox(active)` are hand-written descriptors for
  `get_BoundingBox(null | OwnerView | active view)`. No transaction, no setter. A property redeclared with only a setter
  (`ElementType.Name`) reads the nearest base getter (`Element.Name`), subject to the same policy.
* Limits: 6 member segments (+ an optional trailing `*`), 200 members per `*` listing, the first 50 items of a collection,
  depth-limited nesting, 30 s per call for all member paths (checked between evaluations; a started Revit call cannot be
  interrupted).
* Per field `{value, type}` or `{error:{code, message}}` with `invalid_path`, `not_found`, `member_not_allowed`, `threw`,
  `null`, `budget_exceeded`, `calculating` (a flow or pressure while Revit calculates it); one failed field never fails the call. The result adds `member_paths_note` (units).
* Code: `src/RevitAgent.Contracts/Bridge/MemberPaths.cs` (parser + policy, pure BCL, linked as source like
  `CommandSafety.cs`; tested without Revit in `tests/RevitAgent.Tests/Bridge/MemberPathTests.cs`) and
  `src/RevitAgent.Bridge/Tools/MemberReader.cs` (reflection and converters). `RevitApiMembersTests` checks the policy against the
  metadata of every Revit year in the NuGet cache; a year that adds a readable method with a write verb in its name fails it
  until somebody has reviewed that method.

### Groups and totals

* Decisions in Contracts, linked as source and tested without Revit: `QueryFilter.cs` (arguments, comparison), `QueryValue.cs` (one
  value and its kind), `QueryTotals.cs` (groups, sums, order), `QueryUnits.cs` (unit words, numbers as text). `Tools/QueryReader.cs`
  only fetches values and lets Revit convert (`Quantity`: valid units per spec, the project's unit, the fixed metric one).
* Sums are compensated (Neumaier), rounded once to six decimals and the same for every order of the elements. They are made while the
  elements are counted, so `limit` and `offset` cannot change them.
* A name is looked up on the element, then on its type; without regard to case when there is no exact match; of several parameters
  with one name a filled one wins, a built-in one first (`Contracts/Bridge/Namesakes.cs`; `LookupParameter` returns any). A text parameter
  with "" says that it has a value, and counts as empty. `ParameterReader.Lookup`, which the other tools use, reads the same one. Writing must not depend on values, or one call would write the built-in
  parameter on some elements and a shared one on others: `ParameterWriter.Lookup` takes one that can be written, a built-in one first, then the lowest id, and
  `StoredValue.Parameter` keeps its id for the read-back.
* A member path that runs out of its time budget in a filter, group or total fails the call: a total of a part would look like the whole.

## Installation

`bridge_install` (Admin; `years` default = every installed Revit):

1. Picks the newest build per year (`REVITAGENT_BRIDGE_PAYLOAD`, `<app>\bridge`, repo
   `src\RevitAgent.Bridge\bin\Release|Debug`).
2. Copies it to `%LOCALAPPDATA%\RevitAgent\bridge\R<yy>\<fileversion>-<sha256[0..10]>\`. A changed build
   always goes into a **new** folder, so a DLL locked by a running Revit is never overwritten; the
   manifest is repointed and unlocked old copies are cleaned (locked ones are reported).
3. Writes `%APPDATA%\Autodesk\Revit\Addins\<year>\RevitAgent.Bridge.addin`
   (AddInId `2B0C5AC5-295C-415B-BAAD-F731A61C66D8`, VendorId `RVAG`, absolute assembly path).
4. Pre-trusts **our** AddInId: `HKCU\SOFTWARE\Autodesk\Revit\Autodesk Revit <year>\CodeSigning`,
   value `2b0c5ac5-295c-415b-baad-f731a61c66d8` = REG_DWORD 1. Revit writes the same value when a
   user clicks "Always Load", but it is not enough: Revit 2024.3 still asks once about each new build when a person opens it.
5. Removes the retired v1 manifest (AddInId `B62FE48B-…`) and the v1 trust values, including the braced
   `{b62fe48b-…}` name the old `setup-bridge.ps1` wrote: Revit cannot parse it and logs
   `DBG_WARN: Unrecognized Guid format` (AddInManagerUtils.cpp) at every start.

`bridge_uninstall` removes the manifest, the trust value(s) and the unlocked copies. `bridge_list_installs`
shows per year: installed, trusted, up_to_date vs the newest build, legacy leftovers, running pids and
whether their Bridge is loaded. A running Revit only loads the Bridge at its next start.

**Renewal after an update.** At its start the dashboard installs again, without asking, every Bridge that was installed from
its own `<app>\bridge` folder (as `install.json` records) and differs from the build that lies there now. A Revit without a
Bridge stays without one, and a Bridge installed from another folder is not touched. Each renewal is written to the audit log.

### Startup prompts of other add-ins (observed 2026-11-20)

Revit evaluates all-users add-ins (`%ProgramData%\Autodesk\Revit\Addins\<year>`) before per-user ones,
so a "Security - Unsigned Add-In" prompt raised for **another** add-in blocks Revit before the Bridge is
loaded; the Bridge pipe then does not exist (`bridge_status`: pipe_present=false). An unsigned all-users add-in
with a frequently rebuilt DLL can prompt at every Revit start even when its AddInId already has a CodeSigning
value of 1, so Revit does not always honour that value.

How the gateway treats that prompt:

* A Revit the gateway launched: the gateway answers it only from the owner's add-in allowlist (dashboard), with
  `Load Once` for an add-in on the list and `Do Not Load` otherwise, never `Always Load`. See
  [revit-process-and-dialogs.md](../agent-guide/revit-process-and-dialogs.md).
* A Revit the owner started: the gateway does not touch the prompt. It is the user's decision.

## Tests

`tests/RevitAgent.Tests/Bridge/`: JSON/framing round trips and System.Text.Json interop; the real
pipe-server core ↔ `BridgeClient` over real pipes (BUSY, started/not-started TIMEOUT, error mapping,
missing pipe → DEPENDENCY_FAILED); a hand-written fake Bridge pinning the wire format; gateway contract
(names, permissions, `pid` required), sandbox enforcement on `doc_open`, `doc_close` argument rules;
installer against temp folders and an in-memory trust store. Live checks are opt-in
(`Category=RequiresRevit`): `REVITAGENT_LIVE_REVIT_PID` (+ `REVITAGENT_LIVE_MODEL`, `_MODEL_B`, `_MODE`,
`_EVIDENCE_DIR`), `REVITAGENT_LIVE_INSTALL_YEARS`, `REVITAGENT_LIVE_WINDOWS_PID`.
