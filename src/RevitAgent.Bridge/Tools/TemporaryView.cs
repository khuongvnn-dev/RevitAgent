namespace RevitAgent.Bridge.Tools
{
    using System;
    using System.Linq;
    using Autodesk.Revit.DB;
    using RevitAgent.Contracts.Bridge;
    using RevitAgent.Contracts.Bridge.Checks;
    using RevitException = Autodesk.Revit.Exceptions.ApplicationException;

    /// <summary>
    /// A view made for one look at the model. It exists only inside a transaction that is always rolled back, so the model, its undo list and
    /// its state "modified" stay as they were; <see cref="StateOf"/> before and after tells whether that is so. Sandbox copies only: an original
    /// gets no transaction at all, whatever the owner's switches say, and a Revit that the user started only with "Let AI act" (the gateway sees to both).
    /// </summary>
    internal static class TemporaryView
    {
        /// <summary>
        /// Why this document must not get a temporary view, or another transaction that is rolled back; null when nothing here forbids it. The sandbox is known only in a Revit that the
        /// gateway launched; for any other the gateway has to check the document before the call.
        /// </summary>
        public static string? Refusal(Document doc)
        {
            var file = string.IsNullOrEmpty(doc.PathName) ? DocumentOrigins.Of(doc) : doc.PathName;
            return SandboxSaveGuard.FromEnvironment(Environment.GetEnvironmentVariable)?.ChangeRefusal(file);
        }

        /// <summary>
        /// For a tool that also works without such a view: null only when the gateway has said that it may be made here (<see cref="CheckVocabulary.OnCopy"/>),
        /// and nothing is in the way now. Else a word of <see cref="CheckVocabulary"/>; empty when the gateway did not say why.
        /// </summary>
        public static string? WhyNot(ToolContext ctx, Document doc) =>
            !ctx.Args.Bool(CheckVocabulary.OnCopy, false) ? ctx.Args.Str(CheckVocabulary.NoPlanBecause) ?? string.Empty
            : Refusal(doc) != null ? CheckVocabulary.Original
            : doc.IsReadOnly || doc.IsModifiable || doc.IsLinked || NetworkCalculation.RefusesChange(doc) ? CheckVocabulary.NotNow
            : null;

        /// <summary>Runs <paramref name="look"/> inside a transaction and undoes whatever it made.</summary>
        public static T Undone<T>(Document doc, string tool, Func<T> look)
        {
            NetworkCalculation.NeedsQuiet(doc);
            using (new OwnDialogs())
            using (var t = new Transaction(doc, "RevitAgent: " + tool))
            {
                t.Start();
                t.SetFailureHandlingOptions(t.GetFailureHandlingOptions().SetClearAfterRollback(true));
                try
                {
                    return look();
                }
                finally
                {
                    ModelEdit.End(doc, t.RollBack, onlyViews: true);
                }
            }
        }

        public static (bool Modified, int Views) StateOf(Document doc) => (doc.IsModified, new FilteredElementCollector(doc).OfClass(typeof(View)).GetElementCount());

        /// <summary>What Revit reports as changed though the view was undone; null when nothing.</summary>
        public static string? Change((bool Modified, int Views) before, (bool Modified, int Views) after) => before.Equals(after) ? null
            : "the temporary view was undone, but Revit reports a change: modified " + before.Modified + " -> " + after.Modified + ", views " + before.Views + " -> " + after.Views;

        /// <summary>The usual view type of this family, else any; null when the document has none, as a family file.</summary>
        public static ElementId? TypeOf(Document doc, ViewFamily family, ElementTypeGroup group)
        {
            var types = Find.Types(doc, null, typeof(ViewFamilyType)).Cast<ViewFamilyType>().Where(t => t.ViewFamily == family).ToList();
            var usual = doc.GetDefaultElementTypeId(group);
            return (types.FirstOrDefault(t => t.Id == usual) ?? types.FirstOrDefault())?.Id;
        }

        /// <summary>Takes a new view out of the hands of its template, which can hide what is looked for.</summary>
        public static void Plain(View view, ViewDetailLevel detail)
        {
            if (view.ViewTemplateId != ElementId.InvalidElementId)
            {
                view.ViewTemplateId = ElementId.InvalidElementId;
            }

            Try(() => view.Discipline = ViewDiscipline.Coordination); // the others hide or grey what is not theirs
            view.DetailLevel = detail;
        }

        /// <summary>The heights of a plan, from the internal origin; all four planes count from <paramref name="level"/> then.</summary>
        public static void SetRange(ViewPlan plan, Level level, double top, double cut, double bottom)
        {
            var range = plan.GetViewRange();
            foreach (var (plane, z) in new[] { (PlanViewPlane.TopClipPlane, top), (PlanViewPlane.CutPlane, cut), (PlanViewPlane.BottomClipPlane, bottom), (PlanViewPlane.ViewDepthPlane, bottom) })
            {
                range.SetLevelId(plane, level.Id);
                range.SetOffset(plane, z - level.ProjectElevation);
            }

            plan.SetViewRange(range);
        }

        /// <summary>A setting that some views or elements do not have: the view is worth having without it.</summary>
        public static void Try(Action set)
        {
            try
            {
                set();
            }
            catch (RevitException)
            {
            }
        }
    }
}
