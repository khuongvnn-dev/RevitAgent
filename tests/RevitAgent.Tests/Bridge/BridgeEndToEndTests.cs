using System.IO;
using System.Diagnostics;
using System.Text.Json;
using RevitAgent.Contracts.Protocol;
using RevitAgent.Core.Tools;

namespace RevitAgent.Tests.Bridge;

/// <summary>
/// Host BridgeClient ↔ the real Bridge pipe server core (the code linked into the add-in) over a real
/// named pipe, with a fake executor standing in for Revit's UI thread.
/// </summary>
public class BridgeEndToEndTests
{
    private static JsonElement Args(object o) => JsonSerializer.SerializeToElement(o);

    [Fact]
    public async Task Call_RoundTripsArgsAndResult_OnTheRevitThread()
    {
        using var h = new BridgeHarness();
        var result = await h.Client.CallAsync(BridgeHarness.Pid, "echo", Args(new { category = "OST_Levels", limit = 5, names = new[] { "a", "é" } }), TimeSpan.FromSeconds(10), CancellationToken.None);
        Assert.Equal("OST_Levels", result.GetProperty("echo").GetProperty("category").GetString());
        Assert.Equal(5, result.GetProperty("echo").GetProperty("limit").GetInt32());
        Assert.Equal("é", result.GetProperty("echo").GetProperty("names")[1].GetString());
        Assert.Equal("fake-revit-ui", result.GetProperty("thread").GetString());
        Assert.Contains(h.StateChanges, s => s == (BridgeHarness.Pid, true));
    }

    [Fact]
    public async Task SequentialCalls_NeverSeeStaleBusy()
    {
        using var h = new BridgeHarness();
        for (var i = 0; i < 25; i++)
        {
            var r = await h.Client.CallAsync(BridgeHarness.Pid, "echo", Args(new { i }), TimeSpan.FromSeconds(10), CancellationToken.None);
            Assert.Equal(i, r.GetProperty("echo").GetProperty("i").GetInt32());
        }
    }

    [Fact]
    public async Task ConcurrentRevitCall_GetsBusyAfterTheQueueWait_ImmediateToolsStillAnswer()
    {
        using var h = new BridgeHarness(queueWait: TimeSpan.FromMilliseconds(300));
        var slow = h.Client.CallAsync(BridgeHarness.Pid, "slow", null, TimeSpan.FromSeconds(20), CancellationToken.None);
        await WaitUntil(() => h.Server.BusyTool == "slow");

        var sw = Stopwatch.StartNew();
        var busy = await Assert.ThrowsAsync<GatewayException>(() =>
            h.Client.CallAsync(BridgeHarness.Pid, "echo", null, TimeSpan.FromSeconds(20), CancellationToken.None));
        sw.Stop();
        Assert.Equal(GatewayErrorCodes.Busy, busy.Code);
        Assert.Contains("slow", busy.Message);
        Assert.True(sw.Elapsed < TimeSpan.FromSeconds(3), $"BUSY took {sw.Elapsed}");

        var ping = await h.Client.CallAsync(BridgeHarness.Pid, "ping", null, TimeSpan.FromSeconds(5), CancellationToken.None);
        Assert.Equal("slow", ping.GetProperty("busy_tool").GetString());

        h.Executor.SlowGate.Set();
        var done = await slow;
        Assert.Equal("done", done.GetProperty("slow").GetString());
        var after = await h.Client.CallAsync(BridgeHarness.Pid, "echo", null, TimeSpan.FromSeconds(10), CancellationToken.None);
        Assert.Equal(JsonValueKind.Object, after.ValueKind);
    }

    [Fact]
    public async Task CallThatWaitsForRevit_IsInFlight_ButDoesNotRun()
    {
        using var h = new BridgeHarness();
        h.Ui.Pause(); // the user is busy in his own Revit: a save reminder that opens now is his
        var slow = h.Client.CallAsync(BridgeHarness.Pid, "slow", null, TimeSpan.FromSeconds(20), CancellationToken.None);
        await WaitUntil(() => !h.Executor.Scheduled.IsEmpty);
        Assert.Equal("slow", h.Server.BusyTool);
        Assert.Null(h.Server.RunningTool);

        h.Ui.Resume();
        await WaitUntil(() => h.Server.RunningTool == "slow");
        h.Executor.SlowGate.Set();
        await slow;
        Assert.Null(h.Server.RunningTool);
    }

    [Fact]
    public async Task Timeout_WhenRevitNeverStartsTheCall_CancelsItAndFreesTheBridge()
    {
        using var h = new BridgeHarness(margin: TimeSpan.FromSeconds(1));
        h.Ui.Pause(); // e.g. a modal dialog: ExternalEvents are not processed
        var ex = await Assert.ThrowsAsync<GatewayException>(() =>
            h.Client.CallAsync(BridgeHarness.Pid, "echo", null, TimeSpan.FromSeconds(3), CancellationToken.None));
        Assert.Equal(GatewayErrorCodes.Timeout, ex.Code);
        Assert.Contains("did NOT run", ex.Message);
        Assert.Null(h.Server.BusyTool);

        h.Ui.Resume();
        var ok = await h.Client.CallAsync(BridgeHarness.Pid, "echo", Args(new { again = true }), TimeSpan.FromSeconds(10), CancellationToken.None);
        Assert.True(ok.GetProperty("echo").GetProperty("again").GetBoolean());
        Assert.True(h.Executor.Scheduled.First().Completion.IsCanceled); // the timed-out item never ran
    }

    [Fact]
    public async Task ADialogThatStaysOpen_GivesTheWaitingCallBack_AndItNeverRuns()
    {
        using var h = new BridgeHarness();
        h.Server.ModalGrace = TimeSpan.FromMilliseconds(600);
        h.Server.ModalDialog = () => (1, "Project Units");
        h.Ui.Pause();
        var sw = System.Diagnostics.Stopwatch.StartNew();
        var ex = await Assert.ThrowsAsync<GatewayException>(() =>
            h.Client.CallAsync(BridgeHarness.Pid, "echo", null, TimeSpan.FromSeconds(60), CancellationToken.None));
        Assert.Equal(GatewayErrorCodes.ModalBlocked, ex.Code);
        Assert.Contains("'Project Units'", ex.Message);
        Assert.Contains("did NOT run", ex.Message);
        Assert.InRange(sw.Elapsed.TotalSeconds, 0.6, 20);
        var details = Assert.IsType<JsonElement>(ex.Details);
        Assert.False(details.GetProperty("started").GetBoolean());
        Assert.Equal("Project Units", details.GetProperty("dialog").GetString());
        Assert.Null(h.Server.BusyTool);

        h.Server.ModalDialog = () => null;
        h.Ui.Resume();
        var ok = await h.Client.CallAsync(BridgeHarness.Pid, "echo", Args(new { again = true }), TimeSpan.FromSeconds(10), CancellationToken.None);
        Assert.True(ok.GetProperty("echo").GetProperty("again").GetBoolean());
        Assert.True(h.Executor.Scheduled.First().Completion.IsCanceled);
    }

    [Fact]
    public async Task ADialogThatClosesInTime_DoesNotStopTheCall()
    {
        using var h = new BridgeHarness();
        var looks = 0;
        h.Server.ModalGrace = TimeSpan.FromSeconds(30);
        h.Server.ModalDialog = () =>
        {
            if (Interlocked.Increment(ref looks) == 2)
            {
                h.Ui.Resume(); // the owner closed it
            }

            return Volatile.Read(ref looks) <= 2 ? (1, "Options") : null;
        };
        h.Ui.Pause();
        var ok = await h.Client.CallAsync(BridgeHarness.Pid, "echo", Args(new { n = 1 }), TimeSpan.FromSeconds(30), CancellationToken.None);
        Assert.Equal(1, ok.GetProperty("echo").GetProperty("n").GetInt32());
    }

    [Fact]
    public async Task TheGraceStartsAgain_WhenTheDialogWasGoneForAMoment()
    {
        using var h = new BridgeHarness(margin: TimeSpan.FromSeconds(1));
        var looks = 0;
        h.Server.ModalGrace = TimeSpan.FromMilliseconds(900);
        h.Server.ModalDialog = () => Interlocked.Increment(ref looks) % 2 == 0 ? null : (1, "Flicker"); // never two looks in a row
        h.Ui.Pause();
        var ex = await Assert.ThrowsAsync<GatewayException>(() =>
            h.Client.CallAsync(BridgeHarness.Pid, "echo", null, TimeSpan.FromSeconds(4), CancellationToken.None));
        Assert.Equal(GatewayErrorCodes.Timeout, ex.Code);
        h.Ui.Resume();
    }

    [Theory]
    [InlineData(true, GatewayErrorCodes.Timeout)] // an add-in shows one short message after the other
    [InlineData(false, GatewayErrorCodes.ModalBlocked)] // one window with a counter in its title
    public async Task TheGraceStartsAgain_ForAnotherWindow_NotForAnotherTitle(bool anotherWindow, string code)
    {
        using var h = new BridgeHarness(margin: TimeSpan.FromSeconds(1));
        var looks = 0;
        h.Server.ModalGrace = TimeSpan.FromMilliseconds(900);
        h.Server.ModalDialog = () =>
        {
            var look = Interlocked.Increment(ref looks);
            return (anotherWindow ? look : 1, "Dialog " + look);
        };
        h.Ui.Pause();
        var ex = await Assert.ThrowsAsync<GatewayException>(() =>
            h.Client.CallAsync(BridgeHarness.Pid, "echo", null, TimeSpan.FromSeconds(5), CancellationToken.None));
        Assert.Equal(code, ex.Code);
        h.Ui.Resume();
    }

    [Fact]
    public async Task NobodyLooksForADialog_AfterTheCallHasTimedOut()
    {
        using var h = new BridgeHarness(margin: TimeSpan.FromSeconds(1));
        var looks = 0;
        h.Server.ModalDialog = () =>
        {
            Interlocked.Increment(ref looks);
            return null; // Revit works, no dialog
        };
        h.Ui.Pause();
        for (var i = 0; i < 2; i++)
        {
            var ex = await Assert.ThrowsAsync<GatewayException>(() =>
                h.Client.CallAsync(BridgeHarness.Pid, "echo", null, TimeSpan.FromSeconds(2.5), CancellationToken.None));
            Assert.Equal(GatewayErrorCodes.Timeout, ex.Code);
        }

        var before = Volatile.Read(ref looks);
        Assert.True(before > 0);
        await Task.Delay(1600); // three more looks for every call that still waits
        Assert.Equal(before, Volatile.Read(ref looks));
        h.Ui.Resume();
    }

    [Fact]
    public async Task ACallThatHasStarted_IsNotGivenBackForItsOwnDialog()
    {
        using var h = new BridgeHarness();
        h.Server.ModalGrace = TimeSpan.FromMilliseconds(300);
        h.Server.ModalDialog = () => (1, "Opening the model");
        var slow = h.Client.CallAsync(BridgeHarness.Pid, "slow", null, TimeSpan.FromSeconds(30), CancellationToken.None);
        await WaitUntil(() => h.Server.RunningTool == "slow");
        await Task.Delay(1500);
        Assert.False(slow.IsCompleted);
        h.Executor.SlowGate.Set();
        Assert.Equal("done", (await slow).GetProperty("slow").GetString());
    }

    [Fact]
    public async Task ALookThatFails_LeavesTheCallToItsTimeout()
    {
        using var h = new BridgeHarness(margin: TimeSpan.FromSeconds(1));
        h.Server.ModalGrace = TimeSpan.FromMilliseconds(300);
        h.Server.ModalDialog = () => throw new InvalidOperationException("no window");
        h.Ui.Pause();
        var ex = await Assert.ThrowsAsync<GatewayException>(() =>
            h.Client.CallAsync(BridgeHarness.Pid, "echo", null, TimeSpan.FromSeconds(3), CancellationToken.None));
        Assert.Equal(GatewayErrorCodes.Timeout, ex.Code);
        h.Ui.Resume();
    }

    [Fact]
    public async Task Timeout_WhenTheCallIsStillRunning_SaysSoAndKeepsBusyUntilItEnds()
    {
        using var h = new BridgeHarness(margin: TimeSpan.FromSeconds(1));
        var ex = await Assert.ThrowsAsync<GatewayException>(() =>
            h.Client.CallAsync(BridgeHarness.Pid, "slow", null, TimeSpan.FromSeconds(3), CancellationToken.None));
        Assert.Equal(GatewayErrorCodes.Timeout, ex.Code);
        Assert.Contains("may still be running", ex.Message);

        var busy = await Assert.ThrowsAsync<GatewayException>(() =>
            h.Client.CallAsync(BridgeHarness.Pid, "echo", null, TimeSpan.FromSeconds(5), CancellationToken.None));
        Assert.Equal(GatewayErrorCodes.Busy, busy.Code);

        h.Executor.SlowGate.Set();
        await WaitUntil(() => h.Server.BusyTool is null);
        await h.Client.CallAsync(BridgeHarness.Pid, "echo", null, TimeSpan.FromSeconds(10), CancellationToken.None);
    }

    [Fact]
    public async Task CallAfterACancelledOne_WaitsUntilRevitHasFinishedIt()
    {
        // A stopped scenario run closes its model copy right after it has cancelled the step Revit still works on.
        using var h = new BridgeHarness();
        using var client = new CancellationTokenSource();
        var slow = h.Client.CallAsync(BridgeHarness.Pid, "slow", null, TimeSpan.FromSeconds(600), client.Token);
        await WaitUntil(() => h.Server.BusyTool == "slow");
        client.Cancel();
        var ex = await Assert.ThrowsAsync<GatewayException>(() => slow);
        Assert.Equal(GatewayErrorCodes.Timeout, ex.Code);
        Assert.Contains("may still be running", ex.Message);
        Assert.DoesNotContain("600", ex.Message); // it did not wait that long

        var next = h.Client.CallAsync(BridgeHarness.Pid, "echo", null, TimeSpan.FromSeconds(20), CancellationToken.None);
        await WaitUntil(() => h.Server.RequestCount >= 3); // "slow", "echo" (BUSY), "echo" again
        h.Executor.SlowGate.Set();

        Assert.True((await next).TryGetProperty("echo", out _));
    }

    [Fact]
    public async Task Errors_AreMappedWithCodesAndDetails_WithoutLeakingInternals()
    {
        using var h = new BridgeHarness();
        var nf = await Assert.ThrowsAsync<GatewayException>(() => h.Client.CallAsync(BridgeHarness.Pid, "fail", null, TimeSpan.FromSeconds(10), CancellationToken.None));
        Assert.Equal(GatewayErrorCodes.NotFound, nf.Code);
        Assert.Equal("No such element 42.", nf.Message);
        Assert.Equal(42, ((JsonElement)nf.Details!).GetProperty("id").GetInt32());

        var boom = await Assert.ThrowsAsync<GatewayException>(() => h.Client.CallAsync(BridgeHarness.Pid, "boom", null, TimeSpan.FromSeconds(10), CancellationToken.None));
        Assert.Equal(GatewayErrorCodes.Internal, boom.Code);
        Assert.DoesNotContain("secret", boom.Message);
        Assert.DoesNotContain("stack", boom.Message);

        var unknown = await Assert.ThrowsAsync<GatewayException>(() => h.Client.CallAsync(BridgeHarness.Pid, "no_such_tool", null, TimeSpan.FromSeconds(10), CancellationToken.None));
        Assert.Equal(GatewayErrorCodes.NotFound, unknown.Code);
        Assert.Contains("bridge_install", unknown.Message);

        // The Bridge stays healthy after errors.
        await h.Client.CallAsync(BridgeHarness.Pid, "echo", null, TimeSpan.FromSeconds(10), CancellationToken.None);
    }

    [Fact]
    public async Task OversizedResult_BecomesAnErrorResponse_AndTheConnectionSurvives()
    {
        using var h = new BridgeHarness();
        var ex = await Assert.ThrowsAsync<GatewayException>(() => h.Client.CallAsync(BridgeHarness.Pid, "big", null, TimeSpan.FromSeconds(30), CancellationToken.None));
        Assert.Equal(GatewayErrorCodes.ValidationFailed, ex.Code);
        Assert.Contains("result too large", ex.Message);
        Assert.Contains("32 MB", ex.Message);

        var after = await h.Client.CallAsync(BridgeHarness.Pid, "echo", null, TimeSpan.FromSeconds(10), CancellationToken.None);
        Assert.True(after.TryGetProperty("echo", out _));
    }

    [Fact]
    public async Task ServerCore_HandlesMalformedRequests()
    {
        using var h = new BridgeHarness();
        using var bad = JsonDocument.Parse(await h.Server.HandleRequestAsync("not json"));
        Assert.False(bad.RootElement.GetProperty("ok").GetBoolean());
        Assert.Equal(GatewayErrorCodes.ValidationFailed, bad.RootElement.GetProperty("error").GetProperty("code").GetString());

        using var noTool = JsonDocument.Parse(await h.Server.HandleRequestAsync("{\"id\":\"x1\"}"));
        Assert.Equal("x1", noTool.RootElement.GetProperty("id").GetString());
        Assert.Equal(GatewayErrorCodes.ValidationFailed, noTool.RootElement.GetProperty("error").GetProperty("code").GetString());

        using var badArgs = JsonDocument.Parse(await h.Server.HandleRequestAsync("{\"id\":\"x2\",\"tool\":\"echo\",\"args\":[1]}"));
        Assert.Equal(GatewayErrorCodes.ValidationFailed, badArgs.RootElement.GetProperty("error").GetProperty("code").GetString());

        using var ok = JsonDocument.Parse(await h.Server.HandleRequestAsync("{\"id\":\"x3\",\"tool\":\"ping\"}"));
        Assert.True(ok.RootElement.GetProperty("ok").GetBoolean());
        Assert.True(ok.RootElement.GetProperty("result").GetProperty("pong").GetBoolean());
    }

    [Fact]
    public async Task StoppedServer_IsReportedAsBridgeNotLoaded()
    {
        var h = new BridgeHarness();
        await h.Client.CallAsync(BridgeHarness.Pid, "ping", null, TimeSpan.FromSeconds(5), CancellationToken.None);
        h.Dispose();
        await WaitUntil(() => !h.Client.IsPipePresent(BridgeHarness.Pid));
        var ex = await Assert.ThrowsAsync<GatewayException>(() => h.Client.CallAsync(BridgeHarness.Pid, "ping", null, TimeSpan.FromSeconds(5), CancellationToken.None));
        Assert.Equal(GatewayErrorCodes.DependencyFailed, ex.Code);
        Assert.Contains($"RevitAgent Bridge is not loaded in Revit pid {BridgeHarness.Pid}. Install it with bridge_install and restart that Revit.", ex.Message);
        Assert.Contains(h.StateChanges, s => s == (BridgeHarness.Pid, false));
    }

    private static async Task WaitUntil(Func<bool> condition, int timeoutMs = 5000)
    {
        var sw = Stopwatch.StartNew();
        while (!condition())
        {
            if (sw.ElapsedMilliseconds > timeoutMs)
            {
                throw new TimeoutException("Condition not reached.");
            }

            await Task.Delay(20);
        }
    }
}
