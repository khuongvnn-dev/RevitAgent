using System.IO;
using System.Text.Json;
using Microsoft.Extensions.DependencyInjection;
using RevitAgent.Contracts.Protocol;
using RevitAgent.Core;
using RevitAgent.Core.Bridge;
using RevitAgent.Core.Config;
using RevitAgent.Core.Notify;
using RevitAgent.Core.Policy;
using RevitAgent.Core.Revit;
using RevitAgent.Core.RunStore;
using RevitAgent.Core.Schedule;
using RevitAgent.Core.Tools;
using RevitAgent.Core.Ui;
using RevitAgent.Tests.Bridge;

namespace RevitAgent.Tests.Policy;

/// <summary>What the permission audit of 2026-12-26 found: once the owner takes a right back, nothing goes on with it.</summary>
public class LimitsHoldTests
{
    private const int Revit = 4711;

    private static GatewayException Refused(Action act) => Assert.Throws<GatewayException>(act);

    // ---------------------------------------------------------------- input to the model that is open in the user's Revit

    private sealed class Models
    {
        public Models(bool ownedByGateway = false)
        {
            Provider = TestGateway.BuildProvider(out var paths, s => s
                .AddSingleton<IRevitProcessProbe>(new FakeRevitProbe().Add(Revit))
                .AddSingleton<IOwnedProcessLookup>(new Owned(ownedByGateway)));
            Paths = paths;
            Policy = Provider.GetRequiredService<GatewayPolicy>();
            Guard = new ActiveModelGuard(Policy, paths, Provider.GetRequiredService<ActionGuard>(), (_, _) =>
            {
                Asked++;
                return Answer();
            }, TimeProvider.System);
        }

        public ServiceProvider Provider { get; }

        public AgentPaths Paths { get; }

        public GatewayPolicy Policy { get; }

        public ActiveModelGuard Guard { get; }

        public int Asked { get; private set; }

        public Func<Task<JsonElement>> Answer { get; set; } = () => throw new InvalidOperationException();

        public void Open(string? path, string? openedFrom = null) =>
            Answer = () => Task.FromResult(JsonSerializer.SerializeToElement(new { title = "Model", path, opened_from = openedFrom }));

        public void Fail(string code) => Answer = () => throw new GatewayException(code, "no answer");

        public void Click(bool modal = false) => Guard.EnsureCopy(Revit, modal, "ui_click", CancellationToken.None);

        private sealed record Owned(bool Yes) : IOwnedProcessLookup
        {
            public bool IsOwned(int pid) => Yes;
        }
    }

    [Fact]
    public void Input_ToTheUsersRevit_OnlyWhileACopyIsActive()
    {
        var m = new Models();
        m.Open(@"D:\Projects\Original.rvt");
        Assert.Equal(GatewayErrorCodes.SandboxViolation, Refused(() => m.Click()).Code);

        m.Open(null); // never saved
        Assert.Equal(GatewayErrorCodes.SandboxViolation, Refused(() => m.Click()).Code);

        m.Open(Path.Combine(m.Paths.RunsDir, "r1", "model", "Copy.rvt"));
        m.Click();
        m.Open(null, Path.Combine(m.Paths.RunsDir, "r1", "model", "Copy.rvt")); // detached from central, not saved yet
        m.Click();
        m.Open(@"D:\Projects\Original.rvt");
        Refused(() => m.Click()); // that click was on the tab of the original
    }

    [Fact]
    public void Input_ToTheUsersRevit_WithoutAModel_IsAllowed()
    {
        var m = new Models();
        m.Fail(GatewayErrorCodes.NotFound);
        m.Click();
    }

    [Theory]
    [InlineData(GatewayErrorCodes.DependencyFailed)] // no Bridge
    [InlineData(GatewayErrorCodes.Busy)]
    [InlineData(GatewayErrorCodes.ModalBlocked)]
    [InlineData(GatewayErrorCodes.Timeout)]
    public void Input_ToTheUsersRevit_IsRefused_WhenTheModelIsNotKnown(string code)
    {
        var m = new Models();
        m.Fail(code);
        Assert.Contains(code, Refused(() => m.Click()).Message);
    }

    [Fact]
    public void Input_ToADialog_CountsWithTheModelThatWasActiveBefore()
    {
        var m = new Models();
        m.Open(Path.Combine(m.Paths.RunsDir, "r1", "model", "Copy.rvt"));
        m.Click();
        m.Fail(GatewayErrorCodes.ModalBlocked);
        m.Click(modal: true);
        m.Click(modal: true);
        Assert.Equal(1, m.Asked);
    }

    [Fact]
    public void Input_ToTheDialogOfAPostedCommand_CountsWithTheModelTheCommandWasCheckedAgainst()
    {
        var m = new Models();
        m.Fail(GatewayErrorCodes.ModalBlocked);
        Refused(() => m.Click(modal: true));
        m.Guard.NoteCopy(Revit);
        m.Click(modal: true);
        Refused(() => new Models { Answer = m.Answer }.Click(modal: true));
    }

    /// <summary>Its Bridge has the save guard, so only a known original counts: a menu, a list of recent files or a dialog can open one.</summary>
    [Fact]
    public void Input_ToTheRevitOfTheGateway_IsRefused_OnlyWhileAnOriginalIsActive()
    {
        var m = new Models(ownedByGateway: true);
        m.Open(@"D:\Projects\Original.rvt");
        Assert.Equal(GatewayErrorCodes.SandboxViolation, Refused(() => m.Click()).Code);
        m.Click(modal: true); // to close a dialog
        m.Open(null);
        m.Click(); // a new model
        m.Open(@"D:\Projects\Original.rvt");
        Refused(() => m.Click()); // that click was on the tab of an original

        var silent = new Models(ownedByGateway: true);
        silent.Fail(GatewayErrorCodes.Timeout); // a command is running
        silent.Click();
        silent.Click();
        Assert.Equal(1, silent.Asked);
    }

    [Fact]
    public void Input_IsNotAskedAbout_WhenOriginalsAreAllowed()
    {
        var auto = new Models();
        auto.Policy.EnforceSandbox = false;
        auto.Open(@"D:\Projects\Original.rvt");
        Refused(() => auto.Click()); // level Safe: the switch does not count
        auto.Policy.AllowAuto(TimeSpan.FromHours(1));
        auto.Click();
        auto.Policy.BackToSafe();
        Refused(() => auto.Click());
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task CommandPost_WorksOnTheActiveModel_WhichMustBeACopy(bool copyIsActive)
    {
        var pipe = BridgeClientProtocolTests.NewPipeName();
        var requests = new System.Collections.Concurrent.ConcurrentQueue<(string Tool, JsonElement Args)>();
        using var stop = new CancellationTokenSource();
        var active = @"D:\Projects\Original.rvt";
        var server = ScheduleCreateToolTests.RunScriptedBridge(pipe, 2, (tool, _) => tool == "doc_info"
            ? JsonSerializer.Serialize(new { title = "Model", path = active })
            : """{"posted":true}""", requests, stop.Token);
        await using var sp = TestGateway.BuildProvider(out var paths, s => s
            .AddSingleton<IRevitProcessProbe>(new FakeRevitProbe().Add(Revit))
            .AddSingleton(Granted())
            .AddSingleton(new BridgeClientOptions { PipeNameForPid = _ => pipe, ConnectTimeout = TimeSpan.FromSeconds(3), BridgeTimeoutMargin = TimeSpan.FromSeconds(1) }));
        var copy = Path.Combine(paths.RunsDir, "r1", "Copy.rvt");
        active = copyIsActive ? copy : active;

        // The copy that the call names must not stand in for the active model.
        var named = await sp.GetRequiredService<ToolRegistry>().InvokeAsync("command_post", JsonSerializer.SerializeToElement(new { pid = Revit, command = "ThinLines", document = copy }), "t", CancellationToken.None);
        Assert.Equal(GatewayErrorCodes.ValidationFailed, named.ErrorCode);
        Assert.Empty(requests);

        var r = await sp.GetRequiredService<ToolRegistry>().InvokeAsync("command_post", JsonSerializer.SerializeToElement(new { pid = Revit, command = "ThinLines" }), "t", CancellationToken.None);
        stop.Cancel();
        await Task.WhenAny(server, Task.Delay(2000));

        Assert.False(requests.First().Args.TryGetProperty("document", out _));
        Assert.Equal(copyIsActive ? null : GatewayErrorCodes.SandboxViolation, r.ErrorCode);
        Assert.Equal(copyIsActive ? 2 : 1, requests.Count);
        if (copyIsActive)
        {
            Assert.True(requests.Last().Args.GetProperty("refuse_script_tools").GetBoolean()); // level Safe, whatever the call says
        }
    }

    private static ActionGrantStore Granted()
    {
        var grants = new ActionGrantStore();
        grants.Grant(GrantScope.All, null, null);
        return grants;
    }

    // ---------------------------------------------------------------- a right that is taken back

    [Fact]
    public void Input_StopsWhenTheCeilingIsLowered()
    {
        using var sp = TestGateway.BuildProvider(out _, s => s.AddSingleton<IRevitProcessProbe>(new FakeRevitProbe().Add(Revit)).AddSingleton(Granted()));
        var guard = sp.GetRequiredService<InputTargetGuard>();
        Assert.True(guard.EnsureAllowed(Revit, "ui_run_script"));
        sp.GetRequiredService<GatewayPolicy>().MaxPermission = ToolPermission.Read;
        Assert.Equal(GatewayErrorCodes.PermissionDenied, Refused(() => guard.EnsureAllowed(Revit, "ui_run_script")).Code);
    }

    [Fact]
    public void ARevitWithoutSaveGuard_GetsNoInput_WhileOnlyCopiesMayBeEdited()
    {
        using var sp = TestGateway.BuildProvider(out _, s => s
            .AddSingleton<IRevitProcessProbe>(new FakeRevitProbe().Add(Revit))
            .AddSingleton<IOwnedProcessLookup>(new Unguarded()));
        var (guard, policy) = (sp.GetRequiredService<InputTargetGuard>(), sp.GetRequiredService<GatewayPolicy>());
        policy.EnforceSandbox = false;
        policy.AllowAuto(TimeSpan.FromHours(1));
        guard.EnsureAllowed(Revit, "ui_click");
        policy.BackToSafe();
        Assert.Contains("revit_close", Refused(() => guard.EnsureAllowed(Revit, "ui_click")).Message);
    }

    private sealed class Unguarded : IOwnedProcessLookup
    {
        public bool IsOwned(int pid) => true;

        public bool HasSaveGuard(int pid) => false;
    }

    [Fact]
    public void Shells_GetNoInputInLevelSafe_AlsoWhenTheOwnerListedThem()
    {
        using var sp = TestGateway.BuildProvider(out _, s => s.AddSingleton<IRevitProcessProbe>(new FakeRevitProbe().Add(77, "cmd")));
        var (guard, policy) = (sp.GetRequiredService<InputTargetGuard>(), sp.GetRequiredService<GatewayPolicy>());
        policy.SetAllowedInputProcesses(["cmd"]);
        Assert.Contains("level Safe", Refused(() => guard.EnsureAllowed(77, "ui_type")).Message);
        policy.AllowAuto(TimeSpan.FromHours(1));
        guard.EnsureAllowed(77, "ui_type");
    }

    /// <summary>The call passed its checks and then waited behind another call: what counts is the moment it goes to Revit.</summary>
    [Theory]
    [InlineData("nothing", true)]
    [InlineData("ceiling lowered", false)]
    [InlineData("grant taken back", false)]
    [InlineData("back to Safe", false)]
    [InlineData("copies only switched on", false)]
    public async Task ACallThatWaited_IsCheckedAgain_BeforeItGoesToRevit(string ownerDoes, bool sent)
    {
        var pipe = BridgeClientProtocolTests.NewPipeName();
        var requests = new System.Collections.Concurrent.ConcurrentQueue<(string Tool, JsonElement Args)>();
        using var stop = new CancellationTokenSource();
        using var release = new ManualResetEventSlim();
        var server = ScheduleCreateToolTests.RunScriptedBridge(pipe, 2, (tool, _) =>
        {
            if (tool == "doc_info")
            {
                release.Wait(TimeSpan.FromSeconds(20));
            }

            return "{}";
        }, requests, stop.Token);
        var grants = Granted();
        await using var sp = TestGateway.BuildProvider(out _, s => s
            .AddSingleton<IRevitProcessProbe>(new FakeRevitProbe().Add(Revit))
            .AddSingleton(grants)
            .AddSingleton(new BridgeClientOptions { PipeNameForPid = _ => pipe, ConnectTimeout = TimeSpan.FromSeconds(3), BridgeTimeoutMargin = TimeSpan.FromSeconds(1) }));
        var policy = sp.GetRequiredService<GatewayPolicy>();
        policy.EnforceSandbox = false;
        policy.AllowAuto(TimeSpan.FromHours(1));
        Task<ToolResult> Call(string tool, object args) => sp.GetRequiredService<ToolRegistry>().InvokeAsync(tool, JsonSerializer.SerializeToElement(args), "t", CancellationToken.None);

        var first = Call("doc_info", new { pid = Revit });
        while (requests.IsEmpty && !first.IsCompleted)
        {
            await Task.Delay(20);
        }

        var waiting = Call("view_activate", new { pid = Revit, name = "L1" });
        await Task.Delay(300);
        Assert.False(waiting.IsCompleted);
        switch (ownerDoes)
        {
            case "ceiling lowered":
                policy.MaxPermission = ToolPermission.Read;
                break;
            case "grant taken back":
                grants.RevokeAll();
                break;
            case "back to Safe":
                policy.BackToSafe();
                break;
            case "copies only switched on":
                policy.EnforceSandbox = true;
                break;
        }

        release.Set();
        await first;
        var r = await waiting;
        stop.Cancel();
        await Task.WhenAny(server, Task.Delay(2000));

        Assert.Equal(sent, requests.Any(q => q.Tool == "view_activate"));
        Assert.Equal(sent ? null : GatewayErrorCodes.PermissionDenied, r.ErrorCode);
    }

    [Fact]
    public void Auto_AndAGrant_DoNotComeBack_WhenTheClockIsSetBack()
    {
        var time = new SetBackClock();
        var policy = new GatewayPolicy(time);
        policy.AllowAuto(TimeSpan.FromHours(1));
        var grants = new ActionGrantStore(time);
        grants.Grant(GrantScope.All, null, TimeSpan.FromHours(1));
        time.Elapsed = TimeSpan.FromMinutes(61);
        time.SetBack = TimeSpan.FromHours(3);
        Assert.Equal(SafetyLevel.Safe, policy.Level);
        Assert.Null(grants.FindActive(Revit));
    }

    private sealed class SetBackClock : TimeProvider
    {
        private static readonly DateTimeOffset Start = new(2026, 12, 26, 18, 0, 0, TimeSpan.Zero);

        public TimeSpan Elapsed { get; set; }

        public TimeSpan SetBack { get; set; }

        public override long TimestampFrequency => TimeSpan.TicksPerSecond;

        public override DateTimeOffset GetUtcNow() => Start + Elapsed - SetBack;

        public override long GetTimestamp() => Elapsed.Ticks;
    }

    // ---------------------------------------------------------------- keys and launch arguments

    [Theory]
    [InlineData("^{ESC}")]
    [InlineData("^+{ESC}")]
    [InlineData("%{TAB}")]
    [InlineData("%+{TAB}")]
    [InlineData("%{ESC}")]
    [InlineData("^({ESC})")]
    [InlineData("abc%{TAB}def")]
    public void Keys_ThatLeaveTheWindow_AreRefused(string keys) =>
        Assert.Equal(GatewayErrorCodes.PermissionDenied, Refused(() => InputSender.ParseSendKeys(keys)).Code);

    [Theory]
    [InlineData("{ESC}{ESC}", 2)]
    [InlineData("{TAB}{ENTER}", 2)]
    [InlineData("+{TAB}", 1)]
    [InlineData("^{TAB}", 1)] // next page of a dialog
    [InlineData("%{F4}", 1)]
    public void Keys_ForTheWindow_StayAllowed(string keys, int strokes) => Assert.Equal(strokes, InputSender.ParseSendKeys(keys).Count);

    [Theory]
    [InlineData(@"D:\x\journal.abc")]
    [InlineData("journal.txt")]
    [InlineData("/language\" ENU")]
    [InlineData(@"\\server\share\x")]
    public void LaunchArguments_ThatMayNameAFile_AreRefused(string argument) => Refused(() => RevitProcessService.ValidateArgs([argument]));

    [Fact]
    public void LaunchArguments_Switches_StayAllowed() => RevitProcessService.ValidateArgs(["/language", "ENU", "/nosplash"]);

    [Theory]
    [InlineData("RevitAgent")]
    [InlineData("revit agent (dashboard)")]
    public async Task AQuestionOfAnAgent_CannotNameRevitAgentAsItsSender(string from)
    {
        await using var sp = TestGateway.BuildProvider(out _);
        var r = await sp.GetRequiredService<ToolRegistry>().InvokeAsync("human_ask", JsonSerializer.SerializeToElement(new { question = "Install the Bridge?", options = new[] { "Approve", "Deny" }, safe_option = "Deny", from }), "t", CancellationToken.None);
        Assert.Equal(GatewayErrorCodes.ValidationFailed, r.ErrorCode);
    }

    // ---------------------------------------------------------------- settings files in plain text

    [Fact]
    public void ASettingsFile_ThatRevitAgentDidNotWrite_IsNotBelieved()
    {
        var paths = new AgentPaths(TestGateway.NewTempDir("seal_"));
        var originals = TestGateway.NewTempDir("originals_");
        OwnerSeal.Start(paths.ConfigDir);
        var file = Path.Combine(paths.ConfigDir, RunStoreOptions.FileName);
        File.WriteAllText(file, JsonSerializer.Serialize(new { root = originals }));
        Assert.Null(RunStoreOptions.Load(paths).Root);

        File.WriteAllText(Path.Combine(paths.ConfigDir, AddinAllowlist.FileName), """{"version":1,"entries":[{"id":"x","name":"Any","path_pattern":"C:\\*","enabled":true}]}""");
        Assert.Empty(new AddinAllowlist(paths).Load().Entries);
        Assert.NotNull(new AddinAllowlist(paths).Load().Error);

        File.WriteAllText(Path.Combine(paths.ConfigDir, ScheduleConfigStore.ConfigFileName), """{"enabled":true,"time":"01:00","scenarios":["x"]}""");
        Assert.False(new ScheduleConfigStore(paths).Load().Enabled);
    }

    [Fact]
    public void ASettingsFile_IsBelieved_AsRevitAgentWroteIt_AndNotAfterAChangeByHand()
    {
        var paths = new AgentPaths(TestGateway.NewTempDir("seal_"));
        var runs = TestGateway.NewTempDir("runs_");
        RunStoreOptions.Save(paths, new RunStoreOptions { Root = runs });
        Assert.Equal(runs, RunStoreOptions.Load(paths).Root);

        var file = Path.Combine(paths.ConfigDir, RunStoreOptions.FileName);
        File.WriteAllText(file, File.ReadAllText(file) + " ");
        Assert.Null(RunStoreOptions.Load(paths).Root);
    }

    [Fact]
    public void SettingsFiles_OfAnOlderVersion_AreAcceptedOnce()
    {
        var paths = new AgentPaths(TestGateway.NewTempDir("seal_"));
        var runs = TestGateway.NewTempDir("runs_");
        Directory.CreateDirectory(paths.ConfigDir);
        var file = Path.Combine(paths.ConfigDir, RunStoreOptions.FileName);
        File.WriteAllText(file, JsonSerializer.Serialize(new { root = runs }));
        OwnerSeal.Start(paths.ConfigDir); // the first start of the new version
        Assert.Equal(runs, RunStoreOptions.Load(paths).Root);

        File.Delete(file);
        File.Delete(file + OwnerSeal.Extension);
        File.WriteAllText(file, JsonSerializer.Serialize(new { root = runs }));
        OwnerSeal.Start(paths.ConfigDir);
        Assert.Null(RunStoreOptions.Load(paths).Root);
    }

    [Fact]
    public void TheRunFolder_CannotBeAFolderWithFiles_NorTheOneWithTheSettings()
    {
        var paths = new AgentPaths(TestGateway.NewTempDir("seal_"));
        var originals = TestGateway.NewTempDir("originals_");
        File.WriteAllText(Path.Combine(originals, "Original.rvt"), "x");
        Assert.NotNull(RunStoreOptions.ValidateNew(originals, paths));
        Assert.NotNull(RunStoreOptions.ValidateNew(paths.Root, paths));
        Assert.NotNull(RunStoreOptions.ValidateNew(paths.ConfigDir, paths));
        Assert.Null(RunStoreOptions.ValidateNew(paths.DefaultRunsDir, paths));
        Assert.Null(RunStoreOptions.ValidateNew(TestGateway.NewTempDir("empty_"), paths));
        Assert.Throws<ArgumentException>(() => RunStoreOptions.Save(paths, new RunStoreOptions { Root = originals }));
    }
}
