# RevitAgent

[Tiếng Việt](README.vi.md) (translation; this English README is authoritative)

**An MCP gateway that lets any AI agent drive Autodesk Revit (2022-2026) and its add-ins, with no access to their source code.**
Start the dashboard (or let your AI client start it). Any MCP-capable agent, such as Claude Code, Claude Desktop, Cursor (Grok Build) or
Antigravity, can then observe Revit, act on it like a user, read the model to verify the result, and follow a scenario or improvise.

## Key features

- **Agent-agnostic:** plain MCP over stdio; the safety rules live in the gateway, not in the client.
- **Works with any Revit and any add-in:** a UI Automation layer needs nothing installed in Revit; an optional Bridge add-in adds API-level reads and edits and the ribbon of every add-in.
- **Tools first, UI last:** a few general tools change a model through the Revit API (set values, create, move/copy/rotate/delete, change views, True North, new project, save, export), all or nothing and on a sandbox copy only. The UI is for what no tool covers.
- **Connected systems:** pipes, ducts, trays and conduits with their fittings, sleeves and hangers placed by a rule, electrical circuits. See [What it can build and check](#what-it-can-build-and-check).
- **Checks by measuring:** open ends, joints, clashes, missing openings, levels, a comparison with what was asked, and a LOD grade by its own rules.
- **Observe, act, verify:** UI snapshots and screenshots, dialog detection, model/schedule reads to check what the UI did.
- **Safe by default:** the tools open and edit sandbox copies only, never the original; dialogs that need a human are never answered by the AI.
- **Scenarios and macros:** a scenario is a folder with a `scenario.yaml` run by the gateway; macros are verified recipes exposed through two tools.
- **Record and replay:** record one AI-solved run, replay it without an AI.
- **Small tool surface for small models:** 78 tools; the default `core` profile lists 31.
- **Audited:** every tool call is logged; evidence of a run goes to the run store.

## What it can build and check

This needs the Bridge. Changes go to sandbox copies. A check only reads, so it also works on the model you have open.

| Job | What the tools do |
|---|---|
| New project | From a Revit template, saved in the sandbox (`doc_new`). |
| Building | Levels, grids, walls, floors, roofs, ceilings, stairs, railings, doors, windows, rooms, openings, dimensions, tags, sheets (`model_create_elements`). `family_search` looks for a fitting family in the model, your folders and Revit's libraries. |
| Connected MEP | Routes of pipe, duct, cable tray and conduit with elbows, tees, crosses, reducers, valves, caps and insulation. The answer names every end that stays open. |
| Sleeves and hangers | Placed along the runs by a rule: clearance, sizes, spacing. Runs side by side can share one hanger. Without a hanger family the AI can draw a stand-in of simple shapes, named as one. |
| Electrical circuits | Sockets, lights and equipment on a circuit of a board; a distribution system made from its voltages. Board, distribution system and elements must have the same voltage. |
| Views | Crop, section box, scale, view template, visible categories, ends of grid lines, place on the sheet, for many views in one call (`view_change`). |
| Schedules | Columns, filters, groups and totals, also placed on a sheet. |
| Checks | `model_check` finds open ends, wrong joints, duplicates, clashes, runs through walls, floors and beams without an opening, and elements without a host or far from their level. It also checks your own rules and compares the model with the list it was built from. |
| LOD | `model_check` grades elements 200, 300 or 350 by [its own rules](docs/agent-guide/tool-catalog.md#model_check). This is no certificate and does not replace the LOD specification of a contract. |

**What it cannot do:** no tool makes switch systems (the Revit API cannot), wires, reinforcement or steel connections. Reinforcement is possible only in level Auto, with a script that the AI writes itself. In level Safe the AI stops and says what is missing (see [Safety principles](#safety-principles), 5).

Live trials were on Revit 2024 only. Circuits, shared hangers, join order and the measured rules of LOD 350 are new: tried in test projects and on one sample house so far.

## How it works

```
AI client --stdio MCP--> RevitAgent.Shim --\\.\pipe\revitagent-mcp--> RevitAgent.Host (WPF dashboard + gateway)
                         (or --headless: the gateway runs inside the Shim)
                                                    |
        UI layer (any Revit, nothing to install)    |   API layer (Bridge add-in, pipe revitagent-bridge-<pid>)
        out-of-process UI Automation,               |   model and schedule reads and edits, ribbon of ALL add-ins,
        screenshots, Win32 dialog detection         |   PostCommand, sandbox document open/save/export/close
```

| Project | Role |
|---|---|
| `src/RevitAgent.Shim` | stdio MCP entry point for the client; relays to the Host or runs the gateway headless. |
| `src/RevitAgent.Host` | WPF dashboard (what the AI does now, runs, log, settings) and the gateway. |
| `src/RevitAgent.Core` | Gateway logic: tools, policy, UI automation, Revit process/dialog handling, sandbox, scenarios, macros. |
| `src/RevitAgent.Bridge` | In-Revit add-in, one build per Revit year (net48 for 2022-2024, net8 for 2025-2026). |
| `src/RevitAgent.Contracts` | Shared constants and wire code (netstandard2.0). |
| `tools/RevitAgent.E2E` | End-to-end harness against a real Revit; evidence goes to `runs` in the data folder. |

## Install

**New to it? The [user guide](https://khuongvnn-dev.github.io/RevitAgent/en/) shows every step with pictures.**

Requires Windows and Revit 2022-2026.

1. Download and run [RevitAgentApp-win-Setup.exe](https://github.com/khuongvnn-dev/RevitAgent/releases/download/early-access/RevitAgentApp-win-Setup.exe), the newest Pre version (there is no Stable one yet). It needs no administrator rights. Windows may warn you because the file is not signed.
2. In the dashboard, press *Install Bridge* for your Revit (Settings, Revit and Bridge). Open Revit again if it was running. If Revit asks about the add-in *RevitAgent Bridge*, choose *Always Load*. It asks once more after an update.
3. Press *Connect an AI* and follow the instructions.

- **Updates:** RevitAgent looks for a new version when it starts and once a day, and installs it when you close it. The Bridges it installed are updated with it; they work after Revit is opened again.
- **Stable and Pre:** *0.0.1 Stable* is the official version. *0.0.1 Pre 3* is the third trial on the way to it: new features earlier, and maybe faults. To get them, switch on *Pre versions* in *About*.
- **Report a problem:** makes one ZIP on your computer and sends nothing. *Full logs* and *Last run that failed* hold your file and project names, and the run also typed text and pictures of Revit. The [Issues page](https://github.com/khuongvnn-dev/RevitAgent/issues) is public: anybody can read what you write and download what you attach.

## Build from source

Requires Windows, the .NET 10 SDK (plus the .NET 8 SDK to build the Bridge for Revit 2025/2026) and Revit 2022-2026.

```powershell
dotnet build RevitAgent.slnx -c Debug
dotnet test tests\RevitAgent.Tests\RevitAgent.Tests.csproj     # UI/dialog tests need an unlocked desktop
src\RevitAgent.Host\bin\Debug\net10.0-windows\RevitAgent.Host.exe   # dashboard: install the Bridge, see Revit, connect AI
```

1. **Install the Bridge (optional but recommended):** *Install Bridge* in the dashboard (Settings, Revit and Bridge), or the `bridge_install` tool. Build every year with `scripts\build-bridge.ps1`. A running Revit must be restarted.
2. **Connect an AI client:** every client runs the Shim over stdio, for example

   ```powershell
   claude mcp add revitagent -- <repo>\src\RevitAgent.Shim\bin\Debug\net10.0-windows\RevitAgent.Shim.exe --profile core
   ```

   Setup for Claude Code, Claude Desktop, Cursor (Grok Build), Antigravity (agy), Codex CLI, other MCP clients and open models, and how to choose a profile per model: section 1 of [docs/agent-guide/README.md](docs/agent-guide/README.md).
3. **Tool profile:** `--profile core|full` (or env `REVITAGENT_PROFILE`; default `core`). `core` lists 31 tools, `full` lists all 78. A direct call to a tool outside the profile is refused (`NOT_FOUND`); macros and scenarios still use those tools internally.
4. **Acceptance on a real Revit:** open Revit 2024, then `powershell -ExecutionPolicy Bypass -File scripts\acceptance.ps1`.

## Tool groups

| Group | Tools | Use |
|---|---|---|
| `gateway_*`, `bridge_*` | gateway_get_info; bridge_status, list_installs, install, uninstall | Self-description, install the Bridge per Revit year. |
| `revit_*` | list_installed, list_instances, launch, close, get_state, wait_ready, list_dialogs, handle_dialog | Find, start, close Revit; readiness gate; dialogs. |
| `ui_*` | list_windows, snapshot, find, inspect, click, type, select, toggle, expand, keys, scroll, wait, expect, read_table, screenshot, run_script | Drive Revit and add-in windows. |
| `doc_*`, `model_*`, `schedule_*`, `view_*`, `selection_*` | doc_info, doc_open, doc_close, model_query_elements, model_get_element, model_check, schedule_read, view_export_image, ... | Read and check the model through the Bridge. |
| `model_*`, `view_*`, `project_*`, `doc_*`, `schedule_*` (changes) | model_set_values, model_create_elements, model_transform_elements, view_change, project_set_position, doc_new, doc_save, doc_export, schedule_create | Change, save and export a model through the Revit API; changes only on a sandbox copy, rolled back on any error. |
| `family_*` | search, load_online | Find a fitting family: open model, `.rfa` folders, model files; Autodesk's online library only if the owner switches it on. |
| `ribbon_list_items`, `command_post` | | See and run the ribbon button of any add-in. |
| `sandbox_*` | create_run, copy_model, list_runs | Model copy plus SHA-256 proof the original is unchanged. |
| `scenario_*`, `recorder_*` | validate, run, list_runs; start, stop, export | Scenarios with checks and reports; record and replay. |
| `macro_list`, `macro_run` | built-in `create-schedule`, `run-addin-command`, `run-revit-command`, `read-schedule` | Verified multi-step recipes ([macros](docs/agent-guide/macros.md)). |
| `human_ask` | | Ask the owner on Telegram with buttons and wait. Scripts and agents without MCP use `RevitAgent.Shim.exe ask` ([guide](docs/agent-guide/README.md#ask-the-owner)). |

The table lists the main groups only. All 78 tools are in [docs/agent-guide/tool-catalog.md](docs/agent-guide/tool-catalog.md).

## Safety principles

Enforced by the gateway for every client:

1. **Dialogs that need a human are never answered by the AI:** security, unsigned add-in, licence, recovery, delete/overwrite return `PERMISSION_DENIED`. Documented exceptions only:
   - For a Revit **the gateway launched**, the "Security - Unsigned Add-In" prompt is answered from the owner's add-in allowlist (dashboard): listed add-in gets `Load Once`, anything else `Do Not Load`, never `Always Load`. The AI has no tool to edit the list; each click is audited with a screenshot.
   - The gateway may safe-dismiss harmless dialogs that block its own operation in a Revit it launched (see [revit-process-and-dialogs.md](docs/agent-guide/revit-process-and-dialogs.md)).
   - Optionally, a forbidden dialog in unattended runs can be escalated to the owner, who chooses the button.
   - Dialog safety recognises English and Vietnamese Revit; dialogs in other UI languages are left for a human.
2. **Only a Revit the gateway launched is closed or killed.** Closing the user's own Revit needs the owner's approval (dashboard or Telegram) and is graceful only: one close request, Revit's own save prompt stays for the user, never killed. For the user's own Revit the AI may always read, but may act (click, type, run commands, open/close documents) only after the owner pressed **"Let AI act"** on that Revit in the dashboard. It is time-limited, held in Host memory only, revocable at any moment, and each use is audited.
   - UI input (`ui_*` actions, scripts, `revit_handle_dialog`) reaches only Revit, plus applications the owner lists in the dashboard settings, and never the RevitAgent dashboard or other gateway processes; reading any window stays allowed.
3. **Models are opened only from the sandbox** (`runs` in the data folder chosen in Settings, default `%LOCALAPPDATA%\RevitAgent\runs`) and are never saved over the original. In a Revit the gateway launched, the Bridge cancels saves outside the sandbox and every synchronize with central; workshared copies are always opened detached.
   - Residual risk: only the Bridge cancels saves, so a Revit without it has no such guard against UI input. In the user's own Revit with "Let AI act" on, that is the user's own session, and UI input (for example Ctrl+S) can still save the open model there.
4. **Every tool call is audited** (`%LOCALAPPDATA%\RevitAgent\audit\*.jsonl`); a permission ceiling (Read/Interact/Write/Admin) is set on the dashboard.
5. **Two levels, set by the owner only** ([ADR-007](docs/architecture/decisions/adr-007-safety-levels.md)). No tool runs arbitrary code. What differs is Revit's own script tools:
   - **Safe** (default): Dynamo, macros, Python and the Add-In Manager are refused, and tools always edit copies only. When no tool can do a job, the agent stops and names what is missing.
   - **Auto**: the agent may find a way itself, also with Dynamo, macros and scripts. The owner switches it on in the dashboard for 1, 4 or 12 hours; it ends by itself and with a restart. Rule 1 stays as it is.
   - Residual risk: script tools are recognised by name, so an unknown add-in with a script box is not. In Auto a script has your Windows rights, and rules 2-4 do not reach it.
6. **The Bridge install is owner-approved.** `bridge_install` writes the add-in manifest and the Bridge's AddInId to Revit's per-user CodeSigning registry key. Revit 2024 still asks once about each new build when you open it yourself: choose *Always Load*. The installation needs owner approval, and `bridge_uninstall` removes the trust entry again. After an update, RevitAgent replaces the Bridges it installed itself with its new builds without asking again. It never adds a Bridge to a Revit that has none, and it leaves a Bridge from elsewhere alone.
7. **A closed AI gate stays closed**, also after a restart, until the owner opens it. The owner's limits also hold when the gateway runs without the dashboard (`--headless`).

## Documentation

| Where | What |
|---|---|
| [docs/README.md](docs/README.md) | Index. |
| [docs/agent-guide/](docs/agent-guide/README.md) | For AI agents and scenario authors: connect a client, recipes, UI automation, dialogs, scenarios, macros. |
| [docs/architecture/decisions/](docs/architecture/decisions/) | Architecture decision records. |
| [docs/components/bridge-v2.md](docs/components/bridge-v2.md) | The Bridge add-in. |
| [docs/contributing/](docs/contributing/index.md) | Git, coding, testing, PR rules. |
| [examples/scenarios/](examples/scenarios/README.md) | Example scenarios. |

## Status

Verified live on Revit 2024.3 with Claude Code (Haiku and Opus, 2026-11-26) and Antigravity CLI (Gemini Helium, 2026-12-25: a two-storey house with garden and furniture from a JSON description in 12 minutes).
Early release, Windows only. Tested live on Revit 2024.3; the Bridge builds for Revit 2022-2026.

The Bridge compiles against the community reference-assembly NuGet packages `Nice3point.Revit.Api.*`, so no Revit install is needed to build it, and no Autodesk DLL is shipped in this repository or in its build output.

## License

[MIT](LICENSE). Third-party packages: [THIRD-PARTY-NOTICES.md](THIRD-PARTY-NOTICES.md). Security reports: [SECURITY.md](SECURITY.md). Contributing: [CONTRIBUTING.md](CONTRIBUTING.md).

## Trademarks

Autodesk and Revit are registered trademarks of Autodesk, Inc. RevitAgent is an independent project and is not affiliated with, sponsored by or endorsed by Autodesk.
