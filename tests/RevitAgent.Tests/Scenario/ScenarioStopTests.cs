using System.Diagnostics;
using System.IO;
using System.Text.Json;
using Microsoft.Extensions.DependencyInjection;
using RevitAgent.Contracts.Protocol;
using RevitAgent.Core.Audit;
using RevitAgent.Core.Policy;
using RevitAgent.Core.Revit;
using RevitAgent.Core.Scenario;
using RevitAgent.Core.Tools;

namespace RevitAgent.Tests.Scenarios;

/// <summary>
/// Stopping a run (dashboard, a client's cancel) or a step over its time limit ends the tool that runs at that moment before the
/// run goes on. The tool used to run on: a UI script kept clicking while the clean-up closed Revit.
/// </summary>
public class ScenarioStopTests
{
    private static readonly TimeSpan Soon = TimeSpan.FromSeconds(30); // only a broken runner takes that long
    private static readonly JsonElement NoArguments = Schema.Object().Build();

    private static string NewScenario(string stepOptions = "", string tool = "fake_save") => ScenarioHost.NewScenario("stop-test",
        ("scenario.yaml", $$"""
            name: stop-test
            revit_version: 2024
            model: input/model.rvt
            steps:
              - name: long
                tool: {{tool}}
                {{stepOptions}}
              - name: next
                tool: no_pid_tool
            checks:
              - id: C1
                title: Second step ran
                expect: 'step_ok(next)'
            """),
        ("input/model.rvt", "fake revit model bytes"));

    /// <summary>The runner of <paramref name="host"/> with <paramref name="tool"/> added to (or replacing one of) the fake tools.</summary>
    private static ScenarioRunner Runner(ScenarioHost host, RegistryRig.ScriptedTool tool, TimeSpan? grace = null)
    {
        var registry = new ToolRegistry(
            host.Registry.Tools.Where(t => t.Name != tool.Name).Append(tool),
            host.Policy,
            host.Services.GetRequiredService<ActionGuard>(),
            host.Services.GetRequiredService<AuditLog>(),
            []) { CancelGrace = grace ?? TimeSpan.FromMinutes(1) };
        return new ScenarioRunner(registry, host.Paths, host.Policy) { ProcessLivenessProbe = host.Revit.GetLiveness };
    }

    /// <summary>A tool that runs until its token stops it, then calls <paramref name="onStop"/>.</summary>
    private static RegistryRig.ScriptedTool Waiting(TaskCompletionSource started, Action onStop, string name = "fake_save") => new(async (_, ct) =>
    {
        started.SetResult();
        try
        {
            await Task.Delay(Timeout.Infinite, ct);
        }
        finally
        {
            onStop();
        }

        return null!;
    }, name == "fake_save" ? NoArguments : Schema.Object().Integer("year", "y").Build(), TimeSpan.FromMinutes(5), name);

    [Fact]
    public async Task StoppedRun_EndsTheRunningStep_ThenCleansUp()
    {
        await using var host = new ScenarioHost();
        using var stop = new CancellationTokenSource();
        var started = new TaskCompletionSource();
        int? closedBefore = null;
        var tool = Waiting(started, () => closedBefore = host.Revit.Count("revit_close"));

        var run = Runner(host, tool).RunAsync(new ScenarioRunOptions { Scenario = NewScenario(), Launch = true }, stop.Token);
        await started.Task.WaitAsync(Soon);
        await Task.Run(stop.Cancel); // a client cancels from a pool thread
        var summary = await run.WaitAsync(Soon);

        Assert.Equal(0, closedBefore);
        Assert.Equal(1, host.Revit.Count("revit_close"));
        Assert.Equal(0, host.Revit.Count("no_pid_tool"));
        Assert.Equal("ERROR", summary.Verdict);
        Assert.Contains("Run cancelled", summary.Error);
        using var info = JsonDocument.Parse(File.ReadAllText(Path.Combine(summary.RunDir, "run.json")));
        Assert.True(info.RootElement.GetProperty("stopped").GetBoolean());
        Assert.True((bool)summary.Cleanup["original_model_unchanged"]!);
    }

    [Fact]
    public async Task RunStoppedWhileRevitStarts_ClosesThatRevit()
    {
        await using var host = new ScenarioHost();
        using var stop = new CancellationTokenSource();
        var started = new TaskCompletionSource();
        var launch = Waiting(started, () => host.Revit.LaunchStarted = true, "revit_launch"); // the new process shows up while the launch ends

        var run = Runner(host, launch).RunAsync(new ScenarioRunOptions { Scenario = NewScenario(tool: "echo"), Launch = true }, stop.Token);
        await started.Task.WaitAsync(Soon);
        await Task.Run(stop.Cancel); // a client cancels from a pool thread
        await run.WaitAsync(Soon);

        Assert.Equal(FakeRevit.LaunchedPid, Assert.Single(host.Revit.Tools["revit_close"].Calls).GetProperty("pid").GetInt32());
        Assert.Equal(0, host.Revit.Count("doc_open"));
    }

    [Theory]
    [InlineData(GatewayErrorCodes.ModalBlocked, true, true)]      // Revit still asks about an add-in: it cannot close, and no model is open in it
    [InlineData(GatewayErrorCodes.Timeout, true, true)]
    [InlineData(GatewayErrorCodes.PermissionDenied, true, false)] // the policy refused: never end it after that
    [InlineData(GatewayErrorCodes.ModalBlocked, false, false)]    // not in the list of what the gateway launched
    public async Task RunStoppedWhileRevitStarts_EndsTheRevitThatCannotClose_OnlyWhenItIsItsOwn(string closeError, bool owned, bool ends)
    {
        await using var host = new ScenarioHost();
        using var helper = Process.Start(new ProcessStartInfo("cmd.exe", "/d /c \"set /p line=\"") { RedirectStandardInput = true, UseShellExecute = false, CreateNoWindow = true })!;
        try
        {
            var launched = new LaunchedProcessRegistry(host.Paths);
            if (owned)
            {
                launched.Register(helper, 2024);
            }

            host.Revit.LaunchPid = helper.Id;
            host.Revit.CloseError = closeError;
            using var stop = new CancellationTokenSource();
            var started = new TaskCompletionSource();
            var launch = Waiting(started, () => host.Revit.LaunchStarted = true, "revit_launch");

            var run = Runner(host, launch).RunAsync(new ScenarioRunOptions { Scenario = NewScenario(tool: "echo"), Launch = true }, stop.Token);
            await started.Task.WaitAsync(Soon);
            await Task.Run(stop.Cancel); // a client cancels from a pool thread
            var summary = await run.WaitAsync(Soon);

            Assert.Equal(ends, helper.WaitForExit(ends ? 30000 : 300));
            Assert.Equal(owned && !ends, launched.ReadAllEntries().Any()); // ended by the gateway: no crash for the watchdog to report
            Assert.Equal($"Revit left by the failed launch: {(ends ? "ended, it did not close" : "still running")} (pid {helper.Id})", summary.Cleanup["launch_reconcile"]);
        }
        finally
        {
            if (!helper.HasExited)
            {
                helper.Kill();
            }
        }
    }

    [Fact]
    public async Task StepOverItsTimeLimit_IsStopped_BeforeTheNextStepRuns()
    {
        await using var host = new ScenarioHost();
        int? nextBefore = null;
        var tool = Waiting(new TaskCompletionSource(), () => nextBefore = host.Revit.Count("no_pid_tool"));
        var dir = NewScenario("timeout_sec: 1\n    on_error: continue");

        var summary = await Runner(host, tool).RunAsync(new ScenarioRunOptions { Scenario = dir, Pid = FakeRevit.ExistingPid }, CancellationToken.None).WaitAsync(Soon);

        Assert.Equal(0, nextBefore);
        Assert.Equal(["FAILED", "SUCCEEDED"], summary.Steps.Select(s => s.Status));
        Assert.Equal("TIMEOUT", summary.Steps[0].ErrorCode);
    }

    [Fact]
    public async Task StepThatDoesNotStop_IsNotProbedInALoop()
    {
        await using var host = new ScenarioHost();
        using var stop = new CancellationTokenSource();
        var started = new TaskCompletionSource();
        var release = new TaskCompletionSource();
        var probes = 0;
        host.Revit.ProcessLiveness = _ =>
        {
            Interlocked.Increment(ref probes);
            return new ScenarioRunner.RevitProcessLiveness(false, null, true, "Revit");
        };
        var tool = new RegistryRig.ScriptedTool(async (_, _) =>
        {
            started.SetResult();
            await release.Task;
            return ToolResult.Json(new { ok = true });
        }, NoArguments, TimeSpan.FromMinutes(5));

        var run = Runner(host, tool, grace: TimeSpan.FromMilliseconds(200)).RunAsync(new ScenarioRunOptions { Scenario = NewScenario(), Launch = true }, stop.Token);
        await started.Task.WaitAsync(Soon);
        var before = Volatile.Read(ref probes);
        await Task.Run(stop.Cancel); // a client cancels from a pool thread
        await run.WaitAsync(Soon);

        Assert.InRange(Volatile.Read(ref probes) - before, 0, 3);
        release.SetResult();
    }
}
