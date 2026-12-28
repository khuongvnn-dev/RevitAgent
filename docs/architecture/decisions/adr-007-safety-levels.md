# ADR-007: Two safety levels, a gate that stays closed, and the owner's limits without the dashboard

- **Date:** 2026-12-26
- **Status:** Accepted (owner's decision of 2026-12-26)
- **Extends:** ADR-004 (decision 2, headless mode; decision 5, safety in the gateway; decision 6, no arbitrary code)

## Context

- No tool of RevitAgent runs arbitrary code, but Revit itself has doors to it: Dynamo, the Macro Manager, pyRevit and others. On 2026-12-26 an agent that was told to finish a building in one night found no tool for some jobs, wrote Python for Dynamo and ran it through the UI. The owner had handed over the whole machine for that night, so it was welcome. On an ordinary day nobody would have been asked.
- A script runs with the Windows rights of the user. It is outside the sandbox rule, the permission ceiling and the audit log.
- Two gaps were found on 2026-12-25:
  1. The AI gate was open again after every start of the dashboard, also when an AI program started it.
  2. When the dashboard could not be reached, the Shim ran the gateway in its own process with every right, whatever the owner had set.

## Decisions

1. **Two levels.** The owner chooses, not the agent.

   | | Safe (default) | Auto |
   |---|---|---|
   | Dynamo, macros, scripts | refused | allowed, calls are marked in the audit log |
   | No tool can do the job | the agent stops and names the missing function | the agent may find a way itself |
   | Dialogs that need a human (sign-in, licence, unsigned add-in, overwrite...) | refused | refused |
   | Tools edit copies only | always | as the owner's switch *Edit copies only* says (default: on) |

2. **Only the dashboard switches on Auto**, for 1, 4 or 12 hours. It is held in memory (`GatewayPolicy.AllowAuto`): a restart, the end of the time or a gateway without the dashboard means Safe. No tool, argument, environment variable or settings value sets it. `gateway_get_info` returns the level, and audit entries of calls made in Auto have `level: "auto"`.
3. **Safe refuses known doors by name** (`ScriptDoors`, `ScriptCommands`): commands (`command_post` and the macros that use it), ribbon buttons and menu items (also a click at coordinates), and input to a window of a script tool or to a window that it owns. The window that counts is the one that holds the element, not the one the call names. The Bridge checks the command id that Revit resolved as well. Reading such a window stays allowed. F10 and Alt+letter are refused in the main window: key tips press ribbon buttons that no check has seen.
4. **A closed gate is a setting.** Closing it is saved (`AppConfig.GateClosed`), and only the owner's button opens it again. If the settings file cannot be read, the dashboard starts with the default settings and a closed gate.
5. **A gateway without the dashboard takes the owner's settings** (`OwnerSettings`): permission ceiling, copies only, applications that input may reach. It follows the file while it runs. A closed gate, an unreadable file or one that disappears ends it with exit code 3, also with `--headless`.
6. **A right is checked when it is used, not only when the call begins.** A call can wait for minutes behind another one. Ceiling, level, grant and *Edit copies only* are checked again right before a request goes to Revit (`BridgeForwardingTool.StillAllowed`), then four times a second until Revit begins with it (a command of the user or a calculation can keep it waiting for minutes; `BridgeClient` takes it back, the Bridge says for sure that it did not run; one from before that request cannot, so until Revit is restarted after an update such a call still runs and gives its result), before every click or key, and before a dialog rule presses a button.
7. **Only copies may be edited** also holds for clicks, keys and posted commands, which name no document:
   - `command_post` needs a sandbox copy as the active model.
   - In a Revit that the user started, clicks and keys need one too, or no open model (`ActiveModelGuard`). *Let AI act* lets the agent into that Revit, not into the original.
   - In a Revit of the gateway they are refused while a known original is the active model. Its save guard keeps the file as it is, but an original can be opened by hand there, and in a central model other people see the work before anything is saved.
   - A file dialog takes a full path in its file name box, its main button, *Cancel*, file types and check boxes, nothing else (`FileDialogGuard`). Files are saved only in the run folder; Revit files outside it are not opened. The file list, address bar, *Delete*, *Tools* and keys are refused.
   - Recent files are not opened, by a click or by a command.
   - A tool of permission Read that starts a transaction, also one that is always rolled back, needs what a changing tool needs: a sandbox copy, and *Let AI act* in a Revit that the user started. *Edit copies only* does not lift it: it is about changing originals, and a call that only looks has no reason to.
   - A Revit that was started without the save guard of the Bridge (in Auto with *Edit copies only* off, or without the Bridge) gets no input and no command as long as only copies may be edited.
8. **Settings files in plain text carry a seal** (`OwnerSeal`): data folder, allowed add-ins, schedule and Telegram settings. A file that RevitAgent did not write, or that was changed by hand, is not used. The first start of this version accepts the files that are there, once.

## Consequences

- Turning off *Edit copies only* has an effect in level Auto only. Before, it counted always.
- A scenario with a Dynamo or macro step fails with `PERMISSION_DENIED` in level Safe, also in the nightly schedule. The owner has to switch on Auto for a time that covers the run.
- Settings files can no longer be changed by hand; use the dashboard.
- The `runs` folder of the data folder must be new, empty or one that RevitAgent used before, because an agent may change everything in it. Only `runs` is the sandbox, never the whole data folder.
- Applications that can run any program (`cmd`, PowerShell, Explorer...) get no input in level Safe, also when the owner listed them.
- An agent in level Safe stops more often. What it reports as missing shows which tool to build next (ADR-005, decision 6).

## Limits

- The list of names is not a sandbox. An add-in that is not on it and has a script box of its own is not recognised.
- When Auto ends, a script that is already running is not stopped.
- In Auto a script can do what the user can: change original models, delete files, use the network. The rules for tools do not reach it. The box on the dashboard says so.
- An AI program with a shell of its own can run scripts outside RevitAgent. That is up to the settings of that program.
- A request that Revit already works on cannot be called back. One that begins in the quarter of a second after the owner took the right back counts as that.
- A file dialog is recognised by the controls of Windows and Revit. An add-in that draws its own file window is not, and an add-in that writes without asking for a path writes where it wants.
- A Revit of the gateway that does not answer, because it runs a command, gets input without the check of the active model. The save guard still holds.
- Files that are no Revit files may be opened from any folder, because add-ins need their settings and links.
- `sandbox_copy_model` can copy text files (.json, .txt, .xml) of the user next to a model into the run, where the agent can read them.
- When Telegram writes to a group, every member of the group can press *Approve*. Use a private chat.
- The nightly schedule also runs while the gate is closed. Its scenarios are chosen by the owner, and the same limits apply.
