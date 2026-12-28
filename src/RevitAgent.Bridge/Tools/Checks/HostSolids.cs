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

        /// <summary>What could not be read here; whoever uses the shapes of this document has to tell it.</summary>
        public Unread Unread { get; } = new Unread();

        /// <summary>The id of an element; one in a link with the name of the link, because ids count anew in every document.</summary>
        public object IdOf(Element e) => Link == null ? Ids.Of(e.Id) : (object)(Ids.Of(e.Id) + " (" + Doc.Title + ")");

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
            catch (RevitException ex)
            {
                Unread.Add("Revit cannot tell where it is, so it was not looked at: " + Attempt.Why(ex), IdOf(e));
                return null;
            }
        }

        /// <summary>
        /// The box around what one can see of a family: its solids and those of its nested families. Its bounding box also holds invisible lines, flow
        /// arrows and the like. That one is the answer for everything else, and for a family without a solid.
        /// </summary>
        public Box? BodyOf(Element e)
        {
            if (!(e is FamilyInstance family))
            {
                return BoxOf(e);
            }

            try
            {
                return Box.Around(HostSolids.Whole(family).SelectMany(part => HostSolids.Solids(this, part)).SelectMany(HostSolids.Corners).Select(Point)) ?? BoxOf(e);
            }
            catch (RevitException ex)
            {
                Unread.Add("Revit cannot read its body, so its bounding box was taken, which can be larger: " + Attempt.Why(ex), IdOf(e));
                return BoxOf(e);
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
        public static List<Solid> Solids(Element e) => Solids(ModelSource.Own(e.Document), e);

        /// <summary>The same; what cannot be read is told to <paramref name="source"/>.</summary>
        public static List<Solid> Solids(ModelSource source, Element e) => Parts(source, e).Select(p => p.Solid).ToList();

        /// <summary>The instance and its shared nested families, which are elements of their own.</summary>
        public static IEnumerable<FamilyInstance> Whole(FamilyInstance f) =>
            new[] { f }.Concat(f.GetSubComponentIds().Select(id => f.Document.GetElement(id)).OfType<FamilyInstance>().SelectMany(Whole));

        /// <summary>Points of a solid that hold all of it: those of its edges, and of the faces that bulge between their edges.</summary>
        public static IEnumerable<XYZ> Corners(Solid solid) =>
            solid.Edges.Cast<Edge>().SelectMany(e => e.Tessellate())
                .Concat(solid.Faces.Cast<Face>().Where(f => !(f is PlanarFace || f is CylindricalFace)).SelectMany(f => f.Triangulate()?.Vertices ?? Enumerable.Empty<XYZ>()));

        /// <summary>The solids with the name of their sub-category, null for what belongs to the category itself.</summary>
        /// <param name="read">Another geometry of the element than the one it has now.</param>
        /// <param name="meshes">Gets the parts that are no solids but only triangles.</param>
        public static List<(Solid Solid, string? Part)> Parts(ModelSource source, Element e, Func<GeometryElement?>? read = null, List<Mesh>? meshes = null)
        {
            var result = new List<(Solid Solid, string? Part)>();
            try
            {
                Collect(read != null ? read() : e.get_Geometry(new Options { DetailLevel = ViewDetailLevel.Fine }));
            }
            catch (RevitException ex)
            {
                Tell(ex);
            }

            return result;

            void Tell(RevitException ex) => source.Unread.Add("Revit cannot read all of its shape, so only the rest was looked at: " + Attempt.Why(ex), source.IdOf(e));

            void Collect(GeometryElement? geometry)
            {
                foreach (var part in geometry ?? Enumerable.Empty<GeometryObject>())
                {
                    try
                    {
                        if (part is Solid solid && solid.Faces.Size > 0 && solid.Volume > NoVolume)
                        {
                            result.Add((solid, e.Document.GetElement(solid.GraphicsStyleId) is GraphicsStyle { GraphicsStyleCategory: { Parent: not null } sub } ? sub.Name : null));
                        }
                        else if (part is GeometryInstance instance)
                        {
                            Collect(instance.GetInstanceGeometry());
                        }
                        else if (part is Mesh { NumTriangles: > 0 } mesh)
                        {
                            meshes?.Add(mesh);
                        }
                    }
                    catch (RevitException ex)
                    {
                        Tell(ex);
                    }
                }
            }
        }

        /// <summary>
        /// The surface of a beam or column as it was placed, before joins and cuts. One that lies wholly inside a wall or another beam and is joined to it
        /// has no solid left: Revit counts its volume to the other one.
        /// </summary>
        public static TriMesh MeshBeforeJoins(ModelSource source, FamilyInstance f) =>
            Mesh(source, f, Parts(source, f, () => f.GetOriginalGeometry(new Options { DetailLevel = ViewDetailLevel.Fine })?.GetTransformed(f.GetTransform())).Select(p => p.Solid).ToList());

        /// <summary>The flat and round faces of a host with their edges; faces of another form are left out, and then the way through may stay unclear.</summary>
        public static List<HostFace> Faces(ModelSource source, Element e)
        {
            var result = new List<HostFace>();
            foreach (var face in Solids(source, e).SelectMany(s => s.Faces.Cast<Face>()))
            {
                try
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
                catch (RevitException ex)
                {
                    source.Unread.Add("Revit cannot read one of its faces, so a hole or a way through it can be missing: " + Attempt.Why(ex), source.IdOf(e));
                }
            }

            return result;
        }

        /// <summary>
        /// The surface of an element, or of some of its solids. Revit cannot mesh every solid ("Faceting failed"): then it is tried coarser and face
        /// by face, and what is left is told to the source and missing in the mesh (<see cref="TriMesh.IsPartial"/>).
        /// </summary>
        public static TriMesh Mesh(ModelSource source, Element e, IEnumerable<Solid>? some = null)
        {
            var mesh = new TriMesh();
            foreach (var solid in some ?? Solids(source, e))
            {
                var parts = Attempt.First<List<(List<XYZ> Points, List<(int A, int B, int C)> Triangles)>, RevitException>(
                    out var why, () => Whole(solid, 0.5), () => Whole(solid, null), () => FaceByFace(solid, 0.5), () => FaceByFace(solid, null));
                if (parts == null)
                {
                    mesh.IsPartial = true;
                    source.Unread.Add("Revit cannot mesh its solid, so its distances, and whether it is a sleeve, are not known" + (why.Length > 0 ? ": " + why : string.Empty), source.IdOf(e));
                    continue;
                }

                foreach (var (points, triangles) in parts)
                {
                    mesh.Add(points.Select(source.Point), triangles);
                }
            }

            return mesh;
        }

        /// <param name="detail">From 0 (coarse) to 1; null leaves it to Revit.</param>
        private static List<(List<XYZ> Points, List<(int A, int B, int C)> Triangles)>? Whole(Solid solid, double? detail)
        {
            if (!SolidUtils.IsValidForTessellation(solid))
            {
                return null;
            }

            using (var controls = new SolidOrShellTessellationControls())
            {
                if (detail is { } level)
                {
                    controls.LevelOfDetail = level;
                }

                var triangulated = SolidUtils.TessellateSolidOrShell(solid, controls);
                var shells = Enumerable.Range(0, triangulated.ShellComponentCount).Select(triangulated.GetShellComponent).Select(shell => (
                    Enumerable.Range(0, shell.VertexCount).Select(shell.GetVertex).ToList(),
                    Enumerable.Range(0, shell.TriangleCount).Select(shell.GetTriangle).Select(t => (t.VertexIndex0, t.VertexIndex1, t.VertexIndex2)).ToList())).ToList();
                return shells.Count > 0 ? shells : null;
            }
        }

        /// <summary>Null when one face is missing: a surface with a hole cannot tell what is inside it.</summary>
        private static List<(List<XYZ> Points, List<(int A, int B, int C)> Triangles)>? FaceByFace(Solid solid, double? detail)
        {
            var faces = new List<(List<XYZ> Points, List<(int A, int B, int C)> Triangles)>();
            foreach (var face in solid.Faces.Cast<Face>())
            {
                var part = detail is { } level ? face.Triangulate(level) : face.Triangulate();
                if (part == null || part.NumTriangles == 0)
                {
                    return null;
                }

                faces.Add((part.Vertices.ToList(), Enumerable.Range(0, part.NumTriangles).Select(part.get_Triangle).Select(t => ((int)t.get_Index(0), (int)t.get_Index(1), (int)t.get_Index(2))).ToList()));
            }

            return faces.Count > 0 ? faces : null;
        }

        private static List<IReadOnlyList<P3>> Loops(ModelSource source, Face face)
        {
            var loops = new List<IReadOnlyList<P3>>();
            foreach (var loop in face.GetEdgesAsCurveLoops())
            {
                var points = new List<P3>();
                foreach (var curve in loop)
                {
                    var turns = curve switch { Line _ => 0, Arc arc => arc.Length / arc.Radius, _ => (double?)null };
                    points.AddRange(EdgePoints.Of(curve.Tessellate().Select(source.Point).ToList(), turns, part => source.Point(curve.Evaluate(part, true))));
                }

                loops.Add(points);
            }

            return loops;
        }
    }
}
