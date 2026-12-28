using Microsoft.Extensions.DependencyInjection;
using RevitAgent.Contracts.Bridge;
using RevitAgent.Core.Bridge;
using RevitAgent.Core.Tools;
using RevitAgent.Tests.Bridge;

namespace RevitAgent.Tests.Tools;

/// <summary>
/// What every tool of the gateway may do. A new tool fails here until somebody has decided its permission, and whether it changes a model.
/// </summary>
public class ToolPermissionTableTests
{
    /// <summary>These act in Revit without changing a model: doc_open has a check of its own (only a copy is opened for work), the others show and select.</summary>
    private static readonly string[] ChangeNoModel = [BridgeToolNames.DocOpen, BridgeToolNames.SelectionSet, BridgeToolNames.ViewActivate];

    private static readonly Dictionary<ToolPermission, string[]> Table = new()
    {
        [ToolPermission.Read] =
        [
            "addin_allowlist_get", "bridge_list_installs", "bridge_status", "command_list_postable", "dialog_list_events", "doc_export", "doc_info",
            "doc_list_open", "family_search", "gateway_get_info", "machine_check_unattended", "macro_list", "model_check", "model_get_element",
            "model_get_warnings", "model_list_categories", "model_list_views", "model_query_elements", "notify_status", "recorder_start",
            "recorder_stop", "revit_get_state", "revit_list_dialogs", "revit_list_installed", "revit_list_instances", "revit_watchdog_status",
            "ribbon_list_items", "runs_get", "runs_list", "sandbox_list_runs", "scenario_list_runs", "scenario_validate",
            "schedule_list_schedulable_categories", "schedule_read", "selection_get", "ui_expect", "ui_find", "ui_inspect", "ui_list_windows",
            "ui_read_table", "ui_screenshot", "ui_snapshot", "ui_wait", "view_export_image",
        ],
        [ToolPermission.Interact] =
        [
            "command_post", "human_ask", "revit_handle_dialog", "revit_wait_ready", "selection_set", "ui_click", "ui_expand", "ui_keys",
            "ui_run_script", "ui_scroll", "ui_select", "ui_toggle", "ui_type", "view_activate",
        ],
        [ToolPermission.Write] =
        [
            "doc_close", "doc_new", "doc_open", "doc_save", "family_load_online", "macro_run", "model_create_elements", "model_set_values",
            "model_transform_elements", "project_set_position", "recorder_export", "sandbox_copy_model", "sandbox_create_run", "scenario_run",
            "schedule_create", "view_change",
        ],
        [ToolPermission.Admin] =
        [
            "bridge_install", "bridge_uninstall", "revit_close", "revit_launch",
        ],
    };

    [Fact]
    public async Task EveryToolOfTheGateway_HasThePermissionOfTheTable()
    {
        await using var sp = BridgeGatewayToolsTests.BuildGateway(out _);
        var tools = sp.GetRequiredService<ToolRegistry>().Tools;
        Assert.Equal(
            Table.SelectMany(p => p.Value.Select(name => name + " " + p.Key)).Order(StringComparer.Ordinal),
            tools.Select(t => t.Name + " " + t.Permission).Order(StringComparer.Ordinal));
    }

    /// <summary>Without the flag the gateway sends the call to an original too. The tests that an original is refused go through lists of their own.</summary>
    [Fact]
    public void EveryBridgeToolAboveRead_WorksOnACopyOnly() => Assert.Equal(
        ChangeNoModel,
        BridgeToolCatalog.All.Where(d => d.Permission > ToolPermission.Read && !d.SandboxDocument).Select(d => d.Name).Order(StringComparer.Ordinal));

    /// <summary>The Read tools that start a transaction for some calls; ReadToolTransactionTests has the cases.</summary>
    [Fact]
    public void TheReadToolsWithATransaction_AreKnown()
    {
        Assert.Equal([BridgeToolNames.DocExport, BridgeToolNames.ViewExportImage], BridgeToolCatalog.All.Where(d => d.SandboxWhen is not null).Select(d => d.Name).Order(StringComparer.Ordinal));
        Assert.Equal([BridgeToolNames.ModelCheck], BridgeToolCatalog.All.Where(d => d.TellCopy is not null).Select(d => d.Name));
        Assert.DoesNotContain(BridgeToolCatalog.All, d => d.Permission == ToolPermission.Read && d.SandboxDocument); // it would need Write
    }
}
