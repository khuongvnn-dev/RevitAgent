namespace RevitAgent.Bridge.Tools
{
    using System;
    using System.Collections.Generic;
    using System.Linq;
    using Autodesk.Revit.DB;
    using RevitAgent.Bridge.Tools.Checks;
    using RevitAgent.Contracts.Bridge.ShopDrawing;
    using RevitAgent.Contracts.Bridge.Wire;
    using RevitAgent.Contracts.Protocol;
    using RevitException = Autodesk.Revit.Exceptions.ApplicationException;

    /// <summary>
    /// The kind dimension of model_create_elements: one chain of aligned dimensions between elements named by id. The rows have what Revit
    /// measures, segment by segment, so this is also a way to check a model: the numbers come from Revit and not from the caller.
    /// </summary>
    internal static class CreateDimensionKind
    {
        public const string Dimension = "dimension";

        public static readonly Dictionary<string, Func<CreateItem, IEnumerable<Element>>> Handlers = new Dictionary<string, Func<CreateItem, IEnumerable<Element>>>
        {
            { Dimension, MakeDimension },
        };

        private static IEnumerable<Element> MakeDimension(CreateItem item)
        {
            var doc = item.Doc;
            var view = Find.View(doc, item.ReqKey("view"));
            if (!(view is ViewPlan or ViewSection))
            {
                throw ToolArgs.Invalid(CreateViewKinds.Label(view) + " takes no dimension of model elements: use a plan, section or elevation.");
            }

            var through = InPlane(view, view is ViewPlan ? item.Points(1, 1)[0] : CreateModelKinds.Place(item, 1, 1).Points[0]);
            var type = item.Has("type") ? (DimensionType)CreateViewKinds.Choose(item, "dimension type", LinearTypes(doc), null) : null;
            doc.Regenerate(); // elements and views of earlier items have no geometry yet
            var finder = new DimensionReferences(doc, view);
            var plan = PlanOf(item, view, finder);
            var (from, to) = plan.LineThrough(ModelSource.Of(through));
            var line = Line.CreateBound(CreateSleeveKind.ToXyz(from), CreateSleeveKind.ToXyz(to));
            var references = new ReferenceArray();
            foreach (var stop in plan.Stops)
            {
                references.Append(finder.Of[stop.Option]);
            }

            Dimension dimension;
            try
            {
                dimension = (type == null ? doc.Create.NewDimension(view, line, references) : doc.Create.NewDimension(view, line, references, type))
                    ?? throw new BridgeToolException(GatewayErrorCodes.Conflict, "Revit made no dimension in " + CreateViewKinds.Label(view) + ".");
            }
            catch (RevitException ex)
            {
                throw ToolArgs.Invalid("Revit refuses this chain (" + string.Join(", ", plan.Stops.Select(s => s.Name)) + ") in " + CreateViewKinds.Label(view) + ": " + ModelEdit.Reason(ex) + " Leave out one reference after the other to find the one it does not take.");
            }

            doc.Regenerate();
            var measured = Measured(dimension, plan, finder);
            var short_ = measured.Where(m => m.Value < DimensionPlan.Same).ToList();
            if (short_.Count > 0)
            {
                throw ToolArgs.Invalid("segments without length: " + string.Join(", ", short_.Select(m => m.From?.Name + " to " + m.To?.Name)) + ". Leave out one of the two.");
            }

            item.Rows.AddRange(DimensionPlan.Rows(measured, item.Unit!.Name, out var differing));
            item.Rows.Add(new WireObject { { "from", measured[0].From?.Name }, { "to", measured[measured.Count - 1].To?.Name }, { "total", Math.Round(item.Unit.FromFeet(measured.Sum(m => m.Value)), 3) } });
            if (differing > 0)
            {
                item.Notes.Add(differing + " segment(s) measure otherwise than the coordinates of the elements say (by_coordinates).");
            }

            NoteHidden(item, view, plan, dimension);
            item.Place.Chain = (plan, finder);
            return new Element[] { dimension };
        }

        /// <summary>Compares the segments after the commit with the coordinates of the elements.</summary>
        public static void Compare(ReadBack.Case c)
        {
            if (!(c.Elements.FirstOrDefault() is Dimension dimension) || !(c.Place.Chain is { } chain))
            {
                return;
            }

            var check = c.Check(dimension);
            foreach (var (from, to, value, _) in Measured(dimension, chain.Plan, chain.Finder))
            {
                if (from != null && to != null && DimensionPlan.Expected(from, to) is { } expected)
                {
                    check.Length(from.Name + " to " + to.Name, expected, value);
                }
            }
        }

        private static DimensionPlan PlanOf(CreateItem item, View view, DimensionReferences finder)
        {
            var problems = new List<string>();
            var refs = new List<DimensionRef>();
            foreach (var entry in item.ReqKey("refs") as List<object?> ?? new List<object?> { item.Key("refs") })
            {
                if (!(DimensionWords.Read(entry, out var problem) is { } read))
                {
                    problems.Add(problem!);
                    continue;
                }

                try
                {
                    refs.Add(finder.Find(read.Id, read.Face));
                    if (read.Face == null && refs[refs.Count - 1].Options[0].Face is var used && used != DimensionWords.Center)
                    {
                        item.Notes.Add("refs without a face: used '" + read.Id + ":" + used + "'.");
                    }
                }
                catch (Exception ex) when (ex is BridgeToolException || ex is RevitException)
                {
                    problems.Add(read.Id + ": " + ModelEdit.Reason(ex).TrimEnd('.'));
                }
            }

            var plan = problems.Count > 0 ? null : DimensionPlan.Make(refs, ModelSource.Of(view.RightDirection), ModelSource.Of(view.UpDirection), problems);
            return plan ?? throw ToolArgs.Invalid(string.Join("; ", problems) + ".");
        }

        private static List<(DimensionStop? From, DimensionStop? To, double Value, string? Text)> Measured(Dimension dimension, DimensionPlan plan, DimensionReferences finder)
        {
            var doc = dimension.Document;
            string? Key(Reference r)
            {
                try
                {
                    return r.ConvertToStableRepresentation(doc);
                }
                catch (RevitException)
                {
                    return null;
                }
            }

            var stops = plan.InOrder(dimension.References.Cast<Reference>().Select(r => (Ids.Of(r.ElementId), Key(r))).ToList(), plan.Stops.ToDictionary(s => s, s => Key(finder.Of[s.Option])));
            DimensionStop? At(int i) => i < stops.Count ? stops[i] : null;
            return dimension.NumberOfSegments < 2
                ? new List<(DimensionStop?, DimensionStop?, double, string?)> { (At(0), At(1), dimension.Value ?? 0, dimension.ValueString) }
                : dimension.Segments.Cast<DimensionSegment>().Select((s, i) => (At(i), At(i + 1), s.Value ?? 0, (string?)s.ValueString)).ToList();
        }

        private static void NoteHidden(CreateItem item, View view, DimensionPlan plan, Dimension dimension)
        {
            var shown = CreateViewKinds.Visible(view, plan.Stops.Select(s => Ids.Make(s.Ref.Id)).Concat(new[] { dimension.Id }).Distinct().ToList());
            var hidden = plan.Stops.Select(s => s.Ref.Id).Distinct().Where(id => !shown.Contains(Ids.Make(id))).ToList();
            if (hidden.Count > 0)
            {
                item.Notes.Add("not visible in " + CreateViewKinds.Label(view) + ": " + string.Join(", ", hidden) + "; the values are right, but on paper the dimension ends at nothing.");
            }

            if (!shown.Contains(dimension.Id))
            {
                item.Notes.Add("the view does not show the new dimension: it may lie outside the crop region, or the category Dimensions is off.");
            }
        }

        private static IEnumerable<ElementType> LinearTypes(Document doc) =>
            new FilteredElementCollector(doc).OfClass(typeof(DimensionType)).Cast<DimensionType>().Where(t => t.StyleType == DimensionStyleType.Linear && !string.IsNullOrEmpty(t.Name));

        private static XYZ InPlane(View view, XYZ p) => p - view.ViewDirection.Multiply((p - view.Origin).DotProduct(view.ViewDirection));
    }
}
