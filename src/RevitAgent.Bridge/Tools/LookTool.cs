namespace RevitAgent.Bridge.Tools
{
    using System;
    using System.Diagnostics;
    using Autodesk.Revit.DB;
    using RevitAgent.Contracts.Bridge;
    using RevitAgent.Contracts.Bridge.Look;
    using RevitAgent.Contracts.Bridge.Wire;
    using RevitAgent.Contracts.Protocol;

    /// <summary>
    /// view_export_image with <c>ids</c> or <c>points</c>: a close look at elements in a view made for the purpose. The view exists only
    /// inside a transaction that is always rolled back, so the model, its undo list and its state "modified" stay as they were; the answer
    /// tells whether that is so. Sandbox copies only: an original gets no transaction at all.
    /// </summary>
    internal static class LookTool
    {
        private const string Tool = BridgeToolNames.ViewExportImage;

        /// <summary>Revit refused to export a view of an open transaction, and exported the committed one: no use to try again in this session.</summary>
        private static bool _mustCommit;

        public static bool IsAsked(ToolArgs args) => args.Has("ids") || args.Has("points") || args.Has("from");

        public static WireObject Run(ToolContext ctx, Document doc, string target, int pixels)
        {
            // The gateway has checked the document and named it by its full path, which Document() matches exactly. In a Revit that the
            // gateway launched the sandbox is known here too, so it is checked once more before anything is started.
            var file = string.IsNullOrEmpty(doc.PathName) ? DocumentOrigins.Of(doc) : doc.PathName;
            if (SandboxSaveGuard.FromEnvironment(Environment.GetEnvironmentVariable)?.ChangeRefusal(file) is { } refusal)
            {
                throw new BridgeToolException(GatewayErrorCodes.SandboxViolation, Tool + " with ids or points makes a temporary view and works on sandbox copies only. '" + doc.Title + "': " + refusal + ". " + LookWords.WayOut);
            }

            if (doc.IsReadOnly)
            {
                throw new BridgeToolException(GatewayErrorCodes.TargetNotReady, "'" + doc.Title + "' is read-only now (opened read-only, or an edit mode such as a sketch is active), so Revit makes no temporary view in it. Export an existing view (view_id or name) instead.");
            }

            ModelEdit.TargetDocument(ctx, Tool);
            var clock = Stopwatch.StartNew();
            var scene = new LookScene(ctx.Args, doc, target, pixels);
            var before = StateOf(doc);
            var answer = Take(doc, scene);
            var after = StateOf(doc);
            answer["model_unchanged"] = before.Equals(after);
            if (!before.Equals(after))
            {
                scene.Notes.Add("the temporary view was undone, but Revit reports a change: modified " + before.Modified + " -> " + after.Modified + ", views " + before.Views + " -> " + after.Views);
            }

            if (scene.Notes.Count > 0)
            {
                answer["notes"] = scene.Notes;
            }

            answer["elapsed_ms"] = clock.ElapsedMilliseconds;
            return answer;
        }

        private static WireObject Take(Document doc, LookScene scene)
        {
            if (_mustCommit)
            {
                return Committed(doc, scene);
            }

            try
            {
                return Uncommitted(doc, scene);
            }
            catch (BridgeToolException ex) when (ex.Code == GatewayErrorCodes.TargetNotReady)
            {
                scene.Notes.Clear();
                var answer = Committed(doc, scene);
                _mustCommit = true;
                scene.Notes.Add("Revit exports no view of an open transaction here (" + ex.Message + "), so the view was committed and undone");
                return answer;
            }
        }

        private static WireObject Uncommitted(Document doc, LookScene scene)
        {
            using (new OwnDialogs())
            using (var t = new Transaction(doc, "RevitAgent: " + Tool))
            {
                t.Start();
                t.SetFailureHandlingOptions(t.GetFailureHandlingOptions().SetClearAfterRollback(true));
                try
                {
                    scene.Make();
                    return scene.Export();
                }
                finally
                {
                    t.RollBack();
                }
            }
        }

        private static WireObject Committed(Document doc, LookScene scene)
        {
            using (var group = new TransactionGroup(doc, "RevitAgent: " + Tool))
            {
                group.Start();
                try
                {
                    ModelEdit.InTransaction(doc, Tool, scene.Make, new ModelEdit.FailureCollector());
                    return scene.Export();
                }
                finally
                {
                    group.RollBack();
                }
            }
        }

        private static (bool Modified, int Views) StateOf(Document doc) => (doc.IsModified, new FilteredElementCollector(doc).OfClass(typeof(View)).GetElementCount());
    }
}
