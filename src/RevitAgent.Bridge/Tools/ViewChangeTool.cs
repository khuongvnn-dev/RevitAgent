namespace RevitAgent.Bridge.Tools
{
    using System.Collections.Generic;
    using System.Linq;
    using Autodesk.Revit.DB;
    using RevitAgent.Contracts.Bridge;
    using RevitAgent.Contracts.Bridge.Views;
    using RevitAgent.Contracts.Bridge.Wire;
    using RevitAgent.Contracts.Protocol;

    /// <summary>
    /// view_change: crop, section box, visibility, settings, ends of grid and level lines and the place on the sheet of many views in one
    /// transaction. <see cref="ViewJob"/> does the work for one view; everything is read back from the views after the commit.
    /// </summary>
    internal static class ViewChangeTool
    {
        private const string Tool = BridgeToolNames.ViewChange;
        private const int MaxViews = 200;
        private const int MaxProblems = 10;

        public static object? Change(ToolContext ctx)
        {
            var doc = ModelEdit.TargetDocument(ctx, Tool);
            var unit = LengthUnit.Parse(ctx.Args);
            var jobs = Jobs(doc, ctx.Args.List("changes"), unit);
            return ModelEdit.Run(doc, Tool, () => Apply(doc, jobs), () => Result(jobs, unit ?? LengthUnit.Millimeters));
        }

        /// <summary>One job per view of every entry. A view may be in several entries: all together get an extra, some of them another one.</summary>
        private static List<ViewJob> Jobs(Document doc, List<object?> changes, LengthUnit? unit)
        {
            if (changes.Count == 0)
            {
                throw ToolArgs.Invalid("Pass 'changes'. Example: " + ViewInput.ChangeExample);
            }

            var (jobs, problems, lengths) = (new List<ViewJob>(), new List<string>(), false);
            for (var i = 0; i < changes.Count; i++)
            {
                var (what, known) = ("changes[" + i + "]", problems.Count);
                var change = ViewChange.Read(changes[i], what, unit?.ToFeet(1) ?? 1, problems, ref lengths);
                if (problems.Count > known)
                {
                    continue;
                }

                foreach (var key in change.Views)
                {
                    try
                    {
                        var view = ViewNamed(doc, key);
                        jobs.Add(new ViewJob(view, change, unit) { TakenForView = view.IsTemplate && WireValues.AsString(key)?.Trim() != WireValues.AsString(Ids.Of(view.Id)) });
                    }
                    catch (BridgeToolException ex)
                    {
                        problems.Add(what + ": " + ex.Message);
                    }
                }
            }

            if (lengths && unit == null)
            {
                throw LengthUnit.Missing("the lengths of crop, section_box, annotation_crop, datums and place");
            }

            if (jobs.Count > MaxViews)
            {
                throw ToolArgs.Invalid(jobs.Count + " views in one call; the limit is " + MaxViews + ". Split the call.");
            }

            Refuse(problems);
            for (var i = 0; i < jobs.Count; i++)
            {
                jobs[i].Later.AddRange(jobs.Skip(i + 1).Where(j => j.View.Id == jobs[i].View.Id));
            }

            return jobs;
        }

        /// <summary>A view by name, sheet number or id, also a view template, or the view of a viewport.</summary>
        private static View ViewNamed(Document doc, object key)
        {
            if (key is long id && doc.GetElement(Ids.Make(id)) is Viewport port)
            {
                return (View)doc.GetElement(port.ViewId);
            }

            try
            {
                return Find.View(doc, key);
            }
            catch (BridgeToolException ex) when (ex.Code == GatewayErrorCodes.NotFound)
            {
                try
                {
                    return Find.View(doc, key, templates: true);
                }
                catch (BridgeToolException other) when (other.Code == GatewayErrorCodes.NotFound)
                {
                    throw ex;
                }
            }
        }

        /// <summary>Step by step for all views, because a view can need what an entry did to another one, such as its template.</summary>
        private static void Apply(Document doc, List<ViewJob> jobs)
        {
            foreach (var step in new System.Action<ViewJob>[] { j => j.Settings(), j => j.Visibility(), j => j.Boxes(), j => j.Lines(), j => j.OnSheet() })
            {
                jobs.ForEach(step);
                doc.Regenerate();
            }

            Refuse(jobs.SelectMany(j => j.Problems).ToList());
        }

        private static void Refuse(List<string> problems)
        {
            if (problems.Count > 0)
            {
                throw ToolArgs.Invalid("Nothing was changed. " + string.Join(" | ", problems.Distinct().Take(MaxProblems)) + (problems.Count > MaxProblems ? " | " + (problems.Count - MaxProblems) + " more problems." : string.Empty));
            }
        }

        private static WireObject Result(List<ViewJob> jobs, LengthUnit unit)
        {
            var (rows, checks) = (new Dictionary<long, WireObject>(), new Dictionary<long, Comparison>());
            var notes = new List<(string View, string Note)>();
            var asked = jobs.Select(j => (Ids.Of(j.View.Id), j.Asked)).ToList();
            for (var i = 0; i < jobs.Count; i++)
            {
                jobs[i].Forget(LastAsked.Overruled(asked, i));
            }

            foreach (var job in jobs)
            {
                var id = Ids.Of(job.View.Id);
                if (!rows.TryGetValue(id, out var row))
                {
                    rows[id] = row = new WireObject { { "id", id }, { "name", job.View.Name }, { "kind", ModelTools.KindOf(job.View.ViewType) } };
                    checks[id] = new Comparison(unit.Name);
                }

                try
                {
                    job.Describe(row, unit);
                    job.Compare(checks[id]);
                }
                catch (Autodesk.Revit.Exceptions.ApplicationException ex)
                {
                    job.Notes.Add("the change is made, but not all of it could be read back: " + ModelEdit.Reason(ex));
                }

                notes.AddRange(job.Notes.Select(n => (job.View.Name, n)));
            }

            var result = new WireObject { { "changed", rows.Count }, { "units", unit.Name }, { "elements", rows.Values.ToList<object?>() } };
            if (notes.Count > 0)
            {
                result["notes"] = notes.GroupBy(n => n.Note, n => n.View).Select(g => (object?)("'" + string.Join("', '", g.Distinct()) + "': " + g.Key)).ToList();
            }

            ReadBack.Try(result, () => ReadBackReport.Attach(result, checks.Select(c => (c.Key, c.Value)).ToList()));
            return result;
        }
    }
}
