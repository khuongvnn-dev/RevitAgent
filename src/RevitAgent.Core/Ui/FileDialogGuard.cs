using System.Text.RegularExpressions;
using RevitAgent.Core.Policy;
using RevitAgent.Core.Revit;
using RevitAgent.Core.Tools;

namespace RevitAgent.Core.Ui;

/// <summary>What is about to be done in a window. A caller that says nothing (a click at a point, keys that go to whatever has the focus) gets the strict answer.</summary>
public sealed record UiInput
{
    /// <summary>The element that gets the input.</summary>
    public UiElementId? On { get; init; }

    /// <summary>The whole new text of a box.</summary>
    public string? Text { get; init; }

    public IReadOnlyList<KeyStroke>? Keys { get; init; }

    /// <summary>A plain left click, or the pattern call that stands for one.</summary>
    public bool Press { get; init; }

    /// <summary>Scrolling and opening a list change nothing.</summary>
    public bool Looks { get; init; }

    public static UiInput Of(UiNode node) => new() { On = new UiElementId(node.ControlTypeId, node.AutomationId) };
}

public readonly record struct UiElementId(int ControlType, string AutomationId);

/// <summary>A file dialog as it stands: the label of its main button and what is in its file name box (null when that is not clear).</summary>
/// <param name="FileNameId">Control id of that box: 1001 in Save dialogs and in Revit, 1148 in the Open dialog of Windows.</param>
public sealed record FileDialogState(string Title, string Confirm, string Cancel, string? FileName, int FileNameId = 1001);

/// <summary>
/// While only copies may be edited, a file dialog (Open, Save As, Browse; of Revit, Windows or an add-in) takes a full path and its main
/// button, nothing else. It is a small file manager: its list deletes and renames files, its address bar starts programs, and it saves
/// anywhere (live finding 2026-12-26: a file outside the run folder was deleted with its Delete button).
/// </summary>
public static partial class FileDialogGuard
{
    private static readonly HashSet<string> FileNameBoxes = new(StringComparer.OrdinalIgnoreCase) { "1001", "1148", "1152", "13006", "FileNameControlHost" };

    /// <summary>The address bar and the "Look in" list go to another folder; the path that is typed must be a full one anyway.</summary>
    private const string AddressBar = "41477";

    /// <summary>The main button of a dialog that only reads the file. Any other label counts as writing.</summary>
    private static readonly HashSet<string> OpenLabels = new(StringComparer.OrdinalIgnoreCase)
    {
        "Open", "Öffnen", "Ouvrir", "Abrir", "Apri", "Openen", "Otwórz", "Otevřít", "Otevrít", "Megnyitás", "Открыть", "Mở", "開く", "打开", "開啟", "열기",
    };

    [GeneratedRegex(@"\.(rvt|rfa|rte|rft)$", RegexOptions.IgnoreCase)]
    private static partial Regex RevitFile();

    /// <summary>Revit writes files of its own beside an IFC file that it opens or links (a log, and the model it made of it).</summary>
    [GeneratedRegex(@"\.(ifc|ifczip|ifcxml)$", RegexOptions.IgnoreCase)]
    private static partial Regex IfcFile();

    [GeneratedRegex(@"\.(dll|exe|com|scr|msi|bat|cmd|ps1|vbs|js|lnk|url|addin|py|pyw|rb|cs|csx|vb|dyn|dyf|gh|ghx|lsp|xaml)$", RegexOptions.IgnoreCase)]
    private static partial Regex ProgramOrScript();

    /// <summary>Null when the window is not a file dialog.</summary>
    public static FileDialogState? Read(TopLevelWindow w)
    {
        if (!w.IsDialogClass)
        {
            return null;
        }

        var kids = Win32Windows.Children(w.Handle);
        if (!kids.Any(k => k.ClassName is "SHELLDLL_DefView" or "DUIViewWndClassName" || k.ClassName.StartsWith("SHBrowseForFolder", StringComparison.Ordinal) || k.ControlId == 13006))
        {
            return null;
        }

        string Label(int id) => kids.Where(k => k.ControlId == id && k.ClassName == "Button" && k.Parent == w.Handle).Select(k => Plain(Win32Windows.ReadText(k.Hwnd))).FirstOrDefault() ?? string.Empty;
        var names = kids.Where(k => k.ClassName == "Edit" && k.Visible && k.ControlId is 1001 or 1148 or 1152).Take(2).ToArray();
        return new FileDialogState(w.Title, Label(1), Label(2), names.Length == 1 ? Win32Windows.ReadText(names[0].Hwnd) : null, names.Length == 1 ? names[0].ControlId : 1001);
    }

    /// <summary>"&amp;Open" and "開く(&amp;O)" without the letter of the keyboard.</summary>
    private static string Plain(string? label) => Regex.Replace(label ?? string.Empty, @"\s*\(&.\)|&", string.Empty).Trim();

    /// <summary>Throws unless <paramref name="input"/> may go to the dialog.</summary>
    public static void Ensure(GatewayPolicy policy, AgentPaths paths, FileDialogState dialog, UiInput? input)
    {
        if (!policy.CopiesOnly || input is { Looks: true })
        {
            return;
        }

        if (input?.Keys is { } keys)
        {
            if (keys.All(k => k is { VirtualKey: 0x1B, Modifiers.Length: 0 }))
            {
                return; // Esc
            }

            if (keys.All(k => k is { VirtualKey: 0x0D, Modifiers.Length: 0 }) && IsFileNameBox(input.On))
            {
                EnsureFile(policy, paths, dialog, dialog.FileName);
                return;
            }

            throw Refusal(dialog, "these keys");
        }

        if (input?.On is not { } on)
        {
            throw Refusal(dialog, "input without a named element");
        }

        if (input.Text is { } text)
        {
            if (!IsFileNameBox(on))
            {
                throw Refusal(dialog, "text in this box");
            }

            EnsureFile(policy, paths, dialog, text);
            return;
        }

        if (input.Press && on.AutomationId == "1" && on.ControlType is ControlTypes.Button or ControlTypes.SplitButton)
        {
            EnsureFile(policy, paths, dialog, dialog.FileName);
            return;
        }

        var harmless = on.ControlType switch
        {
            ControlTypes.Button => on.AutomationId is "2" or "Close",
            ControlTypes.CheckBox or ControlTypes.RadioButton => true,
            ControlTypes.ComboBox => on.AutomationId != AddressBar,
            _ => false,
        };
        if (!input.Press || !harmless)
        {
            throw Refusal(dialog, "this element");
        }
    }

    /// <summary>The same rule for a button that is named by its label or its control id (revit_handle_dialog).</summary>
    public static void EnsureButton(GatewayPolicy policy, AgentPaths paths, FileDialogState dialog, string button)
    {
        bool Is(string id, string label) => button.Trim() == id || (label.Length > 0 && Plain(button).Equals(label, StringComparison.OrdinalIgnoreCase));
        var id = Is("2", dialog.Cancel) ? "2" : Is("1", dialog.Confirm) ? "1" : "?";
        Ensure(policy, paths, dialog, new UiInput { On = new UiElementId(ControlTypes.Button, id), Press = true });
    }

    /// <summary>
    /// True when <paramref name="on"/> is the file name box of a file dialog. A value that is only set there is shown, but the dialog keeps
    /// the name it had: it takes over what is typed (live finding 2026-12-27, Save As of Revit).
    /// </summary>
    public static bool TakesOnlyKeys(FileDialogState? dialog, UiElementId? on, string text)
    {
        if (dialog is null || !IsFileNameBox(on))
        {
            return false;
        }

        EnsureOneLine(text);
        return true;
    }

    /// <summary>A line break is Enter: it would press the main button in the middle of the text, with a name that nobody has checked.</summary>
    private static void EnsureOneLine(string? file)
    {
        if (file is not null && file.Any(char.IsControl))
        {
            throw GatewayException.Validation("A file name is one line without line breaks, tabs or other control characters. Type only the path, then press the main button of the dialog (selector id=1 type=Button). Nothing was typed or pressed.");
        }
    }

    private static bool IsFileNameBox(UiElementId? e) => e is { ControlType: ControlTypes.Edit or ControlTypes.ComboBox } box && FileNameBoxes.Contains(box.AutomationId);

    private static void EnsureFile(GatewayPolicy policy, AgentPaths paths, FileDialogState dialog, string? file)
    {
        EnsureOneLine(file); // before the path: "C:\a.csv<line break>\..\runs\b.csv" is one path for Windows, and two lines for the dialog
        if (string.IsNullOrWhiteSpace(file) || file.IndexOfAny(['"', '%', '*', '?', '<', '>', '|']) >= 0 || file.LastIndexOf(':') != 1 || !Path.IsPathFullyQualified(file))
        {
            throw GatewayException.Denied($"Refused in the file dialog \"{dialog.Title}\": the file name box must hold one full path (it holds \"{UiText.Clip(file ?? "nothing readable", 120)}\"). {Way(dialog)}");
        }

        if (policy.Level == SafetyLevel.Safe && ProgramOrScript().IsMatch(file.TrimEnd(' ', '.')))
        {
            throw GatewayException.Denied($"Refused in the file dialog \"{dialog.Title}\": '{file}' is a program or a script, and RevitAgent is in level Safe.");
        }

        if (policy.IsInSandbox(file, paths))
        {
            return;
        }

        if (!OpenLabels.Contains(dialog.Confirm))
        {
            throw new GatewayException(Contracts.Protocol.GatewayErrorCodes.SandboxViolation, $"Refused in the file dialog \"{dialog.Title}\": '{file}' is outside the run folder, and files are saved only there. {Way(dialog)}", new { path = file });
        }

        if (RevitFile().IsMatch(file.TrimEnd(' ', '.')))
        {
            throw new GatewayException(Contracts.Protocol.GatewayErrorCodes.SandboxViolation, $"Refused in the file dialog \"{dialog.Title}\": '{file}' is an original. Copy it with sandbox_copy_model and use the copy (doc_open; families: model_create_elements kind family).", new { path = file });
        }

        if (IfcFile().IsMatch(file.TrimEnd(' ', '.')))
        {
            throw new GatewayException(Contracts.Protocol.GatewayErrorCodes.SandboxViolation, $"Refused in the file dialog \"{dialog.Title}\": Revit writes files beside an IFC file that it opens or links, and '{file}' is outside the run folder. Copy it there with sandbox_copy_model (extra_files) and choose the copy.", new { path = file });
        }

        if (!File.Exists(file))
        {
            throw GatewayException.NotFound($"There is no file '{file}' to open.");
        }
    }

    private static string Way(FileDialogState dialog) => $"Set it with ui_type (selector type=Edit id={dialog.FileNameId}) to a path in the folder of your run (where sandbox_copy_model put the copy), then press the main button (selector id=1 type=Button).";

    private static GatewayException Refusal(FileDialogState dialog, string what) => GatewayException.Denied(
        $"Refused: {what} in the file dialog \"{dialog.Title}\". Its list, folders, menus and keys can delete, rename or start files. Allowed are the file name box, the lists of file types and options, " +
        $"check boxes, the main button (id=1) and Cancel (id=2). {Way(dialog)}");
}
