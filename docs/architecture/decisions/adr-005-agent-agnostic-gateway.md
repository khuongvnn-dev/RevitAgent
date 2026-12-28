# ADR-005: The gateway is the single source of knowledge for every AI agent; installing the Bridge needs the machine owner's approval

- **Date:** 2026-11-26
- **Status:** Accepted (owner approved 2026-11-26). Decision 2 is approved but not yet implemented.
- **Extends:** ADR-004 (decision 5, safety in the gateway)

## Context

On 2026-11-26 a "new user" simulation was run twice with the same prompt ("create a schedule listing level names and offsets") on a real 397 MB MEP model. The first run used Claude Code, the second used a different agent client with a different model.

- Both runs gave the same result: a "Level Schedule" with Name and Elevation, 33 levels, and the source file unchanged (identical SHA-256 before and after the copy).
- Only the Claude Code run could read project memory (`~/.claude/projects/<repo>/memory/`). That is a Claude Code feature, loaded only when the agent runs inside the repository. Other clients, and open LLM clients, cannot read it, and end users do not run agents inside the repository anyway.
- What every MCP client does receive is the server `instructions` at connect time, the tool descriptions, and tool results and errors. One client saved `instructions` to a file and read it first. Some clients ignore `instructions`, but tool descriptions always reach the model.
- Both agents called `bridge_install` without asking the user, although the agent guide says to install only with the user's consent. The gateway did not enforce this. Installing the Bridge changes a shared machine: every Revit started afterwards loads it, and a Revit started by a person or another script shows an "Unsigned Add-In" dialog. Another agent uninstalled the Bridge mid-run, forcing a Revit restart.

Owner goal: no lock-in to any model or agent.

## Decisions

1. **The gateway is the single source of knowledge for every agent.** An agent may rely only on what the gateway provides over MCP.
   - Safety rules are enforced in gateway code, not only written in documents.
   - How to do a task lives in tool descriptions, tool results and errors, and verified macros.
   - Machine state (who is using Revit, whether the Bridge is installed) is held by the gateway and returned through tools.
   - Nothing depends on an agent's private memory (Claude memory, `GEMINI.md`, etc.). `AGENTS.md` in the repository is only for RevitAgent developers.
   - Tool descriptions state only what has been verified.
2. **`bridge_install` needs the machine owner's approval.** *Approved, not yet implemented:* `bridge_install` currently requires only Admin permission (checked in `BridgeInstallTools.cs`), with no owner-approval step. The decision is to use the same mechanism as forbidden dialogs: the owner approves in the dashboard or through Telegram. An agent has no way to approve itself. If nobody approves, nothing is installed and the tool returns `PERMISSION_DENIED` with a reason.
3. **The Bridge holds only generic API primitives; macros are data in Core.**
   - Add a Bridge primitive only when the Revit API offers something the gateway lacks, for example `schedule_create` that works for any category, columns and sorting.
   - A macro is a YAML file in Core that chains existing tools. Every step still goes through `ToolRegistry`, so policy, grants, timeouts and audit apply.
   - Adding or changing a macro needs no Bridge rebuild, reinstall or Revit restart.
   - Testing across the five supported Revit versions grows only with new primitives, not with the number of macros.
4. **Context budget at connect time: a `core` profile by default.**
   - The Shim accepts `--profile core|full` (or `REVITAGENT_PROFILE`).
   - `core` advertises only the core tools plus `macro_list` and `macro_run`. A unit test keeps the tool list plus instructions within the budget set in decision 6.
   - `full` advertises every tool, for authoring scenarios, recording and administration.
   - The profile affects only the advertised list: macros, scenarios and E2E runs can still call any tool by name.
   - Reason: the 63 tools in `full` cost about 22,000 tokens before the agent does anything, which is most of the context of a 32k open model. The `core` size is fixed whether or not the client defers tool loading.
5. **Additions after the Haiku and second-client comparison (2026-11-26 afternoon).**
   - `view_activate` and `model_get_warnings` joined the `core` profile (now 18 core tools). The budget rose to **at most 21,000 characters (about 5,250 tokens)**.
   - A dialog whose destructive button is **disabled** (for example Review Warnings with "Delete Checked...") is not treated as forbidden. The gateway considers the title, the message text and the buttons that can currently be clicked.
   - The gateway clicks a "safe dismiss" button (Close / Cancel / Later / Not now; never OK / Yes / No) only when **all four** conditions hold:
     1. The Revit instance was launched by the gateway.
     2. The dialog is blocking a gateway command.
     3. The title, **message text** and clickable buttons carry no forbidden or destructive meaning.
     4. A safe dismiss button exists.

     Each click captures a screenshot, writes a `safe_dismiss` audit entry and sends a Telegram notice.
   - `revit_launch` and `revit_wait_ready` descriptions now state the real behavior: the "Unsigned Add-In" dialog of a gateway-launched Revit is answered from the owner's allowlist; the agent never answers it.
   - `schedule_read` returns header rows and data rows separately; `limit` counts data rows only.
   - Messages between models, notes and internal status are written in English. Only user-facing text is Vietnamese or English.
6. **General editing primitives, and the API before the UI (2026-12-23).**
   - Six tools cover the common changes to a model: `model_set_values`, `model_create_elements`, `model_transform_elements`, `project_set_position`, `doc_save`, `doc_export`. The aim is the 80/20 rule: a small part of the tools does most of the everyday Revit work.
   - They are general on purpose. A new job becomes a new `kind`, `action` or `format` of an existing tool. A new tool needs a reason why no existing one can take the job.
   - The server `instructions` give every agent the same order: a ready-made tool first, then a Revit command (`run-revit-command`), the UI only when neither exists.
   - One call is one transaction: any error rolls all of it back, and the message names each bad item with the valid values, so that a weaker model can correct itself in one step.
   - `core` now has 31 tools. The budget is **at most 43,030 characters** for the tool list plus instructions, 44,530 with `macro_*` (about 10,900 tokens). On 2026-12-24 it grew by 300 for the form arguments of `human_ask` (decision 7), by 1,300 for eight kinds of `model_create_elements`: `floor`, `ceiling`, `ground`, `roof`, `stair`, `material`, `layered_type`, `family`, and by 1,000 for its kinds `solid` and `family_type` and for attaching walls with `model_transform_elements`. On 2026-12-25 it grew by 2,000 for `family_search` and `family_load_online`: without them an agent drew furniture from simple shapes although fitting families were on the machine. On 2026-12-27 it grew by 600 for `group_by`, `totals` and filter units of `model_query_elements` (sums of a whole model in one call), by 500 for `part`, `needs`, `units` and `values` of `family_search` (names alone did not tell whether a family fits), by 1,100 for connected pipe, duct, tray and conduit systems (kinds `fitting`, `inline_part`, `insulation`, `cap`, `mep_type`; with elbows alone no system could be closed), by 700 for the line and the top of a wall, the opening side of a door and the `source` of sizes: a wall drawn on its middle line instead of the face that the plan dimensions is off by half its thickness, and nobody could tell a size from a drawing from one that the agent had made up; by 1,300 for `model_check`: it measures what an agent would otherwise only claim; by 700 for the kinds `sleeve` and `hanger`: they find their places along the runs, which an agent did one by one or not at all; by 500 for `view_export_image`, which joined `core` with a close look at elements: in the picture of a whole floor a door is three pixels, so nobody saw that it opened the wrong way (the rest of its text was paid for by shorter texts of other tools); and by 700 for the kinds `opening`, `dimension`, `room` and `space`: no tool could cut a hole or name a room, and a dimension lets Revit itself measure what was built. It also grew by 80 for `format` of `model_query_elements`: 1,155 pipes with their ends took 14 calls, now two. The instructions grew by 500 for two rules: build from data, and check what you made before you say done. The last 260 are for the kinds `railing` and `room_separation`, which an agent clicked together in Revit for ten minutes, and for two facts it had to find out by trying: an opening in a wall may be round, and `tilt` turns a part about its own middle. Another 40 say what a wall without `flip` does: all sixteen outside walls that four agents had built were inside out, and nothing had told them. About 1,900 are for `view_change` and the kind `schedule`: no tool could crop a plan, hide a category or end a grid line, and no tool in `core` made a schedule. Another 650 are for `doc_new` and for closing the last document: a new project was a chain of clicks and typed file names. Another 90 are for `rotation`, `join` and `replace` of `model_create_elements`. On 2026-12-28 it grew by 600 for the kinds `circuit` and `distribution_system`: an agent could place sockets, lights and a board, but nothing could feed them.
   - Reason: on 2026-12-23 an agent without these tools turned True North of a sandbox copy by 30° through the UI. It needed 27 model requests, 39 clicks and keys and 2.56 million tokens (94% of them cache reads). The same change is 3 calls and about 5 seconds with `project_set_position` and `model_set_values` (measured from a script, so without the tokens of an agent).

7. **One form and one entry point for questions to the owner (2026-12-24).**
   - Every question (`human_ask`, owner approvals, dialogs of unattended runs, the `ask` command) uses the same Telegram form and button layout.
   - `RevitAgent.Shim.exe ask` lets an agent or script without MCP ask. It is a client of the running RevitAgent and never talks to Telegram itself: a bot has one reader of answers, and the token stays in one place. The gateway checks the values, so the command and the tool cannot have different rules.
   - A question whose asker has gone is withdrawn. Questions are asked one at a time, so an abandoned one would block the next until it times out. Other tools finish what they started when the client only disconnects. A client that cancels its call wants it stopped: every tool then gets the cancel and 2 seconds to clean up.

## Consequences

- Any MCP client (Claude, Codex, Cursor, open LLMs, others) gets the same knowledge and is bound by the same rules, with no per-agent setup.
- Editing a tool description has the same impact as editing code: one wrong sentence can make a weaker model refuse or do the wrong thing.
- Once decision 2 is implemented, auto-approving agents (for example `mcp(.*)` auto mode) can no longer install the Bridge by themselves; a run that needs a missing Bridge stops and waits for the owner.
- "New user" simulations must run from a directory outside the repository, otherwise the agent can read repository memory and notes.

## Known issues recorded on 2026-11-26, checked against the code on 2026-11-26

| Issue | Status |
| --- | --- |
| The description of `schedule_list_schedulable_categories` said "Levels cannot be scheduled", while the tool itself returned `schedulable: true` on Revit 2024 (verified live) and both agents created a Levels schedule. | **Fixed.** The text no longer appears in `src`. |
| The `CodeSigning` registry value written by `bridge_install` had no effect on Revit 2024.3: Revit still asked "Unsigned Add-In" (2 of 2 runs), yet the value made `bridge_list_installs` report `trusted: true`. | **Open.** The value is still written (`BridgeTrustStore.cs`) and still reported as trusted (`MachineReadiness.cs`). The gateway works around it by pre-approving the Bridge in the built-in allowlist entry (`AddinAllowlist.cs`), which covers only gateway-launched Revit. Live on 2026-12-25, Revit opened by hand: after *Always Load* in the dialog Revit does not ask about the same build again, but it asks once about each new build. The registry key stays unchanged, so Revit remembers it elsewhere. The README and the dashboard tell the owner to choose *Always Load*. |
| The Bridge is not code-signed. A certificate the machine trusts would let Revit load it without a prompt, including Revit started by a person or another script. | **Open.** No signing step exists in the repository. |
