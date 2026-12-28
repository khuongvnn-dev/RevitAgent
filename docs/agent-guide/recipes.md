# Recipes

Each recipe has a goal, the steps with tool calls, how to verify, and common traps. Field names in tool results (for example `elements`, `columns`) are **examples**: read the real result and use the names it returns.

Common preconditions: you have a `pid` from `revit_list_instances`; the open model is a **copy** in the sandbox (`sandbox_copy_model` then `doc_open`); `revit_get_state` reports ready. Safety rules: [README.md](README.md) section 4.

Traps common to every recipe:

- A modal dialog hangs every call (`MODAL_BLOCKED`): use `revit_list_dialogs`. Answer only informational dialogs; **never answer** a security / unsigned add-in / license / recovery / delete / overwrite / replace dialog. Stop and ask the user. (A disabled Delete button on a dialog does not make it forbidden; see [revit-process-and-dialogs.md](revit-process-and-dialogs.md).)
- Ribbon buttons have ids like `ID_...`; prefer `id=` over `ref` or `name=`.
- Observe again after each action; do not queue several blind actions.
- Before assembling UI steps, look for a tool (recipe (e)) or a macro (`macro_list`, [macros.md](macros.md)): one call is faster and cheaper than a chain of clicks, and it is rolled back when it fails.

---

## (a) List the names of every Level

**Goal**: get the names (and elevations) of all Levels in the model. Replayable example: `examples/scenarios/levels-inventory`.

Levels are schedulable (verified on Revit 2024.3: `schedule_list_schedulable_categories` returns `schedulable: true`, and a Name + Elevation schedule was created). Pick the path by what the user needs:

1. **Data only** (fast, no model change): read straight from the model.
   ```json
   { "tool": "model_query_elements", "args": { "pid": 12345, "category": "Levels", "fields": ["Name", "Elevation"], "limit": 500 } }
   ```
2. **A schedule inside the model** (on the sandbox copy): use the macro instead of clicking through the UI.
   ```json
   { "tool": "macro_run", "args": { "name": "create-schedule", "args": { "pid": 12345, "category": "OST_Levels", "fields": ["Name", "Elevation"], "sort_by": ["Elevation"] } } }
   ```
   Filters, groups, totals or a place on a sheet: `model_create_elements` with the kind `schedule`, recipe (e). The macro calls `schedule_create` (Write; sandbox copies only, otherwise `SANDBOX_VIOLATION`) then `schedule_read`. For another category you are unsure about, check first with `schedule_list_schedulable_categories` (`category`); if `check.schedulable=false`, fall back to path 1.
3. **Verify**: the number of elements returned matches the Levels you see (open a Section/Elevation view or `ui_screenshot`); names are not empty; `doc_info` confirms you read the copy.
   ```json
   { "tool": "doc_info", "args": { "pid": 12345 } }
   ```

**Traps**: set `limit` high enough. `Elevation` is in Revit API internal units (usually feet), not millimetres.

**Freeze**: `examples/scenarios/levels-inventory` performs the data read without an AI (`scenario_validate`, then `scenario_run`).

---

## (b) Create a Room schedule through the UI

**Goal**: create a Rooms schedule with columns Level, Number, Name through the UI, then read it back. Run for real on Revit 2024.3 against a sandbox copy. Frozen example: `examples/scenarios/room-schedule-ui`.

If you only need the schedule, `macro_run create-schedule {category: "OST_Rooms", fields: ["Level", "Number", "Name"]}` does it in one call. Use the UI route below when the task is to exercise the UI itself.

1. Confirm readiness:
   ```json
   { "tool": "revit_get_state", "args": { "pid": 12345 } }
   ```
2. Open **Schedule/Quantities**. With the Bridge, post the command instead of searching the ribbon:
   ```json
   { "tool": "command_list_postable", "args": { "pid": 12345, "name_contains": "Schedule" } }
   { "tool": "command_post", "args": { "pid": 12345, "command": "ScheduleOrQuantities" } }
   ```
   The correct name is `ScheduleOrQuantities` (not `ScheduleQuantities`). `command_post` wakes Revit's message loop (a posted command runs from Revit's idle processing, which a Revit in the background may otherwise not reach) and tries to bring Revit to the foreground (`revit_activated`). If nothing opens within a few seconds, `ui_snapshot` Revit (it also wakes it) or `ui_click` the Revit status bar (bottom left). Without the Bridge: click the ribbon tab `id=View` (Revit 2024 ribbon tabs are Buttons with `id=<tab name>`), then the Schedules dropdown.
3. The **New Schedule** dialog (its own window; fast to read):
   ```json
   { "tool": "ui_wait", "args": { "pid": 12345, "window": "New Schedule", "state": "appears", "timeout_s": 30 } }
   { "tool": "ui_type", "args": { "pid": 12345, "window": "New Schedule", "selector": "id=3010", "text": "Rooms" } }
   ```
   The Category list (`id=2167`) is an owner-drawn control: UI Automation does **not** see its items, so `ui_select` does not work. Type into the "Category name search" box (`id=3010`) to filter to one item, `ui_screenshot` to see it, then `ui_click` the **Rooms** item by image coordinates (x/y = image pixel / `scale`). Revit changes Name to "Room Schedule" when Rooms is selected, which is a verification sign. To set the name, `ui_type` into `id=2010`. Click `name=OK`.
4. The **Schedule Properties** dialog; the "Available fields" list (`id=2095`) is a standard List:
   ```json
   { "tool": "ui_select", "args": { "pid": 12345, "window": "Schedule Properties", "selector": "in=id=2095;name=Level" } }
   { "tool": "ui_click",  "args": { "pid": 12345, "window": "Schedule Properties", "selector": "id=2092" } }
   ```
   (`id=2092` is the Add button.) Repeat for `Number` and `Name`. Check "Scheduled fields" (`id=2094`) with `ui_snapshot` and `selector: "id=2094"`. To sort, `ui_select` `type=TabItem;name=Sorting/Grouping`, then `ui_select` the combo `id=2104` with `item: "Level"`. Click `name=OK`; `ui_wait` with `state: "gone"`.
5. **Verify in the model** (the UI can lie):
   ```json
   { "tool": "doc_info", "args": { "pid": 12345 } }
   { "tool": "schedule_read", "args": { "pid": 12345, "name": "AI Demo - Rooms by Level" } }
   ```
   Expect: `active_view` is the schedule you just created; `fields` = Level, Number, Name; `body.data_rows` = the number of rooms in the model (rows below the headings); `body.rows` holds data rows only, the column headings are in `body.header_cells` (counted by `body.header_rows`); `body.returned_rows` and `body.truncated` tell you whether `limit` cut the list.

**Traps**: steps 3-4 open **modal dialogs**; if the agent stops halfway, every later Bridge call hangs. Always close them (OK/Cancel). Numeric ids (`2104`, `2092`...) are Win32 control ids of Revit 2024: stable between runs but possibly different in other versions, so confirm with `ui_snapshot`. The "Then by" box may still be locked right after choosing "Sort by": skip it or observe again. The "Delete" / "Delete Field" buttons of this form do not make the gateway refuse it (only a dialog that *asks to confirm* a deletion is blocked). The column and row counts from `schedule_read` are the truth.

---

## (c) Run an add-in command without its source code

**Goal**: run a ribbon command of an add-in, fill in its dialog, and verify the result in the model.

Shortcut: `macro_run run-addin-command {pid, text: "<button text>", wait_window: "<window title>"}` finds the one matching postable ribbon button, posts it, waits for the window, and lists dialogs (see [macros.md](macros.md)). The manual steps follow.

1. List ribbon buttons and postable commands:
   ```json
   { "tool": "ribbon_list_items", "args": { "pid": 12345 } }
   { "tool": "command_list_postable", "args": { "pid": 12345 } }
   ```
   Find the add-in's button (id like `ID_...`, tab, panel). **Read the command name before running it**; if it looks like it deletes or overwrites in bulk, ask the user.
2. Record the state before, for comparison (element count, warnings):
   ```json
   { "tool": "model_query_elements", "args": { "pid": 12345, "category": "Walls", "fields": ["Name"], "limit": 1000 } }
   { "tool": "model_get_warnings", "args": { "pid": 12345 } }
   ```
3. Run the command:
   ```json
   { "tool": "command_post", "args": { "pid": 12345, "command": "ID_..." } }
   ```
   If the add-in has no postable command, click its ribbon button with `ui_click` and an `id=` selector.
4. Observe the add-in window (its own window):
   ```json
   { "tool": "ui_list_windows", "args": { "pid": 12345 } }
   { "tool": "ui_wait", "args": { "pid": 12345, "window": "<add-in window title>" } }
   { "tool": "ui_snapshot", "args": { "pid": 12345, "window": "<add-in window title>" } }
   ```
5. Fill in: `ui_type` into fields (`id=` if the add-in sets AutomationIds; otherwise `ui_inspect` to get the best selector), `ui_select` for combo boxes and lists, `ui_toggle` for check boxes, `ui_click` the run button. Observe again after each step.
6. Close the add-in's dialog with its own button (OK/Close) and `ui_expect` that the window is gone.
7. **Verify in the model**: compare `model_query_elements` / `doc_info` / `model_get_warnings` with the state before (the right number of new elements, no unusual new warnings).

**Traps**: an add-in may raise a security / unsigned / license dialog: **do not answer it; stop and ask the user**. (In a Revit the gateway launched, the unsigned add-in prompt is answered only from the owner's allowlist.) An add-in that shows an overwrite / replace / delete dialog: also stop and ask. Work only on the sandbox copy. A modal add-in window hangs Bridge calls until it is closed: use UI tools (they work while a modal is open) to close it. On `TIMEOUT` the work may still be running: check the state before calling the command again.

---

## (d) Record and replay

**Goal**: turn recipe (b) into a scenario that replays without an AI.

1. Start recording (in the same MCP session that will do the work):
   ```json
   { "tool": "recorder_start", "args": { "name": "Create a Room schedule through the UI" } }
   ```
2. Do recipe (b) from the start through the verification (`schedule_read`, `model_list_views`). Prefer `id=` selectors; failed calls are not recorded.
3. Stop recording:
   ```json
   { "tool": "recorder_stop", "args": {} }
   ```
4. Export a draft:
   ```json
   { "tool": "recorder_export", "args": { "name": "room-schedule-ui" } }
   ```
   The result lists `files`, `todos` and `not_exported`. By default the folder is `<data>\scenarios\room-schedule-ui\` (`<data>`: the data folder of [run-data.md](run-data.md)) and it contains `scenario.yaml` (and `ui\*.json` UI scripts).
5. Fix the TODOs in `scenario.yaml`: `TODO-ref:...` selectors become `id=<AutomationId>` (`ui_inspect`); set `model:` to the original model (the runner copies it into the run folder); set `revit_version`; review the expected values in `checks` (they come from the recording and need a person to confirm them).
6. Validate, then run:
   ```json
   { "tool": "scenario_validate", "args": { "scenario_dir": "C:\\Users\\<user>\\AppData\\Local\\RevitAgent\\scenarios\\room-schedule-ui" } }
   { "tool": "scenario_run", "args": { "scenario_dir": "C:\\Users\\<user>\\AppData\\Local\\RevitAgent\\scenarios\\room-schedule-ui", "pid": 12345 } }
   ```
7. Read `report.md` in the run folder (the path is in the `scenario_run` result; or `scenario_list_runs {scenario: "room-schedule-ui"}`). The "Needs attention" section lists FAIL / NOT_MEASURABLE / SUSPECT checks. Fix the scenario until it PASSes, then copy the folder into the repository and commit.

**Traps**: a ui step that leaves a window open is marked FAILED (`leave_open: false` by default), so close dialogs inside the script. Do not record or replay answers to security / license / recovery / delete / overwrite dialogs: validate refuses them. `scenario_run` runs one at a time and uses its own copy of the model; do not open the model yourself while it runs.

Format details and checks: [scenarios.md](scenarios.md).

---

## (e) Change a model without the UI

**Goal**: set values, create, move, delete, save and export on a sandbox copy with tool calls only. Every call is all or nothing: on any error the model is unchanged and the message names each bad item and the valid values, so correct the arguments and send the call again.

1. **Find ids** (types too: `include_types`, or `class` such as `WallType`):
   ```json
   { "tool": "model_query_elements", "args": { "pid": 12345, "category": "OST_PipeCurves", "fields": ["Diameter"], "limit": 100 } }
   ```
2. **Change values, names, types.** Many elements and many values in one call. Numbers are in the project's units, texts may carry a unit (`"1300 mm"`, the safe way); `notes`, or the error, tells in which unit a plain number was read. Choices as Revit shows them. A renamed level keeps the names of its views (`notes` say so): set their `Name` too if they must match. `notes` also say when a new length made a part of a door, window or other family vanish, such as a frame of 0 mm:
   ```json
   { "tool": "model_set_values", "args": { "pid": 12345, "changes": [
     { "ids": [1001, 1002], "set": { "Comments": "checked", "Diameter": "100 mm" } },
     { "ids": [2001], "set": { "Name": "SITE - True North", "Orientation": "True North", "View Scale": "1:200", "Visual Style": "Shaded", "Detail Level": "Fine" } }
   ] } }
   ```
   Visual styles: Wireframe, Hidden Line, Shaded, Consistent Colors, Realistic, Textures (from Revit 2024); "Shaded with Edges" and "Realistic with Edges" also show edges.
3. **Create.** A route of points becomes connected segments with elbows and transitions; later items may use earlier ones by name:
   ```json
   { "tool": "model_create_elements", "args": { "pid": 12345, "units": "mm", "items": [
     { "kind": "pipe", "level": "Level 1", "points": [[0,0,2700],[5000,0,2700],[5000,4000,2700]], "set": { "Diameter": 100 } },
     { "kind": "view", "view_type": "floor_plan", "level": "Level 1", "name": "Pipes L1" },
     { "kind": "sheet", "number": "M-101", "name": "Pipes" },
     { "kind": "viewport", "sheet": "M-101", "view": "Pipes L1" }
   ] } }
   ```
   Read `notes` in the result: they name every default the tool chose (type, system, height) and every joint it could not make. Then `read_back`: the tool measures the finished elements. "37 of 37 as asked" is done; otherwise the rows with `differs` say what Revit made of them (`asked`, `got`, `because`; also a property that you gave and this kind does not use), and `also_changed` which other elements nearby changed with them. Correct those before you go on.

   **A connected pipe or duct system.** `element_items` names earlier items of the same call by index, from 0:
   ```json
   { "tool": "model_create_elements", "args": { "pid": 12345, "units": "mm", "items": [
     { "kind": "mep_type", "type": "Standard", "name": "Steel welded", "routing": { "elbow": "Elbow - Generic: Standard", "tee": "Tee - Generic: Standard", "transition": "Transition - Generic: Standard", "cap": "Cap - Generic: Standard" } },
     { "kind": "pipe", "type": "Steel welded", "level": "Level 1", "points": [[0,0,3000],[4000,0,3000],[8000,0,3000]], "sizes": [[100],[80]], "slope": 1 },
     { "kind": "pipe", "type": "Steel welded", "level": "Level 1", "points": [[2000,0,2980],[2000,3000,2980]], "sizes": [[50]] },
     { "kind": "fitting", "element_items": [1, 2] },
     { "kind": "inline_part", "type": "Gate Valve: 50 mm", "element_items": [2], "points": [[2000,1500]] },
     { "kind": "cap", "element_items": [1] },
     { "kind": "insulation", "element_items": [1, 2, 3], "thickness": 25 }
   ] } }
   ```
   - `connections` in the result lists per item the fittings that were made with the elements that each one `joins`, the pairs that touch without a fitting (`joined_without_fitting`) and every open end with its place, direction and size. Read it: a drawing looks joined when it is not.
   - `fitting` chooses by geometry. An end that meets the middle of a run breaks the run and makes a tee, or a takeoff with `"junction": "takeoff"` or when the type prefers taps. Ends may miss by `tolerance` (10 mm); an end that misses by more is named with its distance.
   - Parallel ends that look into each other within `tolerance` get an offset transition; both runs stay in their lines. A transition or union in a gap goes where the larger run ended.
   - Revit takes the first fitting of the routing preferences. When it does not fit, for example because a run is too short for it, the next ones are tried and `notes` name the one that was taken. `type` on a `fitting` names the family or type yourself.
   - Every fitting is measured first on long copies of the runs, which are undone. A run that is too short for it is named with its length and with what the fitting takes of it; Revit is not asked to try.
   - The branch of a drainage tee (90 degree Y) bends to one side, and that must be where the flow leaves. On a riser or a sloped main it goes down by itself. On a level main of a drain, vent or condensate system the network is followed from both sides, and the side that alone leads down is taken. Else the equipment and terminals that are connected tell it: the branch bends to the side of the air handler or pump (supply and return alike), or, when none is connected yet, to the only side that is still open. So connect the equipment and the terminals before the tees. When nothing tells, one note lists these tees with the run that each bends to; `toward` on the `fitting` or route, the id of the run or a point `[x, y, z]` downstream, decides it.
   - A tee whose runs do not meet square, such as a stack on a main with 2 % slope or a branch at 45 degrees, is made square and then turned by the angle of its family; no run is moved. Without such an angle a run may leave the tee at up to 3 degrees. `notes` tell both. Beyond that it is refused: `type` names a family with an angle.
   - `slope` of a route is percent (1, "1%" or "1:100"). `points[0]` keeps its height and is the high end; a negative value makes it the low end.
   - `element` on a route joins its two ends to equipment, fixtures, terminals or other runs. Where their free connectors are: `connections` of the item that placed them, or the error of a `fitting` with that element alone. Without `system` the route gets the system type of that element; without `element` the one that most runs of the model have.
   - A type without a tee, cross or cap in its routing preferences cannot make one; the error names loaded families for `mep_type`. None loaded: `family_search`, then kind `family`.
   - A size that no catalogue has is refused with the nearest valid ones; `"any_size": true` allows it.
   - Every new fitting is compared with what it joins, by the rules of `model_check` `joints`. A reducing tee, cross or reducer that Revit put the wrong way round is made again with its ends exchanged, then the other fittings of the type are tried; `notes` tell it. When none has the sizes of the runs, the fitting stands but its row has `differs` (`size at the joint with 123`): it is not as asked.
   - `inline_part` turns the part along the run, gives it the size of the run and joins both sides; `rotation` turns the handle around the run. A part with the inch size of the same nominal pipe size (1" on DN 25) is taken too: directly on the pipe or, where Revit refuses that, with a transition, and `notes` tell which. Other sizes are refused.
   - Joining two networks that have taps can leave the tap in the system of the old network: Revit then warns "not connected in a single physical network" though nothing is open. The call deletes such a leftover system, but only when nothing else in the document belongs to it (a system can have a second network that is not connected) and it has no comment; otherwise, or when that does not help, a note names it with its tap and the reason.
   - Name a fitting, part or cap with its type ("Round Elbow: 1.5 D"). Of a family alone, the type is taken that the pipe, duct, tray or conduit type uses at this size, else the one that the model uses most, else the first; a note tells when it was not the one of the run: "'Round Elbow' has the types 1 D, 1.5 D: took 1 D."

   A small building, from materials to roof. Later items use earlier ones by name:
   ```json
   { "tool": "model_create_elements", "args": { "pid": 12345, "units": "mm", "items": [
     { "kind": "material", "name": "Clay plaster", "color": [201,167,108] },
     { "kind": "layered_type", "name": "Clay wall 150", "type": "Generic - 200mm", "layers": [
       { "material": "Clay plaster", "thickness": 20, "function": "finish1" }, { "material": "Clay plaster", "thickness": 130 } ] },
     { "kind": "level", "name": "Upper floor", "elevation": 2800 },
     { "kind": "wall", "type": "Clay wall 150", "level": "Level 1", "points": [[0,0],[0,6000],[8000,6000],[8000,0],[0,0]] },
     { "kind": "floor", "level": "Upper floor", "points": [[0,0],[8000,0],[8000,6000],[0,6000]], "holes": [[[1000,1000],[2000,1000],[2000,5000],[1000,5000]]] },
     { "kind": "stair", "level": "Level 1", "top_level": "Upper floor", "points": [[1500,1000],[1500,5000]], "width": 900 },
     { "kind": "roof", "level": "Upper floor", "points": [[0,0],[8000,0],[8000,6000],[0,6000]], "slope": 30, "slope_edges": [0,2], "overhang": 600 },
     { "kind": "ground", "level": "Level 1", "elevation": -300, "points": [[-5000,-5000],[13000,-5000],[13000,11000],[-5000,11000]] }
   ] } }
   ```
   - `layered_type` without `layers` is an exact copy of `type` with all its layers; `notes` list them. With `layers` the copy has only those, and `notes` name the ones that are gone. Never invent layers to get a type of another name: a drawing that says "PH WT-01" mostly means the type "WT-01 Outside wall" of the model. The refusal of an unknown type name says which one is nearest.
   - The outer side of a wall (first layer) is on the left of the direction of `points`, with `"flip": true` on the right. Leave `flip` out for the walls of a house: when they close an outline, together with the walls that stand there, their outer side goes to the outside, whichever way round you draw. `notes` say which were turned, and where nothing told the side they say which way it faces. `outer_side` in `elements` is the measured direction. Give all walls of a storey in one call: a wall alone closes nothing.
   - `points` of a wall are its middle line. For dimensions to a face or to the core pass `location_line` (`exterior`, `interior`, `core_exterior`...): the corners of a route are cut to fit. `top_level` with `top_offset` ends it at a level (`top_offset` alone is refused); a height of its own: `"set": { "WALL_USER_HEIGHT_PARAM": 3000 }`; a bearing wall: `"set": { "WALL_STRUCTURAL_SIGNIFICANT": true }`.
   - A door as the plan shows it: `{ "kind": "family_instance", "type": "Single-Flush", "sizes": [[900,2100]], "level": "Level 1", "points": [[2000,0]], "opens_to": [2000,900], "hinge_at": [1550,0], "source": "door schedule row 4" }`. `opens_to` is any point in the room the leaf swings into, `hinge_at` one at the jamb with the hinge. Without them the row in `elements` says how it opens (`opens_toward`, `hinge_at`).
    - Always pass `sizes` [[width, height]] of a door or window, as the drawing has them. A type of that family with this size is used: its parameters count, not its name, and `notes` say so when the name shows another size ("its name says 800 x 2100, its parameters 700 x 2000 mm"); a type without such a name is preferred. When there is none, the named type (else the nearest one) is copied and gets the size, and `notes` say "type 'x' made from 'y'". The body is measured before and after; `rows` have its size with frame and trim. A family that keeps its size on the instance ("size on the instance" in the lists) gets it there, without a new type. A family that is fixed or does not follow is refused with the sizes it has, and nothing is made. Without a `type`, `"category": "OST_Doors"` takes only a type that has exactly this size, and else lists the families that can get it. A `type` without `sizes` is placed as it is, and `notes` say how wide and high that is.
   - `rotation` turns a family that stands on a point: degrees, counter-clockwise seen from above (in a view: on the screen), about its insertion point. 0 is how the family is drawn. It works on a level, floor, ceiling or roof and for columns; `differs` compares the measured turn. A door, a window and what lies between two points is refused: its host or its points give the direction. On a wall the wall gives it: `rotation` may say the same (0 when the front looks to -y, 90 to +x, 180 to +y, 270 to -x), another number is refused with the right one.
   - A socket, switch, panel or wall lamp needs no `element` when its point lies on the wall face or up to 100 mm off: it goes upright on the face at the point, and `notes` name the wall. A lamp at the underside of a ceiling goes on the ceiling the same way. When no face is near, the family lies flat on a horizontal plane; `differs` (`host`) says so, or a note for a family that is only based on a work plane. Every other family made for a face (sink, basin, mirror, cabinet) lies flat at level + `elevation`, or on the floor or roof (also a sloping one) or under the ceiling within 100 mm; an air terminal or a sprinkler takes the ceiling within 100 mm above or below its point, and `differs` (`host`) says when there is none; a note names a wall that is near. To hang it there, pass the wall as `element`. `differs` (`point`) tells a family that landed on the edge of a hole or at the end of its wall, more than 10 mm from its point, or on a face more than 100 mm away.
   - A beam whose end lies in a wall is joined by Revit and drawn up to the far face. `differs` measures the body ("body past the asked start") and names the wall. `"join": false` keeps both ends as asked. Where two beams meet in a corner without a column, one of them runs over the width of the other: that is right and only a note.
   - **Lintels and ring beams in masonry.** Revit can join a beam to the wall it lies in by itself, and then one of the two gets the whole volume they share. When it is the wall, the lintel is still there and has its line and its type, but no body, so a take-off finds no concrete and no bar can be placed in it. `differs` says so (`own volume`, "nothing is left of it: wall 1001 holds its volume"). When the lintel stood there before the wall, the call that makes the wall tells it: `read_back` counts the elements with less than half of their volume left, and `also_changed` has them. Their `was` is null when a wall of an earlier call cuts them too: what they had before this call is not known, and `without_joins` has the whole volume. Two ways to let the beam cut the wall:
     - `"beams_cut": true` on the item. Give it on the walls when the lintels are there already, on the lintels when the walls are; both is fine too. Every beam then cuts the walls it is joined to, and Revit does not join each beam to the wall it lies in, so a beam that only lies there is joined first. Joins with columns and slabs stay. Demolished elements and other design options are left alone. When Revit refuses a join, or no time was left to look at all beams around, `differs` says so (`beams_cut`) and the rest of the call stands. Nothing does it unasked.
       ```json
       { "kind": "wall", "type": "Brick 365", "level": "Level 1", "points": [[0,0],[6000,0]], "beams_cut": true }
       { "kind": "family_instance", "type": "Concrete-Rectangular Beam: 175 x 240", "level": "Level 1", "points": [[1350,0,2440],[2650,0,2440]], "join": false, "beams_cut": true }
       ```
     - Afterwards `cut_joined` of `model_transform_elements` with the wall as `target` (step 4).
     Without `beams_cut` a beam can also lie in its wall unjoined: both are whole, and a take-off counts the volume twice. `notes` name such pairs; `join` with the wall as `target`, then `cut_joined` with the same.
     `"join": false` is something else: it keeps the ends of the beam where they are and does not touch who cuts. A beam that lies mostly inside a slab is told as well; there it is your choice who keeps the concrete.
   - `source` on every item with sizes from a drawing or a person. `{ "tool": "model_query_elements", "args": { "pid": 12345, "filters": [{ "name": "@source", "op": "exists", "value": false }] } }` lists what has none.
   - Three or more `points` with different z make one wall with these corners of its face, in one vertical plane; its first layer is on the left of its base. A gable for the roof above: `{ "kind": "wall", "type": "Clay wall 150", "level": "Upper floor", "points": [[0,0,2800],[0,6000,2800],[0,3000,4532]] }`. The whole outline is measured on the finished body: `differs` says where a corner, a piece past the outline or a missing piece of an edge is (`outline at points[2]`).
   - Revit draws the end of a wall that lies in another wall to the middle line of that one. For a wall made by a route that is the corner, and `notes` tell how far its line moved. An outline would move along as a whole, so its ends are joined only when no wall stands there or they lie on the middle lines of those walls; else they stay free and `notes` say so. Then end the outline at the faces of those walls (it stays free), or on their middle lines. `"join": false` keeps the ends of any wall as asked; corners inside one route are still joined. A wall that you add later can still move an outline that stands there: `also_changed` names it.
   - A stair uses the tread depth and the riser limit of its type; `notes` give the real length of the run. Stairs are made after all other items.
   - `{ "kind": "family", "path": "C:\\Families\\Chair.rfa" }` loads a family; `notes` list its types for `family_instance`. With `"path": "C:\\Samples\\House.rvt", "name": "Chair"` the family is taken out of a model file. `family_search` gives both forms (see "Find a family" below).
   - Before Revit 2024 the ground is a topography surface: no type, no thickness, no holes.
   - `{ "kind": "family_type", "type": "Single-Flush: 700 x 2000", "name": "900 x 2100", "set": { "Width": 900, "Height": 2100 } }` copies a type of a loaded family, or of a system family such as a curtain wall, a railing or a top rail (`"type": "Curtain Wall: Storefront"`). Here the lengths in `set` are in `units`. A type that has this name and these values already is used as it is; with other values the item is refused.

   **Find a family** before you draw an object yourself, when the task names none:
   ```json
   { "tool": "family_search", "args": { "pid": 12345, "words": ["sliding door", "shoji"], "category": "Doors" } }
   ```
   1. `family_search` looks in the open model, in the owner's family folders and in Revit's libraries. `words` are alternatives: give the word in the languages the files may use.
   2. Nothing fits and `not_read` lists model files: call again with `read_models: true`. The first reading of a file takes minutes (a copy is opened in the background, the file itself stays closed); later calls remember it.
   3. Check the size before you place it. `needs` puts the nearest types first and gives the difference; up to 5 hits come with all their sizes, more with `values: true`:
      ```json
      { "tool": "family_search", "args": { "pid": 12345, "category": "Doors", "needs": { "Width": 900, "Height": 2100 }, "units": "mm" } }
      { "tool": "family_search", "args": { "pid": 12345, "part": "tee", "needs": { "Diameter": 65 }, "units": "mm" } }
      ```
      `part` is the same in every language, and so are Width, Height, Length, Depth, Thickness, Diameter, Radius and Angle; other parameters need the name the family uses. No type fits exactly: a door, window or other family with width and height gets them with `sizes` of `family_instance`; for other parameters copy the nearest with kind `family_type` and `set` them. A pipe fitting takes its size from the pipe: `size_tables` and `nearest_in_table` say which sizes it is made in. For a reducing tee pass `{ "Diameter": 100, "Branch": 40 }` or the names of the columns, `{ "ND1": 100, "ND3": 40 }`: `fits` tells whether the table has such a row. `"fits": "any size, taken from what it joins"` is a fitting without a table. `instance_sizes` are set on each instance (`set` of kind `family_instance`), here with the values in use; they are only known when one is placed.
   4. `where` says what to do with a hit: `model` is loaded already, `file` and `model_file` go into kind `family` (`path`, for a model file also `name`).
   5. Still nothing: `family_load_online`, if the owner allows it (dashboard, Settings, What the AI may do). Without `pick` it returns a numbered picture, with `pick` it loads that one. One family per call; needs the internet and an Autodesk sign-in in that Revit.
   6. Only then kind `solid`. Name every such stand-in in your report, so that the owner can replace it.

   What no family covers: one element made of simple shapes.
   ```json
   { "tool": "model_create_elements", "args": { "pid": 12345, "units": "mm", "items": [
     { "kind": "solid", "name": "Table lamp", "category": "Lighting Fixtures", "points": [[4200,1100,750]], "rotation": 90, "material": "Black steel", "parts": [
       { "shape": "cylinder", "radius": 60, "height": 12 },
       { "shape": "cylinder", "center": [60,0,262], "radius": 5, "height": 130, "axis": "x", "tilt": 15 },
       { "shape": "cone", "base": [120,0,200], "radius": 70, "top_radius": 35, "height": 90, "material": "Paper" } ] },
     { "kind": "solid", "name": "Hedge", "category": "Planting", "material": "Leaves", "parts": [
       { "shape": "extrusion", "points": [[300,300],[5200,300],[5200,800],[300,800]], "z": 0, "height": 1100 } ] }
   ] } }
   ```
   - `points` is one point, the origin of the parts; without it their numbers are model coordinates. `rotation` turns the whole element around that point.
   - Place of a part: `center` (its middle, also in height), `base` (the middle of its underside) or `corner` (lowest x, y and z). Without one it stands on the origin.
   - Size: `size` [x, y, z] for a box, a cylinder (also oval) or a sphere (also flattened); or `radius`, and `height` along `axis` (z by default). A cylinder with `size` and no `axis` lies along the direction in which it is round.
   - `tilt` lifts the end at +x, then `rotation` turns counter-clockwise seen from above, both in degrees around the middle of the part.
   - 1 to 200 parts, every size at least 0.8 mm. `category` is any that Revit allows for such an element; the error for another one lists them.
   **Sleeves and hangers** stand where a rule says, not at points you work out. The runs are `element` (ids) or `category`, with `level` or `view` for a part of the model; all lengths are in `units`:
   ```json
   { "tool": "model_create_elements", "args": { "pid": 12345, "units": "mm", "items": [
     { "kind": "sleeve", "type": "Pipe Sleeve: Standard", "category": "OST_PipeCurves", "level": "Level 1", "hosts": ["OST_Walls", "OST_StructuralFraming"],
       "rule": { "clearance": 25, "sizes": [100, 150, 200, 250, 300], "lengths": [300, 600] } },
     { "kind": "hanger", "type": "Clevis Hanger: Standard", "category": "OST_PipeCurves", "level": "Level 1",
       "rule": { "spacing": [[25, 2000], [80, 3000], [300, 4000]], "from_end": 300, "from_fitting": 150 } }
   ] } }
   ```
   - Sleeve size: the smallest of `sizes` that leaves `clearance` around the run; or a table `[[run up to, sleeve], ...]`; or `step` for rectangular ones. The size of the run is always its outside **with insulation**, also in the table; when the insulation makes the sleeve larger, `notes` of the row say so. When the size parameter of the family is the outside of its tube, size and `clearance` are judged by the inside.
   - Sleeve length: the way through the host plus `extend` at each end. That is only the web, 12 to 19 mm, in a steel beam. `lengths` as a list takes the next longer stock length, as one number a fixed length; the sleeve stays centred on the host. `join`: hosts at most this far apart share one sleeve. `gap`: sleeves closer than this are reported. `link`: only hosts in links with this in their name.
   - Hanger spacing: one number or `[[size up to, spacing], ...]` by nominal size. `reach` is how far up to look for a slab or beam (`hosts`; default floors, beams and roofs). Under single joists, rafters or beams the places go along the run to where one is above, in the middle of a narrow one, with the largest spacing and the distance to bends kept (`shifted` in the row = how far from the even place).
   - Hosts count in loaded links too. A place that has a sleeve or a door gets none.
   - A sleeve family that lies level cannot go into a floor. `notes` count these places: report the number, or repeat the item with a type that is placed on a work plane.
   - The tool tries the parameters of the family on a probe and says in `notes` which it used. It names all it found when it cannot tell: then pass `"params": { "diameter": "D", "length": "L" }` (hanger: `rod`, `diameter`, `width`).
   - `rows` has one row per penetration, or per straight line of hangers with `largest_gap`: what was placed and measured, or `why_not`. Read it: `created` alone does not tell what is missing. Rows that need a look come first.
   - Pieces too short for a hanger between two fittings need none. When a chain of them is longer than the spacing, it gets one hanger at its longest piece and one row (`chain_of`, `length`, `ends`).
   - Sending a hanger item again, also after a TIMEOUT, hangs nothing twice: a place that has a hanger says so. When that is of another type (also a stand-in, or real hangers when the item asks for stand-ins), `notes` name the types and ids. `"replace": true` in the `rule` then deletes these hangers along the runs and puts the asked type there, all or nothing: the item is refused when a hanger would go without a new one near its place. Hangers that are pinned or part of a group, an assembly or a design option stay, and those that also carry something that gets no hanger here; `notes` say which. A hanger whose ring or bar is too small for the run is taken away again.
   - **A run that does not hang as asked is told first**: a note "NOT HUNG AS ASKED" and the end of `read_back` name the lines without any hanger and those with a gap over the spacing, and why. `created` and "as asked" are only about what was made. Then give other `hosts`, a larger `reach`, add bearers above, or support the run from below.
   - Under a slope across the run a stand-in gets a length for each of its two rods. A family with one rod length is right for the middle only; the row says how far each side is off. A rod with nothing above it (a rafter along the run, narrower than the hanger) is in `differs`.
   - `hosts` of a hanger is only what it hangs from. Hangers and their rods keep out of all other walls, floors, roofs and beams, with the whole flange of a beam: a hanger moves to the nearest free place, or `why_not` names what "stands between". Only a thin cover (up to 100 mm) of a floor or roof in which the beam itself lies, such as the boards under rafters, lets the rods through: `through` in the row.
   - No hangers where a run lies in the ground (no floor below it, and a toposolid or topography, also of a link, above or beside it) or inside a floor: `left_out` in the row, and a line in `notes`. Without a ground in the model `notes` name hangers with nothing below them: delete them when the run is buried.
   - The finished hanger, with its rods, is compared with walls, structure, runs and other hangers. One that reaches into something moves along the run (`moved`); where that does not help, `hits` and `differs` say into what and how far. Hangers that stood there before get `hits` too. One on a bar also goes sideways, with the run still between its rods (`aside`), which helps beside a wall. Two hangers that a wall pushes together become one when the spacing allows.
   - **Runs side by side share a hanger** where hangers of their own would hit each other or the next run: one bar under all of them with their insulation, rods outside, at the smallest spacing of the runs. It has a row of its own with `shared`, `width` and per hanger `carries`: `{ "run": 7001 }` lies on the bar, `{ "run": 7002, "packer": 97 }` lies that much higher and needs a packer, `"tier"` is an upper bar. `read_back` checks `carries runs` on the finished hanger. The rows of the runs themselves list `shared_hangers` and only what they need beside them.
     - `"shared": false` in the `rule` keeps hangers apart, `true` also joins runs with up to 300 mm between them, a number is that distance. Runs must be parallel, fall alike and differ by at most 150 mm in height (on a stand-in 500 mm).
     - When the type is too narrow, another hanger type of the model that is wide enough is used, else a stand-in; `notes` say which and how wide it has to be. Tell the owner, load or make a wider type and send the item again with `"replace": true`. At most 12 other types are measured; when `notes` say that some were not, pass the wide one as `type`. A real hanger that holds all these runs already stays, also with `replace`.
     - Where the runs have hangers of their own already, nothing is shared; `"replace": true` puts shared ones there. A clevis or ring carries one run, so with such a type runs share only with `"shared": true`.
   - No hanger family anywhere: `"type": "stand-in"` draws a bar on two rods of simple shapes, named "STAND-IN hanger", with a level, a steel (or `material`) and the category Pipe or Duct Accessories (trays and conduits: Specialty Equipment). It is still no family: say so in your report.
   **Openings, dimensions, rooms.** Their `rows` are measured in Revit after the element is made:
   ```json
   { "tool": "model_create_elements", "args": { "pid": 12345, "units": "mm", "items": [
     { "kind": "opening", "element": [1001], "points": [[4000,0,2700]], "sizes": [[600,300]] },
     { "kind": "opening", "for": [7001,7002], "rule": { "clearance": 50, "step": 50, "gap": 100 } },
     { "kind": "opening", "level": "Level 1", "top_level": "Level 3", "points": [[8000,3000]], "sizes": [[1200,800]] },
     { "kind": "dimension", "view": "Level 1", "refs": ["501", "1001:exterior", "1002:center", "502"], "points": [[0,-1500]] },
     { "kind": "room", "level": "Level 1", "points": [[2000,2000]], "name": "Office", "number": "101", "top_offset": 2700 },
     { "kind": "room", "level": "Level 2", "all": true },
     { "kind": "room_separation", "level": "Level 1", "points": [[5000,0],[5000,4000]] }
   ] } }
   ```
   - `opening` at one point (its middle, with z in a wall or beam): `sizes` is `[[diameter]]` or `[[width, height]]`. `element` is the host; without it the host is what is solid at the point. Three and more points are the outline of an opening in a floor, roof or ceiling, cut plumb, also across the ridge of a roof; it is refused when it takes more of the host than the outline. With `top_level` it is a shaft from `level` (plus `elevation`) up; a row per slab says if it was cut.
   - `opening` with `for`: one around every place where these runs go through a host (`element`, `hosts` limit the hosts; `category` with `level` or `view` takes many runs). Size: the run with its insulation, `clearance` on each side, up to the next multiple of `step` (or of `sizes`). `gap`: openings closer than this become one. A hole that is there already and closer than this is told in the `notes` of the row, with the distance. `shape`: `rect` (default in walls) or `round`. Hosts in links cannot be cut: their row has the size and place for the other model, and `why_not`.
   - A round hole works in a wall, too: `"points": [[4000,0,1500]], "sizes": [[900]]`. It goes into the profile of the wall, so there is no opening element, and Revit refuses it where that profile cannot be edited, for example in a group. Around runs in walls prefer `rect`.
   - `dimension`: `refs` are ids of walls, grids, levels, reference planes, lines, family instances, pipes and ducts (centre line), openings, floors; a wall without a face means `exterior`. All must be parallel. Read `value` in the rows (units of the call): it comes from Revit, so compare it with the drawing; `by_coordinates` appears only where the coordinates of the elements say something else. The line of the dimension goes through the point.
   - `room`: refused when no walls close around the point, with the gap it found, or when the region has a room. `top_level` + `top_offset` is its upper limit, `elevation` its base. Tag it with kind `tag`.
   - `room_separation`: lines that bound rooms where no wall stands (an open plan). Revit draws them in a plan of the level, so the level needs one (kind `view`). Put them before the rooms in `items`; their ends must touch walls or other lines.
   **Railings.** The height of the top rail belongs to the type, so copy a type for another height, then draw the path:
   ```json
   { "tool": "model_create_elements", "args": { "pid": 12345, "units": "mm", "items": [
     { "kind": "family_type", "type": "Handrail - Pipe", "name": "Railing 1000", "set": { "RAILING_SYSTEM_TOP_RAIL_HEIGHT_PARAM": 1000 } },
     { "kind": "railing", "type": "Railing 1000", "level": "Level 2", "points": [[0,0],[3000,0],[3000,2000]] }
   ] } }
   ```
   - `points` is one level path; it is closed when the last point is the first one again. `elevation` lifts it above the level. With `element` (a stair, ramp, floor, wall or roof) the railing stands on that element.
   - `element` without `points`: railings on both sides of a stair or ramp that has none. A new stair brings its own: give those another `Type` with `model_set_values`.
   - The rows have `path_length`, `top_rail_height` (of the type) and `top_rail_measured` (from the path to the top of the rail).
   **Electrical circuits.** One item is one circuit: the elements it feeds, and the board it hangs on.
   ```json
   { "tool": "model_create_elements", "args": { "pid": 12345, "items": [
     { "kind": "distribution_system", "volts": [230, 400], "panel": "DB1" },
     { "kind": "circuit", "element": [7001, 7002, 7003], "panel": "DB1", "name": "Sockets kitchen", "rating": 16 },
     { "kind": "circuit", "element": [7101, 7102], "panel": "DB1", "name": "Lights kitchen", "rating": 10 },
     { "kind": "circuit", "circuit": 9001, "element": [7004] }
   ] } }
   ```
   - `panel` is the id or the Panel Name of a board. Name it first (`model_set_values`, `"Panel Name"`): circuits, tags and panel schedules are called after it. `units` are not needed.
   - A board feeds nothing until it has a distribution system. The error names those of the document that fit the board and the elements; `distribution_system` in the circuit item gives it one, once for all its circuits.
   - The kind `distribution_system` makes one that the document has not: many templates know only the voltages of one country. `volts` is [line to ground, line to line]: [230, 400] and [120, 208] are three phases with 4 wires, [120, 240] one phase with 3 wires, [230] one phase, [0, 400] three phases without a neutral. The name is "230/400 Wye" when `name` gives none. Voltages within 5 % count as the same net, so 220, 230 and 240 V lamps go on it. With `panel` it is given to that board at once. One with these voltages that is there already is used; a note says so.
   - Three things must have the same voltage: the board, its distribution system and the elements. Families of another country come with another one: a 120 V socket, a 230 V lamp and a 208 V board do not go together. Each refusal names who wants what, and the parameter to set, such as `'Voltage' of the type 55` to 400 V. Set it with `model_set_values` (`"400 V"`) when the real product is made for that. Many boards have it fixed: then the board needs another family. `Unterverteiler` in the German sample model of Revit (`family_search`, category Electrical Equipment) is one for 230/400 V, the panelboards of the American templates are for 208 V or 480 V. Do the board first, then `distribution_system`, then the sockets and lamps.
   - A board can come in the same call, before the items that name it: `family_instance` with `"set": {"Panel Name": "DB1"}`.
   - A board that feeds circuits keeps its distribution system; another one is refused, because the circuits were made for its voltages. Delete them first, or take another board.
   - A sub-board is an element like any other: `{"kind": "circuit", "element": [7201], "panel": "DB1", "name": "DB2", "rating": 25}`.
   - One circuit has one voltage and one number of poles.
   - `system` is power, data, communication, telephone, security, fire_alarm, nurse_call or controls; without it the connectors decide. `rating` (A) and `wire_type` are for power.
   - `circuit` (an id) adds to a circuit that is there, or gives it another `panel`, `name`, `rating` or `wire_type`. `model_transform_elements` with `delete` and the id of the circuit takes it away; its elements stay.
   - Elements that cannot go on it are left out when others can: `differs` counts them, `left_out` in the row has `ids` and `why` (no electrical connector, another circuit has it). When none can, the item is refused.
   - The row has `number`, `panel_name`, `voltage`, `poles`, `elements`, `connected_load_va`, `current_a`, `rating_a`, `wire_size`. A note tells when the current is more than the breaker lets through; how many sockets go on one breaker is a rule of the country and yours to ask for.
   - A switch is no load. Revit ties it to its lights with a switch system, which its API cannot make.
   - Check: `model_check` `open_ends` lists what is on no circuit.
4. **Move, copy, rotate, delete, attach walls, join:**
   ```json
   { "tool": "model_transform_elements", "args": { "pid": 12345, "action": "copy", "ids": [1001], "vector": [0, 0, 3000], "units": "mm" } }
   { "tool": "model_transform_elements", "args": { "pid": 12345, "action": "rotate", "ids": [3001], "angle": 90 } }
   { "tool": "model_transform_elements", "args": { "pid": 12345, "action": "flip_facing", "ids": [5001] } }
   { "tool": "model_transform_elements", "args": { "pid": 12345, "action": "attach_top", "ids": [1001, 1002], "target": 4001 } }
   { "tool": "model_transform_elements", "args": { "pid": 12345, "action": "cut_joined", "ids": [6001, 6002], "target": 1001 } }
   ```
   `flip_facing` of a wall changes its outer side, for example after `outer_side_inside` of `model_check`. The body stays in its place (the core, when the Location Line belongs to it); `notes` say what moved and which doors and windows turned with the wall.
   `attach_top`, `attach_base` and `detach` need Revit 2026: the API of older versions cannot attach walls, so give a wall its shape when you create it (step 3). The result lists what each wall is attached to.
   `cut_joined` lets `ids` cut the elements they are joined to, so that they keep the volume both share: lintels and ring beams in a wall. Without `target` that is everything they are joined to, also columns and slabs; so name the wall as `target`. What is not joined is refused: `join` first. For a wall that shall cut its beams, give the wall as `ids`. `join` joins `ids` to `target` (Revit chooses who cuts: read `cuts` and `cut_by`), `unjoin` separates them; two bodies in one place then count twice. Each row in `elements` and `others` has `volume_before` and `volume_after` in m3; `notes` name an element of which nothing is left. With very many elements the measuring stops after 10 s: those volumes are empty and `notes` count them.
5. **True North** (the model does not move; a plan turns only when its Orientation is True North, see step 2):
   ```json
   { "tool": "project_set_position", "args": { "pid": 12345, "true_north_angle": 30 } }
   ```
6. **Save and export** (new files in the run folder; the result has the paths):
   ```json
   { "tool": "doc_save", "args": { "pid": 12345 } }
   { "tool": "doc_export", "args": { "pid": 12345, "format": "pdf", "views": ["M-101"], "name": "pipes" } }
   ```
7. **Verify**: the results already hold values read back from the model and `read_back` compares them with the call; look at `warnings`, and at the drawing with `ui_screenshot` when the look matters.

**Traps**: `units` is required for coordinates (there is no default). Coordinates count from the internal origin, as `model_get_element` returns them (feet). A view template can lock a view's scale, detail level or visual style: the error names it. Revit does not change a member of a group that is placed more than once: the error lists those ids, so send the call again without them. No tool manages links or changes Visibility/Graphics: use a Revit command (`run-revit-command`) or the UI.

---

### Views and schedules for a sheet

> Checked on Revit 2024 (2026-12-27): crop, hide, scale, grid ends, section box, schedule with filter and groups. A view with a scope box refuses `crop`; add `"scope_box": "none"` to `set`, as the error says.

1. **Crop the plans to the building, take away what disturbs, end the grid lines at the crop.** All in one call; a view template that locks one of these settings is named in the error:
   ```json
   { "tool": "view_change", "args": { "pid": 12345, "units": "mm", "changes": [
     { "views": ["Level 1", "Level 2"], "set": { "scale": 50, "underlay": "none" }, "crop": { "fit": ["OST_Walls"], "margin": 1500 }, "datums": true, "hide": ["OST_Topography", "imports"] },
     { "views": ["{3D}"], "section_box": { "fit": [1001, 1002], "margin": 500 } }
   ] } }
   ```
2. **Make a schedule and place it.** `fields` are the columns; what only filters or sorts needs no column. `points` is the top left corner on the sheet:
   ```json
   { "tool": "model_create_elements", "args": { "pid": 12345, "units": "mm", "items": [
     { "kind": "schedule", "category": "OST_Doors", "name": "Doors by type", "fields": ["Type", "Width", "Height", "Count"], "filters": [{ "name": "Level", "value": "Level 1" }],
       "group_by": ["Type"], "totals": ["Count"], "itemized": false, "sheet": "A-101", "points": [[20, 270]] }
   ] } }
   ```
   `rows` tells how many elements and data rows it has and shows the first ones. An empty schedule is no error; `notes` say it.
   A filter by `Type` can meet types of several families with one name. `not_equals` leaves out all of them; when `equals` lets only one through, `differs` and `notes` say which and what is missing. `"value": "Family: Type"` names exactly one.
3. **Check `on_sheet`** in both answers: the rectangle that the view or table takes, beside the paper. Move it with `view_change` and `place: {"at": [x, y]}`.

---

## (f) Measure viewport and view placement on sheets

> **Not yet verified on a live Revit.** Member paths (`@` fields, [ADR-008](../architecture/decisions/adr-008-read-only-member-paths.md)) are new. Members and values can differ per Revit year; treat the numbers as a first measurement and spot-check one sheet.

**Goal**: measure where each viewport sits on its sheet (box center, outline, view title), the placed view's crop box and scale, and the titleblock extents, then compute how far viewports are off from a reference point. Read-only: nothing changes in the model. Syntax: [tool-catalog.md, Member paths](tool-catalog.md#member-paths-).

1. Read the viewports:
   ```json
   { "tool": "model_query_elements", "args": { "pid": 12345, "category": "OST_Viewports", "fields": ["Sheet Number", "View Name", "@GetBoxCenter", "@GetBoxOutline", "@GetLabelOutline", "@ViewId.CropBox", "@ViewId.Scale"], "limit": 1000 } }
   ```
   - `Sheet Number`, `View Name`: plain viewport parameters; the sheet number is the key for step 3.
   - `@GetBoxCenter`: center of the viewport box on the sheet, `{x, y, z}` in feet plus `mm`.
   - `@GetBoxOutline`: `{min, max}` of the viewport box on the sheet.
   - `@GetLabelOutline`: `{min, max}` of the viewport's view title (label).
   - `@ViewId.CropBox`: `ViewId` resolves to the placed view; its crop box `{min, max, enabled, transform}`.
   - `@ViewId.Scale`: the view scale as an integer (`100` = 1:100).

   Viewport values are **sheet paper space** (feet on the sheet, so `mm` is paper mm). The crop box is **model space** (`mm` is model mm), with `min`/`max` in the crop box's own coordinates (see `transform`). If `total` is larger than the rows returned, page with `offset`.
2. Read the titleblocks:
   ```json
   { "tool": "model_query_elements", "args": { "pid": 12345, "category": "OST_TitleBlocks", "fields": ["Sheet Number", "@BoundingBox(owner)"], "limit": 1000 } }
   ```
   `@BoundingBox(owner)` is the titleblock's bounding box in its owner view, the sheet: the titleblock extents in paper space.
3. Compute the offsets (your own arithmetic, no tool):
   - Match viewports and titleblocks by `Sheet Number`.
   - Offset of a viewport = its box center (`mm`) minus a reference point, for example the titleblock `min` corner, or the center of the drawing area the office uses (derived from the titleblock extents and the office's margins).
   - Compare the same view type across sheets (for example all floor plans at one scale): a sheet whose offset differs from the others is a candidate to fix.
   - Size on paper: width = `max.x - min.x`, height = `max.y - min.y` of `@GetBoxOutline` (`mm`). `@GetBoxOutline` is the viewport box including the extents it shows; `@GetLabelOutline` is the view title only.
   - Expected paper size of a cropped view ≈ crop box width and height (model mm) / `Scale`. A box outline clearly larger than that probably means annotations or the annotation crop extend the viewport (not yet confirmed live).
4. Discover other members: add `"@*"` (the viewport's readable members) or `"@ViewId.*"` (the placed view's) to `fields`. They return names, kinds and types without values; then read a member with `@Name` or `@ViewId.Name`. Errors are per field (`{error: {code, message}}`): fix or drop that field, the others still return.

**Verify**: every viewport row should find a titleblock with the same `Sheet Number`. Spot-check one sheet you computed as off: `view_export_image` of that sheet (or `view_activate` it and `ui_screenshot`).

**Traps**: parameter display names are localized: in a non-English Revit use `VIEWPORT_SHEET_NUMBER` and `VIEWPORT_VIEW_NAME` (viewports) and `SHEET_NUMBER` (titleblocks) instead of `Sheet Number` / `View Name`. A sheet can have no titleblock or more than one. Schedules placed on sheets are not viewports, so they are not in `OST_Viewports`. The crop box limits the view only when cropping is on: add `"@ViewId.CropBoxActive"`. Many viewports times several member paths can use up the 30 s member-path budget of one call (`budget_exceeded` on the remaining fields): lower `limit` and page with `offset`. `value` numbers are feet; use the `mm` values and read `member_paths_note` in the result.

---

## (g) Quantities and open connectors with one call

> The pipe calls of steps 1, 3 and 4 were checked on Revit 2024 (2026-12-27) against sums made from the raw values. Step 2 (walls) and step 5 are **not yet verified on a live Revit**.

**Goal**: exact sums over a whole category without paging and without your own arithmetic. What the keys mean: [tool-catalog.md, Numbers, filters and totals](tool-catalog.md#numbers-filters-and-totals).

1. **Pipe length per system type and size**, all levels:
   ```json
   { "tool": "model_query_elements", "args": { "pid": 12345, "category": "OST_PipeCurves", "group_by": ["RBS_PIPING_SYSTEM_TYPE_PARAM", "RBS_PIPE_DIAMETER_PARAM"], "totals": ["CURVE_ELEM_LENGTH"] } }
   ```
   `summary.totals` is the whole, `summary.groups` its parts; report `sum` with its `unit`, or `metric`. `"group_by": ["system"]` groups by the system name (Domestic Cold Water 1).
2. **Wall area and volume per type and level**, only walls thicker than 150 mm (the width belongs to the type, the tool looks there too):
   ```json
   { "tool": "model_query_elements", "args": { "pid": 12345, "category": "OST_Walls", "group_by": ["level", "type"], "totals": ["HOST_AREA_COMPUTED", "HOST_VOLUME_COMPUTED"], "filters": [ { "name": "WALL_ATTR_WIDTH_PARAM", "op": "gt", "value": "150 mm" } ] } }
   ```
3. **How many connectors are open**, per type. Pipes, ducts, cable trays and conduits have their connectors directly, fittings and equipment have them in `MEPModel`:
   ```json
   { "tool": "model_query_elements", "args": { "pid": 12345, "category": "OST_PipeCurves", "group_by": ["system"], "totals": ["@ConnectorManager.UnusedConnectors.Size"] } }
   { "tool": "model_query_elements", "args": { "pid": 12345, "category": "OST_PipeFitting", "group_by": ["type"], "totals": ["@MEPModel.ConnectorManager.UnusedConnectors.Size"] } }
   ```
   `sum` is the number of open connectors. `"class": "MEPCurve"` instead of a category takes pipes, ducts, trays and conduits together.
4. **Which ones, and the sizes of their connectors**:
   ```json
   { "tool": "model_query_elements", "args": { "pid": 12345, "category": "OST_PipeCurves", "filters": [ { "name": "@ConnectorManager.UnusedConnectors.Size", "op": "gt", "value": 0 } ], "fields": ["@ConnectorManager.Connectors"], "limit": 200 } }
   ```
   Each connector: `connected`, `shape`, `diameter_mm` (round) or `width_mm` and `height_mm`, `origin` with `mm`.
5. **Every run with its two ends**, for your own arithmetic. `format: "table"` gives 1,000 of them in one answer:
   ```json
   { "tool": "model_query_elements", "args": { "pid": 12345, "category": "OST_PipeCurves", "fields": ["@Location.Curve", "RBS_PIPE_DIAMETER_PARAM", "RBS_PIPING_SYSTEM_TYPE_PARAM"], "format": "table", "limit": 1000 } }
   ```
   A row: `[1001, "Steel", [[0,0,2700],[5000,0,2700]], 100, "Hydronic Supply"]`. While `truncated` is true, call again with `offset` = `offset` + `returned`. For connectors take `@ConnectorManager.Connectors` (fittings: `@MEPModel.ConnectorManager.Connectors`).

**Verify**: `with_value + without_value + not_a_number` is the number of elements. If `without_value` is not 0, find those elements before you report the sum. Read `notes`.

**Traps**: an open connector is not always a mistake: the end of a run at a wall is open too. Totals count every phase and design option; the primary option alone needs a view of it (`view_id`). A stacked wall counts next to its parts. Many elements times several `@` members can use up their 30 s: then there is no total but a TIMEOUT, so narrow the query. Parameter names are in Revit's language; the BuiltInParameter names above work everywhere.

---

## (h) Check a model by measuring

**Goal**: say what is wrong in a model with numbers and ids instead of an impression. `model_check` only reads.

1. **After you changed something**, check what you made: `ids` = the ids the change returned.
   ```json
   { "tool": "model_check", "args": { "pid": 12345, "checks": ["open_ends", "joints", "duplicates", "hosts_levels", "lod"], "ids": [1001, 1002] } }
   ```
   To see whether the change did harm elsewhere, ask for the whole model before and after it with the same arguments. The first call only needs the counts:
   ```json
   { "tool": "model_check", "args": { "pid": 12345, "checks": ["clash", "open_ends"], "limit": 0 } }
   ```
   The second one says `since_last_call: {new, gone}` and lists new problems first.
2. **Runs against the structure**, also when it is a link:
   ```json
   { "tool": "model_check", "args": { "pid": 12345, "checks": ["clash", "penetrations"], "categories": ["OST_DuctCurves", "OST_PipeCurves"], "clearance": 25, "units": "mm", "level": "Level 2" } }
   ```
3. **A table of requirements against the model:**
   ```json
   { "tool": "model_check", "args": { "pid": 12345, "checks": ["rules"], "rules": [
     { "name": "Drains at least 50", "category": "OST_PipeCurves", "filters": [{ "name": "System Type", "op": "contains", "value": "Sanitary" }], "parameter": "Diameter", "op": "gte", "value": 50, "unit": "mm" },
     { "name": "Doors have a fire rating", "category": "OST_Doors", "parameter": "Fire Rating", "op": "exists" } ] } }
   ```

**Read the answer**: only `clean` means that everything was looked at and nothing was found. With `incomplete`, report `not_checked` and `stopped` too, and call again with a smaller scope (`categories`, `level`) or more `max_seconds` (default 120, at most 270; Revit does not react meanwhile). Quote a `lod` grade with its rules: they are the tool's own (table in [tool-catalog.md](tool-catalog.md)), not a certificate.

---

## (i) Look closely at what you made

> **Not yet verified on a live Revit** (2026-12-27).

**Goal**: see with your own eyes that a door opens the right way or that a sleeve sits in its beam, before you report it. In the picture of a whole floor a door is a few pixels. On sandbox copies only, and in a Revit the user started only with "Let AI act"; of an original you can export the views it has (`view_id` or `name`).

1. **Doors in plan**: the swing is part of the picture.
   ```json
   { "tool": "view_export_image", "args": { "pid": 12345, "ids": [1001, 1002, 1003, 1004] } }
   ```
2. **A sleeve in a beam**, cut through the sleeve. Name the sleeve first: the cut goes through the first id.
   ```json
   { "tool": "view_export_image", "args": { "pid": 12345, "ids": [2001, 2002], "from": "section", "look": "across" } }
   ```
3. **What is around a place**, links included:
   ```json
   { "tool": "view_export_image", "args": { "pid": 12345, "points": [[0, 0, 3000], [6000, 4000, 6000]], "units": "mm", "from": "3d" } }
   ```

**Read the answer**: `at` tells where each element is in the picture, `mm_per_pixel` what a distance is. An id under `not_visible` is **not checked**: follow its reason (another `from`, a larger `margin`) before you say that it is right.

**Traps**: few elements per picture; twenty doors of a floor are too small again. `plan` shows a duct only when no door or wall is asked for with it: use `top`. An existing view with its own filters and templates is exported with `view_id`, not with `ids`.

---

## (j) Build at LOD 300 and 350, and prove it

**Goal**: elements that carry the right type, size, place and joints, and a report that says how many of them do. The grades are those of `model_check` ([table](tool-catalog.md)): 300 = the right family or type, material and size at the right place; 350 = also joined to its neighbours. LOD 400 is workshop detail (welds, threads, reinforcement marks); no tool here makes it.

**What usually keeps an element at 200**, and the way out:

| Seen in `lod` | Do this |
|---|---|
| `own_family`, `category`: a solid stands in for a family | `family_search` with `part` ("tee", "door") and `needs` ({"Width": 900}): it reads the values of families on disk without loading them. Then kind `family` with its `path`, and `family_instance`. Nothing fits: `family_load_online`, if the owner allows it. |
| `real_type`: generic or placeholder type | Look for a real one in the model (`include_types`), else make it: `layered_type` for walls and floors, `family_type` for a new size of a family, `mep_type` for pipes and ducts with their fittings. |
| `layers`, `material` | `material`, then `layered_type` with thicknesses from the section drawing. |
| `size_in_table` | Take a size that the segment has; the refusal names the nearest ones. |
| `as_designed`: it is not what was asked | Read its finding in `design`: `wrong_kind` = delete it and make the right one; `differs` = `model_set_values` or `model_transform_elements`. |
| `connected`, `joints` (350) | `fitting` with the ids of the runs that meet, `cap` for real ends, `inline_part` for valves. |
| `reaches_top` (350) | `top_level` on the wall, or attach it to the roof with `model_transform_elements`. |
| `ends_bear`, `stands_on`, `carries`, `carried` (350) | Read `where`: it names the end, the nearest element and the gap. Move or lengthen the member until the solids touch. |
| `suspension` (350) | Model the framing (`beam`) or hangers of the ceiling up to the slab. |
| `openings`, `sleeve_fits` (350) | `sleeve` or `opening` along the runs; a hole in the slab above a stair. |
| `run_support` (350) | `hanger` along the run (`model_create_elements`), or a post or bracket whose top touches its underside. |
| `holds_run`, `hangs_on` (350) | `hanger` again with the right run and reach; its rods must touch the slab or beam. |
| `supported`, `in_room` (350) | Put it on its floor, wall or ceiling; place the room. |
| `clash_free` (350) | Read `where`. Move one of the two; cut the hole (`model_create_elements`, kind `opening`) for a run, light or diffuser; join a beam or lintel with its wall or roof (`model_transform_elements`, action `join`). |
| `circuit` (350); `no_circuit`, `no_panel`, `no_feed` in `open_ends` | Kind `circuit` with `element` and `panel`; first `distribution_system` when the board has none. `no_feed`: several boards feed circuits and nothing feeds them; put each sub-board as `element` on a circuit of the board before it. |
| `dowels`, `steel_connections`, `service_connector` (350) | Bars and structural connections must be in the model; a family without a connector needs another one. If no tool here makes them, say so in the report instead of claiming 350. |

**Order of work**

1. **Collect the data first.** Levels, grids, types and schedules of the model (`model_query_elements`, `format`: "table"), sizes from the drawing. What is nowhere written is a question for the user, not a guess. If you must assume, say so in `source`: `"source": "assumed, no schedule"`.
2. **Build in groups that belong together** and read `read_back` after every call: "37 of 37 as asked", or rows with `differs`. Correct those before you go on.
3. **Join**: fittings, caps, valves; then `sleeve`, `hanger` and `opening` along the runs.
4. **Check what you made**, with all ids of the job:
   ```json
   { "tool": "model_check", "args": { "pid": 12345, "checks": ["open_ends", "joints", "duplicates", "clash", "hosts_levels", "lod"], "ids": [1001, 1002] } }
   ```
5. **Check it against the list you built from**, without `ids`, so that doubled and forgotten elements show up. Pass the same `items` once more, all calls together:
   ```json
   { "tool": "model_check", "args": { "pid": 12345, "checks": ["design", "lod"], "units": "mm", "items": [
     { "kind": "wall", "type": "Generic - 200mm", "level": "Level 1", "top_level": "Level 2", "points": [[0, 0], [8000, 0]] },
     { "kind": "family_instance", "type": "Single-Flush", "sizes": [[900, 2100]], "level": "Level 1", "points": [[2000, 0]], "opens_to": [2000, 1000] },
     { "kind": "room", "level": "Level 1", "points": [[4000, 3000]], "name": "Kitchen" }
   ] } }
   ```
   `summary` must say `right` for every item. `right_as_far_as_compared` is not that: `not_checked` names the values nobody has compared, look at them with `view_export_image` or `model_get_element`. A grade of 300 alone only says that an element is a proper wall or door, not that it is the one that was asked. The list of the drawing is worth more here than the list you corrected while building.
6. **Look at it** where numbers do not help: recipe (i).
7. **Report** the numbers: how many items are `right`, how many elements at 300 and at 350, the ids that stay lower with the reason, what was `not_checked`, which sizes were assumed (query with `filters`: `{"name": "@source", "op": "contains", "value": "assumed"}`).

---

## (k) Check the layers against the design

> The path is new (2026-12-27) and **not yet verified on a live Revit**.

**Goal**: prove that walls, floors, ceilings and roofs have the layers of the design: function, material and thickness, layer by layer.

One path works for all four, because each of them gets its layers from its type: `@GetTypeId.GetCompoundStructure.GetLayers`, then `.Width`, `.MaterialId` or `.Function`.

1. **One row per type**, with the number of elements that have it. Repeat it for `OST_Floors`, `OST_Ceilings` and `OST_Roofs`:
   ```json
   { "tool": "model_query_elements", "args": { "pid": 12345, "category": "OST_Walls", "group_by": ["type", "@GetTypeId.GetCompoundStructure.GetLayers.Width", "@GetTypeId.GetCompoundStructure.GetLayers.MaterialId"] } }
   ```
   A key: `{"mm": [20,115,15]}` for the thicknesses, `[{"id": 70, "name": "Plaster"}, ...]` for the materials. Sixty walls of three types are three groups.
2. **One row per element**, when the report has to name each of them:
   ```json
   { "tool": "model_query_elements", "args": { "pid": 12345, "category": "OST_Walls", "fields": ["@GetTypeId.GetCompoundStructure.GetLayers.Function", "@GetTypeId.GetCompoundStructure.GetLayers.MaterialId", "@GetTypeId.GetCompoundStructure.GetLayers.Width", "@GetTypeId.GetCompoundStructure.GetWidth"], "format": "table", "limit": 1000 } }
   ```
   A row: `[1001, "Brick 150", ["Finish1","Structure","Finish2"], ["Plaster","Brick","Plaster"], [20,115,15], 150]`. The same place in each list is the same layer.
3. **Compare** with the design list by list, in this order: from the exterior to the interior for walls, from top to bottom for floors, ceilings and roofs.

**Verify**: `GetWidth` is the sum of the thicknesses (not for walls whose layers change with the height), and `elements` of the groups add up to all elements.

**Traps**: `null` instead of a list: the type has no layers (curtain walls, stacked walls, glazing). A material `null` is "By Category". A membrane has the thickness 0. Layers are those of the type: painted faces and parts are not in them. Pipe sizes are read the same way: `"class": "PipeSegment"` with `@GetSizes.NominalDiameter`.
