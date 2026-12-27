using System.Text.RegularExpressions;
using Interop.UIAutomationClient;
using RevitAgent.Contracts.Protocol;
using RevitAgent.Core.Policy;
using RevitAgent.Core.Revit;
using RevitAgent.Core.Revit.Native;
using RevitAgent.Core.Tools;

namespace RevitAgent.Core.Ui;

/// <summary>
/// Dialog safety for the UI engine: a security / license / sign-in / recovery / delete / overwrite / replace dialog is
/// never acted on by ui_* actions or UI scripts — a human must answer it (same rule as revit_handle_dialog).
/// Read-only tools are not guarded.
/// </summary>
public static partial class UiSafety
{
    /// <summary>Time budget for reading a dialog's texts before an action.</summary>
    public static readonly TimeSpan ReadBudget = TimeSpan.FromSeconds(3);

    /// <summary>How long a disabled window gets to take input again: its dialog is just closing, or the application is busy for a moment.</summary>
    public static readonly TimeSpan EnabledWait = TimeSpan.FromSeconds(3);

    /// <summary>
    /// Throws PERMISSION_DENIED unless input may go to <paramref name="w"/> (the window that will receive it, after refs and
    /// selectors were resolved): first the process check (<see cref="UiAutomationService.EnsureInputTarget"/>: never the
    /// gateway, Revit or an owner-allowed application only, a grant for a Revit the gateway did not launch), then the script
    /// tools (level Safe), then the dialog check (forbidden dialogs, and prompts in a UI language the gateway cannot classify),
    /// then what a file dialog takes (<see cref="FileDialogGuard"/>).
    /// </summary>
    /// <param name="input">What is about to be done. Without it a file dialog refuses.</param>
    public static void EnsureActionAllowed(UiOp op, TopLevelWindow w, UiInput? input = null)
    {
        op.Service.EnsureInputTarget(w.ProcessId, Sandbox.EvidenceService.CurrentCaller?.Tool ?? "UI input");
        EnsureNoScriptTool(op.Service.Policy, w);
        EnsureNoKeyTips(op.Service.Policy, w, input?.Keys);
        op.Service.EnsureActiveModel(op, w, Sandbox.EvidenceService.CurrentCaller?.Tool ?? "UI input");
        var left = op.WaitUntil - DateTime.UtcNow;
        var now = UiActions.ReadSettled(
            () => TopLevelWindows.Describe(w.Handle) ?? w, (_, _) => false, left < EnabledWait ? left : EnabledWait, op.Sleep, window => window.Enabled);
        if (!now.Enabled)
        {
            EnsureAcceptsInput(now, TopLevelWindows.List(now.ProcessId));
        }

        // The application's main window carries ribbon buttons ("Delete", ...) that are not dialog content: title only.
        // A modal dialog is never "the main window", even when it is the only visible window of its process (its owner hidden).
        bool main = false;
        try
        {
            main = !w.IsModalDialog && op.Service.IsMainWindow(w);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
        }

        DialogContent? content = null;
        if (!main)
        {
            content = Read(op, w);
        }

        EnsureAllowed(w.Title, content, w.IsModalDialog);

        // All this took up to some seconds: the owner may have taken rights back meanwhile.
        op.Service.EnsureInputTarget(w.ProcessId, Sandbox.EvidenceService.CurrentCaller?.Tool ?? "UI input");
        EnsureNoScriptTool(op.Service.Policy, w);
        if (FileDialogGuard.Read(w) is { } dialog)
        {
            FileDialogGuard.Ensure(op.Service.Policy, op.Service.Paths, dialog, input);
        }
    }

    /// <summary>
    /// Level Safe: F10 and Alt open the key tips of the ribbon, and then two letters press a button that no check has seen: Alt, G, M, A
    /// opened the Macro Manager (live finding 2026-12-26). In a dialog Alt+letter names a button of that dialog.
    /// </summary>
    public static void EnsureNoKeyTips(GatewayPolicy policy, TopLevelWindow w, IReadOnlyList<KeyStroke>? keys)
    {
        const ushort alt = 0x12, shift = 0x10, f4 = 0x73, f10 = 0x79;
        if (keys is null || policy.Level != SafetyLevel.Safe || w.IsModalDialog || !w.ProcessName.Equals("Revit", StringComparison.OrdinalIgnoreCase))
        {
            return;
        }

        if (keys.Any(k => (k.VirtualKey == f10 && !k.Modifiers.Contains(shift)) || (k.Modifiers.Contains(alt) && k.VirtualKey != f4)))
        {
            throw GatewayException.Denied("Refused: F10 and Alt+letter press ribbon buttons by their key tips, which cannot be checked in level Safe. Click the button by its name or id (ui_click).");
        }
    }

    /// <summary>
    /// Level Safe: no input to Dynamo, the Macro Manager and the like, nor to a window that belongs to one. This is the check that
    /// counts, because a script tool can also be opened with a keyboard shortcut, or by the user.
    /// </summary>
    public static void EnsureNoScriptTool(GatewayPolicy policy, TopLevelWindow w)
    {
        w = TopLevelWindows.Describe(w.Handle) ?? w; // its title as it is now
        if (policy.Level == SafetyLevel.Safe &&
            ScriptDoors.ToolOf(w.Title, w.Owner, hwnd => TopLevelWindows.Describe(new IntPtr(hwnd)) is { } o ? (o.Title, o.Owner) : null) is { } tool)
        {
            throw ScriptDoors.Refusal(tool);
        }
    }

    [GeneratedRegex(@"^ID_FILE_MRU|\.(rvt|rfa|rte|rft|adsk)_CommandButton$", RegexOptions.IgnoreCase)]
    private static partial Regex RecentFile();

    /// <summary>
    /// Copies only: not a file of the list of recent files. Level Safe: not even the button that opens a script tool. Some run a script without a window (pyRevit). The name counts for
    /// buttons only: a view in the Project Browser may be called "Dynamo".
    /// </summary>
    public static void EnsureNoScriptButton(GatewayPolicy policy, int controlType, string? automationId, string? name)
    {
        if (policy.CopiesOnly && automationId is not null && RecentFile().IsMatch(automationId))
        {
            throw new GatewayException(GatewayErrorCodes.SandboxViolation, $"Refused: \"{name}\" is a recent file, and it would be opened itself, not a copy. Use sandbox_copy_model and doc_open.");
        }

        ScriptDoors.EnsureCommandAllowed(policy, automationId);
        if (controlType is ControlTypes.Button or ControlTypes.SplitButton or ControlTypes.MenuItem or ControlTypes.CheckBox or ControlTypes.Custom or 50005 /* Hyperlink */)
        {
            ScriptDoors.EnsureCommandAllowed(policy, name);
        }
    }

    /// <summary>
    /// A window disabled by a modal window takes no input from a user, so it takes none from the gateway either (pattern
    /// calls would still go through). Throws MODAL_BLOCKED naming the blocking window among <paramref name="sameProcess"/>.
    /// </summary>
    public static void EnsureAcceptsInput(TopLevelWindow w, IEnumerable<TopLevelWindow> sameProcess)
    {
        if (w.Enabled)
        {
            return;
        }

        var blocker = sameProcess
            .Where(o => o.Hwnd != w.Hwnd && o.Enabled && (o.Owner != 0 || o.IsDialogClass))
            .OrderBy(o => o.Owner == w.Hwnd ? 0 : o.IsModalDialog ? 1 : 2) // ties keep the z-order, topmost first
            .FirstOrDefault();
        var by = blocker is null
            ? "a modal window or a busy application"
            : $"the window \"{UiText.Clip(blocker.Title, 80)}\" ({blocker.HwndHex})";
        throw new GatewayException(
            GatewayErrorCodes.ModalBlocked,
            $"Nothing was done: the window \"{UiText.Clip(w.Title, 80)}\" is disabled by {by}. Act on that window first (or close it), then retry.",
            new { window = w.Title, hwnd = w.HwndHex, blocker = blocker?.Title, blocker_hwnd = blocker?.HwndHex });
    }

    /// <summary>
    /// What the dialog shows, by UI Automation and by its native controls. It may be busy for a moment, or be built or torn down just now, so
    /// a modal one that did not come back completely, or whose controls were not the same afterwards, is read once more. If that is no better,
    /// the answer is not <see cref="DialogContent.Complete"/>.
    /// </summary>
    private static DialogContent Read(UiOp op, TopLevelWindow w)
    {
        for (var last = !w.IsModalDialog; ; last = true)
        {
            var controls = Win32Windows.VisibleChildren(w.Handle);
            var named = new HashSet<IntPtr>();
            var seen = TryRead(op, w, named);
            var native = DialogInspector.NativeMessages(w.Handle);
            // The message of a warning that was expanded stands in the hidden dialog below it. UI Automation does not see that one.
            var hidden = Win32Windows.Describe(w.Handle) is { } window ? DialogInspector.TextsOfHiddenOwner(window) : NativeTexts.None;
            var missing = native.Unread.Where(u => !named.Contains(u.Window)).ToArray();
            var content = seen.With(native.Labels, [.. native.Boxes, .. missing.Select(u => u.Box).OfType<DialogTextBox>()], !native.DrawsOwnTexts);
            content = content with
            {
                Texts = [.. hidden.All, .. content.Texts],
                Complete = content.Complete && missing.Length == 0 && controls.SequenceEqual(Win32Windows.VisibleChildren(w.Handle)),
            };
            if (last || (seen.Complete && hidden.Unread.Count == 0 && !content.HasUnreadMessage && (content.Complete || content.IsForm)))
            {
                return hidden.Unread.Count == 0 ? content : throw Refusal(w.Title, DialogSafetyVerdict.UnreadMessage);
            }
        }
    }

    private static DialogContent TryRead(UiOp op, TopLevelWindow w, HashSet<IntPtr> named)
    {
        try
        {
            return Read(op, op.Core.FromHandle(w.Hwnd), ReadBudget, named);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            return DialogContent.Unread;
        }
    }

    /// <summary>
    /// The dialog's own words: names of Text and Button elements and what stands in text boxes, NOT the contents of lists, trees, combo
    /// boxes or grids. Data shown in a dialog (e.g. the category "Security Devices" in Revit's New Schedule list, a view named
    /// "Security Plan") is not a security prompt and must not make the dialog unusable (live finding 2026-11-20).
    /// A dialog without any content is not complete: it is not there yet, or not any more.
    /// </summary>
    /// <param name="named">Gets the native controls whose text was read.</param>
    private static DialogContent Read(UiOp op, IUIAutomationElement root, TimeSpan budget, HashSet<IntPtr> named)
    {
        var texts = new List<string>();
        var buttons = new List<string>();
        var textBoxes = new List<DialogTextBox>();
        bool hasInput = false, hasComboBox = false, complete = true, empty = true;
        var walker = op.Core.Walker(false);
        var cr = op.Core.NewCacheRequest(new[]
        {
            UIA_PropertyIds.UIA_NamePropertyId,
            UIA_PropertyIds.UIA_ControlTypePropertyId,
            UIA_PropertyIds.UIA_IsOffscreenPropertyId,
            UIA_PropertyIds.UIA_ClassNamePropertyId,
            UIA_PropertyIds.UIA_NativeWindowHandlePropertyId,
            UIA_PropertyIds.UIA_IsPasswordPropertyId,
            UIA_PropertyIds.UIA_IsEnabledPropertyId,
            UIA_PropertyIds.UIA_IsKeyboardFocusablePropertyId,
            UIA_PropertyIds.UIA_IsValuePatternAvailablePropertyId,
            UIA_PropertyIds.UIA_ValueIsReadOnlyPropertyId,
        });
        var sw = System.Diagnostics.Stopwatch.StartNew();
        var stack = new Stack<IUIAutomationElement>();
        root = root.BuildUpdatedCache(cr);
        stack.Push(root);
        while (stack.Count > 0 && sw.Elapsed < budget)
        {
            op.Token.ThrowIfCancellationRequested();
            var e = stack.Pop();
            try
            {
                var ct = e.GetCachedPropertyValue(UIA_PropertyIds.UIA_ControlTypePropertyId) is int i ? i : 0;
                if (ct is ControlTypes.TitleBar or ControlTypes.MenuBar)
                {
                    // Window chrome (the caption's Minimize / Maximize / Close, the system menu): in the WINDOWS language, not the
                    // dialog's. Counting its "Close" made a German Revit prompt on an English Windows look English.
                    continue;
                }

                var name = (e.GetCachedPropertyValue(UIA_PropertyIds.UIA_NamePropertyId) as string)?.Trim() ?? string.Empty;
                empty &= e == root || (name.Length == 0 && ct is ControlTypes.Pane or ControlTypes.Custom); // a bare frame says nothing
                if (ct is ControlTypes.List or ControlTypes.Tree or ControlTypes.ComboBox or ControlTypes.DataGrid or ControlTypes.Table)
                {
                    hasInput = true;
                    hasComboBox |= ct == ControlTypes.ComboBox;
                    continue; // data, not the dialog's message
                }

                if (ct == ControlTypes.Tab)
                {
                    hasInput = true;
                }

                if (IsTextBox(e, ct))
                {
                    var box = ReadTextBox(e, ct);
                    textBoxes.Add(box);
                    if (box.Text is not null)
                    {
                        named.Add(WindowOf(e));
                    }

                    continue; // below it are only its own text and the parts of its scroll bar
                }

                if (ct is ControlTypes.Text or ControlTypes.Button && name.Length > 0)
                {
                    (ct == ControlTypes.Text ? texts : buttons).Add(name);
                    named.Add(WindowOf(e));
                }

                if (ct == ControlTypes.Button)
                {
                    continue; // a button's subtree is its own label (WPF exposes it as a Text child): already counted
                }

                var kids = ElementSearch.Children(walker, e, cr, out var all);
                complete &= all;
                for (int j = kids.Count - 1; j >= 0; j--)
                {
                    stack.Push(kids[j]);
                }
            }
            catch (System.Runtime.InteropServices.COMException)
            {
                complete = false;
            }
        }

        return new DialogContent(texts, buttons, hasInput, textBoxes, hasComboBox, complete && !empty && stack.Count == 0);
    }

    /// <summary>The native window of an element, zero when it has none.</summary>
    private static IntPtr WindowOf(IUIAutomationElement e) => e.GetCachedPropertyValue(UIA_PropertyIds.UIA_NativeWindowHandlePropertyId) is int handle ? new IntPtr(handle) : IntPtr.Zero;

    private const int MaxMessageChars = 32000;

    /// <summary>An edit, or the document of a multi-line one (Win32 / WinForms edit and rich edit, WPF RichTextBox). Not a web page: its texts are elements of their own.</summary>
    private static bool IsTextBox(IUIAutomationElement e, int controlType) =>
        controlType == ControlTypes.Edit || (controlType == ControlTypes.Document && (IsEditClass(e) || ClassName(e).Contains("RichTextBox", StringComparison.OrdinalIgnoreCase)));

    private static bool IsEditClass(IUIAutomationElement e) => ClassName(e).Contains("edit", StringComparison.OrdinalIgnoreCase);

    private static string ClassName(IUIAutomationElement e) => e.GetCachedPropertyValue(UIA_PropertyIds.UIA_ClassNamePropertyId) as string ?? string.Empty;

    private static DialogTextBox ReadTextBox(IUIAutomationElement e, int controlType)
    {
        var document = controlType == ControlTypes.Document;
        if (e.GetCachedPropertyValue(UIA_PropertyIds.UIA_IsPasswordPropertyId) is true)
        {
            return new DialogTextBox(ReadOnly: false, document, null);
        }

        var hwnd = IsEditClass(e) ? WindowOf(e) : IntPtr.Zero;
        long? style = hwnd != IntPtr.Zero ? NativeMethods.GetWindowLong(hwnd, NativeMethods.GwlStyle) : null;
        bool? value = e.GetCachedPropertyValue(UIA_PropertyIds.UIA_IsValuePatternAvailablePropertyId) is true
            ? e.GetCachedPropertyValue(UIA_PropertyIds.UIA_ValueIsReadOnlyPropertyId) as bool?
            : null;
        // Only for a box without a window of its own (WPF): enabled, but made so that it never gets the keyboard.
        var focusable = hwnd != IntPtr.Zero || e.GetCachedPropertyValue(UIA_PropertyIds.UIA_IsEnabledPropertyId) is not true || e.GetCachedPropertyValue(UIA_PropertyIds.UIA_IsKeyboardFocusablePropertyId) is not false;
        bool? marked = null;
        var silent = false;
        if (value is null && style is null)
        {
            try
            {
                marked = IsReadOnlyText(e);
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                silent = true; // it can be a message; taken for input, it would make the dialog a form and end the check of its texts
            }
        }

        var readOnly = silent || DialogTextBox.IsReadOnly(document, value, style, marked, focusable);
        var text = readOnly ? TryRead(e, Text) ?? (hwnd != IntPtr.Zero ? Win32Windows.ReadText(hwnd, MaxMessageChars) : TryRead(e, Text)) : null; // one more try
        return new DialogTextBox(readOnly, document || (style & DialogTextBox.EsMultiline) is > 0, text);
    }

    private static bool? IsReadOnlyText(IUIAutomationElement e) => TextRange(e)?.GetAttributeValue(UIA_TextAttributeIds.UIA_IsReadOnlyAttributeId) as bool?;

    private static string? Text(IUIAutomationElement e)
    {
        var text = e.GetCachedPropertyValue(UIA_PropertyIds.UIA_IsValuePatternAvailablePropertyId) is true
            ? e.GetCurrentPropertyValue(UIA_PropertyIds.UIA_ValueValuePropertyId) as string
            : null;
        if (string.IsNullOrWhiteSpace(text))
        {
            text = TextRange(e)?.GetText(MaxMessageChars) ?? text;
        }

        return text is { Length: > MaxMessageChars } ? text[..MaxMessageChars].Trim() : text?.Trim();
    }

    private static IUIAutomationTextRange? TextRange(IUIAutomationElement e) =>
        (e.GetCurrentPattern(UIA_PatternIds.UIA_TextPatternId) as IUIAutomationTextPattern)?.DocumentRange;

    /// <summary>Null also when the application did not answer: that must not end the reading of the dialog.</summary>
    private static T? TryRead<T>(IUIAutomationElement e, Func<IUIAutomationElement, T?> read)
    {
        try
        {
            return read(e);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            return default;
        }
    }

    /// <summary>
    /// The rule for a dialog that was read (no UIA): throws PERMISSION_DENIED when it is forbidden (said first: trying again does not help),
    /// when a prompt has a message that could not be read or did not come back completely, and when a modal prompt is in a UI language whose
    /// forbidden terms cannot be checked (a German "Immer laden").
    /// </summary>
    /// <param name="content">Null when the window was not read: then only the title counts.</param>
    public static void EnsureAllowed(string? title, DialogContent? content, bool modal)
    {
        EnsureAllowed(title, content?.Checked);
        if (content is { HasUnreadMessage: true } || (modal && content is { Complete: false, IsForm: false }))
        {
            throw Refusal(title, DialogSafetyVerdict.UnreadMessage);
        }

        if (modal && content is { IsForm: false, Buttons.Count: > 0 } && !DialogSafety.IsRecognizedLanguage(title, content.Buttons))
        {
            throw Refusal(title, DialogSafetyVerdict.UnrecognizedLanguage);
        }
    }

    /// <summary>Classification only (no UIA): throws PERMISSION_DENIED when the dialog is forbidden.</summary>
    public static void EnsureAllowed(string? title, IEnumerable<string>? texts)
    {
        var verdict = DialogSafety.Classify(title, texts);
        if (verdict.IsForbidden)
        {
            throw Refusal(title, verdict);
        }
    }

    public static GatewayException Refusal(string? title, DialogSafetyVerdict verdict) =>
        GatewayException.Denied(
            $"Refused: the window \"{title}\" {verdict.Reason}. Security / license / sign-in / recovery / delete / overwrite / replace dialogs " +
            "(and save prompts) are never answered by the gateway - a human must answer it: ask the user to do it themselves, then continue. " +
            "Read-only tools (ui_snapshot, ui_screenshot) still work on it.");
}
