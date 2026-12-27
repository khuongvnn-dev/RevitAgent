using FlaUI.Core.AutomationElements;
using FlaUI.Core.Definitions;
using FlaUI.UIA3;
using RevitAgent.Core.Ui;

namespace RevitAgent.Core.Revit;

/// <summary>One UI Automation element read from a dialog.</summary>
public sealed record UiaItem(string ControlType, string Name, string AutomationId, bool Enabled, IntPtr Hwnd);

/// <summary>
/// Reads / invokes dialog content through UI Automation with a hard time limit. UIA is only used for details
/// (TaskDialog texts and button ids, WPF modal windows) — never for detection, because UIA calls hang while
/// Revit's UI thread is busy. Each call runs on a dedicated background MTA thread that is abandoned on timeout.
/// </summary>
public static class UiaDialogReader
{
    /// <summary><see cref="UiaItem.ControlType"/> of a text box nobody can type into. Its Name is its text, or <see cref="Unread"/>.</summary>
    public const string ReadOnlyBox = "ReadOnlyTextBox";

    /// <summary>The text of a read-only box did not come back.</summary>
    public const string Unread = "\0";

    private const int MaxItems = 120;
    private const int MaxBoxChars = 2000;

    /// <summary>Elements of the dialog (all descendants for TaskDialogs, buttons + texts + text boxes + combo boxes + progress bars otherwise), or null on timeout/failure.</summary>
    /// <param name="all">False: these are only the first <see cref="MaxItems"/> of them.</param>
    public static IReadOnlyList<UiaItem>? Read(IntPtr hwnd, bool allDescendants, TimeSpan timeout, out string? note, out bool all)
    {
        var count = 0;
        var (completed, value, error) = RunWithTimeout(
            () =>
            {
                using var automation = CreateAutomation(timeout);
                var root = automation.FromHandle(hwnd);
                var elements = allDescendants
                    ? root.FindAllDescendants()
                    : root.FindAllDescendants(cf => cf.ByControlType(ControlType.Button).Or(cf.ByControlType(ControlType.Text)).Or(cf.ByControlType(ControlType.ProgressBar))
                        .Or(cf.ByControlType(ControlType.Edit)).Or(cf.ByControlType(ControlType.Document)).Or(cf.ByControlType(ControlType.ComboBox)));
                count = elements.Length;
                return elements.Take(MaxItems).Select(e => allDescendants ? ToItem(e) : TextBox(e, ToItem(e))).ToArray();
            },
            timeout);

        note = !completed ? $"UI Automation did not answer within {timeout.TotalSeconds:0.#} s (target busy?)"
            : error is not null ? $"UI Automation failed ({error.GetType().Name})"
            : count > MaxItems ? $"only the first {MaxItems} of {count} elements were read"
            : null;
        all = completed && error is null && count <= MaxItems;
        return completed && error is null ? value : null;
    }

    /// <summary>
    /// Invokes the button whose AutomationId (preferred) or Name matches. Returns true when Invoke was called;
    /// <paramref name="note"/> explains failures. A timeout after the call is reported as invoked (a WPF button
    /// that opens another modal blocks Invoke until that modal closes).
    /// </summary>
    public static bool InvokeButton(IntPtr hwnd, string? automationId, string? name, TimeSpan timeout, out string? note)
    {
        var invoked = 0;
        var (completed, value, error) = RunWithTimeout(
            () =>
            {
                using var automation = CreateAutomation(timeout);
                var root = automation.FromHandle(hwnd);
                AutomationElement? target = null;
                if (!string.IsNullOrEmpty(automationId))
                {
                    target = root.FindFirstDescendant(cf => cf.ByAutomationId(automationId));
                }

                if (target is null && !string.IsNullOrEmpty(name))
                {
                    target = root.FindAllDescendants(cf => cf.ByControlType(ControlType.Button))
                        .FirstOrDefault(e => string.Equals(Win32Windows.StripMnemonic(e.Properties.Name.ValueOrDefault), name, StringComparison.OrdinalIgnoreCase));
                }

                if (target is null)
                {
                    return "button not found through UI Automation";
                }

                var invoke = target.Patterns.Invoke.PatternOrDefault;
                if (invoke is null)
                {
                    return "button does not support the Invoke pattern";
                }

                Interlocked.Exchange(ref invoked, 1);
                invoke.Invoke();
                return null;
            },
            timeout);

        if (!completed)
        {
            note = invoked == 1 ? "Invoke did not return in time (the click may have opened another modal window)" : "UI Automation did not answer in time";
            return invoked == 1;
        }

        note = error is not null ? $"UI Automation failed ({error.GetType().Name})" : value;
        return error is null && value is null;
    }

    private static UIA3Automation CreateAutomation(TimeSpan timeout)
    {
        var automation = new UIA3Automation();
        try
        {
            automation.ConnectionTimeout = timeout;
            automation.TransactionTimeout = timeout;
        }
        catch (Exception)
        {
            // Older UIA (no IUIAutomation2): the outer thread timeout still applies.
        }

        return automation;
    }

    private static UiaItem ToItem(AutomationElement e)
    {
        string type;
        try
        {
            type = e.Properties.ControlType.ValueOrDefault.ToString();
        }
        catch (Exception)
        {
            type = "Unknown";
        }

        return new UiaItem(
            type,
            e.Properties.Name.ValueOrDefault ?? string.Empty,
            e.Properties.AutomationId.ValueOrDefault ?? string.Empty,
            // Fail closed: an unreadable IsEnabled counts as enabled, so the button's label still counts for the dialog's safety class.
            !e.Properties.IsEnabled.TryGetValue(out var enabled) || enabled,
            e.Properties.NativeWindowHandle.ValueOrDefault);
    }

    /// <summary>
    /// A text box of a window without native controls (WPF): read-only, it gives its text. One to type into keeps "Edit" and gives nothing: its
    /// text is data, and may be a password. Any other element comes back as it is.
    /// </summary>
    private static UiaItem TextBox(AutomationElement e, UiaItem item)
    {
        var document = item.ControlType == nameof(ControlType.Document);
        var cls = e.Properties.ClassName.ValueOrDefault ?? string.Empty;
        if (item.ControlType != nameof(ControlType.Edit) && !(document && (cls.Contains("edit", StringComparison.OrdinalIgnoreCase) || cls.Contains("RichTextBox", StringComparison.OrdinalIgnoreCase))))
        {
            return item;
        }

        if (e.Properties.IsPassword.ValueOrDefault)
        {
            return item with { ControlType = nameof(ControlType.Edit), Name = string.Empty };
        }

        var value = e.Patterns.Value.PatternOrDefault;
        var range = value is null ? e.Patterns.Text.PatternOrDefault?.DocumentRange : null;
        bool? valueReadOnly = value is not null && value.IsReadOnly.TryGetValue(out var v) ? v : null;
        var textReadOnly = range?.GetAttributeValue(e.Automation.TextAttributeLibrary.IsReadOnly) as bool?;
        var focusable = !item.Enabled || !e.Properties.IsKeyboardFocusable.TryGetValue(out var f) || f;
        return DialogTextBox.IsReadOnly(document, valueReadOnly, editStyle: null, textReadOnly, focusable)
            ? item with { ControlType = ReadOnlyBox, Name = (value is not null ? value.Value.ValueOrDefault : range?.GetText(MaxBoxChars)) ?? Unread }
            : item with { ControlType = nameof(ControlType.Edit), Name = string.Empty };
    }

    private static (bool Completed, T? Value, Exception? Error) RunWithTimeout<T>(Func<T> work, TimeSpan timeout)
    {
        T? value = default;
        Exception? error = null;
        var thread = new Thread(() =>
        {
            try
            {
                value = work();
            }
            catch (Exception ex)
            {
                error = ex;
            }
        })
        {
            IsBackground = true,
            Name = "RevitAgent UIA dialog reader",
        };
        thread.SetApartmentState(ApartmentState.MTA);
        thread.Start();
        var completed = thread.Join(timeout + TimeSpan.FromMilliseconds(250));
        return (completed, completed ? value : default, completed ? error : null);
    }
}
