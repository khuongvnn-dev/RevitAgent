namespace RevitAgent.Bridge.Tools
{
    using System;
    using System.Collections.Generic;
    using System.Linq;
    using Autodesk.Revit.DB;
    using RevitAgent.Contracts.Bridge;
    using RevitAgent.Contracts.Bridge.Wire;
    using RevitException = Autodesk.Revit.Exceptions.ApplicationException;

    /// <summary>
    /// The kind solid of model_create_elements: one element (a DirectShape) made of simple shapes, for what no family in the model
    /// covers: furniture, lamps, plants, gates. <see cref="SolidPart"/> reads the parts and says where they are; this class builds them.
    /// </summary>
    internal static class CreateSolidKinds
    {
        public static readonly Dictionary<string, Func<CreateItem, IEnumerable<Element>>> Handlers = new Dictionary<string, Func<CreateItem, IEnumerable<Element>>>
        {
            { "solid", MakeSolid },
        };

        private const int MaxProblems = 10;

        private static IEnumerable<Element> MakeSolid(CreateItem item)
        {
            var doc = item.Doc;
            var category = Read(item);
            var (parts, at, turn) = (item.Place.Parts!, item.Place.Points![0], item.Place.Degrees);
            var (unit, shortest) = (item.Unit!, doc.Application.ShortCurveTolerance);
            var problems = new List<string>();
            var materials = new FilteredElementCollector(doc).OfClass(typeof(Material)).Cast<Material>().ToList();
            var shapes = new List<GeometryObject>();
            for (var i = 0; i < parts.Count; i++)
            {
                try
                {
                    var material = parts[i].Material ?? item.Key("material");
                    var id = material == null ? ElementId.InvalidElementId : Find.One(materials, material, "material", m => m.Name).Id;
                    shapes.AddRange(Build(parts[i], at, turn, id, unit, shortest));
                }
                catch (Exception ex) when (ex is RevitException || ex is BridgeToolException)
                {
                    problems.Add("parts[" + i + "] (" + parts[i].Shape + "): " + ModelEdit.Reason(ex));
                }
            }

            NeedNone(problems);
            var lying = parts.Select((p, i) => p.AxisFromSize ? "parts[" + i + "] " + "xyz"[p.Axis] : null).Where(t => t != null).ToList();
            if (lying.Count > 0)
            {
                item.Notes.Add("axis not given, taken from the size in which the cylinder is round: " + string.Join(", ", lying) + ".");
            }

            var solid = DirectShape.CreateElement(doc, category);
            if (item.Str("name") is { } name)
            {
                solid.SetName(name);
            }

            solid.SetShape(shapes);
            return new[] { solid };
        }

        /// <summary>Reads parts, point and turn of an item into its Place and returns its category. Nothing is made.</summary>
        internal static ElementId Read(CreateItem item)
        {
            var unit = item.Unit ?? throw LengthUnit.Missing("'parts'");
            var problems = new List<string>();
            var parts = SolidPart.Read(item.ReqKey("parts"), unit.ToFeet(1), item.Doc.Application.ShortCurveTolerance, problems);
            NeedNone(problems);
            var category = CategoryOf(item);
            (item.Place.Parts, item.Place.Points, item.Place.Degrees) = (parts, new List<XYZ> { PointOf(item) }, CreateRoofStairKinds.Number(item, "rotation") ?? 0);
            return category;
        }

        private static void NeedNone(List<string> problems)
        {
            if (problems.Count > 0)
            {
                throw ToolArgs.Invalid(string.Join("; ", problems.Take(MaxProblems)) + (problems.Count > MaxProblems ? " (+" + (problems.Count - MaxProblems) + " more)" : string.Empty));
            }
        }

        private static ElementId CategoryOf(CreateItem item)
        {
            var doc = item.Doc;
            if (!item.Has("category"))
            {
                item.Notes.Add("category not given: used Generic Models.");
                return new ElementId(BuiltInCategory.OST_GenericModel);
            }

            var asked = item.ReqStr("category");
            var id = ModelTools.ResolveCategory(doc, asked).Id;
            return DirectShape.IsValidCategoryId(id, doc)
                ? id
                : throw ToolArgs.Invalid("Revit does not allow a solid in the category '" + asked + "'. Usable: " + string.Join(", ", doc.Settings.Categories.Cast<Category>()
                    .Where(c => DirectShape.IsValidCategoryId(c.Id, doc)).Select(c => c.Name).OrderBy(n => n, StringComparer.OrdinalIgnoreCase)) + ".");
        }

        /// <summary>Where the origin of the parts goes. A point with z needs no level, so none is chosen or noted for it.</summary>
        private static XYZ PointOf(CreateItem item)
        {
            if (!item.Has("points"))
            {
                item.Notes.Add("points not given: the numbers in 'parts' are model coordinates.");
                return XYZ.Zero;
            }

            var point = item.Points(1, 1, CreateModelKinds.NoZ)[0];
            return point.Z != CreateModelKinds.NoZ && !item.Has("level") && !item.Has("elevation") ? point : CreateModelKinds.Place(item, 1, 1).Points[0];
        }

        private static IEnumerable<GeometryObject> Build(SolidPart part, XYZ at, double turn, ElementId material, LengthUnit unit, double shortest)
        {
            var middle = at + Vector(part.Middle(turn));
            if (part.Axis < 0)
            {
                return Faceted(part, middle, turn, material, shortest);
            }

            // z is the direction in which the part is long, x and y span its cross-section.
            XYZ Along(int axis) => Vector(part.Direction(axis % 3, turn));
            var (x, y, z) = (Along(part.Axis + 1), Along(part.Axis + 2), Along(part.Axis));
            var (a, b, half) = (part.Size[(part.Axis + 1) % 3] / 2, part.Size[(part.Axis + 2) % 3] / 2, part.Size[part.Axis] / 2);
            var (low, high) = (middle - (half * z), middle + (half * z));
            var look = new SolidOptions(material, ElementId.InvalidElementId);
            Solid Extruded(params Curve[] profile) => GeometryCreationUtilities.CreateExtrusionGeometry(new[] { CurveLoop.Create(profile) }, z, 2 * half, look);
            Solid Revolved(params Curve[] profile) => GeometryCreationUtilities.CreateRevolvedGeometry(new Frame(middle, x, y, z), new[] { CurveLoop.Create(profile) }, 0, 2 * Math.PI, look);
            switch (part.Shape)
            {
                case SolidPart.Cylinder: // in two halves: Revit takes no profile of one closed curve
                    return new[] { Extruded(Ellipse.CreateCurve(low, a, b, x, y, 0, Math.PI), Ellipse.CreateCurve(low, a, b, x, y, Math.PI, 2 * Math.PI)) };
                case SolidPart.Cone:
                    var corners = new List<XYZ> { low };
                    corners.AddRange(part.Radius > 0 ? new[] { low + (part.Radius * x) } : new XYZ[0]);
                    corners.AddRange(part.TopRadius > 0 ? new[] { high + (part.TopRadius * x) } : new XYZ[0]);
                    corners.Add(high);
                    return new[] { Revolved(Edges(corners)) };
                case SolidPart.Sphere:
                    try
                    {
                        return new[] { Revolved(Ellipse.CreateCurve(middle, a, half, x, z, -Math.PI / 2, Math.PI / 2), Line.CreateBound(high, low)) };
                    }
                    catch (RevitException)
                    {
                        return Faceted(part, middle, turn, material, shortest);
                    }

                default:
                    if (part.Shape == SolidPart.Extrusion)
                    {
                        PlanOutline.Check(new List<List<XYZ>> { part.Outline!.Select(p => new XYZ(part.Center[0] + p[0], part.Center[1] + p[1], 0)).ToList() }, unit);
                    }

                    return new[] { Extruded(Edges(part.Outline!.Select(p => low + (p[0] * x) + (p[1] * y)).ToList())) };
            }
        }

        /// <summary>A sphere with three different sizes: Revit has no curved surface for it that could be made from a profile.</summary>
        private static IEnumerable<GeometryObject> Faceted(SolidPart part, XYZ middle, double turn, ElementId material, double shortest)
        {
            var (x, y, z) = (Vector(part.Direction(0, turn)), Vector(part.Direction(1, turn)), Vector(part.Direction(2, turn)));
            var builder = new TessellatedShapeBuilder { Target = TessellatedShapeBuilderTarget.AnyGeometry, Fallback = TessellatedShapeBuilderFallback.Mesh };
            builder.OpenConnectedFaceSet(true);
            foreach (var face in part.Faces(shortest))
            {
                builder.AddFace(new TessellatedFace(face.Select(p => middle + (p[0] * x) + (p[1] * y) + (p[2] * z)).ToList(), material));
            }

            builder.CloseConnectedFaceSet();
            builder.Build();
            return builder.GetBuildResult().GetGeometricalObjects();
        }

        private static Curve[] Edges(List<XYZ> corners) => corners.Select((p, i) => (Curve)Line.CreateBound(p, corners[(i + 1) % corners.Count])).ToArray();

        private static XYZ Vector(double[] v) => new XYZ(v[0], v[1], v[2]);
    }
}
