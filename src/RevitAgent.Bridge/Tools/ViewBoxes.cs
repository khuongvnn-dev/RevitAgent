namespace RevitAgent.Bridge.Tools
{
    using System;
    using System.Collections.Generic;
    using System.Linq;
    using Autodesk.Revit.DB;
    using RevitAgent.Bridge.Tools.Checks;
    using RevitAgent.Contracts.Bridge.Views;
    using RevitAgent.Contracts.Bridge.Wire;
    using RevitAgent.Contracts.Protocol;
    using RevitException = Autodesk.Revit.Exceptions.ApplicationException;

    /// <summary>What Revit knows about the crop of a view and the reach of elements, for <see cref="ViewJob"/>. <see cref="ViewPlane"/> does the geometry.</summary>
    internal static class ViewBoxes
    {
        /// <summary>Beyond this many elements their boxes have to do, invisible lines of families included.</summary>
        private const int MaxMeasured = 1000;

        public static bool HasCrop(View view) => !view.IsTemplate && view.get_Parameter(BuiltInParameter.VIEWER_CROP_REGION) != null;

        public static ViewPlane PlaneOf(BoundingBoxXYZ crop) => new ViewPlane(Numbers(crop.Transform.Origin), Numbers(crop.Transform.BasisX), Numbers(crop.Transform.BasisY));

        public static ViewFrame FrameOf(BoundingBoxXYZ crop) => new ViewFrame(crop.Min.X, crop.Min.Y, crop.Max.X, crop.Max.Y);

        /// <summary>The crop as an answer tells it: on or off, and its rectangle in the numbers that <c>crop</c> takes.</summary>
        public static WireObject? DescribeCrop(View view, LengthUnit unit)
        {
            if (!HasCrop(view))
            {
                return null;
            }

            var row = new WireObject { { "on", view.CropBoxActive } };
            if (!(view is View3D { IsPerspective: true }) && view.CropBox is { } box)
            {
                var frame = FrameOf(box);
                var (min, max) = PlaneOf(box).Shown(frame);
                row["min"] = Wire(min, unit);
                row["max"] = Wire(max, unit);
                row["size"] = Wire(new[] { frame.Width, frame.Height }, unit);
            }

            return row;
        }

        public static WireObject? DescribeSectionBox(View view, LengthUnit unit)
        {
            if (!(view is View3D { IsTemplate: false } space))
            {
                return null;
            }

            var row = new WireObject { { "on", space.IsSectionBoxActive } };
            if (space.IsSectionBoxActive)
            {
                var (min, max) = Extents(Corners(space.GetSectionBox()));
                row["min"] = Wire(min, unit);
                row["max"] = Wire(max, unit);
            }

            return row;
        }

        /// <summary>A crop with corners of its own or a break takes no new rectangle: it becomes a plain one first.</summary>
        public static void MakeRectangular(View view, List<string> notes)
        {
            var shape = view.GetCropRegionShapeManager();
            if (shape.CanHaveShape && shape.ShapeSet)
            {
                shape.RemoveCropRegionShape();
                notes.Add("its crop had a shape of its own, now it is a rectangle");
            }

            if (shape.CanBeSplit && shape.Split)
            {
                shape.RemoveSplit();
                notes.Add("its crop was broken in parts, now it is one");
            }
        }

        /// <summary>
        /// Model points around the elements to fit. Of a category those count that the view shows without its crop or section box
        /// (<paramref name="open"/> takes that away), else, when it shows none, all of the model.
        /// </summary>
        public static List<double[]> Reach(View view, List<object> fit, Action open, List<string> notes)
        {
            var doc = view.Document;
            if (fit.Count == 0 || fit.Any(f => f is string))
            {
                open();
                doc.Regenerate();
            }

            var elements = fit.Count == 0 ? Building(view) : fit.SelectMany(f => f is long id ? new List<Element> { Find.ById(doc, id, "to fit") } : OfCategory(view, (string)f, notes)).ToList();
            var points = elements.SelectMany(e => Reach(e, view, elements.Count <= MaxMeasured)).ToList();
            return points.Count > 0 ? points : throw new BridgeToolException(
                GatewayErrorCodes.NotFound,
                fit.Count == 0 ? "the view shows no part of a building to fit; pass {fit: [ids or categories]} or min and max." : "the elements to fit have no shape in the model.");
        }

        public static (double[] Min, double[] Max) Extents(IEnumerable<double[]> points)
        {
            var all = points.ToList();
            return (Enumerable.Range(0, 3).Select(i => all.Min(p => p[i])).ToArray(), Enumerable.Range(0, 3).Select(i => all.Max(p => p[i])).ToArray());
        }

        /// <summary>The corners of a box in model coordinates.</summary>
        public static List<double[]> Corners(BoundingBoxXYZ box) =>
            ViewPlane.Corners(Numbers(box.Min), Numbers(box.Max)).Select(c => Numbers(box.Transform.OfPoint(new XYZ(c[0], c[1], c[2])))).ToList();

        public static double[] Numbers(XYZ p) => new[] { p.X, p.Y, p.Z };

        public static List<object?> Wire(IEnumerable<double> feet, LengthUnit unit) => feet.Select(v => (object?)Math.Round(unit.FromFeet(v), unit.Name == "mm" ? 1 : 4)).ToList();

        private static List<Element> Building(View view) =>
            new FilteredElementCollector(view.Document, view.Id).WhereElementIsNotElementType()
                .Where(e => !e.ViewSpecific && e.Category is { CategoryType: CategoryType.Model } c && !ViewWords.NotBuilding.Contains(Ids.BuiltInCategoryName(c.Id))).ToList();

        private static List<Element> OfCategory(View view, string name, List<string> notes)
        {
            var doc = view.Document;
            var category = ViewJob.CategoryNamed(doc, name);
            var shown = new FilteredElementCollector(doc, view.Id).OfCategoryId(category.Id).WhereElementIsNotElementType().ToList();
            if (shown.Count > 0)
            {
                return shown;
            }

            var all = new FilteredElementCollector(doc).OfCategoryId(category.Id).WhereElementIsNotElementType().Where(e => !e.ViewSpecific).ToList();
            if (all.Count == 0)
            {
                throw new BridgeToolException(GatewayErrorCodes.NotFound, "the model has no element of the category '" + category.Name + "' to fit.");
            }

            notes.Add("it shows nothing of the category '" + category.Name + "': the crop fits all " + all.Count + " of the model");
            return all;
        }

        /// <summary>The corners of what can be seen of an element. The box of a family also holds its invisible lines, so its solids are asked first.</summary>
        private static IEnumerable<double[]> Reach(Element e, View view, bool measure)
        {
            try
            {
                if (measure && e is FamilyInstance && HostSolids.Solids(e) is { Count: > 0 } solids)
                {
                    return solids.SelectMany(s => Corners(s.GetBoundingBox())).ToList();
                }

                return (e.get_BoundingBox(null) ?? e.get_BoundingBox(view)) is { } box ? Corners(box) : new List<double[]>();
            }
            catch (RevitException)
            {
                return new List<double[]>(); // it has no shape Revit can tell
            }
        }
    }
}
