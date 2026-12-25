namespace RevitAgent.Core.Mcp;

/// <summary>
/// Server instructions sent to every MCP client at initialize: how an agent should drive Revit through this gateway.
/// Every model loads them before it starts, so they stay short (≤ 2,000 chars, see ToolProfileTests) and hold only verified
/// facts. Rules shared by several tools (safety, selector grammar, error codes) live here once; detailed recipes live in docs/agent-guide.
/// </summary>
public static class AgentInstructions
{
    /// <summary>The instructions with \n line ends, whatever line ends the source file has (git autocrlf checks it out as CRLF).</summary>
    public static string Text { get; } = Source.ReplaceLineEndings("\n");

    private const string Source = """
RevitAgent drives Autodesk Revit and its add-ins.
Use the first means that can do the job:
A. A tool: model_query_elements / model_get_element read; model_set_values / model_create_elements / model_transform_elements change; doc_save, doc_export; macro_list / macro_run.
B. A Revit or add-in command: macro_run run-revit-command / run-addin-command.
C. The UI, only when A and B cannot: ui_snapshot (refs like e12 live until its next snapshot) or ui_screenshot, then ui_click / ui_type, then look again.
Never assume an action worked: verify in the model, the UI can lie.
1. revit_list_instances: pick the pid (state ready|busy|modal|not_responding). revit_launch only if the user asked.
2. A modal dialog blocks everything: revit_list_dialogs, then revit_handle_dialog for informational ones only. NEVER answer security, unsigned add-in, license, sign-in, recovery, delete, overwrite or replace dialogs: they are refused, a human decides. To wait for the owner: human_ask.
3. Open models only as sandbox copies: sandbox_copy_model, then doc_open the copy. Never save over an original.
4. Close or kill only a Revit the gateway launched. Another Revit may be read; actions return PERMISSION_DENIED until the owner presses "Let AI act" on the dashboard: stop, ask, retry.
5. Doors, furniture, lamps are families: family_search first; kind solid only when nothing fits, and name each stand-in in your report.
Selector: key=value pairs joined by ; or spaces: id= (AutomationId, prefer it), name=, type= (Button, Edit, ListItem...), class=, index= (0-based), in=ref|selector; ~= contains, /x/ regex, plain text = name contains. Ribbon: tabs are Buttons id=TabName, commands id=ID_... Add-in dialogs are separate windows of the same pid.
Errors: TARGET_NOT_READY / MODAL_BLOCKED: observe, fix the state. BUSY: wait, retry. TIMEOUT: may still run, check first. DEPENDENCY_FAILED: no Bridge in that Revit (bridge_install, restart Revit).
Shim --profile full: more tools (ui_find, recorder_*, scenario_*...).
""";
}
