using System.Collections.Concurrent;
using System.IO;
using System.IO.Pipes;
using System.Text.Json;
using Microsoft.Extensions.DependencyInjection;
using RevitAgent.Contracts.Bridge;
using RevitAgent.Contracts.Bridge.Wire;
using RevitAgent.Contracts.Protocol;
using RevitAgent.Core;
using RevitAgent.Core.Bridge;
using RevitAgent.Core.Policy;
using RevitAgent.Core.Tools;

namespace RevitAgent.Tests.Bridge;

/// <summary>
/// A call can wait in Revit for minutes, behind a command of the user or Revit's own calculation. A right that the owner takes back meanwhile must
/// not be used any more (ADR-007, decision 6).
/// </summary>
public class RightsWhileWaitingTests
{
    private static readonly TimeSpan Soon = TimeSpan.FromSeconds(10);

    private bool _taken;

    private void StillAllowed()
    {
        if (Volatile.Read(ref _taken))
        {
            throw GatewayException.Denied("Taken back.");
        }
    }

    private Task<JsonElement> Call(BridgeHarness h, string tool, CancellationToken token = default) =>
        h.Client.CallAsync(BridgeHarness.Pid, tool, null, TimeSpan.FromSeconds(300), token, StillAllowed);

    private static void Until(Func<bool> what) => Assert.True(SpinWait.SpinUntil(what, Soon));

    [Fact]
    public async Task ACallThatRevitHasNotBegun_DoesNotRun()
    {
        using var h = new BridgeHarness();
        h.Ui.Pause();
        var call = Call(h, "echo");
        Until(() => h.Server.BusyTool == "echo");
        await Task.Delay(600);
        Assert.False(call.IsCompleted); // the right is there: it goes on waiting

        Volatile.Write(ref _taken, true);
        var ex = await Assert.ThrowsAsync<GatewayException>(() => call.WaitAsync(Soon));
        Assert.Equal(GatewayErrorCodes.PermissionDenied, ex.Code);
        Assert.Equal("Taken back. 'echo' waited in Revit and did NOT run.", ex.Message);
        h.Ui.Resume();
        Assert.True(h.Executor.Scheduled.Single().Completion.IsCanceled);
        Until(() => h.Server.BusyTool is null);
    }

    [Fact]
    public async Task ACallThatRevitHasBegun_GivesItsResult()
    {
        using var h = new BridgeHarness();
        var call = Call(h, "slow");
        Until(() => h.Server.RunningTool == "slow");
        Volatile.Write(ref _taken, true);
        await Task.Delay(800);
        Assert.False(call.IsCompleted);
        h.Executor.SlowGate.Set();
        Assert.Equal("done", (await call.WaitAsync(Soon)).GetProperty("slow").GetString());
    }

    /// <summary>Also when the gate is closed: that ends the session, and with it the call.</summary>
    [Fact]
    public async Task ACallWhoseCallerLeaves_IsTakenBackAtOnce()
    {
        using var h = new BridgeHarness();
        using var caller = new CancellationTokenSource();
        h.Ui.Pause();
        var call = Call(h, "echo", caller.Token);
        Until(() => h.Server.BusyTool == "echo");
        caller.Cancel();
        var ex = await Assert.ThrowsAsync<GatewayException>(() => call.WaitAsync(Soon));
        h.Ui.Resume(); // no moment in which it could still begin
        Assert.Equal(GatewayErrorCodes.Timeout, ex.Code);
        Assert.Contains("did NOT run", ex.Message);
        Assert.True(h.Executor.Scheduled.Single().Completion.IsCanceled);
    }

    /// <summary>
    /// A Revit that runs since before the update: its Bridge does not know the question. The call may have begun, and it runs also when nobody waits any
    /// more (the released Bridges do not look whether the caller has left). So the agent gets the real answer.
    /// </summary>
    [Fact]
    public async Task ABridgeOfAnOlderVersion_IsWaitedFor()
    {
        var r = await TakenBackWhileItWaits(cancel: """{"id":"x","ok":false,"error":{"code":"NOT_FOUND","message":"Unknown Bridge tool 'cancel'."}}""", answer: """{"id":"x","ok":true,"result":{"changed":1}}""");
        Assert.False(r.IsError, r.Structured?.GetRawText());
        Assert.Equal(1, r.Structured!.Value.GetProperty("changed").GetInt32());
    }

    /// <summary>The Bridge had not read the call yet, or its answer is on the way: that says nothing about whether it ran.</summary>
    [Fact]
    public async Task ABridgeThatDoesNotKnowTheCallRightNow_IsWaitedFor()
    {
        var r = await TakenBackWhileItWaits(cancel: """{"id":"x","ok":true,"result":{"cancelled":false,"started":false}}""", answer: """{"id":"x","ok":true,"result":{"changed":1}}""");
        Assert.False(r.IsError, r.Structured?.GetRawText());
    }

    [Fact]
    public async Task ABridgeThatSaysNothing_LeavesOpenWhetherTheCallRan()
    {
        var r = await TakenBackWhileItWaits(cancel: null, answer: null);
        Assert.Equal(GatewayErrorCodes.PermissionDenied, r.ErrorCode);
        var said = r.Structured!.Value.GetRawText();
        Assert.Contains("look at the model whether it ran", said);
        Assert.DoesNotContain("did NOT run", said);
        Assert.DoesNotContain("\"started\":false", said);
    }

    /// <summary>The owner ends level Auto while model_set_values waits in a Bridge that answers "cancel" and then the call with these texts; null: never.</summary>
    private static async Task<ToolResult> TakenBackWhileItWaits(string? cancel, string? answer)
    {
        var name = BridgeClientProtocolTests.NewPipeName();
        NamedPipeServerStream Pipe() => new(name, PipeDirection.InOut, NamedPipeServerStream.MaxAllowedServerInstances, PipeTransmissionMode.Byte, PipeOptions.Asynchronous | PipeOptions.CurrentUserOnly);
        await using var sp = BridgeGatewayToolsTests.BuildGateway(out _, name);
        var policy = sp.GetRequiredService<GatewayPolicy>();
        policy.AllowAuto(TimeSpan.FromHours(1));
        policy.EnforceSandbox = false; // no question before the call which document it is
        using var first = Pipe();
        using var second = Pipe();
        using var asked = new ManualResetEventSlim();
        _ = Task.Run(async () =>
        {
            await first.WaitForConnectionAsync();
            await WireFraming.ReadFrameAsync(first, CancellationToken.None);
            policy.BackToSafe();
            asked.Wait(Soon);
            await Task.Delay(1000); // four looks at the rights
            if (answer is not null)
            {
                await WireFraming.WriteFrameAsync(first, answer, CancellationToken.None);
            }
        });
        _ = Task.Run(async () =>
        {
            for (var pipe = second; ; pipe = Pipe())
            {
                await pipe.WaitForConnectionAsync();
                Assert.Contains("\"cancel\"", await WireFraming.ReadFrameAsync(pipe, CancellationToken.None));
                asked.Set();
                if (cancel is null)
                {
                    return;
                }

                await WireFraming.WriteFrameAsync(pipe, cancel, CancellationToken.None);
            }
        });
        var args = JsonSerializer.SerializeToElement(new { pid = 616161, changes = new[] { new { ids = new[] { 1 }, set = new { Comments = "x" } } } });
        var r = await sp.GetRequiredService<ToolRegistry>().InvokeAsync(BridgeToolNames.ModelSetValues, args, "t", CancellationToken.None).WaitAsync(Soon);
        Assert.True(asked.IsSet);
        return r;
    }

    /// <summary>The rules themselves, through the tool that an agent calls.</summary>
    [Theory]
    [InlineData("grant")]
    [InlineData("ceiling")]
    [InlineData("level")]
    [InlineData("copies only")]
    public async Task WhatTheOwnerTakesBack_StopsAChangeThatWaits(string what)
    {
        using var revit = new BusyRevit();
        var grants = new ActionGrantStore();
        await using var sp = BridgeGatewayToolsTests.BuildGateway(out var paths, revit.PipeName, configure: s => s.AddSingleton(grants));
        grants.Grant(GrantScope.All, null, null);
        var policy = sp.GetRequiredService<GatewayPolicy>();
        if (what is "level" or "copies only")
        {
            policy.AllowAuto(TimeSpan.FromHours(1));
            policy.EnforceSandbox = false;
        }

        revit.File = Path.Combine(paths.RunsDir, "r1", "house.rvt");
        var args = JsonSerializer.SerializeToElement(new { pid = 616161, changes = new[] { new { ids = new[] { 1 }, set = new { Comments = "x" } } } });
        var call = sp.GetRequiredService<ToolRegistry>().InvokeAsync(BridgeToolNames.ModelSetValues, args, "t", CancellationToken.None);
        Until(() => revit.Server.BusyTool == BridgeToolNames.ModelSetValues);
        switch (what)
        {
            case "grant": grants.RevokeAll(); break;
            case "ceiling": policy.MaxPermission = ToolPermission.Read; break;
            case "level": policy.BackToSafe(); break;
            default: policy.EnforceSandbox = true; break;
        }

        var r = await call.WaitAsync(Soon);
        Assert.Equal(GatewayErrorCodes.PermissionDenied, r.ErrorCode);
        Assert.Contains("did NOT run", r.Structured!.Value.GetRawText());
        revit.Ui.Resume();
        await Task.Delay(100);
        Assert.DoesNotContain(BridgeToolNames.ModelSetValues, revit.Ran);
    }

    /// <summary>Revit answers which document is open, then its user starts a command.</summary>
    internal sealed class BusyRevit : IBridgeExecutor, IDisposable
    {
        public BusyRevit()
        {
            var open = new ManualResetEventSlim();
            Server = new BridgeServerCore(
                PipeName,
                () =>
                {
                    var pipe = new NamedPipeServerStream(PipeName, PipeDirection.InOut, 8, PipeTransmissionMode.Byte, PipeOptions.Asynchronous | PipeOptions.CurrentUserOnly);
                    open.Set();
                    return pipe;
                },
                this,
                new NullBridgeLog());
            Server.Start();
            open.Wait(Soon); // it opens its pipe on another thread; a call before that gets DEPENDENCY_FAILED: no Bridge in this Revit
        }

        public string PipeName { get; } = BridgeClientProtocolTests.NewPipeName();

        public BridgeServerCore Server { get; }

        public FakeRevitThread Ui { get; } = new();

        public string? File { get; set; }

        /// <summary>The user's command has begun already: Revit does not even say which document is open.</summary>
        public bool WaitsWithDocInfo { get; init; }

        /// <summary>Revit begins with the call and does not end before this is set.</summary>
        public ManualResetEventSlim? Works { get; init; }

        public ConcurrentQueue<string> Ran { get; } = new();

        public IReadOnlyCollection<string> ToolNames => BridgeToolNames.Forwarded;

        public BridgeToolKind GetKind(string tool) => BridgeToolKind.Revit;

        public object? RunImmediate(string tool, WireObject args, BridgeServerCore server) => null;

        public IBridgeWork Schedule(string tool, WireObject args, TimeSpan timeout)
        {
            if (WaitsWithDocInfo || (tool != BridgeToolNames.DocInfo && Works is null))
            {
                Ui.Pause();
            }

            var work = new FakeWork(() =>
            {
                Ran.Enqueue(tool);
                if (tool != BridgeToolNames.DocInfo)
                {
                    Works?.Wait(Soon);
                }

                return new WireObject { { "title", "house" }, { "path", File } };
            });
            Ui.Post(work.Run);
            return work;
        }

        public BridgeToolException MapException(string tool, Exception exception) => new(GatewayErrorCodes.Internal, exception.Message);

        public void Dispose()
        {
            Server.Stop();
            Ui.Dispose();
        }
    }
}
