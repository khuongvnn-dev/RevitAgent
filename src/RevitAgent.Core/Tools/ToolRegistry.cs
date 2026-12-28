using System.Diagnostics;
using System.Text.Json;
using System.Text.RegularExpressions;
using RevitAgent.Contracts.Protocol;
using RevitAgent.Core.Audit;
using RevitAgent.Core.Policy;

namespace RevitAgent.Core.Tools;

/// <summary>
/// Observes completed tool calls (e.g. the scenario recorder). Registered in DI like tools:
/// any public class implementing it in a gateway assembly is picked up automatically.
/// </summary>
public interface IToolCallObserver
{
    /// <summary>The call passed the policy and permission checks and is about to run. Must be cheap and must not throw.</summary>
    void OnStarted(ToolCall call, IGatewayTool tool)
    {
    }

    void OnCompleted(ToolCall call, IGatewayTool tool, ToolResult result, TimeSpan duration);
}

/// <summary>
/// The single entry point for running tools: policy check → argument check → timeout → execute → error mapping →
/// audit → observers. Used by the MCP server and the scenario runner.
/// </summary>
public sealed class ToolRegistry
{
    private static readonly Regex NamePattern = new("^[a-z][a-z0-9_]{2,63}$", RegexOptions.Compiled);

    private readonly Dictionary<string, IGatewayTool> _tools;
    private readonly GatewayPolicy _policy;
    private readonly ActionGuard _guard;
    private readonly AuditLog _audit;
    private readonly IReadOnlyList<IToolCallObserver> _observers;
    private readonly AgentPaths? _paths;

    public ToolRegistry(IEnumerable<IGatewayTool> tools, GatewayPolicy policy, ActionGuard guard, AuditLog audit, IEnumerable<IToolCallObserver> observers, AgentPaths? paths = null)
    {
        _paths = paths;
        _policy = policy;
        _guard = guard;
        _audit = audit;
        _observers = observers.ToArray();
        _tools = new Dictionary<string, IGatewayTool>(StringComparer.Ordinal);
        foreach (var tool in tools)
        {
            if (!NamePattern.IsMatch(tool.Name))
            {
                throw new InvalidOperationException($"Tool name '{tool.Name}' ({tool.GetType().FullName}) must match {NamePattern}.");
            }

            if (!_tools.TryAdd(tool.Name, tool))
            {
                throw new InvalidOperationException(
                    $"Duplicate tool name '{tool.Name}': {_tools[tool.Name].GetType().FullName} and {tool.GetType().FullName}.");
            }
        }
    }

    /// <summary>How long a cancelled call waits for its tool to stop and clean up; after that it answers without it.</summary>
    public TimeSpan CancelGrace { get; init; } = TimeSpan.FromSeconds(2);

    public IReadOnlyCollection<IGatewayTool> Tools => _tools.Values;

    public bool TryGet(string name, out IGatewayTool tool) => _tools.TryGetValue(name, out tool!);

    public Task<ToolResult> InvokeAsync(string name, System.Text.Json.JsonElement? arguments, string sessionId, CancellationToken cancellationToken) =>
        InvokeAsync(new ToolCall(name, arguments, sessionId), cancellationToken);

    public async Task<ToolResult> InvokeAsync(ToolCall call, CancellationToken cancellationToken)
    {
        var sw = Stopwatch.StartNew();
        var level = _policy.Level; // when the call began: level Auto may end while it runs
        if (!_tools.TryGetValue(call.Name, out var tool))
        {
            var unknown = ToolResult.Error(GatewayException.NotFound(
                $"Unknown tool '{call.Name}'. Call tools/list (or gateway_get_info) to see available tools."));
            Audit(call, null, unknown, sw.Elapsed, level);
            return unknown;
        }

        ToolResult result;
        var grantUsed = false;
        var budget = tool.Timeout;
        Task<ToolResult>? work = null;
        try
        {
            _policy.EnsureAllowed(tool);
            ArgumentCheck.Ensure(tool, call);
            cancellationToken.ThrowIfCancellationRequested();
            grantUsed = _guard.Check(tool, call);
            budget = tool.TimeoutFor(call);
            var toolCts = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
            toolCts.CancelAfter(budget);
            Notify(o => o.OnStarted(call, tool));
            try
            {
                using (Sandbox.EvidenceService.Enter(call))
                {
                    work = tool.ExecuteAsync(call, toolCts.Token);
                }
            }
            finally
            {
                // Lives as long as the tool, not as this method: disposing it earlier would drop the client's cancel and the time limit.
                _ = ((Task?)work ?? Task.CompletedTask).ContinueWith(_ => toolCts.Dispose(), CancellationToken.None, TaskContinuationOptions.ExecuteSynchronously, TaskScheduler.Default);
            }

            try
            {
                result = await work.WaitAsync(budget + TimeSpan.FromSeconds(2), cancellationToken).ConfigureAwait(false);
            }
            catch (TimeoutException)
            {
                ObserveLate(work, call);
                throw new GatewayException(
                    GatewayErrorCodes.Timeout,
                    $"Tool '{call.Name}' did not finish within {budget.TotalSeconds:0}s. It may still be running in Revit — check Revit with revit_list_instances / revit_list_dialogs before retrying.");
            }
            catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
            {
                // The tool's own token fires with this one. What a tool that stops reports counts; one that does not listen is not waited for.
                if (await Task.WhenAny(work, Task.Delay(CancelGrace, CancellationToken.None)).ConfigureAwait(false) != work)
                {
                    ObserveLate(work, call);
                    throw new GatewayException(
                        GatewayErrorCodes.Timeout,
                        $"Call to '{call.Name}' was cancelled by the client, but the tool has not stopped yet. It may still be running in Revit — check Revit with revit_list_instances / revit_list_dialogs before retrying.");
                }

                result = await work.ConfigureAwait(false);
            }
        }
        catch (GatewayException gex)
        {
            result = ToolResult.Error(gex);
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            result = ToolResult.Error(new GatewayException(GatewayErrorCodes.Timeout, $"Call to '{call.Name}' was cancelled by the client."));
        }
        catch (OperationCanceledException)
        {
            result = ToolResult.Error(new GatewayException(
                GatewayErrorCodes.Timeout,
                $"Tool '{call.Name}' exceeded its {budget.TotalSeconds:0}s budget. It may still be running in Revit — check state before retrying."));
        }
        catch (Exception ex)
        {
            _audit.Diagnostic($"Tool {call.Name} (call {call.CallId}) failed", ex);
            var missing = ex is IOException or UnauthorizedAccessException && _paths is not null ? RunStore.DataFolderChoice.Unavailable(_paths) : null;
            result = ToolResult.Error(missing ?? new GatewayException(
                GatewayErrorCodes.Internal,
                $"Tool '{call.Name}' failed unexpectedly ({ex.GetType().Name}). Details are in the gateway log (call id {call.CallId})."));
        }

        sw.Stop();
        Audit(call, tool, result, sw.Elapsed, level, grantUsed);
        Notify(o => o.OnCompleted(call, tool, result, sw.Elapsed));
        return result;
    }

    private void Notify(Action<IToolCallObserver> tell)
    {
        foreach (var observer in _observers)
        {
            try
            {
                tell(observer);
            }
            catch (Exception ex)
            {
                _audit.Diagnostic($"Observer {observer.GetType().Name} failed", ex);
            }
        }
    }

    private void ObserveLate(Task<ToolResult> work, ToolCall call) =>
        work.ContinueWith(
            t => _audit.Diagnostic($"Tool {call.Name} (call {call.CallId}) finished after its call had ended: {t.Status}", t.Exception),
            TaskScheduler.Default);

    private void Audit(ToolCall call, IGatewayTool? tool, ToolResult result, TimeSpan elapsed, SafetyLevel level, bool grantUsed = false) =>
        _audit.Record(new AuditEntry(
            DateTimeOffset.Now,
            call.CallId,
            call.SessionId,
            call.Name,
            tool?.Permission.ToString() ?? UnknownPermission,
            AuditLog.SummarizeArgs(call.Arguments),
            !result.IsError,
            result.ErrorCode,
            (long)elapsed.TotalMilliseconds,
            Note: Reason(result),
            GrantUsed: grantUsed,
            Level: level == SafetyLevel.Auto ? "auto" : null));

    /// <summary>The permission in the audit log when there is no such tool.</summary>
    public const string UnknownPermission = "unknown";

    private const int MaxReasonChars = 500;

    /// <summary>Why the call failed, as its client was told; null when it did not.</summary>
    private static string? Reason(ToolResult result) =>
        result is { IsError: true, Structured: { ValueKind: JsonValueKind.Object } error } && error.TryGetProperty("message", out var message) && message.GetString() is { } text
            ? text.Length <= MaxReasonChars ? text : text[..MaxReasonChars] + "…"
            : null;
}
