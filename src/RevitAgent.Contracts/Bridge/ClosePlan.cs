namespace RevitAgent.Contracts.Bridge
{
    using System;
    using System.Collections.Generic;
    using System.Globalization;
    using System.Linq;

    /// <summary>What doc_close does first.</summary>
    public enum CloseStep
    {
        /// <summary>Close the document: it is not the active one.</summary>
        Close = 0,

        /// <summary>Make another open document active.</summary>
        SwitchToOther = 1,

        /// <summary>Open the empty helper project, which is active then.</summary>
        OpenEmptyProject = 2,

        /// <summary>Say why it stays open (<see cref="ClosePlan.Refusal"/>).</summary>
        Refuse = 3,
    }

    /// <summary>
    /// Revit cannot close the active document through its API, and only a document with a file can be made active. So the last model of a
    /// session stayed open, also beside a "Project1" that was never saved. In a Revit that the gateway launched an empty helper project
    /// is opened then; a person's Revit gets no document that nobody asked for. Compiled into the Bridge as linked source.
    /// </summary>
    public static class ClosePlan
    {
        /// <summary>Argument of doc_close that only the gateway sets: the folder for the helper, in the sandbox.</summary>
        public const string HelperFolder = "helper_folder";

        /// <summary>Argument of doc_close that only the gateway sets: the caller said save=false in so many words.</summary>
        public const string MayDiscard = "may_discard";

        /// <summary>
        /// The time that is written on the file of a new helper. A save gives it another one, whoever saves: then somebody's work is in it, and
        /// it is not used as the empty one and not deleted any more.
        /// </summary>
        public static readonly DateTime Untouched = new DateTime(2000, 1, 1, 0, 0, 0, DateTimeKind.Utc);

        public static bool IsUntouched(DateTime lastWriteUtc) => Math.Abs((lastWriteUtc - Untouched).TotalSeconds) < 3;

        /// <summary>How the files of all helpers begin.</summary>
        public const string HelperPrefix = "empty-helper-";

        /// <summary>The helper of one Revit process; a later process with the same pid gets another file.</summary>
        /// <param name="number">From 2 on when somebody saved in the ones before.</param>
        public static string HelperName(int pid, DateTime started, int number = 1) =>
            HelperPrefix + pid.ToString(CultureInfo.InvariantCulture) + "-" + started.ToString("yyyyMMddHHmmss", CultureInfo.InvariantCulture) +
            (number > 1 ? "-" + number.ToString(CultureInfo.InvariantCulture) : string.Empty) + ".rvt";

        /// <summary>Why doc_save does not write the helper in place.</summary>
        public static string SaveRefusal(string title) =>
            "'" + title + "' is the empty helper project of doc_close, which closes at the next doc_open, so it is not saved in place. " +
            "To keep what is in it, pass save_as: the absolute path of a new .rvt file in the sandbox. For a new project use doc_new.";

        /// <summary>
        /// The document to make active: the named one, else the first of the open ones; the helper only when there is no other, also when it is
        /// the named one (it stays open when somebody has drawn in it).
        /// </summary>
        /// <param name="named">What the caller asked for, when it can be made active.</param>
        /// <param name="open">All that can be made active.</param>
        public static T? PickOther<T>(T? named, IReadOnlyList<T> open, Func<T, bool> isHelper)
            where T : class =>
            named != null && !isHelper(named) ? named : open.FirstOrDefault(d => !isHelper(d)) ?? open.FirstOrDefault();

        /// <param name="activateOther">The caller allows another document to become the active one.</param>
        /// <param name="hasOther">Another open document has a local file.</param>
        /// <param name="mayOpenEmpty">The gateway launched this Revit and named a folder for the helper.</param>
        /// <param name="isEmptyProject">The document to close is that helper.</param>
        /// <param name="losesChanges">It has unsaved changes, and the caller did not say save=false.</param>
        public static CloseStep First(bool isActive, bool activateOther, bool hasOther, bool mayOpenEmpty, bool isEmptyProject, bool losesChanges)
        {
            if (!isActive)
            {
                return CloseStep.Close;
            }

            if (!activateOther)
            {
                return CloseStep.Refuse;
            }

            return hasOther ? CloseStep.SwitchToOther : mayOpenEmpty && !isEmptyProject && !losesChanges ? CloseStep.OpenEmptyProject : CloseStep.Refuse;
        }

        /// <param name="activateOther">It was allowed, and still no other document is active.</param>
        public static string Refusal(string title, bool activateOther, bool hasOther, bool mayOpenEmpty, bool isEmptyProject, bool losesChanges)
        {
            if (activateOther && !hasOther && mayOpenEmpty && !isEmptyProject && losesChanges)
            {
                return "'" + title + "' is the last model with a file and has unsaved changes, so it stays open. Keep them with doc_save, then call doc_close again; or pass save=false to close it without them.";
            }

            var active = "'" + title + "' is the active document, and Revit cannot close the active document through the API. ";
            if (isEmptyProject && !hasOther)
            {
                return active + "It is the empty helper project of doc_close; it closes by itself when another model is opened with doc_open. To close everything use revit_close.";
            }

            if (!activateOther && (hasOther || mayOpenEmpty))
            {
                return active + "Pass activate_other=true: " + (hasOther
                    ? "another open document becomes the active one, then this one is closed."
                    : "no other open document has a file, so an empty helper project is opened first, then this one is closed.");
            }

            return active + (hasOther || mayOpenEmpty
                ? "Revit did not make another document active. Look at revit_list_dialogs, then try again."
                : "No other open document has a local file to switch to. Open another sandbox copy with doc_open first, then close this one, or ask the user to close it.");
        }
    }
}
