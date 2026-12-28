using System.Windows;
using System.Windows.Automation.Peers;
using System.Windows.Automation.Provider;
using System.Windows.Controls;
using System.Windows.Documents;
using System.Windows.Interop;
using RevitAgent.Core.Revit;
using RevitAgent.Core.Tools;
using RevitAgent.Core.Ui;
using RevitAgent.Tests.Host;
using Forms = System.Windows.Forms;

namespace RevitAgent.Tests.Ui;

/// <summary>
/// Which words of a dialog decide whether ui_* actions are refused (live finding 2026-11-25: Revit's Schedule
/// Properties form was refused because of its "Delete" / "Delete Field" function buttons).
/// </summary>
public class UiSafetyClassificationTests
{
    /// <param name="isForm">It has a list, tree, combo box, tab or grid.</param>
    private static void Check(string title, string[] texts, string[] buttons, bool isForm, params DialogTextBox[] textBoxes) =>
        UiSafety.EnsureAllowed(title, new DialogContent(texts, buttons, isForm, textBoxes), modal: true);

    private static DialogTextBox ReadOnly(string? text, bool multiLine = false) => new(true, multiLine, text);

    private static DialogTextBox Editable(string? text, bool multiLine = false) => new(false, multiLine, text);

    /// <summary>Seen live on 2026-12-25: ui_keys sent ENTER to this one, because its message stands in a text box and was not read.</summary>
    [Theory]
    [InlineData(false)]
    [InlineData(true)] // after "Expand >>" it also shows a tree of the elements
    public void RevitWarning_WhoseMessageIsInATextBox_IsRefused(bool expanded)
    {
        var ex = Assert.Throws<GatewayException>(() => Check(
            "Autodesk Revit 2024",
            new[] { "Warning" },
            new[] { "OK", "Cancel", "Show", "More Info", "Expand >>" },
            expanded,
            ReadOnly("Along with the selection, 319 elements and 4 views will be deleted.\r\nView Floor Plan : L1 - Block A will be deleted.", multiLine: true)));
        Assert.Equal("PERMISSION_DENIED", ex.Code);
    }

    [Theory]
    [InlineData("Delete the old pipe before mounting the new one.")]
    [InlineData("Lấy chữ ký của chủ đầu tư")]
    [InlineData("License plate recognition camera")]
    public void WhatSomebodyTyped_IsNoMessage_AlsoWhenTheTextBoxIsTheOnlyInput(string typed)
    {
        Check("Edit Type", new[] { "Comments:" }, new[] { "OK", "Cancel" }, true, Editable(typed));
        Check("Edit Text", [], new[] { "OK", "Cancel" }, false, Editable(typed, multiLine: true)); // Revit's window for a multi-line parameter
        Check("Edit Text", [], new[] { "Delete", "Cancel" }, false, Editable(typed)); // it is a form: its buttons are commands
    }

    [Theory]
    [InlineData("Security Devices", false, false)] // the category of an element (live finding 2026-11-20)
    [InlineData("D:\\Projects\\Replace\\Tower.rvt", false, false)]
    [InlineData("Delete it?", true, true)]
    [InlineData("Delete it?\nIt is used.", false, true)]
    [InlineData("319 elements and 4 views will be deleted along with the selection.", false, true)]
    public void ReadOnlyTextBoxOfAForm_CountsWhenItIsAMessage_NotAsAField(string text, bool multiLine, bool refused)
    {
        void Form() => Check("Properties", new[] { "Name:" }, new[] { "OK", "Cancel" }, true, ReadOnly(text, multiLine));
        void Prompt() => Check("Properties", new[] { "Name:" }, new[] { "OK", "Cancel" }, false, ReadOnly(text, multiLine));

        Assert.Equal(refused, Record.Exception(Form) is GatewayException);
        Assert.IsType<GatewayException>(Record.Exception(Prompt)); // nothing else is there: it is the message
    }

    /// <summary>An add-in with a log ("3 old sheets deleted") must stay usable: a window with a combo box or an open text box is filled in, not answered.</summary>
    [Theory]
    [InlineData(true, false)]
    [InlineData(false, true)]
    public void LogOfAnAddIn_DoesNotLockItsWindow(bool comboBox, bool editableBox)
    {
        var log = ReadOnly("12:01 3 old sheets deleted\r\n12:02 19 sheets created, 2 views replaced", multiLine: true);
        var boxes = editableBox ? new[] { log, Editable("Block 11") } : new[] { log };
        UiSafety.EnsureAllowed("Sheet Maker", new DialogContent(["Progress"], ["Create", "Delete", "Close"], true, boxes, comboBox), modal: true);
        Assert.Throws<GatewayException>(() => UiSafety.EnsureAllowed("Sheet Maker", new DialogContent(["Progress"], ["Create", "Delete", "Close"], true, [log]), modal: true));
    }

    [Fact]
    public void MessageThatCouldNotBeRead_RefusesAPrompt_AndSaysWhy()
    {
        var ex = Assert.Throws<GatewayException>(() => Check("Purge", new[] { "Note" }, new[] { "OK", "Cancel" }, false, ReadOnly(null, multiLine: true)));
        Assert.Equal("PERMISSION_DENIED", ex.Code);
        Assert.Contains("could not be read", ex.Message);

        // Next to a tree it would be refused with "delete" in it, so also when nobody knows what is in it. In a window to fill in it is data.
        Assert.Throws<GatewayException>(() => Check("Purge", new[] { "Note" }, new[] { "OK", "Cancel" }, true, ReadOnly(null, multiLine: true)));
        Check("Purge", new[] { "Note" }, new[] { "OK", "Cancel" }, true, ReadOnly(null, multiLine: true), Editable("Block 11"));
    }

    /// <summary>
    /// Seen once on 2026-12-25 on a busy machine: UI Automation left the text box of the warning out, without an error, and ENTER would have gone in.
    /// So the native texts count as well, and a prompt that did not come back completely is refused.
    /// </summary>
    [Fact]
    public void PromptThatDidNotComeBackCompletely_IsRefused_UnlessItsNativeTextsWereRead()
    {
        static string? Refusal(DialogContent content, bool modal = true) => Record.Exception(() => UiSafety.EnsureAllowed("Autodesk Revit 2024", content, modal))?.Message;

        Assert.Contains("could not be read", Refusal(DialogContent.Unread));
        Assert.Contains("could not be read", Refusal(new DialogContent(["Warning"], ["OK", "Cancel"], false, [], Complete: false)));
        Assert.Null(Refusal(new DialogContent(["Name:"], ["OK", "Cancel"], true, [], Complete: false))); // a big form is seldom read to its end
        Assert.Null(Refusal(DialogContent.Unread, modal: false)); // no question: a window that stays open beside Revit

        var missed = new DialogContent(["Warning"], ["OK", "Cancel"], false, []);
        Assert.Null(Refusal(missed));
        Assert.Contains("'delete'", Refusal(missed.With(["Warning"], [ReadOnly(Message, multiLine: true)])));
        Assert.Contains("'delete'", Refusal(DialogContent.Unread.With([Message], [])));
        Assert.Null(Refusal(DialogContent.Unread.With(["The walls overlap."], [])));
        Assert.Contains("could not be read", Refusal(DialogContent.Unread.With(["The walls overlap."], [], wholeDialog: false))); // the rest of it is drawn by WPF
        Assert.Contains("'delete'", Refusal(new DialogContent([Message], ["OK", "Cancel"], false, [], Complete: false))); // trying again would not help
    }

    private const long Multiline = 0x0004;
    private const long EsReadOnly = 0x0800;
    private const long TabStop = 0x00010000;

    [Theory]
    [InlineData(true, 0L, null, true)] // the value pattern first
    [InlineData(false, EsReadOnly, true, false)]
    [InlineData(null, EsReadOnly, null, true)] // then the style of a native edit
    [InlineData(null, Multiline | TabStop, true, false)]
    [InlineData(false, Multiline, null, true)] // Revit's warnings: not marked read-only, but the TAB key does not go there
    [InlineData(false, Multiline, false, true)]
    [InlineData(false, Multiline | TabStop, null, false)] // Revit's window for a multi-line parameter
    [InlineData(false, 0L, null, false)] // the cell of a grid that is being edited has no tab stop either
    [InlineData(null, null, true, true)] // then the text pattern
    [InlineData(null, null, false, false)]
    [InlineData(null, null, null, true)] // nothing tells: its text is checked
    public void TextBox_IsReadOnly_AsTheFirstSourceSaysThatKnows(bool? valuePattern, long? style, bool? textPattern, bool expected) =>
        Assert.Equal(expected, DialogTextBox.IsReadOnly(valuePattern, style, textPattern));

    [Theory]
    [InlineData(null)]
    [InlineData(false)]
    public void TextBox_ThatNeverGetsTheKeyboard_IsNoInput(bool? valuePattern) =>
        Assert.True(DialogTextBox.IsReadOnly(valuePattern, editStyle: null, textPattern: false, focusable: false));

    // ---------------------------------------------------------------- real text boxes

    private const string Message = "Along with the selection, 319 elements and 4 views will be deleted.";

    /// <summary>The same words in the same control: a message when only the application can write there, else input.</summary>
    [Theory]
    [InlineData("WPF TextBox")]
    [InlineData("WPF TextBox without the keyboard")] // not marked read-only
    [InlineData("WPF RichTextBox")]
    [InlineData("WinForms TextBox")]
    [InlineData("WinForms TextBox, one line")]
    [InlineData("WinForms RichTextBox")]
    [InlineData("Win32 edit")]
    [InlineData("Win32 edit, one line")]
    [InlineData("Win32 edit of Revit's warnings")] // not marked read-only, no tab stop
    public async Task RealTextBox_IsAMessageWhenReadOnly_AndInputWhenNot(string kind)
    {
        await BothFind("delete", parent => TextBox(kind, readOnly: true, parent));
        await BothFind(null, parent => TextBox(kind, readOnly: false, parent));
    }

    private static object TextBox(string kind, bool readOnly, IntPtr parent)
    {
        switch (kind)
        {
            case "WPF TextBox":
                return new TextBox { IsReadOnly = readOnly, AcceptsReturn = true, TextWrapping = TextWrapping.Wrap, Text = Message };
            case "WPF TextBox without the keyboard":
                return new TextBox { Focusable = !readOnly, AcceptsReturn = true, TextWrapping = TextWrapping.Wrap, Text = Message };
            case "WPF RichTextBox":
                return new RichTextBox(new FlowDocument(new Paragraph(new Run(Message)))) { IsReadOnly = readOnly };
            case "WinForms RichTextBox":
                return new Forms.RichTextBox { ReadOnly = readOnly, Text = Message };
            case "WinForms TextBox" or "WinForms TextBox, one line":
                return new Forms.TextBox { ReadOnly = readOnly, Multiline = !kind.EndsWith("one line", StringComparison.Ordinal), Text = Message };
            default: // the control of Windows itself, as in Revit's own dialogs
                const long childVisible = 0x50000000;
                var marked = !kind.EndsWith("warnings", StringComparison.Ordinal);
                var style = childVisible | (kind.EndsWith("one line", StringComparison.Ordinal) ? 0 : Multiline) | (readOnly ? (marked ? EsReadOnly : 0) : TabStop);
                return CreateWindowEx(0, "EDIT", Message, (int)style, 0, 0, 300, 40, parent, IntPtr.Zero, IntPtr.Zero, IntPtr.Zero);
        }
    }

    [System.Runtime.InteropServices.DllImport("user32.dll", EntryPoint = "CreateWindowExW", CharSet = System.Runtime.InteropServices.CharSet.Unicode)]
    private static extern IntPtr CreateWindowEx(int exStyle, string className, string text, int style, int x, int y, int width, int height, IntPtr parent, IntPtr menu, IntPtr instance, IntPtr data);

    /// <summary>The log of an add-in in a window to fill in is data, for revit_handle_dialog too.</summary>
    [Fact]
    public async Task ReadOnlyBox_NextToAnInput_DoesNotLockTheWindow() =>
        await BothFind(null, _ =>
        {
            var form = new StackPanel();
            form.Children.Add(new TextBox { IsReadOnly = true, Text = Message });
            form.Children.Add(new TextBox { Text = "Block 11" });
            return form;
        });

    [Theory]
    [InlineData(1, "Everything is fine.", null)] // the second try reads it
    [InlineData(1, Message, "delete")]
    [InlineData(3, "Everything is fine.", null)] // the second look at the dialog reads it
    [InlineData(3, Message, "delete")]
    public async Task MessageThatFailsToRead_GetsMoreTries(int failures, string text, string? term) =>
        await BothFind(term, _ => new FailingTextBox(failures, text));

    [Fact]
    public async Task MessageThatNeverReads_IsRefused() => await BothMissAText(_ => new FailingTextBox(1000, "Everything is fine."));

    /// <summary>A read-only text box that throws the first times somebody asks for its text.</summary>
    private sealed class FailingTextBox(int failures, string text) : TextBox
    {
        protected override AutomationPeer OnCreateAutomationPeer() => new Peer(this, failures, text);

        private sealed class Peer(TextBox owner, int failures, string text) : TextBoxAutomationPeer(owner), IValueProvider
        {
            private int _reads;

            public bool IsReadOnly => true;

            public string Value => ++_reads <= failures ? throw new InvalidOperationException("busy") : text;

            public void SetValue(string value) => throw new NotSupportedException();

            public override object? GetPattern(PatternInterface pattern) => pattern == PatternInterface.Value ? this : null;
        }
    }

    /// <summary>A text box of WPF that does not say whether somebody types there or reads there. Taken for input, it made the warning a form.</summary>
    [Theory]
    [InlineData(Silence.Keyboard, "delete")] // the rest of it answers, so its text is checked
    [InlineData(Silence.Enabled, "delete")]
    [InlineData(Silence.Patterns, null)]
    [InlineData(Silence.Text, null)]
    public async Task TextBoxThatDoesNotSayWhatItIs_IsNoInput(Silence silence, string? term)
    {
        // Each time only the silent part could tell: that the box never gets the keyboard, or that it is marked read-only.
        object Box(IntPtr parent) => new MuteTextBox(silence) { Text = Message, IsReadOnly = term is null, Focusable = term is null };
        await (term is null ? BothMissAText(Box) : BothFind(term, Box));
    }

    public enum Silence
    {
        Keyboard,
        Enabled,
        Patterns,
        Text,
    }

    private sealed class MuteTextBox(Silence silence) : TextBox
    {
        protected override AutomationPeer OnCreateAutomationPeer() => new Peer(this, silence);

        private sealed class Peer(TextBox owner, Silence silence) : TextBoxAutomationPeer(owner), ITextProvider
        {
            protected override bool IsKeyboardFocusableCore() => silence == Silence.Keyboard ? throw new InvalidOperationException("busy") : base.IsKeyboardFocusableCore();

            protected override bool IsEnabledCore() => silence == Silence.Enabled ? throw new InvalidOperationException("busy") : base.IsEnabledCore();

            public ITextRangeProvider DocumentRange => throw new InvalidOperationException("busy");

            public System.Windows.Automation.SupportedTextSelection SupportedTextSelection => System.Windows.Automation.SupportedTextSelection.None;

            public ITextRangeProvider[] GetSelection() => throw new InvalidOperationException("busy");

            public ITextRangeProvider[] GetVisibleRanges() => throw new InvalidOperationException("busy");

            public ITextRangeProvider RangeFromChild(IRawElementProviderSimple childElement) => throw new InvalidOperationException("busy");

            public ITextRangeProvider RangeFromPoint(Point screenLocation) => throw new InvalidOperationException("busy");

            public override object? GetPattern(PatternInterface pattern) => silence switch
            {
                Silence.Patterns => throw new InvalidOperationException("busy"),
                Silence.Text => pattern == PatternInterface.Text ? this : null,
                _ => base.GetPattern(pattern),
            };
        }
    }

    /// <summary>A dialog that is just built or torn down: "nothing forbidden in it" says nothing.</summary>
    [Fact]
    public async Task DialogWithNothingInIt_IsRefused() => await BothMissAText(_ => null);

    /// <summary>revit_handle_dialog reads the first 120 elements: what stands after them can be the message.</summary>
    [Fact]
    public async Task DialogWithMoreElementsThanAreRead_IsNotAnswered()
    {
        var (_, answer) = await AskBoth(_ =>
        {
            var many = new StackPanel();
            for (var i = 0; i < 130; i++)
            {
                many.Children.Add(new TextBlock { Text = "Wall " + i });
            }

            many.Children.Add(new TextBlock { Text = Message });
            return many;
        });
        Assert.True(answer.IsForbidden);
    }

    /// <summary>The label is there, but its text does not come back. One that is only slow is read by UI Automation, which waits longer.</summary>
    [Theory]
    [InlineData(false, "could not be read")]
    [InlineData(true, null)]
    public async Task LabelThatDoesNotAnswerInTime_RefusesTheDialog_UnlessUiAutomationReadIt(bool answers, string? expected)
    {
        var refusal = await RefusalOf(parent => new BusyLabel(Label("The walls overlap.", parent), () => Thread.Sleep(600), answers));
        if (expected is null)
        {
            Assert.Null(refusal);
        }
        else
        {
            Assert.Contains(expected, refusal);
        }
    }

    [Fact]
    public async Task DialogWhoseControlsChangeWhileItIsRead_IsRefused() =>
        Assert.Contains("could not be read", await RefusalOf(parent => new BusyLabel(Label("The walls overlap.", parent), () => Label(string.Empty, parent), answers: true)));

    private static IntPtr Label(string text, IntPtr parent) =>
        CreateWindowEx(0, "STATIC", text, 0x50000000, 0, 0, 300, 40, parent, IntPtr.Zero, IntPtr.Zero, IntPtr.Zero);

    /// <summary>A native control in which something happens each time somebody asks for its text.</summary>
    internal sealed class BusyLabel : Forms.NativeWindow
    {
        private readonly Action _asked;
        private readonly bool _answers;

        public BusyLabel(IntPtr hwnd, Action asked, bool answers)
        {
            (_asked, _answers) = (asked, answers);
            AssignHandle(hwnd);
        }

        protected override void WndProc(ref Forms.Message m)
        {
            const int getText = 0x000D, getTextLength = 0x000E;
            if (m.Msg == getText)
            {
                _asked();
            }

            if (_answers || m.Msg is not (getText or getTextLength))
            {
                base.WndProc(ref m);
            }
        }
    }

    [System.Runtime.InteropServices.DllImport("user32.dll")]
    private static extern IntPtr SetParent(IntPtr child, IntPtr parent);

    [System.Runtime.InteropServices.DllImport("user32.dll")]
    private static extern bool ShowWindow(IntPtr hwnd, int command);

    /// <summary>
    /// The guard of the ui_* tools and that of revit_handle_dialog, which reads in another way, both refuse the warning for this term, or both let it
    /// through (null). On a busy PC a dialog is not always read within the time limit: that is a refusal too, and the caller asks again. So does this,
    /// each time with a new dialog. But a warning that gets through once is a fault, however busy the PC is.
    /// </summary>
    private static async Task BothFind(string? term, Func<IntPtr, object?> textBox)
    {
        for (var tries = 1; ; tries++)
        {
            var (refusal, answer) = await AskBoth(textBox);
            if (term is not null)
            {
                Assert.NotNull(refusal);
                Assert.True(answer.IsForbidden);
            }

            if (tries < 3 && (refusal?.Contains(NotRead) == true || answer.ForbiddenTerm == "incomplete read"))
            {
                continue;
            }

            if (term is null)
            {
                Assert.Null(refusal);
            }
            else
            {
                Assert.Contains($"'{term}'", refusal);
            }

            Assert.Equal(term, answer.ForbiddenTerm);
            return;
        }
    }

    private static async Task BothMissAText(Func<IntPtr, object?> textBox)
    {
        var (refusal, answer) = await AskBoth(textBox);
        Assert.Contains(NotRead, refusal);
        Assert.True(answer.IsForbidden);
    }

    private const string NotRead = "could not be read";

    /// <summary>
    /// Why input into a warning with this text box is refused, or null. The dialog is far outside the screen and is shown without the focus.
    /// </summary>
    private static async Task<string?> RefusalOf(Func<IntPtr, object?> textBox) => (await AskBoth(textBox)).Refusal;

    /// <param name="textBox">Gives an element of WPF, a control of WinForms, or anything else for a native control it made itself; null: the dialog stays empty.</param>
    private static async Task<(string? Refusal, DialogSafetyVerdict Answer)> AskBoth(Func<IntPtr, object?> textBox)
    {
        const string title = "Autodesk Revit 2024";
        const int showNoActivate = 8;
        Exception? refusal = null;
        DialogSafetyVerdict? answer = null;
        await UiThread.RunAsync(async () =>
        {
            using var dialog = new HwndSource(new HwndSourceParameters(title, 500, 300)
            {
                PositionX = -20000,
                PositionY = -20000,
                WindowStyle = unchecked((int)0x80000000), // WS_POPUP
                ExtendedWindowStyle = 0x08000080, // WS_EX_NOACTIVATE | WS_EX_TOOLWINDOW
            });
            var box = textBox(dialog.Handle);
            var controls = new List<Forms.Control>();
            if (box is UIElement element)
            {
                var panel = new StackPanel();
                foreach (var child in new[] { new TextBlock { Text = "Warning" }, element, new Button { Content = "OK" }, new Button { Content = "Cancel" } })
                {
                    panel.Children.Add(child);
                }

                dialog.RootVisual = panel;
            }
            else if (box is not null)
            {
                controls.AddRange([new Forms.Label { Text = "Warning" }, new Forms.Button { Text = "OK" }, new Forms.Button { Text = "Cancel" }]);
                if (box is Forms.Control control)
                {
                    controls.Add(control);
                }

                controls.ForEach(c => SetParent(c.Handle, dialog.Handle));
            }

            ShowWindow(dialog.Handle, showNoActivate);
            var window = UiFixTests.Win(dialog.Handle, title, cls: "#32770");
            refusal = await UiFixTests.InAction(op => Record.Exception(() => UiSafety.EnsureActionAllowed(op, window)));
            answer = await Task.Run(() => RevitReadiness.VerdictOf(title, DialogInspector.Inspect(Win32Windows.Describe(dialog.Handle)!, TimeSpan.FromSeconds(5))));

            // Nothing else holds the controls, and WinForms destroys the window of a collected one: in a full Release run on 2026-12-27 the
            // dialog was empty before it was read, and nothing was left to refuse.
            controls.ForEach(c => c.Dispose());
            GC.KeepAlive(box);
        });
        return (refusal?.Message, answer!);
    }

    [Fact]
    public void Form_WithDeleteFunctionButtons_IsAllowed()
    {
        Check(
            "Schedule Properties",
            new[] { "Select available fields from:", "Available fields:", "Scheduled fields (in order):" },
            new[] { "Edit", "Delete", "Add", "Remove", "Delete Field", "OK", "Cancel" },
            isForm: true);
    }

    [Fact]
    public void Prompt_WhoseOnlyForbiddenWordIsTheAnswerButton_IsRefused()
    {
        var ex = Assert.Throws<GatewayException>(() =>
            Check("Revit", new[] { "Are you sure?" }, new[] { "Delete", "Cancel" }, isForm: false));
        Assert.Equal("PERMISSION_DENIED", ex.Code);
    }

    [Fact]
    public void Form_WithForbiddenStaticText_IsStillRefused()
    {
        var ex = Assert.Throws<GatewayException>(() =>
            Check("Add-in options", new[] { "The publisher of this add-in could not be verified." }, new[] { "OK" }, isForm: true));
        Assert.Equal("PERMISSION_DENIED", ex.Code);
    }

    [Fact]
    public void Form_WithForbiddenTitle_IsStillRefused()
    {
        Assert.Throws<GatewayException>(() =>
            Check("Security - Unsigned Add-In", Array.Empty<string>(), new[] { "Load Once" }, isForm: true));
    }
}
