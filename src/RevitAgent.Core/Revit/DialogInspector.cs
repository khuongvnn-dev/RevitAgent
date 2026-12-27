using System.Diagnostics;
using System.Globalization;
using System.Text.RegularExpressions;
using RevitAgent.Contracts.Bridge;
using RevitAgent.Core.Revit.Native;
using RevitAgent.Core.Ui;

namespace RevitAgent.Core.Revit;

/// <summary>What the native controls of a window say, read without UI Automation.</summary>
/// <param name="Boxes">Text boxes nobody types into.</param>
/// <param name="Unread">The windows of labels and such boxes whose text did not come back in time: nobody knows what they say. A label has no Box.</param>
/// <param name="DrawsOwnTexts">The window (WPF) or a part of it (WPF, the content of a TaskDialog) has texts that only UI Automation can read.</param>
public sealed record NativeTexts(IReadOnlyList<string> Labels, IReadOnlyList<DialogTextBox> Boxes, IReadOnlyList<(IntPtr Window, DialogTextBox? Box)> Unread, bool DrawsOwnTexts)
{
    public static NativeTexts None { get; } = new([], [], [], false);

    public IEnumerable<string> All => Labels.Concat(Boxes.Select(b => b.Text ?? string.Empty));
}

/// <summary>
/// Reads the texts and buttons of a blocking window.
/// Classic dialogs (#32770 MessageBox etc.): Win32 child controls — Static/Edit text via WM_GETTEXT with
/// SendMessageTimeout, "Button" children with their real control ids.
/// TaskDialogs (#32770 + DirectUIHWND, Revit's TaskDialog): texts are windowless, button windows have id 0 —
/// texts and TaskDialog ids (AutomationId CommandButton_&lt;n&gt; / CommandLink_&lt;n&gt;) come from UI Automation
/// with a strict timeout; without UIA, the exact button windows can still be clicked (BM_CLICK).
/// Other modal windows (WPF): UI Automation buttons/texts with the same timeout; title only as last resort.
/// </summary>
public static class DialogInspector
{
    private const int MaxTextChars = 2000;
    private static readonly TimeSpan Win32TextBudget = TimeSpan.FromSeconds(2.5);
    private static readonly Regex TaskDialogId = new(@"^(CommandButton|CommandLink)_(\d+)$", RegexOptions.CultureInvariant | RegexOptions.Compiled);

    public static DialogDetails Inspect(WindowInfo window, TimeSpan uiaTimeout)
    {
        var controls = Win32Windows.VisibleChildren(window.Hwnd);
        var details = Read(window, uiaTimeout);
        return controls.SequenceEqual(Win32Windows.VisibleChildren(window.Hwnd))
            ? details
            : details with { Complete = false, Note = Join([.. details.Note is { } note ? [note] : Array.Empty<string>(), "the dialog changed while it was read"]) };
    }

    private static DialogDetails Read(WindowInfo window, TimeSpan uiaTimeout)
    {
        var children = Win32Windows.Children(window.Hwnd);
        var isTaskDialog = window.IsDialogClass && children.Any(c => c.ClassName == "DirectUIHWND");
        var win32Progress = children.Any(c => c.Visible && WindowClasses.IsProgressBar(c.ClassName));
        var notes = new List<string>();

        var hidden = TextsOfHiddenOwner(window);
        var texts = new List<string>(hidden.All);
        var typed = new List<string>();
        var win32Buttons = new List<(ChildControl Control, string Text)>();
        var unread = new List<ChildControl>();
        var complete = hidden.Unread.Count == 0;
        var sw = Stopwatch.StartNew();
        foreach (var c in children.Where(c => c.Visible))
        {
            if (sw.Elapsed > Win32TextBudget)
            {
                notes.Add("text reading stopped after 2.5 s (target slow)");
                complete = false;
                break;
            }

            if (IsButtonClass(c.ClassName) && IsPushButtonStyle(c.Style))
            {
                var label = Win32Windows.ReadText(c.Hwnd, 300);
                if (label is null)
                {
                    unread.Add(c);
                }
                else if (!string.IsNullOrWhiteSpace(label))
                {
                    win32Buttons.Add((c, Win32Windows.StripMnemonic(label)));
                }
            }
            else if (IsTextClass(c.ClassName) && !IsPasswordEdit(c))
            {
                var text = Win32Windows.ReadText(c.Hwnd, MaxTextChars);
                if (text is null)
                {
                    unread.Add(c);
                }
                else if (!string.IsNullOrWhiteSpace(text))
                {
                    (IsInput(c) ? typed : texts).Add(text.Trim());
                }
            }
        }

        typed.RemoveAll(texts.Contains); // the dialog says the same itself
        texts.AddRange(typed);

        var needsUia = isTaskDialog || (!window.IsDialogClass && win32Buttons.Count == 0);
        if (!needsUia)
        {
            var nothing = texts.Count == 0 && win32Buttons.Count == 0;
            return new DialogDetails
            {
                Texts = texts,
                Typed = typed,
                Buttons = win32Buttons.Select(b => ClassicButton(b.Control, b.Text, win32Buttons)).ToArray(),
                IsTaskDialog = false,
                Source = nothing ? "title_only" : "win32",
                Complete = complete && unread.Count == 0 && !nothing,
                Note = Join(notes),
                HasProgressBar = win32Progress,
            };
        }

        var items = UiaDialogReader.Read(window.Hwnd, allDescendants: isTaskDialog, uiaTimeout, out var uiaNote, out var all);
        if (uiaNote is not null)
        {
            notes.Add(uiaNote);
        }

        if (items is null)
        {
            // UIA unavailable: keep what Win32 gave us. TaskDialog button windows are still clickable precisely (BM_CLICK).
            var fallback = win32Buttons.Select(b => isTaskDialog
                ? new DialogButton { Text = b.Text, Id = null, Enabled = b.Control.Enabled, Kind = DialogButtonKind.Win32Window, Hwnd = b.Control.Hwnd }
                : ClassicButton(b.Control, b.Text, win32Buttons)).ToArray();
            return new DialogDetails
            {
                Texts = texts,
                Typed = typed,
                Buttons = fallback,
                IsTaskDialog = isTaskDialog,
                Source = texts.Count == 0 && fallback.Length == 0 ? "title_only" : "win32",
                Complete = false, // the content lives in UIA, which did not answer
                Note = Join(notes),
                HasProgressBar = win32Progress,
            };
        }

        // An add-in's own warning can stand in a read-only text box. In a window to fill in, such a box is a field or a log: data.
        var message = !items.Any(i => i.ControlType is "Edit" or "ComboBox");
        foreach (var t in items.Where(i => (i.ControlType == "Text" || (message && i.ControlType == UiaDialogReader.ReadOnlyBox)) && !string.IsNullOrWhiteSpace(i.Name)))
        {
            var s = Truncate(t.Name.Trim());
            if (!texts.Contains(s) && !string.Equals(s, window.Title, StringComparison.Ordinal))
            {
                texts.Add(s);
            }
        }

        var buttons = new List<DialogButton>();
        if (isTaskDialog)
        {
            foreach (var item in items)
            {
                var m = TaskDialogId.Match(item.AutomationId);
                if (!m.Success)
                {
                    continue;
                }

                var id = int.Parse(m.Groups[2].Value, CultureInfo.InvariantCulture);
                var name = Win32Windows.StripMnemonic(item.Name);
                var match = win32Buttons.FirstOrDefault(b => b.Control.Hwnd == item.Hwnd || b.Control.Parent == item.Hwnd);
                if (match.Control is null)
                {
                    match = win32Buttons.FirstOrDefault(b => string.Equals(FirstLine(b.Text), FirstLine(name), StringComparison.OrdinalIgnoreCase));
                }

                buttons.Add(new DialogButton
                {
                    Text = name,
                    Id = item.AutomationId,
                    Enabled = item.Enabled,
                    Kind = DialogButtonKind.TaskDialog,
                    NumericId = id,
                    Hwnd = match.Control?.Hwnd ?? IntPtr.Zero,
                });
            }

            // Buttons UIA did not expose with a TaskDialog id stay clickable through their own window.
            foreach (var b in win32Buttons.Where(b => buttons.All(x => x.Hwnd != b.Control.Hwnd)))
            {
                buttons.Add(new DialogButton { Text = b.Text, Enabled = b.Control.Enabled, Kind = DialogButtonKind.Win32Window, Hwnd = b.Control.Hwnd });
            }
        }
        else
        {
            buttons.AddRange(win32Buttons.Select(b => ClassicButton(b.Control, b.Text, win32Buttons)));
            foreach (var item in items.Where(i => i.ControlType == "Button" && (i.Name.Length > 0 || i.AutomationId.Length > 0)))
            {
                buttons.Add(new DialogButton
                {
                    Text = Win32Windows.StripMnemonic(item.Name),
                    Id = item.AutomationId.Length > 0 ? item.AutomationId : null,
                    Enabled = item.Enabled,
                    Kind = DialogButtonKind.Uia,
                });
            }
        }

        return new DialogDetails
        {
            Texts = texts,
            Typed = typed,
            Buttons = buttons,
            IsTaskDialog = isTaskDialog,
            Complete = complete && all && unread.All(Answered) && texts.Count + buttons.Count > 0 && // a dialog that says nothing is not there yet, or not any more
                (!message || !items.Any(i => i is { ControlType: UiaDialogReader.ReadOnlyBox, Name: UiaDialogReader.Unread })),
            Source = win32Buttons.Count > 0 ? "win32+uia" : "uia",
            Note = Join(notes),
            HasProgressBar = win32Progress || items.Any(i => i.ControlType == "ProgressBar"),
        };

        // UI Automation waits longer than the 0.4 s of a native read. The window of a TaskDialog button stands in another one, which has the name.
        bool Answered(ChildControl c) => items.Any(i => (i.Hwnd == c.Hwnd || (isTaskDialog && i.Hwnd == c.Parent)) && !string.IsNullOrWhiteSpace(i.Name) && i.Name != UiaDialogReader.Unread);
    }

    /// <summary>
    /// The texts of the dialog that <paramref name="window"/> took the place of. Revit's "Expand >>" hides a warning and shows a second dialog
    /// that it owns, with a tree of the elements and the same OK, but without the message ("319 elements and 4 views will be deleted", seen
    /// live on 2026-12-25). Without it nobody can tell what OK does.
    /// </summary>
    public static NativeTexts TextsOfHiddenOwner(WindowInfo window)
    {
        if (!window.IsDialogClass || !window.IsOwned || Win32Windows.IsVisible(window.Owner) || Win32Windows.ClassName(window.Owner) != Win32Windows.DialogClass)
        {
            return NativeTexts.None;
        }

        // The parent is hidden, so none of its controls is visible now; their style tells which ones showed up in it.
        return Messages(window.Owner, c => (c.Style & NativeMethods.WsVisible) != 0);
    }

    /// <summary>
    /// What the native controls of a window say: its labels, and the text boxes nobody types into. Read without UI Automation, which can come back
    /// without an element while the application is busy.
    /// </summary>
    public static NativeTexts NativeMessages(IntPtr hwnd) => Messages(hwnd, c => c.Visible);

    private static NativeTexts Messages(IntPtr hwnd, Func<ChildControl, bool> shown)
    {
        var labels = new List<string>();
        var boxes = new List<DialogTextBox>();
        var unread = new List<(IntPtr, DialogTextBox?)>();
        var children = Win32Windows.Children(hwnd).Where(shown).ToArray();
        var sw = Stopwatch.StartNew();
        foreach (var c in children.Where(c => IsTextClass(c.ClassName) && !IsPasswordEdit(c) && !IsInput(c)))
        {
            var text = sw.Elapsed > Win32TextBudget ? null : Win32Windows.ReadText(c.Hwnd, MaxTextChars)?.Trim();
            var box = IsLabelClass(c.ClassName) ? null : new DialogTextBox(ReadOnly: true, (c.Style & DialogTextBox.EsMultiline) != 0, text);
            if (text is null)
            {
                unread.Add((c.Hwnd, box));
            }
            else if (text.Length > 0 && box is null)
            {
                labels.Add(text);
            }
            else if (text.Length > 0)
            {
                boxes.Add(box!);
            }
        }

        return new NativeTexts(labels, boxes, unread, children.Select(c => c.ClassName).Append(Win32Windows.ClassName(hwnd)).Any(DrawsOwnTexts));

        static bool DrawsOwnTexts(string cls) => cls == "DirectUIHWND" || cls.StartsWith(Win32Windows.WpfClassPrefix, StringComparison.Ordinal);
    }

    private static DialogButton ClassicButton(ChildControl c, string text, List<(ChildControl Control, string Text)> all)
    {
        // A real, unique control id → WM_COMMAND(BN_CLICKED); otherwise click that exact window (BM_CLICK).
        var unique = c.ControlId > 0 && c.ControlId < 0xFFFF && all.Count(x => x.Control.ControlId == c.ControlId && x.Control.Parent == c.Parent) == 1;
        return new DialogButton
        {
            Text = text,
            Id = unique ? c.ControlId.ToString(CultureInfo.InvariantCulture) : null,
            Enabled = c.Enabled,
            Kind = unique ? DialogButtonKind.Win32 : DialogButtonKind.Win32Window,
            NumericId = unique ? c.ControlId : null,
            Hwnd = c.Hwnd,
        };
    }

    private static bool IsButtonClass(string cls) =>
        string.Equals(cls, "Button", StringComparison.OrdinalIgnoreCase) || cls.Contains(".BUTTON.", StringComparison.OrdinalIgnoreCase);

    /// <summary>ES_PASSWORD edits are never read: WM_GETTEXT ignores the mask and would return the typed secret.</summary>
    private static bool IsPasswordEdit(ChildControl c) =>
        (c.ClassName.Equals("Edit", StringComparison.OrdinalIgnoreCase) || c.ClassName.Contains(".EDIT.", StringComparison.OrdinalIgnoreCase) ||
         c.ClassName.Contains("RichEdit", StringComparison.OrdinalIgnoreCase)) && (c.Style & 0x20) != 0;

    /// <summary>A box somebody types into, by the same rule as for the ui tools.</summary>
    private static bool IsInput(ChildControl c) =>
        !IsLabelClass(c.ClassName) && !DialogTextBox.IsReadOnly(document: false, valuePattern: null, c.Style, textPattern: null, focusable: c.Enabled);

    private static bool IsLabelClass(string cls) =>
        string.Equals(cls, "Static", StringComparison.OrdinalIgnoreCase) || cls.Contains(".STATIC.", StringComparison.OrdinalIgnoreCase);

    private static bool IsTextClass(string cls) =>
        IsLabelClass(cls) ||
        string.Equals(cls, "Edit", StringComparison.OrdinalIgnoreCase) ||
        cls.Contains("RichEdit", StringComparison.OrdinalIgnoreCase) || // also inside the longer class names of WinForms and MFC
        cls.Contains(".EDIT.", StringComparison.OrdinalIgnoreCase);

    /// <summary>Push-like button styles (push, default push, split, command link, owner-draw); not check/radio/group boxes.</summary>
    private static bool IsPushButtonStyle(long style) => (style & 0xF) is 0x0 or 0x1 or 0xB or 0xC or 0xD or 0xE or 0xF;

    private static string FirstLine(string s) => s.Split('\n')[0].Trim();

    private static string Truncate(string s) => s.Length <= MaxTextChars ? s : s[..MaxTextChars] + "…";

    private static string? Join(List<string> notes) => notes.Count == 0 ? null : string.Join("; ", notes);
}
