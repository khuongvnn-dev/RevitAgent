namespace RevitAgent.Contracts.Bridge
{
    using System;
    using System.Collections.Generic;

    /// <summary>
    /// The dialogs of Revit that the Bridge answers itself, so that a call of a model-changing tool comes back although nobody is there to
    /// press a button. Only known, harmless ones, by dialog id, or by the exact text of a message that has no id. Only while a transaction
    /// of the tool runs: an instance is that time. (<see cref="SaveReminder"/> has a rule of its own.) Every other dialog is shown and stays
    /// for the user. Compiled into the Bridge as linked source; plain C# for net48 and net8+.
    /// </summary>
    public sealed class OwnDialogs : IDisposable
    {
        /// <summary>
        /// "You have not saved your project recently." Revit asks it when a document comes to the front that was not saved for a while, so also
        /// because of a call that opens or activates one. When it opens a moment after that call, the gateway finds it with the next one.
        /// </summary>
        public const string SaveReminder = "TaskDialog_Project_Not_Saved_Recently";

        /// <summary>"An unknown error occurred while accessing (file)." A family file that is cut off or partly overwritten; one button, Close.</summary>
        private const string UnknownFileError = "TaskDialog_Revit_File_Unknown_Error";

        private const int Ok = 1;
        private const int Cancel = 2;
        private const int No = 7;
        private const int Close = 8;

        /// <summary>Questions with the buttons Yes and No after an element got a new name. No, Revit's own default, renames nothing else.</summary>
        private static readonly Dictionary<string, string> RenameQuestions = new Dictionary<string, string>(StringComparer.Ordinal)
        {
            { "TaskDialog_Confirm_Level_Rename", "Revit asked whether the views of the renamed level get the new name too; answered No, they keep their names." },
            { "TaskDialog_Confirm_Plan_View_Rename", "Revit asked whether the level and the other views of the renamed plan get the new name too; answered No, they keep their names." },
        };

        /// <summary>
        /// A message without a dialog id and with one button, Close: "Failed to open document." in the languages of Revit 2022 and 2024
        /// (string 0xF101 of &lt;language&gt;\AdApplicationFrameRes.dll; the Hungarian file has none).
        /// </summary>
        private static readonly HashSet<string> OpenFailed = new HashSet<string>(StringComparer.Ordinal)
        {
            "Failed to open document.",
            "Dokument nelze otevřít.",
            "Fehler beim Öffnen des Dokuments.",
            "Error al abrir el documento.",
            "L'ouverture du document a échoué.",
            "Impossibile aprire il documento.",
            "ドキュメントを開くことに失敗しました。",
            "문서를 여는 데 실패했습니다.",
            "Otworzenie dokumentu nie powiodło się.",
            "Falha ao abrir documento.",
            "Не удалось открыть документ.",
            "打开文档失败。",
            "無法開啟文件。",
        };

        [ThreadStatic]
        private static OwnDialogs? _running;

        private readonly OwnDialogs? _outer = _running;
        private List<string> _notes = new List<string>();

        /// <summary>The transaction starts, on this thread (Revit's UI thread, which also raises the dialogs).</summary>
        public OwnDialogs() => _running = this;

        /// <summary>
        /// For Revit's DialogBoxShowing event. Presses the button through <paramref name="overrideResult"/> (true: Revit accepted it) and
        /// returns its label; null when the dialog is shown.
        /// </summary>
        /// <param name="callRuns">A call of the gateway runs, also without a transaction: enough for the save reminder.</param>
        public static string? Answer(string? dialogId, string? message, Func<int, bool> overrideResult, bool callRuns = false)
        {
            var id = (dialogId ?? string.Empty).Trim();
            if (id == SaveReminder)
            {
                // Its other buttons save the document or open the settings of the reminder, the next dialog.
                return callRuns && overrideResult(Cancel) ? "Cancel" : null;
            }

            var running = _running;
            if (running == null)
            {
                return null;
            }

            if (id.Length > 0 && id != UnknownFileError)
            {
                return RenameQuestions.TryGetValue(id, out var note) && overrideResult(No) ? running.Pressed("No", note) : null;
            }

            var text = (message ?? string.Empty).Trim();
            return id.Length == 0 && !OpenFailed.Contains(text) ? null
                : overrideResult(Close) ? running.Pressed("Close", "Revit said: " + text)
                : overrideResult(Ok) ? running.Pressed("OK", "Revit said: " + text) // the only button of a classic message box
                : null;
        }

        /// <summary>What the running transaction answered since the last call, one sentence per dialog, for the result or the error of the tool.</summary>
        public static IReadOnlyList<string> TakeNotes()
        {
            var running = _running;
            if (running == null)
            {
                return new string[0];
            }

            var notes = running._notes;
            running._notes = new List<string>();
            return notes;
        }

        public void Dispose() => _running = _outer;

        private string Pressed(string button, string note)
        {
            if (!_notes.Contains(note))
            {
                _notes.Add(note);
            }

            return button;
        }
    }
}
