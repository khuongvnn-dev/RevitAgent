using System.Text.Json;
using System.Text.Json.Nodes;
using RevitAgent.Contracts.Bridge;
using RevitAgent.Contracts.Protocol;
using RevitAgent.Core.Bridge;
using RevitAgent.Core.Revit;
using RevitAgent.Core.Tools;

namespace RevitAgent.Core.Sandbox.Tools;

/// <summary>
/// doc_new: a new project from a template, a sandbox document from the first second. Revit makes it, saves it in a run and closes it (the
/// API gives a document without a window); then doc_open opens the file, with the same checks and the same handling of dialogs as for a copy.
/// </summary>
public sealed class DocNewTool : GatewayTool
{
    private const int MakeSeconds = 300; // a template of an older version is upgraded first

    private readonly SandboxService _sandbox;
    private readonly BridgeForwardingTool _make;
    private readonly BridgeForwardingTool _open;

    public DocNewTool(SandboxService sandbox, BridgeClient client, BridgeToolServices services, IRevitReadiness? readiness = null)
    {
        _sandbox = sandbox;
        // The Bridge part is no tool of its own: only here is its path one that the gateway chose.
        _make = new BridgeForwardingTool(
            new BridgeToolDefinition(BridgeToolNames.DocNew, ToolPermission.Write, string.Empty, s => s, MakeSeconds, WatchDialogs: true), client, services, readiness);
        _open = new BridgeForwardingTool(BridgeToolCatalog.All.Single(d => d.Name == BridgeToolNames.DocOpen), client, services, readiness);
    }

    public override string Name => BridgeToolNames.DocNew;

    public override string Description =>
        "New project from a template (.rte, only read): saved in a sandbox run, opened, active. Returns path.";

    public override ToolPermission Permission => ToolPermission.Write;

    public override TimeSpan Timeout => _make.Timeout + _make.Timeout + _open.Timeout;

    protected override Schema BuildSchema() => Schema.Object()
        .Integer("pid", "Revit pid.", required: true, minimum: 1)
        .String("template", "Path or file name (default: Revit's own; a wrong one lists all).")
        .String("name", "File name.")
        .String("run_id", "Existing run.");

    public override async Task<ToolResult> ExecuteAsync(ToolCall call, CancellationToken cancellationToken)
    {
        var pid = call.RequireInt("pid");
        // First only the template, so that a wrong name leaves no empty run behind.
        var asked = new JsonObject { ["pid"] = pid, ["template"] = call.GetString("template") };
        var template = Text(await RunAsync(_make, call, asked, cancellationToken).ConfigureAwait(false), "template")!;
        var before = SandboxService.Sha256(template, cancellationToken);

        var place = _sandbox.PlaceForNewModel(call.GetString("name"), call.GetString("run_id"), call.SessionId);
        await RunAsync(_make, call, new JsonObject { ["pid"] = pid, ["template"] = template, ["path"] = place.Path }, cancellationToken).ConfigureAwait(false);
        var made = _sandbox.NoteNewModel(place, template, before, cancellationToken);

        JsonElement opened;
        try
        {
            opened = await RunAsync(_open, call, new JsonObject { ["pid"] = pid, ["path"] = place.Path }, cancellationToken).ConfigureAwait(false);
        }
        catch (GatewayException ex)
        {
            throw new GatewayException(
                ex.Code,
                $"The new project was made and saved as '{place.Path}', but it is not open yet: {ex.Message} Do not make it again; open it with doc_open.",
                new { path = place.Path, run_id = place.RunId, error_details = ex.Details },
                ex);
        }

        var result = new JsonObject
        {
            ["created"] = true,
            ["path"] = place.Path,
            ["run_id"] = place.RunId,
            ["run_dir"] = place.RunDir,
            ["run_created"] = place.RunCreated,
            ["template"] = template,
            ["template_unchanged"] = made.SourceUnchanged,
        };
        foreach (var field in opened.EnumerateObject().Where(f => !result.ContainsKey(f.Name)))
        {
            result[field.Name] = JsonNode.Parse(field.Value.GetRawText());
        }

        return ToolResult.Json(result);
    }

    private static async Task<JsonElement> RunAsync(BridgeForwardingTool tool, ToolCall call, JsonObject args, CancellationToken cancellationToken)
    {
        var inner = new ToolCall(tool.Name, JsonSerializer.SerializeToElement(args), call.SessionId) { ClientGone = call.ClientGone };
        return (await tool.ExecuteAsync(inner, cancellationToken).ConfigureAwait(false)).Structured!.Value;
    }

    private static string? Text(JsonElement obj, string name) => obj.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.String ? v.GetString() : null;
}
