namespace RevitAgent.Host.Services;

using System;
using System.Collections.Concurrent;
using System.Linq;
using System.Text.Json;
using RevitAgent.Core.Tools;
using RevitAgent.Host.ViewModels;

/// <summary>What the AI is doing right now: the calls in progress and the last one per Revit. Thread-safe.</summary>
public sealed class ActivityTracker : IToolCallObserver
{
    /// <summary>An AI thinks between two calls; it still counts as working for this long after the last one.</summary>
    public static readonly TimeSpan StillWorking = TimeSpan.FromSeconds(20);

    public const string AskOwnerTool = "human_ask";

    private sealed record Call(string Tool, int? Pid);

    private readonly ConcurrentDictionary<string, Call> _running = new();
    private readonly ConcurrentDictionary<int, (string Tool, DateTimeOffset At)> _lastByPid = new();
    private readonly Func<DateTimeOffset> _now;
    private volatile string? _lastTool;
    private volatile string? _scenarioTool;
    private long _lastTicks;

    public ActivityTracker()
        : this(null)
    {
    }

    internal ActivityTracker(Func<DateTimeOffset>? now) => _now = now ?? (() => DateTimeOffset.UtcNow);

    /// <summary>An AI is waiting for the owner's answer on Telegram.</summary>
    public bool IsAskingOwner => _running.Values.Any(c => c.Tool == AskOwnerTool);

    /// <summary>A call is in progress, or ended a moment ago.</summary>
    public bool IsWorking => _running.Values.Any(c => c.Tool != AskOwnerTool) || _now().UtcTicks - Interlocked.Read(ref _lastTicks) < StillWorking.Ticks;

    /// <summary>The last tool used on that Revit; a call without a pid counts for every Revit.</summary>
    public string? LastTool(int pid) => _lastByPid.TryGetValue(pid, out var last) ? last.Tool : _lastTool;

    /// <summary>The step a running scenario is at (the tool of its last call).</summary>
    public string? ScenarioTool => _scenarioTool;

    /// <summary>A new run begins: its first step is not known yet.</summary>
    public void ForgetScenario() => _scenarioTool = null;

    public void OnStarted(ToolCall call, IGatewayTool tool)
    {
        if (call.SessionId.Contains("/scenario", StringComparison.OrdinalIgnoreCase))
        {
            _scenarioTool = call.Name;
        }

        if (IsAi(call))
        {
            _running[call.CallId] = new Call(call.Name, Pid(call));
        }
    }

    public void OnCompleted(ToolCall call, IGatewayTool tool, ToolResult result, TimeSpan duration)
    {
        if (!IsAi(call))
        {
            return;
        }

        _running.TryRemove(call.CallId, out _);
        Interlocked.Exchange(ref _lastTicks, _now().UtcTicks);
        if (Pid(call) is int pid)
        {
            _lastByPid[pid] = (call.Name, _now());
        }
        else
        {
            _lastTool = call.Name;
        }
    }

    /// <summary>The Revit a call names. What an AI sends may be anything; the tool answers for a wrong value, not the tracker.</summary>
    private static int? Pid(ToolCall call) =>
        call.Arguments is { ValueKind: JsonValueKind.Object } args && args.TryGetProperty("pid", out var pid) && pid.ValueKind == JsonValueKind.Number && pid.TryGetInt32(out var number) ? number : null;

    private static bool IsAi(ToolCall call) => call.SessionId != DashboardViewModel.SessionId;
}
