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
    /// view_export_image with <c>ids</c> or <c>points</c>: a close look at elements in a view made for the purpose (<see cref="TemporaryView"/>);
    /// the answer tells whether the model stayed as it was.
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
            if (TemporaryView.Refusal(doc) is { } refusal)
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
            var before = TemporaryView.StateOf(doc);
            var answer = Take(doc, scene);
            var change = TemporaryView.Change(before, TemporaryView.StateOf(doc));
            answer["model_unchanged"] = change == null;
            if (change != null)
            {
                scene.Notes.Add(change);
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

        private static WireObject Uncommitted(Document doc, LookScene scene) => TemporaryView.Undone(doc, Tool, () =>
        {
            scene.Make();
            return scene.Export();
        });

        private static WireObject Committed(Document doc, LookScene scene)
        {
            NetworkCalculation.NeedsQuiet(doc);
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
                    ModelEdit.End(doc, group.RollBack, onlyViews: true);
                }
            }
        }
    }
}
