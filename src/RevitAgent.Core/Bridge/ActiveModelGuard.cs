using System.Collections.Concurrent;
using System.Text.Json;
using RevitAgent.Contracts.Bridge;
using RevitAgent.Contracts.Protocol;
using RevitAgent.Core.Policy;
using RevitAgent.Core.Tools;

namespace RevitAgent.Core.Bridge;

/// <summary>
/// While only copies may be edited, clicks and keys go to a Revit of the user only when its active model is a sandbox copy, or none is
/// open. The tools that change a model check their document themselves; a click on Delete or Ctrl+S would not, and a Revit that the
/// gateway did not start has no save guard. "Let AI act" lets the AI work in that Revit, not on the original.
/// In a Revit of the gateway the save guard keeps the file as it is, so only a known original is refused there: one can be opened by
/// hand, and work in a central model shows up at the other people of the project before anything is saved.
/// </summary>
public sealed class ActiveModelGuard
{
    private static readonly TimeSpan AskBudget = TimeSpan.FromSeconds(4);

    /// <summary>A Revit of the gateway that does not answer (it runs a command) is not asked again before every click.</summary>
    private static readonly TimeSpan SilentInOwn = TimeSpan.FromSeconds(15);

    /// <summary>Behind a dialog Revit cannot be asked, and the active model cannot change: the last answer counts, for as long as input goes on.</summary>
    private static readonly TimeSpan BehindDialog = TimeSpan.FromMinutes(10);

    private readonly GatewayPolicy _policy;
    private readonly AgentPaths _paths;
    private readonly ActionGuard _actions;
    private readonly Func<int, CancellationToken, Task<JsonElement>> _ask;
    private readonly TimeProvider _time;
    private readonly ConcurrentDictionary<int, (string? Original, long At)> _last = new();
    private readonly ConcurrentDictionary<int, long> _silent = new();

    public ActiveModelGuard(GatewayPolicy policy, AgentPaths paths, ActionGuard actions, BridgeClient bridge)
        : this(policy, paths, actions, (pid, ct) => bridge.CallAsync(pid, BridgeToolNames.DocInfo, JsonSerializer.SerializeToElement(new { }), AskBudget, ct), TimeProvider.System)
    {
    }

    /// <summary>Test seam: how the active document is asked for.</summary>
    public ActiveModelGuard(GatewayPolicy policy, AgentPaths paths, ActionGuard actions, Func<int, CancellationToken, Task<JsonElement>> ask, TimeProvider time)
    {
        _policy = policy;
        _paths = paths;
        _actions = actions;
        _ask = ask;
        _time = time;
    }

    /// <summary>Throws SANDBOX_VIOLATION when the active model of that Revit is not a sandbox copy, or cannot be found out.</summary>
    /// <param name="modal">The input goes to a dialog, so Revit does not answer.</param>
    public void EnsureCopy(int pid, bool modal, string what, CancellationToken cancellationToken)
    {
        if (!_policy.CopiesOnly)
        {
            return;
        }

        if (!_actions.IsRevitOfUser(pid))
        {
            EnsureNoOriginalInOwn(pid, modal, what, cancellationToken);
            return;
        }

        // Outside a dialog it is asked every time: the click before this one may have switched to another model.
        (string? Original, long At) last = default;
        var known = modal && _last.TryGetValue(pid, out last) && _time.GetElapsedTime(last.At) < BehindDialog;
        if (!known)
        {
            try
            {
                last = (OriginalOf(_ask(pid, cancellationToken).GetAwaiter().GetResult()), _time.GetTimestamp());
            }
            catch (GatewayException ex) when (ex.Code == GatewayErrorCodes.NotFound)
            {
                last = (null, _time.GetTimestamp()); // no document is open
            }
            catch (GatewayException ex)
            {
                throw Refusal(what, pid, $"the model that is open there could not be checked ({ex.Code})", null);
            }
        }

        _last[pid] = (last.Original, _time.GetTimestamp());
        if (last.Original is { } original)
        {
            _last.TryRemove(pid, out _); // asked again next time: the user may switch to a copy
            throw Refusal(what, pid, $"the active model there is '{original}', not a sandbox copy", original);
        }
    }

    private void EnsureNoOriginalInOwn(int pid, bool modal, string what, CancellationToken cancellationToken)
    {
        if (modal || !_actions.IsRevit(pid) || (_silent.TryGetValue(pid, out var at) && _time.GetElapsedTime(at) < SilentInOwn))
        {
            return;
        }

        string? path;
        try
        {
            var info = _ask(pid, cancellationToken).GetAwaiter().GetResult();
            path = Text(info, "path") ?? Text(info, "opened_from");
        }
        catch (GatewayException)
        {
            _silent[pid] = _time.GetTimestamp(); // no Bridge, no document, or busy with a command: the save guard is there
            return;
        }

        if (path is null || _policy.IsInSandbox(path, _paths))
        {
            return;
        }

        throw new GatewayException(
            GatewayErrorCodes.SandboxViolation,
            $"{what} refused: the active model in Revit pid {pid} is '{path}', not a sandbox copy. Only copies may be edited. Open your copy with doc_open (that makes it the active one), then retry.",
            new { pid, path });
    }

    /// <summary>A posted command was checked against the active model just now; it may open a dialog, behind which Revit cannot be asked.</summary>
    public void NoteCopy(int pid) => _last[pid] = (null, _time.GetTimestamp());

    /// <summary>Null for a sandbox copy; else the path or the title of the model.</summary>
    private string? OriginalOf(JsonElement info)
    {
        var file = Text(info, "path") ?? Text(info, "opened_from");
        return file is not null && _policy.IsInSandbox(file, _paths) ? null : file ?? Text(info, "title") ?? "(untitled)";
    }

    private static GatewayException Refusal(string what, int pid, string why, string? path) =>
        new(GatewayErrorCodes.SandboxViolation,
            $"{what} refused: Revit pid {pid} was started by the user, and {why}. Only copies may be edited, also with \"Let AI act\". " +
            "Copy the model with sandbox_copy_model and open the copy with doc_open; reading the original is allowed.",
            new { pid, path });

    private static string? Text(JsonElement obj, string name) =>
        obj.ValueKind == JsonValueKind.Object && obj.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.String && !string.IsNullOrWhiteSpace(v.GetString()) ? v.GetString() : null;
}
