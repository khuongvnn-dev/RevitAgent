using System.Collections.Concurrent;
using System.IO;
using System.Text.Json;
using Microsoft.Extensions.DependencyInjection;
using RevitAgent.Core.Bridge;
using RevitAgent.Core.Families;
using RevitAgent.Core.Revit;
using RevitAgent.Core.Tools;
using RevitAgent.Tests.Families;

namespace RevitAgent.Tests.Bridge;

/// <summary>
/// doc_open waits on Revit for minutes; an informational dialog (e.g. 'Unresolved References') used to block it until a
/// human clicked (seen live 2026-11-25: 9 min). The forwarding tool now answers rule-matched dialogs while it waits.
/// </summary>
public class DocOpenDialogWatchTests
{
    private const int Pid = 616161;

    [Fact]
    public async Task DocOpen_AnswersRuleMatchedDialogsWhileWaiting_AndListsThemInTheResult()
    {
        var readiness = new WatchOnlyReadiness(new HandledDialog { Hwnd = "0xABC", Title = "Unresolved References", Button = "Ignore and continue", By = "rule: Unresolved References -> Ignore and continue", Method = "tdm_click_button", DialogClosed = true });
        var pipe = BridgeClientProtocolTests.NewPipeName();
        var server = BridgeClientProtocolTests.RunFakeBridge(pipe, (_, _) =>
        {
            Thread.Sleep(TimeSpan.FromSeconds(5.5)); // the model is "opening": long enough for three watcher ticks (1.5 s each)
            return "{\"id\":\"x\",\"ok\":true,\"result\":{\"opened\":true}}";
        });

        await using var sp = BridgeGatewayToolsTests.BuildGateway(out var paths, pipe, configure: s => s.AddSingleton<IRevitReadiness>(readiness));
        var copy = Path.Combine(paths.RunsDir, "r1", "model.rvt");
        var r = await sp.GetRequiredService<ToolRegistry>().InvokeAsync("doc_open", JsonSerializer.SerializeToElement(new { pid = Pid, path = copy }), "t", CancellationToken.None);
        await server;

        Assert.False(r.IsError, (r.Content[0] as TextContent)?.Text);
        var result = r.Structured!.Value;
        Assert.True(result.GetProperty("opened").GetBoolean());
        var handled = result.GetProperty("handled_dialogs");
        Assert.True(handled.GetArrayLength() is >= 1 and <= 2, handled.ToString()); // at most two tries per dialog window
        Assert.Equal("Unresolved References", handled[0].GetProperty("title").GetString());
        Assert.All(readiness.Pids, p => Assert.Equal(Pid, p));
        Assert.Contains(readiness.Skips, skip => skip.Contains("0xABC")); // after two tries the window is skipped
    }

    /// <summary>Seen live on a busy PC: the dialog was there before its buttons were, two looks at it used up both tries, and nobody pressed it.</summary>
    [Fact]
    public async Task ADialogWithoutButtonsYet_IsLookedAtAgain_UntilItsButtonIsPressed()
    {
        var pressed = new HandledDialog { Hwnd = "0xABC", Title = "Unresolved References", Button = "Ignore and continue", By = "rule: unresolved-references", Method = "tdm_click_button", DialogClosed = true };
        var notYet = pressed with { Method = HandledDialog.NotPressed, DialogClosed = false, Error = "no buttons readable" };
        var readiness = new WatchOnlyReadiness(pressed) { NotYet = notYet, LooksWithoutButtons = 3 };
        var pipe = BridgeClientProtocolTests.NewPipeName();
        var server = BridgeClientProtocolTests.RunFakeBridge(pipe, (_, _) =>
        {
            Thread.Sleep(TimeSpan.FromSeconds(8)); // five looks, 1.5 s apart
            return "{\"id\":\"x\",\"ok\":true,\"result\":{\"opened\":true}}";
        });

        await using var sp = BridgeGatewayToolsTests.BuildGateway(out var paths, pipe, configure: s => s.AddSingleton<IRevitReadiness>(readiness));
        var r = await sp.GetRequiredService<ToolRegistry>().InvokeAsync("doc_open", JsonSerializer.SerializeToElement(new { pid = Pid, path = Path.Combine(paths.RunsDir, "r1", "model.rvt") }), "t", CancellationToken.None);
        await server;

        Assert.False(r.IsError, (r.Content[0] as TextContent)?.Text);
        var handled = r.Structured!.Value.GetProperty("handled_dialogs").EnumerateArray().ToList();
        Assert.All(handled, h => Assert.True(h.GetProperty("dialog_closed").GetBoolean())); // the looks without a button are no news once it is pressed
        Assert.NotEmpty(handled);
    }

    [Theory]
    [InlineData("doc_info")]
    [InlineData("family_search")] // lists the families of a model that is open already
    public async Task ToolsWithoutDialogWatch_NeverLookForDialogs(string tool)
    {
        var readiness = new WatchOnlyReadiness(new HandledDialog { Hwnd = "0x1", Title = "x" });
        var pipe = BridgeClientProtocolTests.NewPipeName();
        var server = BridgeClientProtocolTests.RunFakeBridge(pipe, (_, _) =>
        {
            Thread.Sleep(TimeSpan.FromSeconds(2));
            return "{\"id\":\"x\",\"ok\":true,\"result\":{\"title\":\"m\",\"families\":[]}}";
        });

        await using var sp = BridgeGatewayToolsTests.BuildGateway(out _, pipe, configure: s => s.AddSingleton<IRevitReadiness>(readiness).AddSingleton<IFamilyPlaces>(new FamilyToolTests.Places([], [])));
        object args = tool == "doc_info" ? new { pid = Pid } : new { pid = Pid, words = "door" };
        var r = await sp.GetRequiredService<ToolRegistry>().InvokeAsync(tool, JsonSerializer.SerializeToElement(args), "t", CancellationToken.None);
        await server;

        Assert.False(r.IsError);
        Assert.False(r.Structured!.Value.TryGetProperty("handled_dialogs", out _));
        Assert.Empty(readiness.Pids);
    }

    /// <summary>Seen live: the reminder opened 0.1 s after doc_open had returned; every later call then waited 56 s for nothing.</summary>
    [Theory]
    [InlineData("doc_info")]
    [InlineData("model_set_values")] // finds the reminder while it asks doc_info for the document
    public async Task AnyTool_GetsTheSaveReminderOutOfItsWay_AndListsIt(string tool)
    {
        var reminder = new HandledDialog { Hwnd = "0xD4", Title = "Project Not Saved Recently", Button = "Cancel", By = "safe_dismiss: " + tool, DialogClosed = true };
        var readiness = new WatchOnlyReadiness(new HandledDialog { Hwnd = "0x1", Title = "x" }, reminder);
        var pipe = BridgeClientProtocolTests.NewPipeName();
        await using var sp = BridgeGatewayToolsTests.BuildGateway(out var paths, pipe, configure: s => s.AddSingleton<IRevitReadiness>(readiness));
        var copy = Path.Combine(paths.RunsDir, "r1", "model.rvt");
        string Answer(byte[] header, string json)
        {
            if (JsonDocument.Parse(json).RootElement.GetProperty("tool").GetString() != "doc_info")
            {
                return "{\"id\":\"x\",\"ok\":true,\"result\":{\"changed\":1}}";
            }

            Thread.Sleep(TimeSpan.FromSeconds(2)); // the first call waits behind the open dialog
            return "{\"id\":\"x\",\"ok\":true,\"result\":" + JsonSerializer.Serialize(new { title = "m", path = copy }) + "}";
        }

        // All pipes are there before the call: on a busy PC it came before the first one, or between two, and nobody answered it.
        var server = Task.WhenAll(Enumerable.Range(0, tool == "doc_info" ? 1 : 2).Select(_ => BridgeClientProtocolTests.RunFakeBridge(pipe, Answer)).ToList());
        object args = tool == "doc_info" ? new { pid = Pid } : new { pid = Pid, changes = new[] { new { ids = new[] { 1 }, set = new { Comments = "x" } } } };
        var r = await sp.GetRequiredService<ToolRegistry>().InvokeAsync(tool, JsonSerializer.SerializeToElement(args), "t", CancellationToken.None);

        Assert.False(r.IsError, (r.Content[0] as TextContent)?.Text);
        await server;
        Assert.Equal("0xD4", Assert.Single(r.Structured!.Value.GetProperty("handled_dialogs").EnumerateArray()).GetProperty("hwnd").GetString());
        Assert.Contains((Pid, tool), readiness.ReminderCalls);
        Assert.Empty(readiness.Pids); // no other dialog is looked at
    }

    /// <summary>Seen live: in a Revit that the owner had opened, doc_open waited 10 minutes behind 'Unresolved References' without a word.</summary>
    [Theory]
    [InlineData(false)] // a question
    [InlineData(true)] // a window with a progress bar: Revit goes on by itself
    public async Task ADialogThatNobodyAnswers_GivesDocOpenBack_AndSaysWhichOne(bool progress)
    {
        var dialog = new WindowInfo(0x5E, "Unresolved References", "#32770", true, true, false, false, 1, 400, 300, 0, 0);
        var readiness = new WatchOnlyReadiness(null) { Clears = progress, Blocker = new RawBlocker(dialog, BlockerKinds.Dialog) };
        var pipe = BridgeClientProtocolTests.NewPipeName();
        var closed = new ManualResetEventSlim();
        var server = BridgeClientProtocolTests.RunFakeBridge(pipe, (_, _) =>
        {
            closed.Wait(TimeSpan.FromSeconds(progress ? 9 : 60)); // Revit is inside OpenDocument until somebody closes the question
            return "{\"id\":\"x\",\"ok\":true,\"result\":{\"opened\":true}}";
        });
        await using var sp = BridgeGatewayToolsTests.BuildGateway(out var paths, configure: s => s.AddSingleton<IRevitReadiness>(readiness)
            .AddSingleton(new BridgeClientOptions { PipeNameForPid = _ => pipe, DialogPatience = TimeSpan.FromSeconds(3) }));

        var time = System.Diagnostics.Stopwatch.StartNew();
        var r = await sp.GetRequiredService<ToolRegistry>().InvokeAsync(
            "doc_open", JsonSerializer.SerializeToElement(new { pid = Pid, path = Path.Combine(paths.RunsDir, "r1", "model.rvt") }), "t", CancellationToken.None);
        closed.Set();

        if (progress)
        {
            Assert.False(r.IsError, (r.Content[0] as TextContent)?.Text);
            return;
        }

        Assert.Equal("MODAL_BLOCKED", r.ErrorCode);
        Assert.InRange(time.Elapsed.TotalSeconds, 3, 18); // about 6 s on a free PC: its patience, then up to 2 s to take the call back
        var text = Assert.IsType<TextContent>(r.Content[0]).Text;
        Assert.Contains("'Unresolved References'", text);
        Assert.Contains("call doc_open again", text);
        await server.ContinueWith(_ => { }); // its answer finds nobody any more
    }

    /// <summary>
    /// A window that does not lock Revit (the Bridge leaves it alone) while the call waits for a calculation. After its patience the gateway takes the call back
    /// for good; the agent must not wait for it to go on by itself.
    /// </summary>
    [Theory]
    [InlineData("doc_save", false)]
    [InlineData("doc_save", true)] // waits already with the question which document it is
    [InlineData("doc_export", false)]
    public async Task ACallThatWasTakenBackBehindAWindow_SaysThatItDidNotRun(string tool, bool withDocInfo)
    {
        using var revit = new RightsWhileWaitingTests.BusyRevit { WaitsWithDocInfo = withDocInfo };
        var r = await CallBehindAWindow(revit, tool);
        revit.Ui.Resume();
        await Task.Delay(100);

        Assert.Equal("MODAL_BLOCKED", r.ErrorCode);
        var text = Assert.IsType<TextContent>(r.Content[0]).Text;
        Assert.Contains("'Add-in progress'", text);
        Assert.Contains("did NOT run. Call it again", text);
        Assert.DoesNotContain("goes on by itself", text);
        Assert.False(r.Structured!.Value.GetProperty("details").GetProperty("started").GetBoolean());
        Assert.DoesNotContain(tool, revit.Ran);
    }

    [Fact]
    public async Task ACallThatHasBegunBehindAWindow_GoesOn()
    {
        using var end = new ManualResetEventSlim();
        using var revit = new RightsWhileWaitingTests.BusyRevit { Works = end };
        var r = await CallBehindAWindow(revit, "doc_save");
        end.Set();

        Assert.Equal("MODAL_BLOCKED", r.ErrorCode);
        Assert.Contains("goes on by itself", Assert.IsType<TextContent>(r.Content[0]).Text);
        Assert.True(r.Structured!.Value.GetProperty("details").GetProperty("started").GetBoolean());
        Assert.Contains("doc_save", revit.Ran);
    }

    private static async Task<ToolResult> CallBehindAWindow(RightsWhileWaitingTests.BusyRevit revit, string tool)
    {
        var window = new WindowInfo(0x5E, "Add-in progress", "#32770", true, true, false, false, 1, 400, 300, 0, 0);
        var readiness = new WatchOnlyReadiness(null) { Blocker = new RawBlocker(window, BlockerKinds.Dialog) };
        await using var sp = BridgeGatewayToolsTests.BuildGateway(out var paths, configure: s => s.AddSingleton<IRevitReadiness>(readiness)
            .AddSingleton(new BridgeClientOptions { PipeNameForPid = _ => revit.PipeName, DialogPatience = TimeSpan.FromSeconds(1) }));
        revit.File = Path.Combine(paths.RunsDir, "r1", "house.rvt");
        object args = tool == "doc_save" ? new { pid = Pid } : new { pid = Pid, format = "pdf", views = new[] { "A101" } };
        return await sp.GetRequiredService<ToolRegistry>().InvokeAsync(tool, JsonSerializer.SerializeToElement(args), "t", CancellationToken.None).WaitAsync(TimeSpan.FromSeconds(20));
    }

    private const string GivenBack =
        """{"id":"x","ok":false,"error":{"code":"MODAL_BLOCKED","message":"Revit shows the dialog 'Exporting'","details":{"started":false,"dialog":"Exporting"}}}""";

    /// <summary>The Bridge cannot see the progress bar of a WPF window: after 10 s it gives the call back, although Revit goes on by itself.</summary>
    [Theory]
    [InlineData("doc_info", "doc_info,doc_info")]
    [InlineData("model_set_values", "doc_info,doc_info,model_set_values,doc_info,model_set_values")] // also when it already waits with the question which document it is
    public async Task ACallBehindAProgressWindow_IsSentAgain(string tool, string calls)
    {
        var readiness = new WatchOnlyReadiness(new HandledDialog { Hwnd = "0x1", Title = "x" }) { Clears = true };
        var (r, sent) = await CallBehindADialog(tool, calls.Split(',').Length, readiness);

        Assert.False(r.IsError, (r.Content[0] as TextContent)?.Text);
        Assert.Equal(calls, string.Join(",", sent));
    }

    [Fact]
    public async Task ACallBehindAQuestion_IsGivenBack()
    {
        var readiness = new WatchOnlyReadiness(new HandledDialog { Hwnd = "0x1", Title = "x" }) { Clears = false };
        var (r, sent) = await CallBehindADialog("doc_info", 1, readiness);

        Assert.Equal("MODAL_BLOCKED", r.ErrorCode);
        Assert.Equal(["doc_info"], sent);
    }

    /// <summary>Calls <paramref name="tool"/> on a Bridge that gives the first call of each tool back and answers the others.</summary>
    private static async Task<(ToolResult Result, List<string> Sent)> CallBehindADialog(string tool, int calls, IRevitReadiness readiness)
    {
        var pipe = BridgeClientProtocolTests.NewPipeName();
        await using var sp = BridgeGatewayToolsTests.BuildGateway(out var paths, pipe, configure: s => s.AddSingleton<IRevitReadiness>(readiness));
        var copy = Path.Combine(paths.RunsDir, "r1", "model.rvt");
        var sent = new List<string>();
        string Answer(byte[] header, string json)
        {
            var name = JsonDocument.Parse(json).RootElement.GetProperty("tool").GetString()!;
            var first = !sent.Contains(name);
            sent.Add(name);
            return first ? GivenBack : "{\"id\":\"x\",\"ok\":true,\"result\":" + JsonSerializer.Serialize(new { title = "m", path = copy }) + "}";
        }

        var server = Task.WhenAll(Enumerable.Range(0, calls).Select(_ => BridgeClientProtocolTests.RunFakeBridge(pipe, Answer)).ToList());
        object args = tool == "doc_info" ? new { pid = Pid } : new { pid = Pid, changes = new[] { new { ids = new[] { 1 }, set = new { Comments = "x" } } } };
        var r = await sp.GetRequiredService<ToolRegistry>().InvokeAsync(tool, JsonSerializer.SerializeToElement(args), "t", CancellationToken.None);
        await server.WaitAsync(TimeSpan.FromSeconds(20));
        return (r, sent);
    }

    [Fact]
    public async Task DocOpen_SafeDismissesHarmlessDialogsWhileWaiting_AfterTheRules_AndListsThem()
    {
        var readiness = new DismissingReadiness(
            rule: new HandledDialog { Hwnd = "0xA1", Title = "Unresolved References", Button = "Ignore and continue", By = "rule: Unresolved References -> Ignore and continue", DialogClosed = true },
            dismissed: new HandledDialog
            {
                Hwnd = "0xB2", Title = "MyAddin.App - MyProject", Button = "Để sau", ButtonId = "CommandLink_1002", By = "safe_dismiss: doc_open",
                Method = "tdm_click_button", DialogClosed = true, SafeDismiss = new SafeDismissInfo { Operation = "doc_open", Text = "update available" },
            });
        var pipe = BridgeClientProtocolTests.NewPipeName();
        var server = BridgeClientProtocolTests.RunFakeBridge(pipe, (_, _) =>
        {
            Thread.Sleep(TimeSpan.FromSeconds(4)); // long enough for two watcher ticks (1.5 s each)
            return "{\"id\":\"x\",\"ok\":true,\"result\":{\"opened\":true}}";
        });

        await using var sp = BridgeGatewayToolsTests.BuildGateway(out var paths, pipe, configure: s => s.AddSingleton<IRevitReadiness>(readiness));
        var copy = Path.Combine(paths.RunsDir, "r1", "model.rvt");
        var r = await sp.GetRequiredService<ToolRegistry>().InvokeAsync("doc_open", JsonSerializer.SerializeToElement(new { pid = Pid, path = copy }), "t", CancellationToken.None);
        await server;

        Assert.False(r.IsError, (r.Content[0] as TextContent)?.Text);
        var handled = r.Structured!.Value.GetProperty("handled_dialogs").EnumerateArray().ToList();
        var dismissed = Assert.Single(handled, h => h.GetProperty("by").GetString() == "safe_dismiss: doc_open");
        Assert.Equal("Để sau", dismissed.GetProperty("button").GetString());
        Assert.Equal("doc_open", dismissed.GetProperty("safe_dismiss").GetProperty("operation").GetString());
        Assert.Contains(handled, h => h.GetProperty("hwnd").GetString() == "0xA1");

        Assert.NotEmpty(readiness.DismissCalls);
        Assert.All(readiness.DismissCalls, c => Assert.Equal((Pid, "doc_open"), (c.Pid, c.Operation)));
        Assert.Contains("0xA1", readiness.DismissCalls.First().Skip); // a rule just answered it: not dismissed in the same pass
    }

    [Fact]
    public async Task DocOpen_FailsAfterASafeDismiss_TheErrorDetailsListIt()
    {
        var readiness = new DismissingReadiness(
            rule: null,
            dismissed: new HandledDialog { Hwnd = "0xC3", Title = "Add-in", Button = "Cancel", By = "safe_dismiss: doc_open", DialogClosed = true, SafeDismiss = new SafeDismissInfo { Operation = "doc_open" } });
        var pipe = BridgeClientProtocolTests.NewPipeName();
        var server = BridgeClientProtocolTests.RunFakeBridge(pipe, (_, _) =>
        {
            Thread.Sleep(TimeSpan.FromSeconds(2.5));
            return "{\"id\":\"x\",\"ok\":false,\"error\":{\"code\":\"CONFLICT\",\"message\":\"The open was cancelled.\",\"details\":{\"running_tool\":\"doc_open\"}}}";
        });

        await using var sp = BridgeGatewayToolsTests.BuildGateway(out var paths, pipe, configure: s => s.AddSingleton<IRevitReadiness>(readiness));
        var copy = Path.Combine(paths.RunsDir, "r1", "model.rvt");
        var r = await sp.GetRequiredService<ToolRegistry>().InvokeAsync("doc_open", JsonSerializer.SerializeToElement(new { pid = Pid, path = copy }), "t", CancellationToken.None);
        await server;

        Assert.True(r.IsError);
        Assert.Equal("CONFLICT", r.ErrorCode);
        var details = r.Structured!.Value.GetProperty("details");
        Assert.Equal("safe_dismiss: doc_open", details.GetProperty("handled_dialogs")[0].GetProperty("by").GetString());
        Assert.Equal("doc_open", details.GetProperty("error_details").GetProperty("running_tool").GetString());
    }

    /// <summary>Rule pass returns <paramref name="rule"/> on the first tick only; the safe-dismiss pass returns <paramref name="dismissed"/> once.</summary>
    private sealed class DismissingReadiness(HandledDialog? rule, HandledDialog dismissed) : IRevitReadiness
    {
        private int _ruleTicks;
        private int _dismissTicks;

        public ConcurrentQueue<(int Pid, string Operation, HashSet<string> Skip)> DismissCalls { get; } = new();

        public IReadOnlyList<HandledDialog> AnswerRuledDialogs(int pid, IReadOnlySet<string>? skipHwnds = null) =>
            rule is not null && Interlocked.Increment(ref _ruleTicks) == 1 ? new[] { rule } : Array.Empty<HandledDialog>();

        public IReadOnlyList<HandledDialog> SafeDismissDialogs(int pid, string operation, IReadOnlySet<string>? skipHwnds = null)
        {
            DismissCalls.Enqueue((pid, operation, skipHwnds is null ? new HashSet<string>() : new HashSet<string>(skipHwnds)));
            return Interlocked.Increment(ref _dismissTicks) == 1 ? new[] { dismissed } : Array.Empty<HandledDialog>();
        }

        public RevitSnapshot Detect(int pid) => throw new NotSupportedException();

        public RevitState GetState(int pid, bool includeDetails = true, string? screenshotDir = null) => throw new NotSupportedException();

        public Task<ReadinessResult> WaitReadyAsync(int pid, ReadinessOptions options, CancellationToken cancellationToken) => throw new NotSupportedException();

        public DialogClickResult HandleDialog(int pid, IntPtr hwnd, string button, bool discardChanges, TimeSpan verifyTimeout, string by = "revit_handle_dialog") => throw new NotSupportedException();

        public void EnsureNoBlockers(int pid)
        {
        }

        public IDisposable AcquireActionLock(int pid) => new MemoryStream();
    }

    /// <summary>Only the watcher entry point is real: returns <paramref name="dialog"/> on every tick unless its hwnd is skipped.</summary>
    private sealed class WatchOnlyReadiness(HandledDialog? dialog, HandledDialog? reminder = null) : IRevitReadiness
    {
        /// <summary>A dialog that the gateway may not answer.</summary>
        public RawBlocker? Blocker { get; init; }

        public bool Clears { get; init; }

        /// <summary>What the first <see cref="LooksWithoutButtons"/> looks give instead of the answered dialog.</summary>
        public HandledDialog? NotYet { get; init; }

        public int LooksWithoutButtons { get; init; }

        public bool ClearsByItself(int pid) => Clears;

        public ConcurrentQueue<int> Pids { get; } = new();

        public ConcurrentQueue<(int Pid, string Operation)> ReminderCalls { get; } = new();

        public HandledDialog? DismissSaveReminder(int pid, string operation)
        {
            ReminderCalls.Enqueue((pid, operation));
            return ReminderCalls.Count == 1 ? reminder : null;
        }

        public ConcurrentQueue<HashSet<string>> Skips { get; } = new();

        public IReadOnlyList<HandledDialog> AnswerRuledDialogs(int pid, IReadOnlySet<string>? skipHwnds = null)
        {
            Pids.Enqueue(pid);
            Skips.Enqueue(skipHwnds is null ? new HashSet<string>() : new HashSet<string>(skipHwnds));
            return dialog is null || skipHwnds?.Contains(dialog.Hwnd) == true ? Array.Empty<HandledDialog>() : new[] { Pids.Count <= LooksWithoutButtons ? NotYet! : dialog };
        }

        public RevitSnapshot Detect(int pid) => new(pid, true, "Revit", null, Blocker is null ? [] : [Blocker]);

        public RevitState GetState(int pid, bool includeDetails = true, string? screenshotDir = null) => throw new NotSupportedException();

        public Task<ReadinessResult> WaitReadyAsync(int pid, ReadinessOptions options, CancellationToken cancellationToken) => throw new NotSupportedException();

        public DialogClickResult HandleDialog(int pid, IntPtr hwnd, string button, bool discardChanges, TimeSpan verifyTimeout, string by = "revit_handle_dialog") => throw new NotSupportedException();

        public void EnsureNoBlockers(int pid)
        {
        }

        public IDisposable AcquireActionLock(int pid) => new MemoryStream();
    }
}
