using System.Text.Json;
using RevitAgent.Core.Policy;
using RevitAgent.Core.Revit;
using RevitAgent.Core.Tools;
using RevitAgent.Host.Controls;
using RevitAgent.Host.Models;
using RevitAgent.Host.ViewModels;

namespace RevitAgent.Tests.Host;

/// <summary>The first page: which sentence it says, which line it draws, and what it puts in front of the owner.</summary>
public class NowViewModelTests
{
    private static HostRig Rig(int sessions = 1, params RevitInstance[] revits)
    {
        var rig = new HostRig();
        rig.Localization.SetLanguage("en-US");
        rig.Dashboard.IsServerRunning = true;
        rig.Dashboard.ActiveSessions = sessions;
        Show(rig, revits);
        return rig;
    }

    private static void Show(HostRig rig, params RevitInstance[] revits)
    {
        var items = revits.Select(r => RevitInstanceItem.From(r, uacMatched: true)).ToArray();
        rig.Dashboard.RevitInstances = new(items);
        rig.Dashboard.Grants.Update(items);
    }

    private static RevitState Stuck(string? title = "Unresolved References", string? text = "Some links are missing", string hwnd = "0x10") => new()
    {
        Blocked = true,
        State = RevitStates.Modal,
        MainWindowHwnd = "0x1A2B",
        Blockers = new[] { new Blocker { Hwnd = hwnd, Title = title ?? string.Empty, Text = text } },
    };

    /// <summary>On a new computer nothing else tells it: a Revit without Bridge opens as usual, and the AI cannot read the model.</summary>
    [Fact]
    public void BesideOpenRevit_ItSaysThatTheBridgeIsMissing()
    {
        using var rig = Rig(sessions: 0);
        var now = rig.NewNow();

        rig.Dashboard.SelectedInstalled = new InstalledRevitItem { Year = 2024 };
        now.Update();
        Assert.StartsWith("No Bridge yet.", now.OpenText);

        rig.Dashboard.SelectedInstalled = new InstalledRevitItem { Year = 2024, BridgeInstalled = true };
        now.Update();
        Assert.Equal("Open a new Revit for the AI", now.OpenText);
    }

    [Fact]
    public void ClosedGate_ComesBeforeEverythingElse()
    {
        using var rig = Rig(sessions: 2, HostRig.Instance(1, launchedByGateway: true));
        var now = rig.NewNow(desktop: () => false);
        rig.Dashboard.IsServerRunning = false; // the page follows at once, without a tick

        Assert.Equal("The AI gate is closed.", now.Headline);
        Assert.False(now.IsGateOpen);
        Assert.False(now.HasAi);
        Assert.Equal("Cut off", now.AiText);
        Assert.Equal("Gate closed", now.GateText);
        Assert.Equal(PipeKind.Off, now.GatePipe);
        Assert.Equal(PipeKind.Off, Assert.Single(now.Branches).Pipe);
    }

    [Fact]
    public void LockedScreen_IsSaid_AndTheLinesOfRevitsTheAiMayActOnAreBlocked()
    {
        using var rig = Rig(1, HostRig.Instance(1, launchedByGateway: true, bridge: true), HostRig.Instance(2, bridge: true));
        var now = rig.NewNow(desktop: () => false);

        Assert.Equal("The Windows screen is locked.", now.Headline);
        Assert.Equal(PipeKind.Blocked, now.Branches[0].Pipe);
        Assert.Equal(PipeKind.Thin, now.Branches[1].Pipe); // reading still works
    }

    [Fact]
    public void WithoutAnAi_AndWithoutRevit_ThePageSaysWhatIsMissing()
    {
        using var rig = Rig(sessions: 0);
        var now = rig.NewNow();
        Assert.Equal("No AI is connected yet.", now.Headline);
        Assert.Equal("Nothing connected", now.AiText);
        Assert.Equal("No Revit open", now.OpenTitle);

        rig.Dashboard.ActiveSessions = 1;
        now.Update();
        Assert.Equal("An AI is connected, no Revit is open yet.", now.Headline);
        Assert.Equal("Programs connected: 1", now.AiText);
        Assert.Equal(PipeKind.Thick, now.GatePipe);
    }

    [Fact]
    public void OpeningARevit_IsSaidAtOnce()
    {
        using var rig = Rig(sessions: 0);
        var now = rig.NewNow();

        rig.Dashboard.LaunchingYear = 2024;
        Assert.Equal("Opening Revit 2024.", now.Headline);
        Assert.Contains("2024", now.OpenTitle);

        rig.Dashboard.LaunchingYear = null;
        Assert.Equal("No AI is connected yet.", now.Headline);
    }

    [Fact]
    public async Task OwnersRevit_IsReadOnlyUntilTheOwnerAllowsMore()
    {
        using var rig = Rig(1, HostRig.Instance(10, bridge: true, document: "Tower"));
        var now = rig.NewNow();
        var branch = Assert.Single(now.Branches);

        Assert.Equal("The AI can only read your Revit.", now.Headline);
        Assert.Equal("Revit 2024", branch.Title);
        Assert.Equal("Tower", branch.Document);
        Assert.Equal("Opened by you.", branch.Note);
        Assert.True(branch.IsOwners);
        Assert.Equal((PipeKind.Thin, "Read only"), (branch.Pipe, branch.PipeText));

        rig.AddTool(new FakeTool("model_query_elements"));
        var probe = rig.Tools["model_query_elements"];
        rig.Activity.OnCompleted(new ToolCall("model_query_elements", JsonSerializer.SerializeToElement(new { pid = 10 }), "agent-1"), probe, ToolResult.Json(new { }), TimeSpan.Zero);
        now.Update();
        Assert.Equal("The AI is reading your Revit.", now.Headline);

        branch.Grant!.GrantCommand.Execute(null);
        Assert.Equal("The AI is working in Revit 2024.", now.Headline);
        Assert.Equal((PipeKind.Flow, "Can act"), (branch.Pipe, branch.PipeText));

        rig.Now += TimeSpan.FromSeconds(21); // nothing for a while
        now.Update();
        Assert.Equal("Revit 2024 is open for the AI.", now.Headline);
        Assert.Equal(PipeKind.Thick, branch.Pipe);

        branch.Grant.RevokeCommand.Execute(null);
        Assert.Equal("The AI can only read your Revit.", now.Headline);
        await Task.CompletedTask;
    }

    [Fact]
    public async Task RevitOfTheAi_ShowsTheLastCommand_AndTheDashboardsOwnCallsAreNotTheAis()
    {
        using var rig = new HostRig(new[] { "revit_list_installed", "ui_screenshot", "model_query_elements" });
        rig.Localization.SetLanguage("en-US");
        rig.Dashboard.IsServerRunning = true;
        rig.Dashboard.ActiveSessions = 1;
        Show(rig, HostRig.Instance(20, launchedByGateway: true, bridge: true));
        var now = rig.NewNow();
        Assert.Equal("Revit 2024 is open for the AI.", now.Headline);
        Assert.Null(now.Branches[0].Grant);

        await rig.Dashboard.RefreshInstalledAsync(); // the dashboard itself
        now.Update();
        Assert.Equal("Revit 2024 is open for the AI.", now.Headline);

        await rig.AiCallsAsync("ui_screenshot", new { pid = 20 });
        now.Update();
        Assert.Equal("The AI is working in Revit 2024.", now.Headline);
        Assert.Contains("took a screenshot", now.Branches[0].Note);
        Assert.DoesNotContain("..", now.Branches[0].Note);
    }

    [Fact]
    public void AskingTheOwnerOnTelegram_IsSaid_WhileTheQuestionIsOpen()
    {
        using var rig = Rig(1, HostRig.Instance(20, launchedByGateway: true, bridge: true));
        var now = rig.NewNow();
        var call = new ToolCall("human_ask", null, "agent-1");
        var tool = new FakeTool("human_ask", ToolPermission.Interact);

        rig.Activity.OnStarted(call, tool);
        now.Update();
        Assert.Equal("The AI is asking you on Telegram.", now.Headline);

        rig.Activity.OnCompleted(call, tool, ToolResult.Json(new { }), TimeSpan.FromMinutes(3));
        now.Update();
        Assert.Equal("The AI is working in Revit 2024.", now.Headline);
    }

    [Fact]
    public async Task ADialogThatStays_IsPutInFrontOfTheOwner_AndDisappearsWhenItIsGone()
    {
        using var rig = Rig(1, HostRig.Instance(30, state: "modal", launchedByGateway: true, bridge: true));
        var activated = new List<(IntPtr Window, int Pid)>();
        var state = Stuck(text: "Some links\n  are missing");
        var now = rig.NewNow((_, _) => state, bringToFront: (window, pid) => activated.Add((window, pid)));

        await now.UpdateStuckAsync();
        rig.Now += TimeSpan.FromSeconds(3); // an AI often answers within seconds
        await now.UpdateStuckAsync();
        Assert.Empty(now.Waiting);

        rig.Now += TimeSpan.FromSeconds(4);
        await now.UpdateStuckAsync();
        var row = Assert.IsType<StuckRevit>(Assert.Single(now.Waiting));
        Assert.Equal("Revit 2024 stands at the dialog \"Unresolved References\"", row.Title);
        Assert.StartsWith("\"Some links are missing\"", row.Text);
        Assert.Equal("Waiting for you: 1.", now.Headline);
        Assert.True(now.HasWaiting);
        Assert.Equal((PipeKind.Blocked, true), (now.Branches[0].Pipe, now.Branches[0].IsTrouble));
        Assert.Contains("Stuck at a dialog", now.Branches[0].Note);

        await now.BringToFrontCommand.ExecuteAsync(row);
        Assert.Equal((new IntPtr(0x10), 30), Assert.Single(activated));

        // A form is not a message: a list of its labels tells the owner nothing.
        state = Stuck("Open", "File &name:\nFiles of &type:\nLook &in:", "0x13");
        await now.UpdateStuckAsync();
        Assert.Equal("Bring Revit to the front to read and answer it.", Assert.IsType<StuckRevit>(Assert.Single(now.Waiting)).Text);
        state = Stuck("Keyboard Shortcuts", string.Join('\n', Enumerable.Range(1, 40).Select(i => "Label " + i)), "0x12");
        await now.UpdateStuckAsync();
        Assert.Equal("Bring Revit to the front to read and answer it.", Assert.IsType<StuckRevit>(Assert.Single(now.Waiting)).Text);

        // The next dialog replaces the text in the same panel.
        state = Stuck("Save File", "Save changes?", "0x11");
        await now.UpdateStuckAsync();
        Assert.Same(row, Assert.Single(now.Waiting));
        Assert.Contains("Save File", row.Title);

        Show(rig, HostRig.Instance(30, launchedByGateway: true, bridge: true));
        await now.UpdateStuckAsync();
        Assert.Empty(now.Waiting);
        Assert.False(now.HasWaiting);
        Assert.Equal("Revit 2024 is open for the AI.", now.Headline);
    }

    /// <summary>2026-12-24: a message box of an add-in had no title and no readable text, and nobody was told for seven minutes.</summary>
    [Fact]
    public async Task AWindowWithoutANameOrText_IsShownToo()
    {
        using var rig = Rig(1, HostRig.Instance(31, state: "modal", launchedByGateway: true));
        var now = rig.NewNow((_, _) => Stuck(title: null, text: null));
        await now.UpdateStuckAsync();
        rig.Now += TimeSpan.FromSeconds(7);
        await now.UpdateStuckAsync();

        var row = Assert.IsType<StuckRevit>(Assert.Single(now.Waiting));
        Assert.Equal("Revit 2024 waits at a window without a name", row.Title);
        Assert.Equal("Bring Revit to the front to read and answer it.", row.Text);
        Assert.Equal(new IntPtr(0x10), row.Window);
    }

    [Fact]
    public async Task DialogsOfTheOwnersOwnWork_AreNotShown_UnlessTheAiMayActThere()
    {
        using var rig = Rig(1, HostRig.Instance(32, state: "modal"));
        var now = rig.NewNow((_, _) => Stuck());
        await now.UpdateStuckAsync();
        rig.Now += TimeSpan.FromMinutes(1);
        await now.UpdateStuckAsync();
        Assert.Empty(now.Waiting);

        now.Branches[0].Grant!.GrantCommand.Execute(null);
        await now.UpdateStuckAsync();
        rig.Now += TimeSpan.FromSeconds(7);
        await now.UpdateStuckAsync();
        Assert.Single(now.Waiting);
    }

    [Fact]
    public async Task ARequestForPermission_ComesFirst_AndTheAnswerGoesBackToTheAi()
    {
        using var rig = Rig(1, HostRig.Instance(33, state: "modal", launchedByGateway: true));
        var now = rig.NewNow((_, _) => Stuck());
        await now.UpdateStuckAsync();
        rig.Now += TimeSpan.FromSeconds(7);
        await now.UpdateStuckAsync();

        var first = rig.Approvals.AskAsync(new OwnerApprovalRequest("bridge_install", "agent-1", new[] { 2024 }, TimeSpan.FromMinutes(5)), CancellationToken.None);
        Assert.Equal(2, now.WaitingCount);
        var row = Assert.IsType<ApprovalRow>(now.Waiting[0]);
        Assert.IsType<StuckRevit>(now.Waiting[1]);
        Assert.Contains("2024", row.Text);
        Assert.NotEmpty(row.Countdown);

        row.ApproveCommand.Execute(null);
        Assert.True((await first).Approved);
        Assert.Equal(1, now.WaitingCount);

        var second = rig.Approvals.AskAsync(new OwnerApprovalRequest("bridge_uninstall", "agent-1", new[] { 2024 }, TimeSpan.FromMinutes(5)), CancellationToken.None);
        Assert.IsType<ApprovalRow>(now.Waiting[0]).DenyCommand.Execute(null);
        Assert.False((await second).Approved);
    }

    [Fact]
    public void AHungOrElevatedRevit_IsATroubledBranch()
    {
        using var rig = Rig(1, HostRig.Instance(40, state: RevitStates.NotResponding, launchedByGateway: true, bridge: true));
        var now = rig.NewNow();
        Assert.Contains("Not responding", now.Branches[0].Note);
        Assert.Equal(PipeKind.Blocked, now.Branches[0].Pipe);

        var elevated = RevitInstanceItem.From(HostRig.Instance(41, bridge: true), uacMatched: false);
        rig.Dashboard.RevitInstances = new(new[] { elevated });
        rig.Dashboard.Grants.Update(new[] { elevated });
        now.Update();
        Assert.Equal(41, Assert.Single(now.Branches).Pid);
        Assert.Contains("administrator", now.Branches[0].Note);
    }

    [Fact]
    public void ARunningScenario_IsSaid_AlsoWithoutAnAi()
    {
        using var rig = Rig(0, HostRig.Instance(44, launchedByGateway: true, bridge: true));
        var now = rig.NewNow();
        Assert.Equal("No AI is connected yet.", now.Headline);
        now.RunningScenario = "walls";
        now.Update();
        Assert.Equal("Running the scenario walls.", now.Headline);
        Assert.Equal((PipeKind.Flow, "Used by the scenario"), (now.Branches[0].Pipe, now.Branches[0].PipeText));
        now.RunningScenario = null;
        now.Update();
        Assert.Equal("No AI is connected yet.", now.Headline);
    }

    [Fact]
    public void ARevitWithoutAMainWindow_IsStarting_OrClosingWhenItWasOpen()
    {
        using var rig = Rig(1, HostRig.Instance(42, state: RevitStates.Busy, launchedByGateway: true, hwnd: null));
        var now = rig.NewNow();
        Assert.EndsWith("Starting", now.Branches[0].Note);

        Show(rig, HostRig.Instance(42, launchedByGateway: true, bridge: true));
        now.Update();
        Show(rig, HostRig.Instance(42, state: RevitStates.Busy, launchedByGateway: true, hwnd: null));
        now.Update();
        Assert.EndsWith("Closing", now.Branches[0].Note);
    }

    [Fact]
    public void ARevitWithoutBridge_SaysIfItIsMissing_OrOnlyNotConnectedYet()
    {
        using var rig = Rig(1, HostRig.Instance(43, year: 2024));
        var now = rig.NewNow();
        rig.Dashboard.InstalledVersions = new(new[] { new InstalledRevitItem { Year = 2024, BridgeInstalled = false } });
        now.Update();
        Assert.Contains("No Bridge", now.Branches[0].Note);

        rig.Dashboard.InstalledVersions = new(new[] { new InstalledRevitItem { Year = 2024, BridgeInstalled = true } });
        now.Update();
        Assert.Contains("Not connected to the Bridge yet", now.Branches[0].Note);
    }

    [Fact]
    public void SwitchingTheLanguage_TranslatesTheWholePage()
    {
        using var rig = Rig(1, HostRig.Instance(50, bridge: true, document: null));
        var now = rig.NewNow();
        rig.Localization.SetLanguage("vi-VN");

        Assert.Equal("AI chỉ đọc Revit của bạn.", now.Headline);
        Assert.Equal("Bạn mở.", now.Branches[0].Note);
        Assert.Equal("Chỉ đọc", now.Branches[0].PipeText);
        Assert.Equal(rig.Localization.GetString("Str_NoDocument"), now.Branches[0].Document);
        Assert.Equal("15 phút", now.Branches[0].Grant!.Options[0].Label);
    }
}
