using System.IO;
using System.Text.Json;
using Microsoft.Extensions.DependencyInjection;
using RevitAgent.Contracts.Protocol;
using RevitAgent.Core;
using RevitAgent.Core.Audit;
using RevitAgent.Core.Revit;
using RevitAgent.Core.Tools;
using RevitAgent.Tests.Notify;

namespace RevitAgent.Tests.Revit;

/// <summary>
/// When the watchdog asks the owner about a dialog: after 60 s in which nobody looked after it, once per window. Fake windows, fake clock.
/// What the question looks like and what an answer presses: <see cref="EscalationDialogTests"/>.
/// </summary>
public class UnattendedDialogTests
{
    private const int Pid = 9201;
    private static readonly IntPtr Box = new(0x5001);
    private static readonly IntPtr Second = new(0x5002);

    [Fact]
    public async Task OpenFor60Seconds_TheOwnerIsAskedOnce()
    {
        using var rig = new Rig(Pid);
        rig.Open(Box);
        await rig.PollAt(0);
        await rig.PollAt(55);
        Assert.Empty(rig.Readiness.Asked);

        await rig.PollAt(60);
        Assert.Equal((Pid, Box, 60d), Assert.Single(rig.Readiness.Asked));

        await rig.PollAt(65);
        await rig.PollAt(3600);
        Assert.Single(rig.Readiness.Asked);
    }

    [Fact]
    public async Task TwoDialogs_HaveTheirOwnTime()
    {
        using var rig = new Rig(Pid);
        rig.Open(Box);
        await rig.PollAt(0);
        rig.Open(Second);
        await rig.PollAt(30);
        await rig.PollAt(60);
        Assert.Equal(new[] { Box }, rig.AskedAbout);

        await rig.PollAt(90);
        Assert.Equal(new[] { Box, Second }, rig.AskedAbout);
    }

    [Fact]
    public async Task ClosedInTime_NothingIsSent_AndItsNextTimeStartsAgain()
    {
        using var rig = new Rig(Pid);
        rig.Open(Box);
        await rig.PollAt(0);
        rig.Close(Box);
        await rig.PollAt(40);
        rig.Open(Box);
        await rig.PollAt(45);
        await rig.PollAt(60);
        await rig.PollAt(100);
        Assert.Empty(rig.Readiness.Asked);

        await rig.PollAt(105);
        Assert.Single(rig.Readiness.Asked);
    }

    [Fact]
    public async Task NothingToTellYet_ADialogWithProgress_IsLookedAtAgainAfterTheSameTime()
    {
        using var rig = new Rig(Pid);
        rig.Readiness.CanAsk = false;
        rig.Open(Box);
        await rig.PollAt(0);
        await rig.PollAt(60);
        await rig.PollAt(65);
        Assert.Single(rig.Readiness.Asked);

        rig.Readiness.CanAsk = true;
        await rig.PollAt(120);
        await rig.PollAt(180);
        Assert.Equal(2, rig.Readiness.Asked.Count);
    }

    [Fact]
    public async Task OnlyADialogThatCanBeAnsweredNow_Counts()
    {
        using var rig = new Rig(Pid);
        rig.Open(new IntPtr(0x5010), BlockerKinds.Disabled);
        rig.Open(new IntPtr(0x5011), BlockerKinds.Hung);
        rig.Open(Box, BlockerKinds.ModalWindow, enabled: false); // behind the second one
        rig.Open(Second);
        await rig.PollAt(0);
        await rig.PollAt(60);
        Assert.Equal(new[] { Second }, rig.AskedAbout);

        rig.Close(Second);
        rig.Close(Box);
        rig.Open(Box, BlockerKinds.ModalWindow);
        await rig.PollAt(70);
        await rig.PollAt(125);
        Assert.Single(rig.Readiness.Asked);
        await rig.PollAt(130);
        Assert.Equal(new[] { Second, Box }, rig.AskedAbout);
    }

    [Theory]
    [InlineData(ToolPermission.Interact, Pid, true, true)]
    [InlineData(ToolPermission.Write, Pid, true, true)]
    [InlineData(ToolPermission.Interact, null, true, true)] // a click on an element or a window: the call does not say in which Revit
    [InlineData(ToolPermission.Interact, Pid + 1, true, false)]
    [InlineData(ToolPermission.Interact, Pid, false, false)] // revit_wait_ready again and again: MODAL_BLOCKED
    [InlineData(ToolPermission.Read, Pid, true, false)] // only looks at it
    public async Task AnAgentThatWorksInThisRevit_StartsTheTimeAgain(ToolPermission permission, int? pid, bool worked, bool startsAgain)
    {
        using var rig = new Rig(Pid);
        rig.Open(Box);
        await rig.PollAt(0);
        rig.Now(50);
        rig.Call("some_tool", permission, pid, worked);

        await rig.PollAt(60);
        Assert.Equal(startsAgain ? 0 : 1, rig.Readiness.Asked.Count);
        await rig.PollAt(109);
        Assert.Equal(startsAgain ? 0 : 1, rig.Readiness.Asked.Count);
        await rig.PollAt(110);
        Assert.Single(rig.Readiness.Asked);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)] // cancelled or failed
    public async Task WhileAnAgentAsksTheOwner_NoSecondQuestionIsSent(bool answered)
    {
        using var rig = new Rig(Pid);
        rig.Open(Box);
        await rig.PollAt(0);
        rig.Now(20);
        var finish = rig.Start("human_ask", ToolPermission.Interact, null);
        await rig.PollAt(60);
        await rig.PollAt(600);
        finish(answered);
        await rig.PollAt(601);
        await rig.PollAt(655);
        Assert.Empty(rig.Readiness.Asked);

        await rig.PollAt(661);
        Assert.Single(rig.Readiness.Asked);
    }

    [Theory]
    [InlineData("ui_run_script", Pid, true)]
    [InlineData("ui_wait", null, true)] // names a window, not the process
    [InlineData("ui_expect", Pid, true)]
    [InlineData("ui_run_script", Pid + 1, false)] // in another Revit
    [InlineData("doc_open", Pid, false)] // may be stuck on this very dialog
    public async Task WhileACallWorksWithTheWindows_TheyAreLookedAfter(string tool, int? pid, bool lookedAfter)
    {
        using var rig = new Rig(Pid);
        rig.Open(Box);
        await rig.PollAt(0);
        var finish = rig.Start(tool, ToolPermission.Read, pid);
        await rig.PollAt(60);
        await rig.PollAt(600);
        Assert.Equal(lookedAfter ? 0 : 1, rig.Readiness.Asked.Count);

        finish(false);
        await rig.PollAt(659);
        Assert.Equal(lookedAfter ? 0 : 1, rig.Readiness.Asked.Count);
        await rig.PollAt(660);
        Assert.Single(rig.Readiness.Asked);
    }

    [Fact]
    public async Task APersonWhoWorksInThisRevit_IsNotDisturbed_UntilHeLeaves()
    {
        using var rig = new Rig(Pid);
        rig.Open(Box);
        rig.InputIdle = TimeSpan.FromSeconds(2);
        await rig.PollAt(0);
        await rig.PollAt(300);
        Assert.Empty(rig.Readiness.Asked);

        rig.InputIdle = TimeSpan.FromSeconds(59);
        await rig.PollAt(357);
        Assert.Empty(rig.Readiness.Asked);

        rig.InputIdle = null; // another application is in front now
        await rig.PollAt(357);
        Assert.Empty(rig.Readiness.Asked);
        await rig.PollAt(358);
        Assert.Single(rig.Readiness.Asked);
    }

    [Theory]
    [InlineData("""{"dialog_after_sec":20}""", 20)]
    [InlineData("""{"hang_after_sec":300}""", 60)]
    [InlineData("""{"dialog_after_sec":"soon"}""", 60)]
    [InlineData("""{"dialog_after_sec":0}""", null)]
    [InlineData("""{"dialog_after_sec":-1}""", null)]
    [InlineData("""{"enabled":false}""", null)]
    public async Task TimeComesFromWatchdogJson(string config, int? askedAfter)
    {
        using var rig = new Rig(Pid);
        File.WriteAllText(Path.Combine(rig.Paths.ConfigDir, WatchdogOptions.FileName), config);
        rig.Open(Box);
        await rig.PollAt(0);
        await rig.PollAt((askedAfter ?? 3600) - 1);
        Assert.Empty(rig.Readiness.Asked);

        await rig.PollAt(askedAfter ?? 3600);
        Assert.Equal(askedAfter is null ? 0 : 1, rig.Readiness.Asked.Count);
    }

    [Fact]
    public async Task WhileRevitCloseCloses_OrRevitHangs_NothingIsAsked()
    {
        using var rig = new Rig(Pid);
        rig.Open(Box);
        await rig.PollAt(0);
        rig.Registry.BeginGracefulClose(Pid);
        await rig.PollAt(60);
        rig.Registry.CancelGracefulClose(Pid);
        rig.Responding = false;
        await rig.PollAt(120);
        await rig.PollAt(180);
        Assert.Empty(rig.Readiness.Asked);

        rig.Responding = true;
        await rig.PollAt(200);
        await rig.PollAt(260);
        Assert.Single(rig.Readiness.Asked);
    }

    [Fact]
    public async Task AfterAHang_TheTimeStartsAgain()
    {
        using var rig = new Rig(Pid);
        rig.Open(Box); // the window of an add-in that keeps Revit busy
        await rig.PollAt(0);
        rig.Responding = false;
        await rig.PollAt(5);
        await rig.PollAt(90);
        rig.Responding = true;
        await rig.PollAt(95);
        await rig.PollAt(154);
        Assert.Empty(rig.Readiness.Asked);

        await rig.PollAt(155);
        Assert.Single(rig.Readiness.Asked);
    }

    [Fact]
    public async Task AFailedLook_DoesNotStopTheWatchOfTheOthers()
    {
        using var rig = new Rig(Pid, Pid + 1);
        rig.Readiness.FailsFor = Pid;
        rig.Open(Box);
        await rig.PollAt(0);
        await rig.PollAt(60);
        Assert.Equal(Pid + 1, Assert.Single(rig.Readiness.Asked).Pid);
    }

    [Fact]
    public void InTheGateway_TheWatchdogHearsOfEveryToolCall()
    {
        using var sp = TestGateway.BuildProvider(out _);
        Assert.Same(sp.GetRequiredService<RevitWatchdog>(), Assert.Single(sp.GetServices<IToolCallObserver>().OfType<RevitWatchdog>()));
    }

    /// <summary>A watchdog over fake Revits that all show the same windows.</summary>
    private sealed class Rig : IDisposable
    {
        private static readonly DateTimeOffset Start0 = new(2026, 1, 2, 3, 4, 5, TimeSpan.Zero);
        private readonly RevitWatchdog _watchdog;
        private DateTimeOffset _now = Start0;

        public Rig(params int[] pids)
        {
            Paths = new AgentPaths(TestGateway.NewTempDir("unattended_dialog_tests_"));
            Registry = new LaunchedProcessRegistry(Paths);
            File.WriteAllText(Registry.FilePath, JsonSerializer.Serialize(
                pids.Select(p => new LaunchedProcess { Pid = p, StartTimeUtc = DateTime.UtcNow, Year = 2024, LaunchedAtUtc = DateTime.UtcNow }), GatewayJson.Options));
            _watchdog = new RevitWatchdog(
                Registry, new FakeNotifier(), new GatewayEvents(), Paths, new AuditLog(Paths),
                probe: _ => new ProcessProbeResult(true, false, null, Responding, !Responding, "Revit", IntPtr.Zero),
                clock: () => _now, readiness: Readiness, inputIdle: _ => InputIdle);
        }

        public AgentPaths Paths { get; }

        public LaunchedProcessRegistry Registry { get; }

        public FakeReadiness Readiness { get; } = new();

        public bool Responding { get; set; } = true;

        public TimeSpan? InputIdle { get; set; }

        public IEnumerable<IntPtr> AskedAbout => Readiness.Asked.Select(a => a.Hwnd);

        public void Open(IntPtr hwnd, string kind = BlockerKinds.Dialog, bool enabled = true) =>
            Readiness.Blockers.Add(new RawBlocker(new WindowInfo(hwnd, string.Empty, "#32770", true, enabled, false, false, IntPtr.Zero, 400, 200, 0, 0), kind));

        public void Close(IntPtr hwnd) => Readiness.Blockers.RemoveAll(b => b.Window.Hwnd == hwnd);

        public void Now(int second) => _now = Start0.AddSeconds(second);

        public Task PollAt(int second)
        {
            Now(second);
            return _watchdog.PollOnceAsync();
        }

        public void Call(string tool, ToolPermission permission, int? pid, bool worked) => Start(tool, permission, pid)(worked);

        /// <summary>What the registry tells an observer about one call; the returned action ends the call.</summary>
        public Action<bool> Start(string name, ToolPermission permission, int? pid)
        {
            IToolCallObserver observer = _watchdog;
            var tool = new NamedTool(name, permission);
            var call = new ToolCall(name, pid is null ? null : JsonSerializer.SerializeToElement(new { pid }));
            observer.OnStarted(call, tool);
            return worked => observer.OnCompleted(
                call, tool, worked ? ToolResult.Json(new { ok = true }) : ToolResult.Error(new GatewayException(GatewayErrorCodes.ModalBlocked, "blocked")), TimeSpan.FromSeconds(1));
        }

        public void Dispose() => _watchdog.Dispose();
    }

    private sealed class NamedTool(string name, ToolPermission permission) : GatewayTool
    {
        public override string Name => name;

        public override string Description => name;

        public override ToolPermission Permission => permission;

        public override Task<ToolResult> ExecuteAsync(ToolCall call, CancellationToken cancellationToken) => throw new NotSupportedException();
    }

    private sealed class FakeReadiness : IRevitReadiness
    {
        public List<RawBlocker> Blockers { get; } = new();

        public List<(int Pid, IntPtr Hwnd, double Seconds)> Asked { get; } = new();

        public bool CanAsk { get; set; } = true;

        public int? FailsFor { get; set; }

        public RevitSnapshot Detect(int pid) =>
            pid == FailsFor ? throw new InvalidOperationException("no windows") : new RevitSnapshot(pid, true, "Revit", null, Blockers.ToArray());

        public bool AskOwner(int pid, IntPtr hwnd, TimeSpan unattended, CancellationToken cancellationToken)
        {
            Asked.Add((pid, hwnd, unattended.TotalSeconds));
            return CanAsk;
        }

        public RevitState GetState(int pid, bool includeDetails = true, string? screenshotDir = null) => throw new NotSupportedException();

        public Task<ReadinessResult> WaitReadyAsync(int pid, ReadinessOptions options, CancellationToken cancellationToken) => throw new NotSupportedException();

        public DialogClickResult HandleDialog(int pid, IntPtr hwnd, string button, bool discardChanges, TimeSpan verifyTimeout, string by = "revit_handle_dialog") =>
            throw new NotSupportedException();

        public void EnsureNoBlockers(int pid) => throw new NotSupportedException();

        public IDisposable AcquireActionLock(int pid) => throw new NotSupportedException();
    }
}
