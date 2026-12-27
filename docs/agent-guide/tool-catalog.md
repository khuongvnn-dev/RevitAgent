# RevitAgent tool catalog (generated from `tools/list`)

78 tools. Regenerate: `tools\RevitAgent.E2E\bin\Debug\net10.0-windows\RevitAgent.E2E.exe catalog` (from the repo folder; calls `tools/list` + `gateway_get_info` through the Shim `--headless --profile full`). Permission: Read (observe only) · Interact (UI/commands) · Write (change models/files in the sandbox) · Admin (processes, installs). `*` = required. Core = listed in the default `core` profile (31 tools); other tools need `--profile full` or a macro.

## `addin_*`

| Tool | Core | Permission | Parameters | Description (short) |
|---|---|---|---|---|
| `addin_allowlist_get` |  | Read | — | List the add-in allowlist: add-ins (name + path pattern) the owner trusts. |

## `bridge_*`

| Tool | Core | Permission | Parameters | Description (short) |
|---|---|---|---|---|
| `bridge_install` |  | Admin | `years` | Install or update the RevitAgent Bridge add-in for the given Revit years (default: every installed Revit 2022-2026). |
| `bridge_list_installs` |  | Read | — | Show the RevitAgent Bridge installation for every Revit version installed on this machine: manifest path, installed assembly and stamp, trusted (the value that Always Load writes is there; Revit may still ask once about  |
| `bridge_status` |  | Read | `pid` | Check the RevitAgent Bridge (the in-Revit add-in behind doc_*, model_*, schedule_*, ribbon_*, command_*, view_*, selection_* and dialog_* tools). |
| `bridge_uninstall` |  | Admin | `years` | Uninstall the RevitAgent Bridge for the given Revit years (default: every installed Revit): removes RevitAgent.Bridge.addin (and the retired v1 manifest), the Bridge's CodeSigning trust value, and the installed copies th |

## `command_*`

| Tool | Core | Permission | Parameters | Description (short) |
|---|---|---|---|---|
| `command_list_postable` |  | Read | `pid`*, `name_contains`, `limit` | List Revit's PostableCommand names (built-in commands command_post can run, e.g. |
| `command_post` |  | Interact | `pid`*, `command`* | Post a Revit command, as if the user clicked it: a PostableCommand name (command_list_postable) or a ribbon command_id (ribbon_list_items, e.g. |

## `dialog_*`

| Tool | Core | Permission | Parameters | Description (short) |
|---|---|---|---|---|
| `dialog_list_events` |  | Read | `pid`*, `after_seq`, `limit` | Recent dialogs Revit announced through its DialogBoxShowing event (time, dialog_id, kind, message, during_tool), oldest first; seq numbers allow polling with after_seq. |

## `doc_*`

| Tool | Core | Permission | Parameters | Description (short) |
|---|---|---|---|---|
| `doc_close` |  | Write | `pid`*, `path`, `title`, `document`, `activate_other`, `activate_document`, `save` | Close an open sandbox copy (else SANDBOX_VIOLATION) in Revit pid WITHOUT saving (unsaved changes are discarded; to keep them call doc_save first). |
| `doc_export` | yes | Read | `pid`*, `document`, `format`*, `views`, `name`, `combine`, `setup`, `folder` | Export views and sheets to PDF or DWG, or a sandbox copy to IFC, as new files in the run folder. |
| `doc_info` |  | Read | `pid`*, `document` | Describe a document open in Revit pid: title, path, is_workshared, is_modifiable/modified, active view (name, id, type), project info, display units (length/area/volume/angle) and the Revit version/build. |
| `doc_list_open` |  | Read | `pid`* | List the documents open in Revit pid (title, path, active, linked, family, workshared, modified). |
| `doc_new` | yes | Write | `pid`*, `template`, `name`, `run_id` | New project from a template (.rte, only read): saved in a sandbox run, opened, active. |
| `doc_open` | yes | Write | `pid`*, `path`*, `detach_from_central`, `audit`, `activate`, `worksets` | Open a model COPY in Revit pid: the path must be in the sandbox (sandbox_copy_model); originals get SANDBOX_VIOLATION. |
| `doc_save` | yes | Write | `pid`*, `document`, `save_as` | Save a sandbox copy in place, or as a new file (save_as). |

## `family_*`

| Tool | Core | Permission | Parameters | Description (short) |
|---|---|---|---|---|
| `family_load_online` | yes | Write | `pid`*, `text`*, `pick` | Autodesk's online family library, if the owner allows it: without pick a numbered picture of what the search finds, with pick that family is loaded into the active sandbox copy. |
| `family_search` | yes | Read | `pid`*, `words`, `category`, `part`, `needs`, `units`, `values`, `places`, `read_models`, `limit` | Find families (doors, furniture, lamps, fittings...) and their sizes in the open model, the family folders of this machine and the sample models of Revit. |

## `gateway_*`

| Tool | Core | Permission | Parameters | Description (short) |
|---|---|---|---|---|
| `gateway_get_info` | yes | Read | — | Describe the RevitAgent gateway: version, sandbox/run folders, current policy, macro names (macro_list) and all tools grouped by area with their permission. |

## `human_*`

| Tool | Core | Permission | Parameters | Description (short) |
|---|---|---|---|---|
| `human_ask` | yes | Interact | `question`*, `options`*, `safe_option`*, `timeout_minutes`, `screenshot_path`, `title`, `from`, `columns`, `confirm` | Ask the owner on Telegram with 2-100 buttons and wait. |

## `machine_*`

| Tool | Core | Permission | Parameters | Description (short) |
|---|---|---|---|---|
| `machine_check_unattended` |  | Read | `year` | Check whether this machine is ready to run Revit tests unattended overnight: interactive desktop session, workstation lock, RDP state, sleep/hibernate timeouts on AC, pending reboot, elevation, Revit & Bridge install, al |

## `macro_*`

| Tool | Core | Permission | Parameters | Description (short) |
|---|---|---|---|---|
| `macro_list` | yes | Read | `name` | Verified macros: fixed chains of gateway tools for common tasks (e.g. |
| `macro_run` | yes | Write | `name`*, `args`, `verbose` | Run a macro from macro_list. |

## `model_*`

| Tool | Core | Permission | Parameters | Description (short) |
|---|---|---|---|---|
| `model_check` | yes | Read | `pid`*, `document`, `checks`*, `ids`, `categories`, `view_id`, `level`, `against`, `clearance`, `sleeves`, `rules`, `items`, `units`, `limit`, `offset`, `max_seconds` | Measure a model and its links: counts, worst findings, what could not be checked. |
| `model_create_elements` | yes | Write | `pid`*, `document`, `units`, `items`* | Create elements in a sandbox copy (else SANDBOX_VIOLATION), all or nothing. |
| `model_get_element` | yes | Read | `pid`*, `document`, `id`, `unique_id`, `include_type_parameters` | Read one element: name, category, class, type, level, workset, location, bounding box (feet) and all parameters. |
| `model_get_warnings` | yes | Read | `pid`*, `document`, `limit` | List the model's Revit warnings (Manage > Warnings): description, severity, failing and additional element ids. |
| `model_list_categories` |  | Read | `pid`*, `document`, `name_contains`, `type`, `limit` | List the categories of a model: name (localized), id, builtin (OST_* name, use it in model_query_elements), type (model/annotation/...), schedulable, subcategory_count. |
| `model_list_views` |  | Read | `pid`*, `document`, `type`, `name_contains`, `include_templates`, `limit` | List the views of a model (id, name, kind, view_type, level, sheet_number, is_active). |
| `model_query_elements` | yes | Read | `pid`*, `document`, `category`, `class`, `filters`, `fields`, `format`, `group_by`, `totals`, `view_id`, `include_types`, `offset`, `limit` | Query elements by category and/or class with filters (parameter or BuiltInParameter name, of the element or its type). |
| `model_set_values` | yes | Write | `pid`*, `document`, `changes`* | Change parameters, name, type or Pinned of elements in a sandbox copy (else SANDBOX_VIOLATION). |
| `model_transform_elements` | yes | Write | `pid`*, `document`, `action`*, `ids`*, `vector`, `angle`, `center`, `target`, `units` | Move, copy, rotate, flip, delete, join elements or attach walls to a roof or floor (Revit 2026+) in a sandbox copy (else SANDBOX_VIOLATION), all or nothing. |

## `notify_*`

| Tool | Core | Permission | Parameters | Description (short) |
|---|---|---|---|---|
| `notify_status` |  | Read | — | Check whether Telegram notification and human escalation channel is configured and enabled. |

## `project_*`

| Tool | Core | Permission | Parameters | Description (short) |
|---|---|---|---|---|
| `project_set_position` | yes | Write | `pid`*, `document`, `true_north_angle`, `east_west`, `north_south`, `elevation`, `units` | Set True North or the shared coordinates of the project base point in a sandbox copy (else SANDBOX_VIOLATION); without values it only reads them. |

## `recorder_*`

| Tool | Core | Permission | Parameters | Description (short) |
|---|---|---|---|---|
| `recorder_export` |  | Write | `name`*, `out_dir`, `overwrite`, `session_id` | Write this session's recording as a DRAFT scenario folder (default <gateway home>\scenarios\<name>\): scenario.yaml (consecutive ui_* actions become one 'ui' step with a generated UI script ui\NN-ui.json, other calls bec |
| `recorder_start` |  | Read | `name`, `restart` | Start recording THIS session's successful tool calls, to turn an exploration into a replayable scenario: UI actions (ui_click/type/select/toggle/keys/wait/expect...), Revit commands and writes, plus your verification rea |
| `recorder_stop` |  | Read | — | Stop recording this session. |

## `revit_*`

| Tool | Core | Permission | Parameters | Description (short) |
|---|---|---|---|---|
| `revit_close` | yes | Admin | `pid`*, `discard_changes`, `grace_sec`, `force_foreign`, `confirm_pid`, `force_kill` | Close a Revit the gateway launched: WM_CLOSE, wait grace_sec, kill. |
| `revit_get_state` |  | Read | `pid`, `include_details`, `include_screenshot`, `run_id` | Is this Revit ready to be driven? Returns {pid, ready, state (ready \| busy = no main window yet \| modal \| not_responding \| exited), blocked, responding, main_window_enabled, bridge_pipe_available, launched_by_gateway |
| `revit_handle_dialog` | yes | Interact | `pid`*, `hwnd`*, `button`*, `discard_changes`, `verify_timeout_sec` | Click one button of a blocking Revit dialog (hwnd, button from revit_list_dialogs) and verify it closed. |
| `revit_launch` | yes | Admin | `year`, `exe_path`, `args`, `timeout_sec`, `settle_sec`, `tie_to_gateway`, `wait_for_bridge`, `escalate_dialogs` | Start a NEW gateway-owned Revit without a model and wait until ready; rule-matched info dialogs are answered, harmless lingering ones get Close/Cancel/Later (handled). |
| `revit_list_dialogs` | yes | Read | `pid`, `include_screenshot`, `limit` | Dialogs blocking a Revit: hwnd, title, text, buttons [{text, id, enabled}], category (info\|forbidden\|unknown), forbidden_reason, save_prompt. |
| `revit_list_installed` |  | Read | `year` | List the Revit versions installed on this machine (registry, uninstall entries, default folders; any drive): year, Revit.exe path, product version, add-in folders, and bridge_manifest_installed (the RevitAgent Bridge add |
| `revit_list_instances` | yes | Read | `year`, `launched_by_gateway`, `limit` | Running Revit processes: pid (for other tools), year, state (ready\|busy\|modal\|not_responding), launched_by_gateway (only those can be closed), bridge_pipe_available (Bridge loaded: doc/model tools work), active_docume |
| `revit_wait_ready` |  | Interact | `pid`*, `timeout_sec`, `settle_sec`, `phase`, `apply_rules`, `require_bridge`, `run_id`, `escalate_dialogs` | Wait until Revit is ready: main window present, enabled and responding, no dialog, stable for settle_sec. |
| `revit_watchdog_status` |  | Read | — | Inspect the Revit watchdog background service: watched processes (PIDs launched by the gateway), their liveness and hang states, configuration (enabled, hang_after_sec, dialog_after_sec), and recent watchdog events (hang |

## `ribbon_*`

| Tool | Core | Permission | Parameters | Description (short) |
|---|---|---|---|---|
| `ribbon_list_items` |  | Read | `pid`*, `tab`, `panel`, `text_contains`, `include_hidden`, `postable_only`, `offset`, `limit` | List the Revit ribbon as the user sees it, INCLUDING third-party add-in tabs: tabs (id, title, visible, contextual, item_count) and flattened items (tab, panel, id, text, tooltip, kind, enabled, visible, command_id, post |

## `runs_*`

| Tool | Core | Permission | Parameters | Description (short) |
|---|---|---|---|---|
| `runs_get` |  | Read | `run_id`* | Get full run metadata (run.json) and a recursive list of all files with their byte sizes for a run_id. |
| `runs_list` |  | Read | `scenario`, `verdict`, `from`, `to`, `limit` | List runs (newest first) from the run data store index and crash-safe folder scan: run id, scenario, verdict, trigger, start/end timestamps, folder paths and report links. |

## `sandbox_*`

| Tool | Core | Permission | Parameters | Description (short) |
|---|---|---|---|---|
| `sandbox_copy_model` | yes | Write | `source_path`*, `run_id`, `extra_files`, `name` | Copy a Revit file (.rvt/.rfa/.rte/.rft) and extra_files into a sandbox run, so you never work on the original (only read; sha256 proves it: original_unchanged). |
| `sandbox_create_run` |  | Write | `name`, `purpose` | Create a sandbox run folder <runs>\<yyyyMMdd-HHmmss>-<slug>\ with data\ (outputs), evidence\ (screenshots, reports) and run-info.json. |
| `sandbox_list_runs` |  | Read | `contains`, `limit` | List sandbox runs, newest first: run_id, path, created_at, name, purpose, models (copies made with sandbox_copy_model), copy_count. |

## `scenario_*`

| Tool | Core | Permission | Parameters | Description (short) |
|---|---|---|---|---|
| `scenario_list_runs` |  | Read | `scenario`, `verdict`, `limit` | List recent scenario_run runs (newest first) from the sandbox runs folder: run id, scenario, verdict, start/end, RUN_DIR and report paths. |
| `scenario_run` |  | Write | `scenario_dir`, `scenario_path`, `pid`, `launch`, `keep_open`, `dataset` | Run a scenario (scenario.yaml: steps + checks) end to end WITHOUT AI and evaluate its checks: creates a RUN_DIR in the sandbox, attaches to Revit (pid) or launches revit_version (launch: true), copies the model into RUN_ |
| `scenario_validate` |  | Read | `scenario_dir`, `scenario_path`, `dataset` | Lint a scenario folder (scenario.yaml + ui\*.json UI scripts) without touching Revit: YAML errors with line numbers, steps calling tools unknown to this gateway or forbidden in scenarios (Admin, scenario_*, recorder_*),  |

## `schedule_*`

| Tool | Core | Permission | Parameters | Description (short) |
|---|---|---|---|---|
| `schedule_create` |  | Write | `pid`*, `document`, `category`*, `fields`*, `sort_by`, `sort_descending`, `name`, `activate` | Create a schedule view in a sandbox copy (else SANDBOX_VIOLATION) in one transaction; any error rolls it back. |
| `schedule_list_schedulable_categories` |  | Read | `pid`*, `document`, `category`, `name_contains`, `limit` | List the categories Revit can build a schedule for (ViewSchedule.GetValidCategoriesForSchedule). |
| `schedule_read` |  | Read | `pid`*, `document`, `view_id`, `name`, `offset`, `limit` | Read a schedule view as text exactly as Revit displays it: fields (name, heading, hidden), header (title rows) and body. |

## `selection_*`

| Tool | Core | Permission | Parameters | Description (short) |
|---|---|---|---|---|
| `selection_get` |  | Read | `pid`*, `limit` | Return the elements currently selected in the active document (id, unique_id, name, category, class) and the total count. |
| `selection_set` |  | Interact | `pid`*, `ids`* | Replace the selection in the active document with the given element ids ([] clears it). |

## `ui_*`

| Tool | Core | Permission | Parameters | Description (short) |
|---|---|---|---|---|
| `ui_click` | yes | Interact | `pid`, `window`, `hwnd`, `ref`, `selector`, `timeout_s`, `button`, `double`, `mouse`, `x`, `y` | Click an element (ref or selector): UI Automation patterns first (no focus needed), else a real mouse click. |
| `ui_expand` |  | Interact | `pid`, `window`, `hwnd`, `ref`, `selector`, `timeout_s`, `collapse` | Expand (or collapse=true) a tree item, combo box, expander, menu or collapsed Revit ribbon panel / split button (ExpandCollapse pattern). |
| `ui_expect` |  | Read | `pid`, `window`, `hwnd`, `ref`, `selector`, `is`, `text`, `exact`, `match`, `count`, `timeout_s` | Retrying UI assertion: checks an element (ref/selector) or the window (none) until it passes or timeout_s (default 5) elapses, and returns {pass, message, actual} — a failed check is data, not an error. |
| `ui_find` |  | Read | `pid`, `window`, `hwnd`, `selector`*, `limit`, `include_offscreen`, `timeout_s` | Find elements matching a selector in a window and give them refs (added to the window's current refs). |
| `ui_inspect` |  | Read | `pid`, `window`, `hwnd`, `ref`, `selector` | All UI Automation properties of one element (or of the window when no ref/selector): type, name, automation_id, class, framework, bounds (screen and window-relative), enabled/offscreen/focused, supported patterns, value, |
| `ui_keys` |  | Interact | `pid`, `window`, `hwnd`, `ref`, `selector`, `keys`* | Send a key sequence (SendKeys syntax) to a window after bringing it to the foreground: {TAB} {ENTER} {ESC} {F2} {DOWN 3}, ^a = Ctrl+A, +{TAB} = Shift+Tab, %f = Alt+F, ~ = Enter. |
| `ui_list_windows` |  | Read | `pid`, `title`, `include_untitled`, `limit` | List visible top-level windows (z-order, topmost first): hwnd, title, class, pid, owner, is_modal_dialog (#32770 or an owned window whose owner is disabled), enabled, bounds, is_main. |
| `ui_read_table` |  | Read | `pid`, `window`, `hwnd`, `ref`, `selector`, `limit` | Read a grid/table/list element as headers + rows of cell text (GridPattern/TablePattern, else row-like children: DataItem/ListItem rows, WinForms DataGridView). |
| `ui_run_script` |  | Interact | `pid`*, `script_path`, `script`, `out_dir`, `vars`, `screenshots`, `validate_only`, `timeout_s` | Run a UI script against one process: {name, timeout (s per step, default 10), screenshots: fail\|each\|none, vars, dialogs (rules file(s) or array), steps: [{action, name, optional, window, ref\|selector, timeout_s, ...t |
| `ui_screenshot` | yes | Read | `pid`, `window`, `hwnd`, `ref`, `selector`, `save_path`, `max_width`, `include_image` | PNG of a window or element (ref/selector), scaled to max_width; for the model use view_export_image. |
| `ui_scroll` |  | Interact | `pid`, `window`, `hwnd`, `ref`, `selector`, `timeout_s`, `direction`, `amount` | Scroll a list / grid / pane (the target or its nearest scrollable ancestor; Scroll pattern, mouse wheel as fallback): direction down\|up\|pagedown\|pageup\|left\|right with amount steps, or direction=into to scroll the t |
| `ui_select` |  | Interact | `pid`, `window`, `hwnd`, `ref`, `selector`, `timeout_s`, `item`, `index` | Select an item: with 'item' (name, exact first then contains) or 'index' (0-based), picks it inside a combo box / list / tab control / tree (a combo is expanded and collapsed again); without them, selects the target itse |
| `ui_snapshot` | yes | Read | `pid`, `window`, `hwnd`, `ref`, `selector`, `interactive_only`, `max_depth`, `max_nodes`, `bounds`, `include_offscreen`, `raw` | UI Automation tree of a window as text, one element per line with a ref (e12) for actions. |
| `ui_toggle` |  | Interact | `pid`, `window`, `hwnd`, `ref`, `selector`, `timeout_s`, `state` | Toggle a check box / toggle button (Toggle pattern). |
| `ui_type` | yes | Interact | `pid`, `window`, `hwnd`, `ref`, `selector`, `timeout_s`, `text`, `keyboard`, `clear`, `append`, `verify` | Type into an edit field (ref or selector; none = the focused element). |
| `ui_wait` |  | Read | `pid`, `window`, `hwnd`, `ref`, `selector`, `state`, `timeout_s` | Wait until a window appears / is gone (no ref/selector: e.g. |

## `view_*`

| Tool | Core | Permission | Parameters | Description (short) |
|---|---|---|---|---|
| `view_activate` | yes | Interact | `pid`*, `document`, `view_id`, `name`, `type` | Make a view, sheet or schedule the active view (view_id or name). |
| `view_change` | yes | Write | `pid`*, `document`, `changes`*, `units` | Change views and view templates (crop, visibility, settings) of a sandbox copy, all or nothing. |
| `view_export_image` | yes | Read | `pid`*, `document`, `view_id`, `name`, `ids`, `points`, `from`, `look`, `margin`, `units`, `detail`, `style`, `links`, `highlight`, `annotations`, `pixel_width`, `save_path` | PNG of a view (default: active), or LOOK closely at what you made: ids, or points of an area, cropped, highlighted and to scale (sandbox copies only). |

<!-- Hand-written below this line: tools/RevitAgent.E2E/CatalogMode.cs keeps it when it regenerates the tables above. -->

## Notes

The tables above hold only the first sentence of each description. What a tool returns and what it refuses is in `tools/list`; what needs more room is here.

- `doc_close`: with `activate_other` the last model closes too: a Revit that the gateway launched gets an empty helper project instead (with unsaved changes only when `save: false` is passed).
- `doc_export`: IFC needs a transaction (rolled back), so an original gives `SANDBOX_VIOLATION`, and a Revit the user started needs "Let AI act"; pdf and dwg work everywhere. `files[].view` says which sheet or view a file shows.
- `model_create_elements`: kinds `sleeve` and `hanger` find their places along runs by a rule, `opening` cuts holes at a point or around runs, `dimension` returns what Revit measures between elements, `room` and `space` fill closed regions, `room_separation` closes an open one, `railing` follows a path or a stair, `schedule` makes a table with filters, groups and totals, also on a sheet, `circuit` puts sockets, lights and equipment on an electrical circuit of a board, `distribution_system` makes the voltages that a board feeds them with. Calls: [recipe (e)](recipes.md#e-change-a-model-without-the-ui), step 3.
- `ui_snapshot`: of Revit's main window it lists ribbon tabs and the active panel first; docked panes are only named, read one by its ref.
- More below: [`model_check`](#model_check), [`model_query_elements`](#numbers-filters-and-totals), [`view_change`](#changing-views-view_change), [`view_export_image`](#close-look-view_export_image).

### `model_check`

Every check answers with `result`: `problems`, `clean`, `nothing to check` or `incomplete` (something could not be read, a link is not loaded, or the time was over: `not_checked` and `stopped` say what). Lengths and points are in `units` (default mm), from the internal origin. `limit` (20, at most 500; 0 = only the counts) and `offset` page through the findings, worst first. The order is the same in every call.

| Check | Finds |
|---|---|
| `open_ends` | Ends of runs, fittings and equipment that nothing is connected to, with the nearest other open end (`near_miss` up to 50 mm) and the run whose side they stop at. Then the electrical fixtures, lights, devices and boards with a connector that no circuit feeds: `problem` is `no_circuit`, or `no_panel` when their circuit hangs on no board; the counts `no_circuit` and `circuit_without_panel` tell how many. The own supply of the first board is no open end: it comes from outside the model. When several boards feed power circuits and no circuit feeds them, only one can be the first, so each is listed as `no_feed` (count `board_without_feed`). The electrical connector of mechanical or plumbing equipment is not looked at. |
| `joints` | Connected ends whose shape, size (0.5 mm), position (1 mm), direction or twist (1 degree) differ (the inch and the metric size of one nominal pipe size, 2" and DN 50, agree; so do a conduit and a fitting of its trade size); sizes that their size table does not have, with the nearest one (a pipe without a segment is compared with every segment of its type); elbows that are not 90, 60, 45, 30, 22.5, 15 or 11.25 degrees (what only the fall of a drain up to 6.5 % makes odd, such as 88.8, is right). |
| `duplicates` | The same type at the same place (10 mm); walls, runs and beams that lie on each other; pieces too short to be made (runs under 50 mm: one finding per type with `count`, `shortest` and the first 20 ids). |
| `clash` | The scope (default: everything that has a body, runs and equipment first) against `against` (default: the same), also in links. `compared_with` names the categories of the other side, `not_compared` counts what was left out: reinforcement, ground, roads, planting, people, vehicles, masses, railings. Without `against` a run that goes through a wall, floor or roof is for `penetrations`; a note counts these pairs. `clashes_by_category` counts the findings by kind. `not_joined` counts walls, slabs, roofs, ceilings, beams, columns and foundations that fill the same space and are not joined (such an item has `not_joined: true` and comes after the other clashes): move them, or join them. Right by nature are a run inside its sleeve in an uncut wall, a hanger in the insulation of the run that lies on it, and its upper end in what it hangs on. One finding per pair of runs, with volume, depth of round runs, points. `clearance` finds what is too close. Connected, joined and hosted elements are left out; a scope that only touches its own hosts in `against` (doors and their walls) has `nothing to check`, and when no pair was tested a note says why. A sleeve (a family without a connector that stands close around a run, and all others of that family; never a beam, wall, column or fitting) is not compared with its own run or with walls, floors, roofs and structure: `sleeves_in_structure` counts those that share material with them, and a note names the hosts that are not cut there. With other runs, equipment and other sleeves it can clash; two runs of the same equipment are compared, except within 300 mm of its nozzles when these stand side by side; insulation counts as part of its run. A solid that a family draws as free space (known by its sub-category, or by a clearance parameter that fits its place and thickness) is not the thing: something in it is `free_zone_blocked`, two such zones are only listed (`free_zone_overlap`). A clash with the `hint` "maybe a free zone" hits a sub-category that lies wholly beside the rest of its family: look at it before you call it a clash. `part` names the sub-category that is hit, `common_size` the extent of the common body along x, y, z. |
| `penetrations` | Where runs go through walls, floors, roofs and beams (or `against`), also in links: point, angle, thickness, hole or sleeve and the free distance around the run with its insulation. A hole counts too when it is open at the edge of the face (it cuts into the flange of a beam). A sleeve is any family instance around the run, whatever its category or parameter names, but never the host itself or a full body more than 600 mm bigger than the run; `sleeves` limits it to families or categories of any size. `by_host` counts per kind of host (beam, structural_wall, ... wall) and link; missing openings in beams and structural walls come first, partitions last. A run that lies along inside a host (in a floor build-up, a riser in a chase: within 15 degrees of its two faces and longer inside it than twice its thickness; in a beam or column only along its axis) is no crossing: it is listed once per host and layer (`listed: along_inside_host` with `layer`, `length`, `runs`), counted in `along_inside_host`, and gets no sleeve or opening from `model_create_elements`. Where it leaves the host square to it, that is a crossing. |
| `hosts_levels` | No level or host, far from the level, walls that do not reach the constraint they name, doors and windows outside their wall, rooms not placed or not enclosed. `outer_side_inside`: a wall with Function Exterior whose sides differ has its outer side (`outer_side`) on the closed side of the plan and not on the open one (`outside`); `flip_facing` turns it. Judged are only straight walls with the unbounded side of the plan on one hand and a closed face on the other, in every storey that they are cut in (1200 mm above its level; openings up to 300 mm count as closed; when the storey has rooms, there must be one behind the wall). `summary.outer_sides` counts the judged walls and those that are not, with the reason: a courtyard or a room on both sides, a wall that encloses nothing, a parapet, another wall within 1000 mm outside, a type with another Function (a lining turns its board to the room). `inside_out_but_same_layers` counts walls on which nobody can see it. A note names walls that only lack a room behind them. The balusters that Revit keeps for its railing types (no level, no host, nothing to see) are no elements of the building: every check leaves them out and counts them in `scope.left_out`. Runs and their fittings far from their level are no problem: one listed entry per level (`runs_far_from_level`). Heights of families are those of their visible solids, not of the bounding box, which also holds invisible lines and flow arrows. Runs, landings and supports of a stair, rails, curtain panels, mullions and other parts belong where their whole does; a fitting or accessory without a level has the one of the nearest run it is connected to. `structure_in_outer_face`: the end of a beam lies in the outer face of an outer wall (`by` 0) or comes out of it, with `wall`, `side`, `end` and `at`. Judged are only straight, about level members (up to 10 degrees) that come from inside and run towards the wall, by their measured body: no rafters, no columns, no slabs, no edge beam along the wall. An end more than 100 mm outside is told only when nothing rests on it or stands at it (a purlin under the verge, a balcony beam), and none that a wall within 300 mm or a slab outside hides. A concrete beam that ends flush in a wall of bare concrete is not judged: there that is right. In brick, timber or generic walls, and of steel or timber beams, it is told. `beam_ends_not_judged` counts the others with the reason. |
| `rules` | `rules` = `[{category, filters, parameter, op, value, unit, name}]`: per rule passed, failed, not checked, and the failing elements with their value. Without `unit` numbers are in the project's unit. The number decides, never the rounded text: 374.5 is not 375. |
| `design` | `items` = the list of `model_create_elements`: what is missing, of another kind, different, or extra beside that list. Details below. |
| `lod` | A grade for every element by the table below; equal results of one family are one finding. `where` names the first places of a finding ("1234 ends_bear: end: 5678 (OST_Walls) is 12 mm away at (x, y, z)"), `not_measured` the rules without an answer and `not_measured_because` the reason with the ids for each, `seconds_by_rule` what each measured rule cost. Families for which no rule of 350 exists are named once in `no_rule_for_350`; kinds that have no 350 here are counted in `no_350_defined`. |

`against` takes categories (also in links) and ids of this model. With ids alone only these elements are looked at. An id that does not exist is `NOT_FOUND`; one without a body is in `not_checked`.

An element that Revit cannot read or mesh ("Faceting failed") does not end a check: it is in `not_checked` with its id, and the name of its link when it is in one ("123456 (Architecture)"), and everything else is checked.

**Before and after a change.** Ask twice with the same arguments. The second answer has `since_last_call` `{seconds_ago, new, gone}` for each check; new problems come first and have `new: true`. The Bridge remembers this until Revit is closed. Only equal questions are compared (same model, scope, `against`, `clearance`, `sleeves`, `rules`, `items`), and only calls that were not `stopped`. A connection that is made or broken can change which pieces count as one run, so such a finding may appear as gone and new.

**`design`: is it what was asked?** The other checks know only what the model says about itself: a window where a door was drawn is a perfect window to them. `design` takes the list an agent builds from, in the words of `model_create_elements` (kind, type, level, points, sizes, set ...; a `family_instance` from a drawing needs no `type`, only its `category`), before, after or long after the build, also for a model that somebody else made. Nothing is changed.

- **Which element is meant** is decided by kind and place, never by an id: category, level and height, then the point, line or outline. One element answers for one item, the nearest first; the order of the items does not matter. Two walls on one line (one split by another wall), the pieces of a pipe with a valve in it and those of a railing answer together. Pieces of a wall have the asked type and stand at one height; one of another type counts only where none of the asked type is, and a wall above it (a moulding, the next storey) never. A column is found by the point it stands on and by base level + base offset, because Revit gives its location with z = 0. A door that is a panel of a curtain wall stands where the middle of its box is on the line of that wall. A `railing` with `points` is compared by its path, and by the measured height of its top rail when its type or `set` says one; one with `element` alone needs a railing on both sides of that stair or ramp. The railings that Revit builds with a stair are not `extra`. The scope (`ids`, `categories`, `level`) only limits which elements can be `extra`; an item is looked for in the whole model.
- **Tolerances**: place 5 mm, sizes 1 mm, angles 0.1 degree, `rotation` of a family 1 degree (360 is 0, but half a turn is a difference also when the family looks the same). An element up to 500 mm away (or half its size, at most 1,500 mm) is the same one: `moved_by` says how far.
- **`problem`** of an item: `missing`; `wrong_kind` (`design` "door", `model` "window": something of a related category or a plain solid stands there); `differs` with `differences` `[{what, design, model, by, unit}]`. `differs_only_in_constraint` is counted apart: the element stands and ends at the asked height, but on another level or on none (each such difference has `same_height: true`). A route has one result for each segment in `not_right`. Only what the item names is compared: a wall without `top_level` is not asked for its height, a door without `sizes` (or a `type`) not for its width. The one exception is the outer side of a wall without `flip`: when the walls of the list close an outline, it must be outside ("outer side"), unless both sides of the type look the same. With `sizes` the family of `type` counts and not the name of the type, because one may have been made for the size; the size is read from the instance, else from its type, and one that neither of them says is in `not_checked`. A parameter in `set` is read from the element, else from its type.
- **`extra`**: an element of a category that the items have, on their levels (of runs: in the box around them), that no item asks for: doubled, forgotten, or missing in the list. `extra_by_category` counts them.
- **`summary`**: `items`, `right`, `right_as_far_as_compared`, `differs`, `differs_only_in_constraint`, `wrong_kind`, `missing`, `extra`, `not_checked`. What cannot be compared (`opening`, `sleeve`, `hanger`, `fitting`, `cap`, rooms with `all`, everything on drawings) is in `not_checked` with the reason and never counts as right.
- **`right` means that every property the item has was compared.** An item without a difference of which one was not (the model does not show it, or this check does not look at it) counts as `right_as_far_as_compared`; `result` is "incomplete" then and `complete` false, `not_checked` says which property and why, a note names the items. Properties that the item does not have are never told.
- **How a door or window opens** (`opens_to`, `hinge_at`) is read from the swing it draws in a plan of its level, or as another one of its type draws it. When no plan shows one (many windows draw it at detail level Fine only), a sandbox copy gets a temporary plan as for the close look of `view_export_image`: detail Fine, cut above the sill, one per level, at most 8, always rolled back, told in `notes`. An element that is hidden there too (workset, phase, option) is judged by another one of its type on another level, else it counts as not compared. An original gets none, nor does a Revit the user started without "Let AI act"; the two values count as not compared there. `not_checked` says which it was: no grant, no copy, hidden in the temporary plan too, or a family that draws no swing.
- An end that Revit joined to another wall may lie inside that wall. A type that the model does not have, and a level that only the list has, are differences and not errors, so the list can be checked before the build. A hole of a floor or ceiling that touches the outline from inside counts as a notch: the outline without it is compared (a new floor needs the notch in `points`). A level that neither has is an error, as in `model_create_elements`.
- With `lod` in the same call an element that differs from its item gets no 300 (`as_designed`; a difference of the constraint alone takes nothing away), one that was compared only in part keeps its grade and is told in `not_checked`, and `lod` says how many elements were compared.

**Grading table.** This is the tool's own rule set, not a certificate, and it does not replace the LOD specification of a contract. An element has 300 when no rule of 300 fails, and 350 when besides that at least one rule of 350 is met and none fails. What could not be measured holds the grade back.

The rules of 350 follow the fundamental definition of LOD 350 (300 plus the interfaces with adjacent or dependent elements) and the inclusions of the BIMForum LOD Specification 2024, part I, for each kind. They measure the solids: "touches" means a gap of at most 3 mm (a steel member 28.4 mm, the usual cutback that its connection fills), in the model and its loaded links. What to know about them:

- **Each kind is asked only its own rules**, and a rule that is asked must be answered: one without an answer (`not_measured`: no solid, no room in the model, a material nobody can tell, no time left) keeps the element at 300. No rule may use more than 40 % of the time of the check; the elements after that are in `not_checked`.
- **Concrete**: the specification puts dowels and embeds at 350 and all other reinforcement at 400. `dowels` follows the line of every bar: one has to lie at least 50 mm in the member and at least 50 mm in another wall (masonry too), slab, beam, column, foundation or stair. A cage that stays inside is no proof, and a bar that ends in the air ties nothing. What a member is made of is told by its material (class, physical asset, then its name) before its family: a timber rafter drawn with a family for concrete is asked for its ends only. Slabs, walls and foundations under floors are not asked for reinforcement, so a 350 says nothing about it.
- **`run_support`** `{asked, not_asked}` counts the runs by reason. The specification asks for all hangers and supports that the layout uses; one is enough here, so a yes says nothing about their spacing or load. A run cut into pieces under 1500 mm is not asked, and a hanger more than 3 mm away does not count. A run below the ground counts as buried when no slab is within 4 m below it; with a slab below and another one above it stands in a room, however high.
- **`bars`** `{sets, in_host, not_in_host, corner_bars, corner_ids, not_measured, ids, where, not_measured_because}`: Revit counts no material for reinforcement either, so sets of bars have no grade and are not in `in_scope`; `bar_in_host` is measured for each set in the scope and told here. A set that is not in its host does not change `result`.
- **Railings have no grade**: Revit counts no material for their category, and that is how the checks know a body. Only `stair_railing` looks at them, as a part of what a stair needs.
- **`clash_free`** `{pairs_tested, near_without_solid, near_with_mesh, host_not_cut}` tells how much the rule compared. `near_without_solid` names what has no solid (a mesh, only lines) and whose box something enters: the rule has no answer there, look at the two by eye. `near_with_mesh` `{elements, ids}` names what is a mesh in part, and the ground when it is only triangles: only solids were compared there, so a yes says nothing about the mesh. `host_not_cut` names hosted elements that lie in the material of their host: they pass, because a socket box in a wall is right so, but a recessed light or a diffuser needs its opening. `where` names what an element shares its space with, how large and where; "not joined" means that a join would settle it.
- **Not looked at**: anchor bolts, embeds, joints, chamfers, stiffeners, seismic bracing, clear zones for access, and how many supports a run needs. `suspension` of a ceiling is no until its framing or hangers are modelled.
- **`without_own_solid`** `{elements, ids}`: beams and columns whose whole volume a join gave to the wall or beam around them, such as a lintel inside its wall. They are measured as they were placed. Give it back with `model_transform_elements`, action `cut_joined`, the wall as `target` ([recipes.md](recipes.md), "Lintels and ring beams in masonry").
- **Furniture and casework**: the specification stops at 300 for them; the rules here are the fundamental definition only.
- **`no_350_defined`** `{elements, categories}`: planting, entourage (people, cars), topography, parking, roads, masses and loose generic models. They stay at 300 and never pass. For plants the specification asks for clear zones and stakes, which nothing here measures.

| Rule | LOD | Says no when |
|---|---|---|
| `own_family` | 300 | it is a plain solid (kind `solid`, an imported shape) in place of a family or system type |
| `category` | 300 | it is such a solid in Generic Models |
| `real_type` | 300 | the family or type is a placeholder or named generic, default, dummy, temporary, tbd |
| `layers` | 300 | a layer has no thickness and is no membrane |
| `material` | 300 | it has no material, or a layer without one. Not asked: runs, fittings and equipment, and render content (RPC trees, people, cars), which has no solid and carries its look in its own file |
| `size_in_table` | 300 | the size of a run is not in its segment or size list |
| `level` | 300 | it has neither level nor host, is no part of something that has (a stair, a railing, a curtain wall), and is not connected to a run that has a level |
| `as_designed` | 300 | it differs from its item of the design (only with `design` in the same call; an element without an item is not asked) |
| `connected` | 350 | an end is not connected; for electrical fixtures, lights, devices and boards also: no circuit with a panel feeds it |
| `joints` | 350 | a joint does not agree in shape, size, position or direction |
| `in_wall` | 350 | a door or window has no wall or is not inside it |
| `reaches_top` | 350 | a wall is not tied to a level or roof at its top, or does not reach it |
| `ends_bear` | 350 | an end of a beam, rafter or purlin touches nothing that holds it. What only lies on top does not hold it; an end past its support (eaves) is held by what is under the outer third |
| `stands_on` | 350 | the foot of a column touches nothing that goes on below it |
| `carries` | 350 | the upper half of a column or foundation touches no wall, column, beam, slab, roof or stair that begins higher than its foot, and no pipe, duct, tray or conduit lies on its top (3 mm, with its insulation). A run beside it, through it or clamped to its side is not carried |
| `carried` | 350 | a floor or roof touches no wall, beam, column, foundation, slab or ground that begins lower |
| `suspension` | 350 | a ceiling touches no framing, hanger, slab or roof above it (the walls around it do not count) |
| `openings` | 350 | a run goes through the wall, floor, roof, ceiling or beam without an opening or sleeve, or does not fit it; or a stair goes up into the slab. No answer: a run that could not be followed (flexible, bent) touches it, or it has a face that is neither flat nor round where a run goes in |
| `dowels` | 350 | a concrete beam, column or foundation has no bar that goes from it into a neighbour, 50 mm or more in both |
| `steel_connections` | 350 | a steel beam or column has no structural connection |
| `stair_ends` | 350 | a stair does not touch a floor at its foot, or none at its head that is at most a riser higher |
| `stair_opening` | 350 | a slab, roof or ceiling is less than 1800 mm above a tread |
| `stair_railing` | 350 | a side of a run more than 500 mm above the foot has neither a wall within 150 mm nor a railing within 300 mm: its balusters or a rail, 100 to 1000 mm above the tread (landings are not looked at) |
| `holds_run` | 350 | a hanger (known by its name) touches no pipe, duct, tray or conduit |
| `hangs_on` | 350 | a hanger touches no slab, roof, beam, wall or column |
| `run_support` | 350 | nothing carries a horizontal pipe, duct, tray or conduit that lies free over 1500 mm or more: no hanger, post, bracket, structure, equipment, ground or bed of sand touches the middle of its underside (3 mm, the run or its insulation) or both of its sides like a clamp, on it or within 500 mm of its ends on the next part of the same run. A rod or wall beside it, what it goes through, and the equipment at its end do not carry it. Not asked: mostly vertical, flexible and shorter runs, and those inside a wall, slab or the ground |
| `sleeve_fits` | 350 | a sleeve (known by its name) stands around no run inside a host, is too small, or ends more than 10 mm inside the host |
| `supported` | 350 | a fixture, equipment, piece of furniture or hosted generic model touches nothing that holds it. A wall, post or floor that touches it holds it wherever that is; else furniture and equipment that stops up to 100 mm straight above a floor floats, and another piece of furniture or equipment holds it only when that one is held |
| `service_connector` | 350 | a fixture or equipment has no connector at all |
| `circuit` | 350 | a fixture or equipment with an electrical connector is on no circuit with a panel (a panel: feeds none and is on none; a switch: is in no switch system). Two or more panels that feed circuits and are fed by none have no answer: only one can be the first of the building. Nor has such a panel when Revit could not read another one; the reason names it |
| `in_room` | 350 | furniture, casework or special equipment stands inside the building and in no room. Inside: under a slab or roof, and walls or a sloping roof are around it on every side. Not asked: what is on the facade, under the eaves, in the thickness of a wall or in a carport |
| `clash_free` | 350 | it fills the same space as another body: more than 10 mm deep, or half of the smaller one. Each common body is judged by itself, and its depth is taken across its own flat faces too, so a turned house measures the same. A rod, sheet, flange or web that is itself no thicker than 10 mm counts when it goes in by more than that; what comes free by moving it 10 mm or less does not (a face plate in the plaster). A thin round shell with a hole through it is not found. Asked of every kind with a body, against every other one, with the solids and the exceptions of the check `clash` (joined, hosted, connected; a run in its sleeve; a hanger and its run); a run in a wall or slab counts too. No answer: it or something whose box it enters has no solid, Revit could not compare the two, or the time was over. Yes alone gives no 350: that nothing is in the way is no interface |
| `bar_in_host` | 350 | a rebar has no host, a bar of the set lies less than 50 mm in it (also one that is itself shorter: `where` tells its length), or 50 mm or more of a bar are in the air (a starter bar may go on into the next member). Concrete that touches the host counts as the host: the corner bar of a wall lies in the wall that crosses it. But one bar of the set at least has to lie in the host itself; a set of a single bar that lies only beside it has no answer. A bar wholly in masonry beside its host fails |
| `requirements` | 350 | it does not meet a rule given in `rules` (meeting one proves nothing by itself) |

### Member paths (`@`)

`model_query_elements` entries of `fields`, `group_by`, `totals` and the `name` of a filter that start with `@` read Revit API members of each element, read-only. Plain entries (parameter names, BuiltInParameter names, `Name`) work as before. Design and safety policy: [ADR-008](../architecture/decisions/adr-008-read-only-member-paths.md). Worked example: [recipe (f)](recipes.md#f-measure-viewport-and-view-placement-on-sheets).

| Entry | Returns |
|---|---|
| `@*` | The element's readable members, no values: `{class, members:[{name, kind, type}], total, truncated}`; `kind` = `property`, `method` or `descriptor`; at most 200. |
| `@A.B.C` | The value at that path, e.g. `@Location.Point`, `@Position` (base point), `@Curve` (grid), `@GetBoxCenter`, `@ViewId.CropBox`, `@ViewId.Scale`. At most 6 member segments. |
| `@A.B.*` | The members of a nested object, e.g. `@ViewId.*`. |
| `@BoundingBox` | `get_BoundingBox(null)`: model extents. |
| `@BoundingBox(owner)` | The bounding box in the element's owner view, e.g. a titleblock or viewport on its sheet. |
| `@BoundingBox(active)` | The bounding box in the active view (active document only). |

- An ElementId inside a path resolves to its element (`@ViewId.CropBox` reads the placed view's crop box); at the end of a path it is returned as `{id, name}`. Names match case-insensitively (exact case preferred).
- **Through a list**: a path that goes on behind a list of plain API objects gives the value of each item, in its order: `@GetTypeId.GetCompoundStructure.GetLayers.Width` → `value` is a list, and `mm` `[20,115,15]`. A place without a value is `null`, an item that cannot be read has its own `{error}`. At most the first 50 items (`count`, `truncated`). A member of the list itself comes first (`Connectors.Size`); `.*` behind a list names the members of its items. Not for lists of elements or ids: query those by category. In `group_by` such a list is one key; it is no number for `totals`. Example: [recipe (k)](recipes.md#k-check-the-layers-against-the-design).
- Readable: public instance properties (getter, no index) and zero-argument methods named `Get…`, `Is…`, `Has…`, `Can…` on `Autodesk.Revit.DB` types. Always refused (`member_not_allowed`): names that start with a write verb such as Set, Delete, Create, Start, Close or Save (so `StartPoint` too), geometry (`Solid`, `Face`, `GeometryElement`, ...), members of `System.Object` and of non-DB types. Only the `BoundingBox` entries take an argument.
- Each field returns `{value, type}` (`type` = .NET type name; a plain decimal number also has `unit: "internal (ft, ft2, ft3, rad)"`, because Revit gives no unit with it: `@Width` of a 200 mm wall is 0.656; widths of walls and layers and the diameters of `@GetSizes` of a pipe segment also have `mm`) or `{error: {code, message}}`; one failed field never fails the call. Codes: `invalid_path` (syntax), `not_found` (no such member, or id not in the document), `member_not_allowed`, `threw` (the Revit call threw; the message carries the exception), `null` (a value on the path is null, an invalid id, or not visible in that view), `budget_exceeded` (the 30 s per-call budget for member paths is used up), `calculating` (see *Flow and pressure* below).
- Values: `XYZ` → `{x, y, z}` in feet plus `mm`; a direction (the last member is or ends in `Orientation`, `Direction`, `Normal`, `Axis`, `BasisX`, `XVec`...) → only `{x, y, z}` of the vector, no unit; `UV`, `Outline`, `BoundingBoxUV` and `BoundingBoxXYZ` (`min`, `max`, `enabled`, `transform`) likewise; `Transform` → `origin`, `basis_x/y/z`, `rotation_deg`, `scale`, `is_identity`; lines and arcs → `{class, start, end, length, length_mm}` (+ `center`, `radius` for arcs); Element → `{id, name, class, category}`; Category → `{id, name, builtin}`; Parameter → like a plain field; enums by name; Connector → `{id, kind, domain, connected, shape, diameter_mm | width_mm + height_mm, origin}`; collections → `{items (first 50), count, truncated}`; other objects → `{class, hint}` (append `.*` to list their members).
- Units: the result includes `member_paths_note`. Viewport and sheet values (`GetBoxCenter`, `GetBoxOutline`, `GetLabelOutline`, `BoundingBox(owner)` of a titleblock) are sheet paper space, so `mm` is paper mm; a view `CropBox` is model space; `Scale` is an integer (`100` = 1:100).

### Numbers, filters and totals

What `model_query_elements` returns for a parameter, and which key to use:

| Key | Meaning |
|---|---|
| `display_number` + `unit_id` | The number in the project's unit; `unit_id` (`millimeters`, `squareMeters`, `degrees`...) is the same in every language, `unit` is Revit's label for it. **Use this one.** |
| `metric` + `metric_unit` | The same in a fixed unit (mm, m2, m3, deg, L/s, Pa, W...), when the project's unit is another one. A plain Number has none. |
| `value` | Revit's internal number: feet, square feet, cubic feet, radians, kelvin. |
| `display` | The text Revit shows: **rounded**, with the project's separators ("2.743" can be 2743 mm). Never compute with it. |
| `yes_no` | `true` / `false` of a yes/no parameter (`value` is 1 / 0, `display` is in Revit's language). |
| `has_value: false` | The parameter is empty. A 0 in `value` then means nothing. |
| `from: "type"` | The element has no such parameter, its type has it (`Width` of a door). `null` instead of an object: neither has it. |

- **`format: "table"`**, for many elements: `{columns, rows, errors}` instead of `elements`, about 85 characters for a pipe with both ends, diameter and system instead of 800. `columns` begins with `id`, `name`; each unit stands once, in the name of its column (`Diameter [mm]`). Numbers are metric, or in the unit a field asks for: `"Length [m]"`. Points are `[x,y,z]` in mm, rounded to 0.1; `@Location.Curve` is `[start,end]` (a third entry names a curve that is not straight); boxes `[min,max]`; connectors `[[x,y,z,size,connected],...]`, the size of a rectangular one `[width,height]`; other elements are their name; empty is `null`. A cell that could not be read is `"error: <code>"`, explained once in `errors`. When `truncated` is true, go on with `offset` + `returned`. `@*` needs the full answer.
- **Filters** (`{name, op, value, units}`): a plain number is in the project's unit; `"300 mm"`, `"2,5 m"` or `300` with `units: "mm"` is compared in that unit. The number decides, never the rounded text, and 300 mm made of feet is 300 mm (tolerance 0.000001). A unit that does not fit, or a number that can be read in two ways (`"1,234"`), is refused. An empty parameter matches only `not_equals`, and `exists` with the value `false`, which finds the elements without a value. Yes/no takes `true`, `"Yes"` or `1`.
- **`circuit` and `panel`** are no parameters: for sockets, lights and equipment `circuit` gives `"DB1: 3"` (panel and number, with `circuit_ids`), `panel` the board; both work in `fields`, `filters` and `group_by`. `{"category": "OST_LightingFixtures", "filters": [{"name": "circuit", "op": "exists", "value": false}]}` lists the lights on no circuit. The circuits themselves are `class: "ElectricalSystem"`. A parameter of the model with that name comes first (`Panel` in an English Revit, the same value).
- **`@source`** is no member path: in `fields`, `filters` and `group_by` it is the text that `source` of `model_create_elements` or `model_set_values` left on the element. `{"name": "@source", "op": "exists", "value": false}` needs no `category` or `class` and lists what stands in the building without one.
- **`totals`** (numeric parameters or `@` members) and **`group_by`** (parameters, `@` members, or `type`, `level`, `category`, `system`) fill `summary`, always over **all** matching elements, whatever `limit` and `offset` are. Without `fields` and `limit` no elements are listed.
- `summary`: `{elements, totals: {<name>: {sum, min, max, unit, metric: {sum, min, max, unit}, min_id, max_id, with_value, without_value}}, groups_total, groups_truncated, groups: [{key, elements, totals}]}`. At most 500 groups are listed; the totals above them count all.
- Elements without the value are in `without_value` and never count as 0; texts are in `not_a_number` (with an example), also a room area that Revit shows as "Not Enclosed". Numbers of different units give `error` and one total each in `by_unit`. Temperatures and slopes have no `sum`. The sum of a yes/no parameter is the number of yes.
- **Flow and pressure** (`RBS_*FLOW*`, `RBS_*VELOCITY*`, `RBS_*PRESSURE*`, friction, loss, fixture units; `@ConnectorManager.Connectors.Direction`, `.Flow`, `.PressureDrop`; `@GetFlow` of a system) are calculated by Revit in the background after each change of a network, some seconds to half a minute. A call that asks for one, an edit, a save, an export or a change of the view waits for the end by itself, at most 90 s (`waited` in the answer tells it when it took more than 3 s): just call, do not sleep between edits. When the calculation does not end in that time, an edit ends with `BUSY` and was not started; a read has `null` for these values, `notes` says so, and all other fields are there; parameters that only the family of a fitting or a piece of equipment has are `null` too, and `model_get_element` leaves them out (`parameters_note`). A filter, `group_by` or total on one, and `schedule_read` of a schedule with such a column, end with `BUSY` then: wait and ask again. A value that Revit could not calculate is `null` with a note, and in no total.
- Several parameters of an element can share a name ("Sheet Number" of a sheet): the one that is filled is read, a built-in one first. A value is written to the one that can be written, a built-in one first, whatever they hold, and that one is read back.
- Read `notes`: names that no element has, parameters that share a name and have different values, elements of other design options, demolished elements and stacked walls inside a total.

### Changing views (`view_change`)

One entry of `changes` does the same to all its `views` (names, sheet numbers, ids of views, view templates or viewports). Steps run in this order for the whole call: `set`, `hide` and `show`, `crop`, `annotation_crop`, `section_box`, `datums`, `place`.

| Argument | Values |
|---|---|
| `set` | `scale` (50 or "1:50"), `detail_level`, `visual_style`, `template` (name; `none` takes it off), `apply_template` (copies its settings once, nothing stays locked; `none` is for `template`, `underlay` and `scope_box`), `underlay` (a level; `none`), `scope_box`, `crop_visible`, `far_clip`, `name`, or any parameter of the view |
| `crop` | `on`, `off`, `fit` (the whole building), `{fit: [ids or categories], margin}`, or `{min, max}`: of a plan the model's `[x, y]`, of a section or elevation `[along, z]`, where along is the model's x or y; of a section that is turned give both corners as `[x, y, z]` |
| `annotation_crop` | `true`, `false`, or its offset on paper |
| `section_box` | as `crop`, with `[x, y, z]`; 3D views only |
| `hide`, `show` | categories (`OST_Grids`, the name Revit shows, `Walls: Common Edges`, the file name of an imported drawing), ids, or whole classes: `annotations`, `imports`, `model`, `analytical` |
| `datums` | `true`: the lines of grids and levels end at the crop, in this view only; a number: that far beyond it |
| `place` | on its sheet: `at` (middle of the viewport; top left corner of a schedule), `title` (`on`, `off` or a viewport type), `title_at`, `title_length` |

- **Everything is read back** from the views after the commit: `elements` has per view the values before and after, `read_back` counts what is as asked, and a row with `differs` says what is not and why (an element that was shown while its category is hidden).
- **A view may be in several entries**: all plans get something, one of them something else. They are applied in their order; of what two of them decide the last one counts, and `notes` say so. A later template decides the settings and categories it locks, a later class its categories, a later scope box the crop. `set` of all entries runs first: what an earlier entry hides stays hidden after `apply_template` of a later one.
- **A name that no view has can be a view template.** The change then goes to every view that uses it: the row says `is_template` and `views_using`, and `notes` name the views. A view goes first when both have the name.
- **A view template locks settings.** Then nothing is changed and the error names the template and both ways out: `set: {"template": "none"}` in the same entry, or the id of the template in `views`. `template_locks` of each row lists what its template locks.
- **A scope box decides the crop** of its views: `set: {"scope_box": "none"}` first. A crop with a shape of its own or with a break becomes a rectangle; `notes` say so.
- **On a sheet** a new crop or scale changes the room a view takes: `on_sheet` has its rectangle beside the paper, and `notes` say when it reaches over the edge.

### Close look (`view_export_image`)

It renders through the Revit API, so it works when Revit is covered, minimized, locked or RDP-disconnected. Without `ids` and `points` it exports a view as it is (`view_id`, `name`, default: the active view; 1600 pixels wide) and answers with the path. With them it is a **close look**: a temporary view around the elements, exported and rolled back; the picture comes with the answer. A close look works on **sandbox copies only** (else `SANDBOX_VIOLATION`): an original gets no transaction, not even one that is rolled back, and not in level Auto with *Edit copies only* off either. In a Revit the user started it needs "Let AI act" (else `PERMISSION_DENIED`). Use `sandbox_copy_model`, or export an existing view of the original.

| Argument | Meaning |
|---|---|
| `ids` | Up to 200 elements of the open model. An element of a link has no id here: use `points`. |
| `points` | Corners of an area, `[x,y,z]` with `units`. Without `ids` a z is needed: the floor of the storey; one height counts as 3 m. Together with `ids` the picture holds **both** (it is never cut down to the points): `area.at` = the pixels of the points' area, and `notes` say when the area is cut away or the ids need a wider picture anyway. |
| `from` | `plan` (default): cut like a floor plan through doors, windows, walls and columns, just above everything else. `top`: from above, what lies higher is cut away. `front` looks north, `back` south, `left` east, `right` west; what stands before the elements is cut away. `3d`: from the south-east above. `section`: a vertical cut through the middle of the first id. |
| `look` | Section only: `across` (default; square to the first element that has a direction, a door: its wall), `along`, or a direction as text, `"[0,1]"` = north. |
| `margin` | Around the elements, with `units`; default a tenth of their size, at least 500 mm. |
| `detail`, `style` | `coarse`, `medium`, `fine` (default); the visual styles of Revit's interface, default Hidden Line, for `3d` Shaded with Edges. |
| `links`, `highlight`, `annotations` | Default true, true, false. Highlight: the asked elements in magenta, all others grey. |
| `pixel_width` | The longer side of the picture; default 1200, at most 4096. |

The answer: `frame` (`left_bottom` and `right_top` in model coordinates, the directions `right` and `up`, `width`, `height`, `mm_per_pixel`, and `pixels` `[x0,y0,x1,y1]` of the frame in the picture), `visible` (each asked element with `at` = its pixels), `not_visible` (`ids` with the `reason`), `model_unchanged`. A distance in the picture is pixels x `mm_per_pixel`, square to the look. Without `mm_per_pixel` the frame was not found in the picture: do not measure.
