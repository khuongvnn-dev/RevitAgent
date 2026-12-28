namespace RevitAgent.Core.Ui;

/// <summary>A text box of a dialog, as far as the safety check needs it.</summary>
/// <param name="ReadOnly">Nobody can type into it (<see cref="IsReadOnly"/>), so the application wrote its text.</param>
/// <param name="MultiLine">It is made for several lines: a document, or an edit control with ES_MULTILINE.</param>
/// <param name="Text">Null when it could not be read. The text of an editable box is data and is not read.</param>
public sealed record DialogTextBox(bool ReadOnly, bool MultiLine, string? Text)
{
    internal const long EsMultiline = 0x0004;
    internal const long EsReadOnly = 0x0800;
    internal const long WsTabStop = 0x00010000;

    /// <summary>A longer text is a message, a shorter one can be the value of a field ("Security Devices").</summary>
    private const int LongestValue = 60;

    /// <summary>The text is a message of the application, not the short value of a field.</summary>
    public bool IsMessage => ReadOnly && Text is { } text && (MultiLine || text.Length > LongestValue || text.IndexOfAny(['\r', '\n']) >= 0);

    /// <summary>
    /// Whether a text box shows what the application says, not what somebody types. The first source that tells decides. When none does, it
    /// counts as read-only, so its text is checked: taken for input, it would make a warning a form. Revit's warnings ("319 elements and 4 views will be
    /// deleted", seen live on 2026-12-25) stand in a native edit of several lines that is NOT marked read-only, but the TAB key does not go
    /// there: nobody is meant to type into it. A box to type into has a tab stop.
    /// </summary>
    /// <param name="valuePattern">IsReadOnly of its value pattern.</param>
    /// <param name="editStyle">Window style of a native edit control.</param>
    /// <param name="textPattern">The read-only attribute of its text pattern.</param>
    /// <param name="focusable">False: it can never have the keyboard, or nobody knows whether it can.</param>
    public static bool IsReadOnly(bool? valuePattern, long? editStyle, bool? textPattern, bool focusable = true) =>
        !focusable ||
        editStyle is { } native && (native & (EsMultiline | WsTabStop)) == EsMultiline ||
        (valuePattern ?? (editStyle is { } style ? (style & EsReadOnly) != 0 : textPattern) ?? true);
}

/// <summary>
/// What a dialog shows, and which of it decides whether input may go to it. A dialog with input controls is a FORM: its buttons ("Delete",
/// "Delete Field" in Revit's Schedule Properties) are commands of the form, not the answer to a question, and must not make it unusable
/// (live finding 2026-11-25). Any other dialog is a PROMPT, a message with answer buttons: there "Delete" is the answer. A prompt can carry
/// its message in a read-only text box, as Revit's warnings do ("319 elements and 4 views will be deleted").
/// </summary>
/// <param name="Texts">Its static texts. They always count.</param>
/// <param name="Buttons">Its button labels. They count in a prompt.</param>
/// <param name="HasInput">It has a list, tree, combo box, tab or grid. What stands in them is data and is not here.</param>
/// <param name="TextBoxes">A read-only one counts in a prompt, and next to a list or tree when it holds a message (<see cref="DialogTextBox.IsMessage"/>).</param>
/// <param name="HasComboBox">Somebody chooses something in it.</param>
/// <param name="Complete">False when the application stopped answering or took too long, or when there was nothing at all or the dialog changed meanwhile: there may be more than this.</param>
public sealed record DialogContent(
    IReadOnlyList<string> Texts, IReadOnlyList<string> Buttons, bool HasInput, IReadOnlyList<DialogTextBox> TextBoxes, bool HasComboBox = false, bool Complete = true)
{
    /// <summary>Nothing came back.</summary>
    public static DialogContent Unread { get; } = new([], [], false, [], Complete: false);

    public bool IsForm => HasInput || TakesValues;

    /// <summary>
    /// A window to fill in, not a warning with a list of what it is about. A read-only text box in it is a field or the log of an add-in
    /// ("3 old sheets deleted"): data, which must not lock the window.
    /// </summary>
    private bool TakesValues => HasComboBox || TextBoxes.Any(b => !b.ReadOnly);

    /// <summary>
    /// A message that could not be read, in a prompt or in a warning with a list of what it is about: nobody knows what the buttons answer.
    /// In a window to fill in it would not count anyway.
    /// </summary>
    public bool HasUnreadMessage => !TakesValues && TextBoxes.Any(b => b.Text is null);

    /// <summary>
    /// The same with what the native controls say. UI Automation can leave a text box out without an error (seen on 2026-12-25 on a busy machine:
    /// ENTER went into a delete warning), so its answer is never the only one. A dialog whose native texts were read is not unread.
    /// </summary>
    /// <param name="wholeDialog">False: a part of the dialog has no native texts, so these do not make up for what UI Automation did not read.</param>
    public DialogContent With(IReadOnlyList<string> labels, IReadOnlyList<DialogTextBox> boxes, bool wholeDialog = true) => this with
    {
        Texts = [.. labels, .. Texts],
        TextBoxes = [.. TextBoxes, .. boxes],
        Complete = Complete || (wholeDialog && labels.Count + boxes.Count > 0),
    };

    /// <summary>The words that are checked for forbidden terms.</summary>
    public IEnumerable<string> Checked => Texts
        .Concat(TextBoxes.Where(b => b.ReadOnly && (!IsForm || (!TakesValues && b.IsMessage))).Select(b => b.Text ?? string.Empty))
        .Concat(IsForm ? [] : Buttons);
}
