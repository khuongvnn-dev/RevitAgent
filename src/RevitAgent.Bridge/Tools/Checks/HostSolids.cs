namespace RevitAgent.Bridge.Tools.Checks
{
    using System;
    using System.Collections.Generic;
    using System.Linq;
    using Autodesk.Revit.DB;
    using RevitAgent.Contracts.Bridge.Checks;
    using RevitException = Autodesk.Revit.Exceptions.ApplicationException;

    /// <summary>
    /// A document a check looks into: the model itself, or a loaded link with its place in the model. In an MEP model the walls, floors and
    /// beams usually are in links. Everything that comes out of here is in the coordinates of the model.
    /// </summary>
    internal sealed class ModelSource
    {
        private ModelSource(Document doc, RevitLinkInstance? link)
        {
            Doc = doc;
            Link = link;
            ToModel = link?.GetTotalTransform() ?? Transform.Identity;
        }

        public Document Doc { get; }

        /// <summary>The placed link; null for the model itself.</summary>
        public RevitLinkInstance? Link { get; }

        public Transform ToModel { get; }

        /// <summary>The model itself, without looking for links.</summary>
        public static ModelSource Own(Document doc) => new ModelSource(doc, null);

        /// <summary>The model and its loaded links. A link that is not loaded is added to <paramref name="notLoaded"/>.</summary>
        public static List<ModelSource> All(Document doc, List<RevitLinkInstance> notLoaded)
        {
            var all = new List<ModelSource> { new ModelSource(doc, null) };
            foreach (var link in new FilteredElementCollector(doc).OfClass(typeof(RevitLinkInstance)).Cast<RevitLinkInstance>())
            {
                if (link.GetLinkDocument() is { } linked)
                {
                    all.Add(new ModelSource(linked, link));
                }
                else
                {
                    notLoaded.Add(link);
                }
            }

            return all;
        }

        /// <summary>Names an element of this document; the same link placed twice gives two names.</summary>
        public string Key(Element e) => (Link == null ? string.Empty : Ids.Of(Link.Id) + ":") + Ids.Of(e.Id);

        public P3 Point(XYZ p) => Of(ToModel.OfPoint(p));

        public P3 Vector(XYZ v) => Of(ToModel.OfVector(v));

        public Box? BoxOf(Element e)
        {
            try
            {
                return e.get_BoundingBox(null) is { } b
                    ? Box.Around(new Box(Of(b.Min), Of(b.Max)).Corners().Select(c => Point(b.Transform.OfPoint(new XYZ(c.X, c.Y, c.Z)))))
                    : null;
            }
            catch (RevitException)
            {
                return null;
            }
        }

        /// <summary>
        /// The elements of the given categories (null: all family instances) whose box touches <paramref name="box"/>, without demolished ones and
        /// those of a design option that is not the primary one.
        /// </summary>
        public List<Element> Near(ICollection<ElementId>? categories, Box box)
        {
            var back = ToModel.Inverse;
            var local = Box.Around(box.Corners().Select(c => Of(back.OfPoint(new XYZ(c.X, c.Y, c.Z)))))!.Value.Grown(Penetrations.Touch);
            var collector = new FilteredElementCollector(Doc).WhereElementIsNotElementType();
            collector = categories == null ? collector.OfClass(typeof(FamilyInstance)) : collector.WherePasses(new ElementMulticategoryFilter(categories));
            return collector
                .WherePasses(new BoundingBoxIntersectsFilter(new Outline(new XYZ(local.Min.X, local.Min.Y, local.Min.Z), new XYZ(local.Max.X, local.Max.Y, local.Max.Z))))
                .Where(IsBuilt)
                .OrderBy(e => Ids.Of(e.Id))
                .ToList();
        }

        /// <summary>Not demolished, and in the main model or the primary design option.</summary>
        public static bool IsBuilt(Element e) => !(e.DesignOption is { IsPrimary: false }) && (e.DemolishedPhaseId == null || e.DemolishedPhaseId == ElementId.InvalidElementId);

        internal static P3 Of(XYZ p) => new P3(p.X, p.Y, p.Z);
    }

    /// <summary>The shape of an element: its solids, its faces with their holes (for what goes through it) and its surface as triangles.</summary>
    internal static class HostSolids
    {
        private const double NoVolume = 1e-9; // cubic feet

        /// <summary>The solids of <paramref name="e"/> in the coordinates of its own document.</summary>
        public static List<Solid> Solids(Element e) => Parts(e).Select(p => p.Solid).ToList();

        /// <summary>The solids with the name of their sub-category, null for what belongs to the category itself.</summary>
        public static List<(Solid Solid, string? Part)> Parts(Element e)
        {
            var result = new List<(Solid Solid, string? Part)>();
            try
            {
                Collect(e.Document, e.get_Geometry(new Options { DetailLevel = ViewDetailLevel.Fine }), result);
            }
            catch (RevitException)
            {
                result.Clear(); // no readable shape: the caller names the element as not checked
            }

            return result;
        }

        /// <summary>The flat and round faces of a host with their edges; faces of another form are left out, and then the way through may stay unclear.</summary>
        public static List<HostFace> Faces(ModelSource source, Element e)
        {
            var result = new List<HostFace>();
            foreach (var face in Solids(e).SelectMany(s => s.Faces.Cast<Face>()))
            {
                switch (face)
                {
                    case PlanarFace flat:
                        result.Add(HostFace.Flat(source.Point(flat.Origin), source.Vector(flat.FaceNormal), Loops(source, face)));
                        break;
                    case CylindricalFace round:
                        var box = face.GetBoundingBox();
                        var middle = (box.Min + box.Max) * 0.5;
                        var (at, normal) = (face.Evaluate(middle), face.ComputeNormal(middle));
                        var fromAxis = at - round.Origin - round.Axis.Multiply((at - round.Origin).DotProduct(round.Axis));
                        result.Add(HostFace.Curved(source.Point(round.Origin), source.Vector(round.Axis), fromAxis.GetLength(), normal.DotProduct(fromAxis) > 0, Loops(source, face)));
                        break;
                }
            }

            return result;
        }

        public static TriMesh Mesh(ModelSource source, Element e) => Mesh(source, Solids(e));

        public static TriMesh Mesh(ModelSource source, IEnumerable<Solid> solids)
        {
            var mesh = new TriMesh();
            foreach (var solid in solids)
            {
                using (var controls = new SolidOrShellTessellationControls { LevelOfDetail = 0.5 })
                {
                    if (!SolidUtils.IsValidForTessellation(solid))
                    {
                        continue;
                    }

                    var triangulated = SolidUtils.TessellateSolidOrShell(solid, controls);
                    for (var i = 0; i < triangulated.ShellComponentCount; i++)
                    {
                        var shell = triangulated.GetShellComponent(i);
                        mesh.Add(
                            Enumerable.Range(0, shell.VertexCount).Select(v => source.Point(shell.GetVertex(v))).ToList(),
                            Enumerable.Range(0, shell.TriangleCount).Select(shell.GetTriangle).Select(t => (t.VertexIndex0, t.VertexIndex1, t.VertexIndex2)));
                    }
                }
            }

            return mesh;
        }

        private static void Collect(Document doc, GeometryElement? geometry, List<(Solid Solid, string? Part)> into)
        {
            foreach (var part in geometry ?? Enumerable.Empty<GeometryObject>())
            {
                if (part is Solid solid && solid.Faces.Size > 0 && solid.Volume > NoVolume)
                {
                    into.Add((solid, doc.GetElement(solid.GraphicsStyleId) is GraphicsStyle { GraphicsStyleCategory: { Parent: not null } sub } ? sub.Name : null));
                }
                else if (part is GeometryInstance instance)
                {
                    Collect(doc, instance.GetInstanceGeometry(), into);
                }
            }
        }

        private static List<IReadOnlyList<P3>> Loops(ModelSource source, Face face)
        {
            var loops = new List<IReadOnlyList<P3>>();
            foreach (var loop in face.GetEdgesAsCurveLoops())
            {
                var points = new List<P3>();
                foreach (var curve in loop)
                {
                    var tessellated = curve.Tessellate();
                    points.AddRange(tessellated.Take(tessellated.Count - 1).Select(source.Point)); // the last one is the first of the next curve
                }

                loops.Add(points);
            }

            return loops;
        }
    }
}
