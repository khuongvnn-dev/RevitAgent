using System.Runtime.InteropServices;
using RevitAgent.Core.Revit;
using RevitAgent.Core.Tools;
using RevitAgent.Core.Ui;
using RevitAgent.Tests.Host;
using RevitAgent.Tests.Ui;

namespace RevitAgent.Tests.Revit;

/// <summary>
/// Revit's "Expand >>" hides a warning and shows a second dialog that it owns: a tree of the elements and the same OK, but not the message.
/// Seen live on 2026-12-25: revit_handle_dialog pressed that OK, and a level with 319 elements and 4 views was gone (in a sandbox copy).
/// </summary>
public class ExpandedWarningTests
{
    private const string Title = "Autodesk Revit 2024";
    private const string Message = "Along with the selection, 319 elements and 4 views will be deleted.";

    [Theory]
    [InlineData(false, Message, true)]
    [InlineData(false, "The highlighted walls overlap.", false)]
    [InlineData(true, Message, false)] // both are on the screen: each is judged by itself
    public async Task TheMessageOfTheHiddenDialog_CountsForTheOneThatTookItsPlace(bool firstIsVisible, string message, bool forbidden)
    {
        await UiThread.RunAsync(async () =>
        {
            const int popup = unchecked((int)0x80C00000), child = 0x40000000, visible = 0x10000000, multiLine = 0x0004;
            const int showNoActivate = 8;
            var first = Create("#32770", Title, popup, IntPtr.Zero);
            var second = Create("#32770", Title, popup, first);
            try
            {
                Create("EDIT", message, child | visible | multiLine, first);
                Create("STATIC", "Delete it?", child, first); // never shown, so it says nothing about this warning
                Create("STATIC", "To highlight an element in the graphics window, select it in this tree.", child | visible, second);
                Create("BUTTON", "OK", child | visible, second, id: 1);
                Create("BUTTON", "Cancel", child | visible, second, id: 3);
                if (firstIsVisible)
                {
                    ShowWindow(first, showNoActivate);
                }

                ShowWindow(second, showNoActivate);

                await Task.Run(() =>
                {
                    var window = Win32Windows.Describe(second)!;
                    var details = DialogInspector.Inspect(window, TimeSpan.FromSeconds(2));
                    Assert.Equal(forbidden, DialogSafety.ClassifyDialog(window.Title, details).IsForbidden);
                    Assert.Equal(!firstIsVisible, details.Texts.Contains(message)); // the agent and the owner read it too
                    Assert.DoesNotContain("Delete it?", details.Texts);
                    Assert.Contains(details.Buttons, b => b.Text == "OK");
                });

                var refusal = await UiFixTests.InAction(op => Record.Exception(() => UiSafety.EnsureActionAllowed(op, UiFixTests.Win(second, Title, owner: first, cls: "#32770"))));
                Assert.Equal(forbidden, refusal is GatewayException);
            }
            finally
            {
                DestroyWindow(second);
                DestroyWindow(first);
            }
        });
    }

    /// <summary>Its message is there but does not come back (Revit is busy): no "nothing forbidden", also not when the tree of the elements makes the second dialog a form.</summary>
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task AMessageOfTheHiddenDialogThatCouldNotBeRead_RefusesTheOneThatTookItsPlace(bool form)
    {
        await UiThread.RunAsync(async () =>
        {
            const int popup = unchecked((int)0x80C00000), child = 0x40000000, visible = 0x10000000, multiLine = 0x0004;
            const int showNoActivate = 8;
            var first = Create("#32770", Title, popup, IntPtr.Zero);
            var second = Create("#32770", Title, popup, first);
            var message = new UiSafetyClassificationTests.BusyLabel(Create("EDIT", Message, child | visible | multiLine, first), () => Thread.Sleep(600), answers: false);
            try
            {
                Create("STATIC", "To highlight an element in the graphics window, select it in this tree.", child | visible, second);
                Create("BUTTON", "OK", child | visible, second, id: 1);
                Create("BUTTON", "Cancel", child | visible, second, id: 3);
                if (form)
                {
                    Create("COMBOBOX", string.Empty, child | visible, second);
                }

                ShowWindow(second, showNoActivate);

                var answer = await Task.Run(() => RevitReadiness.VerdictOf(Title, DialogInspector.Inspect(Win32Windows.Describe(second)!, TimeSpan.FromSeconds(2))));
                Assert.True(answer.IsForbidden);
                var refusal = await UiFixTests.InAction(op => Record.Exception(() => UiSafety.EnsureActionAllowed(op, UiFixTests.Win(second, Title, owner: first, cls: "#32770"))));
                Assert.Contains("could not be read", refusal?.Message);
            }
            finally
            {
                DestroyWindow(second);
                DestroyWindow(first);
                GC.KeepAlive(message);
            }
        });
    }

    private static IntPtr Create(string cls, string text, int style, IntPtr parent, int id = 0)
    {
        var hwnd = CreateWindowEx(0, cls, text, style, parent == IntPtr.Zero || cls == "#32770" ? -20000 : 10, 10, 300, 40, parent, new IntPtr(id), IntPtr.Zero, IntPtr.Zero);
        Assert.NotEqual(IntPtr.Zero, hwnd);
        return hwnd;
    }

    [DllImport("user32.dll", EntryPoint = "CreateWindowExW", CharSet = CharSet.Unicode)]
    private static extern IntPtr CreateWindowEx(int exStyle, string className, string text, int style, int x, int y, int width, int height, IntPtr parent, IntPtr menu, IntPtr instance, IntPtr data);

    [DllImport("user32.dll")]
    private static extern bool ShowWindow(IntPtr hwnd, int command);

    [DllImport("user32.dll")]
    private static extern bool DestroyWindow(IntPtr hwnd);
}
