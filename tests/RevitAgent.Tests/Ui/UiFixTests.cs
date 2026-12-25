using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Text.Json;
using System.Windows.Interop;
using System.Windows.Threading;
using Microsoft.Extensions.DependencyInjection;
using RevitAgent.Contracts.Protocol;
using RevitAgent.Core.Bridge;
using RevitAgent.Core.Tools;
using RevitAgent.Core.Ui;
using RevitAgent.Core.Ui.Script;
using RevitAgent.Tests.Bridge;

namespace RevitAgent.Tests.Ui;

/// <summary>Fixes found by the live ui_* runs; pure logic, no desktop input.</summary>
public class UiFixTests
{
    private static async Task<ToolResult> Keys(object args)
    {
        await using var sp = TestGateway.BuildProvider(out _);
        return await sp.GetRequiredService<ToolRegistry>().InvokeAsync(new ToolCall("ui_keys", JsonSerializer.SerializeToElement(args), "s"), CancellationToken.None);
    }

    [Theory]
    [InlineData(" ")]
    [InlineData("  ")]
    public async Task Keys_BlankStringIsAKey_NotAMissingArgument(string keys)
    {
        // A pid that cannot exist: the call stops at targeting, nothing is sent.
        var r = await Keys(new { pid = 999999999, keys });
        Assert.DoesNotContain("Missing required argument", JsonSerializer.Serialize(r));
    }

    [Fact]
    public async Task Keys_AbsentOrEmptyIsStillMissing()
    {
        foreach (var args in new object[] { new { pid = 999999999 }, new { pid = 999999999, keys = "" } })
        {
            var r = await Keys(args);
            Assert.Equal(GatewayErrorCodes.ValidationFailed, r.ErrorCode);
        }
    }

    // ---------------------------------------------------------------- disabled windows (TK-33, ST-09)

    internal static TopLevelWindow Win(long hwnd, string title, long owner = 0, bool enabled = true, string cls = "HwndWrapper") =>
        new(hwnd, 1, "app", title, cls, owner, enabled, 0, 0, 100, 100);

    [Fact]
    public void DisabledWindow_IsRefusedNamingTheModalWindowItOwns()
    {
        var main = Win(1, "Main", enabled: false);
        var ex = Assert.Throws<GatewayException>(() => UiSafety.EnsureAcceptsInput(main, new[] { Win(3, "Other"), Win(4, "Tool", owner: 9), main, Win(2, "Settings", owner: 1) }));
        Assert.Equal(GatewayErrorCodes.ModalBlocked, ex.Code);
        Assert.Contains("\"Settings\"", ex.Message);
    }

    [Fact]
    public void DisabledWindow_FindsADialogWithoutOwner_AndRefusesWhenNoneIsFound()
    {
        var main = Win(1, "Main", enabled: false);
        Assert.Contains("\"Ask\"", Assert.Throws<GatewayException>(() => UiSafety.EnsureAcceptsInput(main, new[] { main, Win(5, "Ask", cls: "#32770") })).Message);
        var none = Assert.Throws<GatewayException>(() => UiSafety.EnsureAcceptsInput(main, new[] { main, Win(3, "Other") }));
        Assert.Equal(GatewayErrorCodes.ModalBlocked, none.Code);
        Assert.DoesNotContain("\"Other\"", none.Message);
    }

    [Fact]
    public void EnabledWindow_IsAccepted_EvenWithOwnedWindows()
    {
        var main = Win(1, "Main");
        UiSafety.EnsureAcceptsInput(main, new[] { main, Win(2, "Modeless", owner: 1) });
    }

    [DllImport("user32.dll")]
    private static extern bool EnableWindow(IntPtr hwnd, bool enable);

    /// <summary>Runs <paramref name="work"/> as an input action that may go to the (fake) process of <see cref="Win"/>.</summary>
    internal static async Task<T> InAction<T>(Func<UiOp, T> work)
    {
        await using var sp = TestGateway.BuildProvider(out _, s => s.AddSingleton<IRevitProcessProbe>(new FakeRevitProbe().Add(1)));
        sp.GetRequiredService<Core.Policy.ActionGrantStore>().Grant(Core.Policy.GrantScope.Pid, 1, TimeSpan.FromMinutes(5));
        return await sp.GetRequiredService<UiAutomationService>().RunAsync("s", TimeSpan.FromSeconds(20), input: true, CancellationToken.None, work);
    }

    [Fact]
    public async Task WindowThatIsDisabledForAMoment_TakesTheAction()
    {
        // A window that is never shown, on a thread of its own: disabled, as the main window still is right after the click that closes its dialog.
        var made = new TaskCompletionSource<HwndSource>();
        var thread = new Thread(() =>
        {
            made.SetResult(new HwndSource(new HwndSourceParameters("Main") { WindowStyle = 0x08000000 })); // WS_DISABLED
            Dispatcher.Run();
        }) { IsBackground = true };
        thread.SetApartmentState(ApartmentState.STA);
        thread.Start();
        var window = await made.Task;
        try
        {
            var target = Win(window.Handle, "Main", enabled: false);
            _ = Task.Delay(500).ContinueWith(_ => EnableWindow(target.Handle, true), TaskScheduler.Default);

            Assert.True(await InAction(op =>
            {
                UiSafety.EnsureActionAllowed(op, target);
                return true;
            }));
        }
        finally
        {
            window.Dispatcher.InvokeShutdown();
        }
    }

    [Fact]
    public async Task WindowThatStaysDisabled_IsRefused_InTheTimeOfTheCall()
    {
        var took = await InAction(op =>
        {
            op.WaitUntil = DateTime.UtcNow.AddMilliseconds(200);
            var sw = Stopwatch.StartNew();
            var ex = Assert.Throws<GatewayException>(() => UiSafety.EnsureActionAllowed(op, Win(0x7FFFFFF1, "Main", enabled: false)));
            Assert.Equal(GatewayErrorCodes.ModalBlocked, ex.Code);
            return sw.Elapsed;
        });

        Assert.InRange(took, TimeSpan.FromMilliseconds(150), UiSafety.EnabledWait - TimeSpan.FromMilliseconds(500));
    }

    // ---------------------------------------------------------------- refs (ST-01)

    [Fact]
    public void RefNames_NeverStartAgain()
    {
        var store = new RefStore();
        var first = new[] { store.NextRef(), store.NextRef() };
        store.Replace("s", Win(1, "Main"));
        store.Replace("other", Win(2, "Child"));
        Assert.Equal(new[] { "e1", "e2" }, first);
        Assert.Equal("e3", store.NextRef());
        Assert.Equal("e1", new RefStore().NextRef());
    }

    // ---------------------------------------------------------------- index= in ui_find (FS-24)

    [Theory]
    [InlineData("type=ListItem", "a,b,c")]
    [InlineData("type=ListItem;index=0", "a")]
    [InlineData("type=ListItem;index=2", "c")]
    [InlineData("type=ListItem;index=3", "")]
    public void Index_KeepsOnlyThatMatch(string selector, string expected)
    {
        var matches = new List<string> { "a", "b", "c" };
        Selector.Parse(selector).ApplyIndex(matches);
        Assert.Equal(expected, string.Join(",", matches));
    }

    // ---------------------------------------------------------------- default snapshot (WS-10b)

    [Theory]
    [InlineData("Tree", false, "treeNodes", "", true)]
    [InlineData("DataGrid", true, "", "", true)]
    [InlineData("List", false, "", "Sheets", true)]
    [InlineData("Table", true, "", "", true)]
    [InlineData("List", false, "", "", false)]
    [InlineData("Pane", true, "scroller", "", false)]
    [InlineData("Group", false, "box", "Box", false)]
    public void Snapshot_KeepsScrollableOrNamedDataContainers(string type, bool scrolls, string id, string name, bool kept) =>
        Assert.Equal(kept, TreeSnapshot.IsDataContainer(type, scrolls, id, name));

    // ---------------------------------------------------------------- values that settle late (SC-06, SE-03)

    [Fact]
    public void ReadSettled_WaitsPastTheOldValue_AndStopsWhenStable()
    {
        var values = new Queue<int>(new[] { 0, 0, 6, 6, 99 });
        Assert.Equal(6, UiActions.ReadSettled(values.Dequeue, (a, b) => a == b && b != 0, TimeSpan.FromSeconds(5), _ => { }));
        Assert.Equal(99, Assert.Single(values));
    }

    [Fact]
    public void ReadSettled_GivesUpAtTheLimit_AndReadsOnceWhenAlreadyEnough()
    {
        Assert.Equal(7, UiActions.ReadSettled(() => 7, (_, _) => false, TimeSpan.FromMilliseconds(60), Thread.Sleep));
        int reads = 0;
        Assert.Equal(1, UiActions.ReadSettled(() => ++reads, (_, _) => false, TimeSpan.FromSeconds(5), _ => { }, v => v == 1));
    }

    // ---------------------------------------------------------------- run time budget (UR-24)

    [Fact]
    public void StepError_SaysWhenTheRunBudgetEndedIt()
    {
        Assert.Equal("run time budget exhausted: paused 2 of 9 ms", UiScriptRunner.TimedOutError("paused 2 of 9 ms", budgetOver: true));
        Assert.Equal("boom", UiScriptRunner.TimedOutError("boom", budgetOver: false));
    }
}
