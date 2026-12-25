using System.Diagnostics;
using RevitAgent.Contracts.Bridge;
using RevitAgent.Core.Revit;

namespace RevitAgent.Tests.Revit;

/// <summary>
/// Which windows count as blockers, without a desktop: the styles are the ones WPF, WinForms, Revit's docking library and the ribbon
/// really give their windows (read with GetWindowLongPtr).
/// </summary>
public class BlockerFinderTests
{
    private const int UiThread = 10;
    private const string Wpf = "HwndWrapper[Revit.exe;;0f5d1c1e-0000-0000-0000-000000000001]";
    private const string WinForms = "WindowsForms10.Window.8.app.0.3cc7433_r10_ad1";

    // GWL_STYLE without WS_VISIBLE / WS_DISABLED.
    private const long WpfNormal = 0x06CF0000;
    private const long WpfBorderless = 0x060F0000;
    private const long WpfPopup = 0x84000000;
    private const long RibbonFrame = 0x86080000;
    private const long FormNormal = 0x06CF0000;
    private const long FormWithoutControlBox = 0x06870000;
    private const long FormBorderless = 0x06010000;
    private const long NativePopup = 0x94000000;

    private const long ExAppWindow = 0x00040100;
    private const long ExLayered = 0x00080100;
    private const long ExToolWindow = 0x00000180;
    private const long ExPopup = 0x08000088; // WS_EX_NOACTIVATE | WS_EX_TOOLWINDOW | WS_EX_TOPMOST

    private static readonly IntPtr MainHwnd = new(0x100);
    private static readonly IntPtr BoxHwnd = new(0x200);
    private static readonly IntPtr HiddenOwner = new(0x900);

    [Theory]
    [InlineData(Wpf, WpfNormal, ExAppWindow, false)] // the real case: ShowDialog of a WPF window with neither a title nor an owner
    [InlineData(Wpf, WpfNormal, 0x100L, true)] // ShowInTaskbar = false gives it a hidden owner window
    [InlineData(Wpf, WpfBorderless, ExLayered, true)]
    [InlineData(Wpf, WpfBorderless, 0x000C0100L, false)]
    [InlineData(Wpf, WpfNormal, 0x00040180L, false)] // WindowStyle = ToolWindow
    [InlineData(WinForms, FormWithoutControlBox, 0x00050100L, false)]
    [InlineData(WinForms, FormBorderless, 0x00050000L, false)]
    [InlineData(WinForms, 0x06CB0000L, 0x00010180L, true)] // FixedToolWindow outside the taskbar
    public void WindowWithoutTitleAndOwner_WhileMainIsDisabled_IsTheModal(string className, long style, long exStyle, bool hiddenOwner)
    {
        var main = MainWindow(enabled: false);
        var box = Window(BoxHwnd, string.Empty, className, style, exStyle, hiddenOwner ? HiddenOwner : IntPtr.Zero);

        var raw = Assert.Single(Find(main, box));

        Assert.Equal(BlockerKinds.ModalWindow, raw.Kind);
        Assert.Equal(BoxHwnd, raw.Window.Hwnd);
        Assert.Equal(RevitStates.Modal, new RevitSnapshot(1, true, "Revit", main, new[] { raw }).State);
    }

    /// <summary>The Bridge and the gateway leave a window with a progress bar out: Revit goes on by itself.</summary>
    [Theory]
    [InlineData("msctls_progress32", true)]
    [InlineData("WindowsForms10.msctls_progress32.app.0.3307f1_r10_ad1", true)] // as WinForms really names it
    [InlineData("WindowsForms10.BUTTON.app.0.3307f1_r10_ad1", false)]
    public void ProgressBar_IsKnownByItsClass_AlsoInWinForms(string className, bool progress) =>
        Assert.Equal(progress, WindowClasses.IsProgressBar(className));

    [Fact]
    public void WindowWithoutTitle_WhileMainIsEnabled_IsNoBlocker()
    {
        Assert.Empty(Find(MainWindow(enabled: true), Window(BoxHwnd, string.Empty, Wpf, WpfNormal, ExAppWindow)));
    }

    public static TheoryData<string, string, string, long, long, bool> NotDialogs => new()
    {
        // what, title, class, style, exStyle, owned by the main window
        { "tooltip", "", "tooltips_class32", NativePopup, ExPopup, true },
        { "WinForms tooltip that carries its text", "Draws a wall", "WindowsForms10.tooltips_class32.app.0.3cc7433_r10_ad1", NativePopup, 0x88, false },
        { "WPF tooltip, menu or drop-down", "", Wpf, WpfPopup, ExPopup, false },
        { "WinForms menu", "", "WindowsForms10.Window.20808.app.0.3cc7433_r10_ad1", 0x86000000, 0x00010000, false },
        { "balloon of the ribbon's info center", "", Wpf, WpfBorderless, ExLayered, true },
        { "application menu of the ribbon", "", Wpf, 0x06080000, 0, true },
        { "torn-off ribbon panel", "", Wpf, RibbonFrame, 0x00080000, true },
        { "splash screen", "", "Afx:00007FF6:0", NativePopup, 0x8, false },
        { "splash screen with a title", "Autodesk Revit 2024", "Afx:00007FF6:0", NativePopup, 0x8, false },
        { "splash screen of WPF", "", "SplashScreen", NativePopup, 0x00080088, false },
        { "tool window of Revit without a title", "", "Afx:00007FF6:1", 0x94C80000, 0x80, true },
    };

    [Theory]
    [MemberData(nameof(NotDialogs))]
    public void SmallWindowsOfRevit_AreNotTakenForTheModal(string what, string title, string className, long style, long exStyle, bool ownedByMain)
    {
        var main = MainWindow(enabled: false);
        var w = Window(BoxHwnd, title, className, style, exStyle, ownedByMain ? MainHwnd : IntPtr.Zero);

        var raw = Assert.Single(Find(main, w));

        Assert.True(raw.Kind == BlockerKinds.Disabled, what);
        Assert.Equal(MainHwnd, raw.Window.Hwnd);
    }

    [Fact]
    public void TornOffRibbonPanel_EvenAsTheActivePopup_IsNotTheModal()
    {
        var raw = Assert.Single(Find(MainWindow(enabled: false), popup: BoxHwnd, windows: Window(BoxHwnd, string.Empty, Wpf, RibbonFrame, 0x00080000, MainHwnd)));
        Assert.Equal(BlockerKinds.Disabled, raw.Kind);
    }

    [Theory]
    [InlineData("Project Browser - Project1", true)]
    [InlineData("Project Browser - Project1", false)]
    [InlineData("", true)]
    public void FloatingPane_IsNotTheModal_ButAnOwnedDialogOfTheSameStyleIs(string title, bool active)
    {
        // Both are WPF windows with a caption that the main window owns; only the pane keeps its content in a WPF child window.
        var main = MainWindow(enabled: false);
        var w = Window(BoxHwnd, title, Wpf, WpfNormal, 0x100, MainHwnd);
        var popup = active ? BoxHwnd : MainHwnd;

        Assert.Equal(BlockerKinds.Disabled, Assert.Single(BlockerFinder.Find(new[] { w, main }, main, _ => popup, h => h == BoxHwnd)).Kind);
        Assert.Equal(BlockerKinds.ModalWindow, Assert.Single(BlockerFinder.Find(new[] { w, main }, main, _ => popup, _ => false)).Kind);
    }

    [Fact]
    public void WindowThatCannotTakeInput_IsNotTheModal()
    {
        var main = MainWindow(enabled: false);
        var box = Window(BoxHwnd, string.Empty, Wpf, WpfNormal, ExAppWindow);
        foreach (var w in new[]
                 {
                     box with { Enabled = false },
                     box with { Minimized = true },
                     box with { Title = "Add-in settings", Minimized = true },
                     box with { Width = 0 },
                     box with { ThreadId = UiThread + 1 }, // a modal window runs on the thread of the window it disables
                 })
        {
            Assert.Equal(BlockerKinds.Disabled, Assert.Single(Find(main, w)).Kind);
        }
    }

    [Fact]
    public void WindowsWithATitle_AreFoundAsBefore_TheActivePopupFirst()
    {
        var main = MainWindow(enabled: false);
        var other = Window(new IntPtr(0x300), "Export options", WinForms, FormNormal, 0x00050100);
        var active = Window(BoxHwnd, "Pick a level", Wpf, WpfNormal, ExAppWindow, MainHwnd);
        var native = Window(new IntPtr(0x400), string.Empty, "MyNativeBox", NativePopup, 0, MainHwnd);

        Assert.Equal(new[] { BoxHwnd, other.Hwnd }, Find(main, BoxHwnd, other, active).Select(b => b.Window.Hwnd));

        // An owned native window without a title or a caption still counts while it is the active popup.
        Assert.Equal(native.Hwnd, Assert.Single(Find(main, native.Hwnd, native)).Window.Hwnd);
    }

    [Fact]
    public void BoxOnTheUiThread_ComesBeforeAWindowOfAnotherThread()
    {
        var main = MainWindow(enabled: false);
        var progress = Window(new IntPtr(0x300), "Exporting...", Wpf, WpfNormal, ExAppWindow) with { ThreadId = UiThread + 1 };
        var box = Window(BoxHwnd, string.Empty, Wpf, WpfNormal, ExAppWindow);

        Assert.Equal(new[] { BoxHwnd, progress.Hwnd }, Find(main, progress, box).Select(b => b.Window.Hwnd));
    }

    [Fact]
    public void BoxOpenedByAnotherModal_OnlyTheBoxIsReported()
    {
        var main = MainWindow(enabled: false);
        var outer = Window(new IntPtr(0x300), "Pick a level", Wpf, WpfNormal, ExAppWindow, MainHwnd) with { Enabled = false };
        var box = Window(BoxHwnd, string.Empty, Wpf, WpfNormal, 0x100, outer.Hwnd);

        Assert.Equal(BoxHwnd, Assert.Single(Find(main, box, outer)).Window.Hwnd);
    }

    [Fact]
    public void StandardDialog_AndHungMain_AreReportedAsBefore()
    {
        var dialog = Window(BoxHwnd, "Autodesk Revit 2024", Win32Windows.DialogClass, 0x94C801C5, 0x00010101, MainHwnd);
        var box = Window(new IntPtr(0x300), string.Empty, Wpf, WpfNormal, ExAppWindow);

        Assert.Equal((BoxHwnd, BlockerKinds.Dialog), Pair(Assert.Single(Find(MainWindow(enabled: false), dialog, box))));
        Assert.Equal((BoxHwnd, BlockerKinds.Dialog), Pair(Assert.Single(Find(MainWindow(enabled: true), dialog))));
        Assert.Equal((MainHwnd, BlockerKinds.Hung), Pair(Assert.Single(Find(MainWindow(enabled: true) with { Hung = true }))));
        Assert.Equal(new[] { BlockerKinds.ModalWindow, BlockerKinds.Hung }, Find(MainWindow(enabled: false) with { Hung = true }, box).Select(b => b.Kind));
        Assert.Empty(BlockerFinder.Find(new[] { box }, null, h => h, _ => false)); // still starting: no main window yet
    }

    [Theory]
    [InlineData("", "(no title)")]
    [InlineData("  ", "(no title)")]
    [InlineData("Pick a level", "Pick a level")]
    public void Label_NamesAWindowWithoutATitle(string title, string expected) =>
        Assert.Equal(expected, Window(BoxHwnd, title, Wpf, WpfNormal, 0).Label);

    /// <summary>Revit's "Model Upgrade" has no progress bar and one button, like a question. Unlike a question, Revit computes behind it.</summary>
    [Fact]
    public void AProcessThatComputes_IsToldFromOneThatWaits()
    {
        var sample = TimeSpan.FromSeconds(1);
        using var stop = new CancellationTokenSource();
        var token = stop.Token;
        new Thread(() =>
        {
            while (!token.IsCancellationRequested)
            {
            }
        }) { IsBackground = true }.Start();
        Assert.True(RevitReadiness.Works(Environment.ProcessId, sample));
        stop.Cancel();

        using var idle = Process.Start(new ProcessStartInfo("ping", "-n 20 127.0.0.1") { UseShellExecute = false, CreateNoWindow = true, RedirectStandardOutput = true })!;
        Assert.False(RevitReadiness.Works(idle.Id, sample));
        idle.Kill();
        idle.WaitForExit();
        Assert.False(RevitReadiness.Works(idle.Id, sample)); // gone
    }

    private static (IntPtr, string) Pair(RawBlocker b) => (b.Window.Hwnd, b.Kind);

    private static IReadOnlyList<RawBlocker> Find(WindowInfo main, params WindowInfo[] windows) => Find(main, MainHwnd, windows);

    /// <summary>GetLastActivePopup returns the window itself when it owns no active popup.</summary>
    private static IReadOnlyList<RawBlocker> Find(WindowInfo main, IntPtr popup, params WindowInfo[] windows) =>
        BlockerFinder.Find(windows.Append(main).ToArray(), main, _ => popup, _ => false);

    private static WindowInfo MainWindow(bool enabled) =>
        Window(MainHwnd, "Autodesk Revit 2024.3 - [Project1 - Floor Plan: Level 1]", Wpf, 0x17CF0000, ExAppWindow) with { Enabled = enabled };

    private static WindowInfo Window(IntPtr hwnd, string title, string className, long style, long exStyle, IntPtr owner = default) =>
        new(hwnd, title, className, Visible: true, Enabled: true, Hung: false, Minimized: false, owner, 420, 180, style, exStyle) { ThreadId = UiThread };
}
