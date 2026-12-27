namespace RevitAgent.Bridge.Tools
{
    using System;
    using System.Collections.Generic;
    using System.Linq;
    using Autodesk.Revit.ApplicationServices;
    using Autodesk.Revit.DB;
    using Autodesk.Revit.DB.Events;
    using RevitAgent.Contracts.Bridge;
    using RevitAgent.Contracts.Bridge.Wire;
    using RevitException = Autodesk.Revit.Exceptions.ApplicationException;

    /// <summary>
    /// While family_read opens a file and the families in it: warnings of Revit about these documents are dismissed, as with OK in the window that
    /// would hold up the call ("Constraints between geometry in the family can behave unpredictably ..."). Nothing is resolved, so no constraint is
    /// removed. Only warnings, and only of documents that this read opened and closes without saving; the documents of the user keep their windows,
    /// and so does every error. The dialogs of a file that cannot be opened are closed (<see cref="OwnDialogs"/>).
    /// </summary>
    internal sealed class BackgroundWarnings : IDisposable
    {
        private readonly Application _app;
        private readonly IBridgeLog? _log;
        private readonly List<Document> _others;
        private readonly OwnDialogs _dialogs = new OwnDialogs();
        private readonly List<string> _texts = new List<string>();

        public BackgroundWarnings(Application app, IBridgeLog? log)
        {
            (_app, _log, _others) = (app, log, app.Documents.Cast<Document>().ToList());
            _app.FailuresProcessing += OnFailures;
        }

        /// <summary>What was dismissed, each text once.</summary>
        public IReadOnlyList<string> Texts => _texts;

        public void Dispose()
        {
            _app.FailuresProcessing -= OnFailures;
            _dialogs.Dispose();
        }

        private void OnFailures(object? sender, FailuresProcessingEventArgs e)
        {
            try
            {
                var failures = e.GetFailuresAccessor();
                if (!(failures.GetDocument() is { } doc) || _others.Any(o => o.Equals(doc)))
                {
                    return;
                }

                foreach (var warning in failures.GetFailureMessages().Where(f => f.GetSeverity() == FailureSeverity.Warning).ToList())
                {
                    var text = (warning.GetDescriptionText() ?? string.Empty).Trim();
                    failures.DeleteWarning(warning);
                    if (!_texts.Contains(text))
                    {
                        _texts.Add(text);
                    }
                }
            }
            catch (RevitException ex)
            {
                _log?.Error("a warning about a family that is only read was left to Revit", ex); // it shows its window then
            }
        }
    }
}
