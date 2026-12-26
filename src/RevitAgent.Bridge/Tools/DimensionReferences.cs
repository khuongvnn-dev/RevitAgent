namespace RevitAgent.Bridge.Tools
{
    using System;
    using System.Collections.Generic;
    using System.Linq;
    using Autodesk.Revit.DB;
    using RevitAgent.Bridge.Tools.Checks;
    using RevitAgent.Contracts.Bridge;
    using RevitAgent.Contracts.Bridge.Checks;
    using RevitAgent.Contracts.Bridge.ShopDrawing;
    using RevitAgent.Contracts.Bridge.Wire;
    using RevitAgent.Contracts.Protocol;
    using RevitException = Autodesk.Revit.Exceptions.ApplicationException;

    /// <summary>
    /// Finds what a dimension can hold on to: for an element id and the word of a face the reference of Revit, with its place and direction for
    /// <see cref="DimensionPlan"/>. Nothing is decided here.
    /// </summary>
    internal sealed class DimensionReferences
    {
        private const double Square = 0.999; // cosine: a face that looks along a direction
        private const int CenterIndexes = 8; // of the hidden references of a wall

        private static readonly Dictionary<string, FamilyInstanceReferenceType> InFamily = new Dictionary<string, FamilyInstanceReferenceType>
        {
            { DimensionWords.Left, FamilyInstanceReferenceType.Left },
            { DimensionWords.Right, FamilyInstanceReferenceType.Right },
            { DimensionWords.Front, FamilyInstanceReferenceType.Front },
            { DimensionWords.Back, FamilyInstanceReferenceType.Back },
            { DimensionWords.Top, FamilyInstanceReferenceType.Top },
            { DimensionWords.Bottom, FamilyInstanceReferenceType.Bottom },
        };

        private readonly Document _doc;
        private readonly View _view;
        private readonly Dictionary<string, string> _hidden = new Dictionary<string, string>(); // word -> the form of its reference that worked before

        public DimensionReferences(Document doc, View view)
        {
            _doc = doc;
            _view = view;
        }

        /// <summary>The reference behind each option that was handed out.</summary>
        public Dictionary<DimensionOption, Reference> Of { get; } = new Dictionary<DimensionOption, Reference>();

        /// <summary>What <paramref name="face"/> of an element can mean; null: the usual face of its kind. An error names the faces it has.</summary>
        public DimensionRef Find(long id, string? face)
        {
            var e = _doc.GetElement(Ids.Make(id)) ?? throw new BridgeToolException(GatewayErrorCodes.NotFound, "no element has the id " + id);
            var center = face is null or DimensionWords.Center;
            switch (e)
            {
                case Grid { Curve: Line line } when center:
                    return new DimensionRef(id, new[] { Plane(DimensionWords.Center, line.Origin, line.Direction.CrossProduct(XYZ.BasisZ), new Reference(e)) });
                case Level level when center:
                    return new DimensionRef(id, new[] { Plane(DimensionWords.Center, new XYZ(0, 0, level.ProjectElevation), XYZ.BasisZ, level.GetPlaneReference()) });
                case ReferencePlane plane when center:
                    return new DimensionRef(id, new[] { Plane(DimensionWords.Center, plane.BubbleEnd, plane.Normal, plane.GetReference()) });
                case CurveElement { GeometryCurve: Line drawn } when center:
                    return new DimensionRef(id, new[] { Along(drawn.Origin, drawn.Direction, drawn.Reference ?? new Reference(e)) });
                case MEPCurve { Location: LocationCurve { Curve: Line axis } } when center:
                    return new DimensionRef(id, new[] { Along(axis.Origin, axis.Direction, CenterLine(e, axis)) });
                case Wall wall:
                    return new DimensionRef(id, new[] { OfWall(wall, face ?? DimensionWords.Exterior) });
                case FamilyInstance instance:
                    return new DimensionRef(id, OfFamily(instance, face ?? DimensionWords.Center));
                case Opening opening:
                    return new DimensionRef(id, new[] { OfOpening(opening, face) });
                case Floor or RoofBase or Ceiling:
                    return new DimensionRef(id, new[] { OfSlab((HostObject)e, face) });
            }

            throw ToolArgs.Invalid(e is Grid or Level or ReferencePlane or CurveElement or MEPCurve && !center
                ? "it has one reference only, center: write the id alone"
                : e is Grid or CurveElement or MEPCurve ? "it is curved: a chain needs straight references"
                : (e.Category?.Name ?? "this") + " gives no reference: use walls, grids, levels, reference planes, lines, family instances, pipes and ducts, openings, floors, roofs or ceilings");
        }

        // ---- walls ----

        private DimensionOption OfWall(Wall wall, string face)
        {
            var side = face == DimensionWords.Interior ? ShellLayerType.Interior : ShellLayerType.Exterior;
            var (reference, flat) = HostObjectUtils.GetSideFaces(wall, side).Select(r => (Reference: r, Face: wall.GetGeometryObjectFromReference(r) as PlanarFace)).FirstOrDefault(r => r.Face != null);
            if (flat == null)
            {
                throw ToolArgs.Invalid("the wall has no flat " + side.ToString().ToLowerInvariant() + " face (curved, curtain or stacked)");
            }

            if (face is DimensionWords.Exterior or DimensionWords.Interior)
            {
                return Plane(face, flat.Origin, flat.FaceNormal, reference);
            }

            if (!EditVocabulary.LocationLines.Contains(face))
            {
                throw ToolArgs.Invalid("a wall has the faces " + string.Join(", ", EditVocabulary.LocationLines) + ", not " + face);
            }

            var depth = Depth(wall, face);
            var at = flat.Origin - flat.FaceNormal.Multiply(depth);
            var option = DimensionOption.Plane(face, ModelSource.Of(at), ModelSource.Of(flat.FaceNormal));
            if (option.SeenFrom(ModelSource.Of(_view.ViewDirection)) == null)
            {
                return option; // refused by the plan, with the kind of view that shows it
            }

            Of[option] = depth < DimensionPlan.Same ? reference
                : Hidden(wall, face, reference, flat, depth) ?? throw ToolArgs.Invalid("Revit gives no reference to its " + face + " here: use exterior or interior");
            return option;
        }

        private static double Depth(Wall wall, string face)
        {
            var layers = wall.WallType.GetCompoundStructure();
            if (layers == null || layers.GetFirstCoreLayerIndex() < 0)
            {
                return wall.Width / 2;
            }

            var widths = layers.GetLayers().Select(l => l.Width).ToList();
            var (first, last) = (layers.GetFirstCoreLayerIndex(), layers.GetLastCoreLayerIndex());
            return WallLine.Depth(face, widths.Take(first).Sum(), widths.Skip(first).Take(last - first + 1).Sum(), widths.Skip(last + 1).Sum());
        }

        /// <summary>
        /// The API has no name for the middle and the core of a wall, only numbered references that the user interface uses too. Which number is
        /// which is not documented, so each is tried: the right one is as far from the outer face as the layers say.
        /// </summary>
        private Reference? Hidden(Wall wall, string face, Reference outer, PlanarFace flat, double depth)
        {
            var forms = Enumerable.Range(0, CenterIndexes).SelectMany(i => new[] { ":-9999:" + i, ":-9999:" + i + ":SURFACE" });
            if (_hidden.TryGetValue(face, out var worked))
            {
                forms = new[] { worked }.Concat(forms.Where(f => f != worked));
            }

            foreach (var form in forms)
            {
                try
                {
                    var reference = Reference.ParseFromStableRepresentation(_doc, wall.UniqueId + form);
                    if (reference != null && Measured(outer, reference, flat) is { } value && Math.Abs(value - depth) < DimensionPlan.Same)
                    {
                        _hidden[face] = form;
                        return reference;
                    }
                }
                catch (RevitException)
                {
                    // no such reference
                }
            }

            return null;
        }

        private double? Measured(Reference a, Reference b, PlanarFace face)
        {
            using (var trial = ModelEdit.Attempt(_doc))
            {
                try
                {
                    var both = new ReferenceArray();
                    both.Append(a);
                    both.Append(b);
                    var from = face.Origin - _view.ViewDirection.Multiply((face.Origin - _view.Origin).DotProduct(_view.ViewDirection));
                    var dimension = _doc.Create.NewDimension(_view, Line.CreateBound(from - face.FaceNormal.Multiply(3), from + face.FaceNormal), both);
                    _doc.Regenerate();
                    return dimension?.Value;
                }
                finally
                {
                    trial.RollBack();
                }
            }
        }

        // ---- families ----

        private List<DimensionOption> OfFamily(FamilyInstance f, string face)
        {
            var toModel = f.GetTransform();
            var box = f.GetOriginalGeometry(new Options { DetailLevel = ViewDetailLevel.Fine })?.GetBoundingBox();
            var (min, max) = box == null ? (XYZ.Zero, XYZ.Zero) : (box.Min, box.Max);
            var options = new List<DimensionOption>();
            void Add(FamilyInstanceReferenceType type, XYZ at, XYZ normal)
            {
                if (f.GetReferences(type)?.FirstOrDefault() is { } reference)
                {
                    options.Add(Plane(face, toModel.OfPoint(at), toModel.OfVector(normal), reference, exact: false));
                }
            }

            if (face == DimensionWords.Center)
            {
                Add(FamilyInstanceReferenceType.CenterLeftRight, XYZ.Zero, XYZ.BasisX);
                Add(FamilyInstanceReferenceType.CenterFrontBack, XYZ.Zero, XYZ.BasisY);
                Add(FamilyInstanceReferenceType.CenterElevation, (min + max).Multiply(0.5), XYZ.BasisZ);
            }
            else if (InFamily.TryGetValue(face, out var type))
            {
                var (at, normal) = face switch
                {
                    DimensionWords.Left => (min, XYZ.BasisX),
                    DimensionWords.Right => (max, XYZ.BasisX),
                    DimensionWords.Front => (min, XYZ.BasisY),
                    DimensionWords.Back => (max, XYZ.BasisY),
                    DimensionWords.Bottom => (min, XYZ.BasisZ),
                    _ => (max, XYZ.BasisZ),
                };
                Add(type, at, normal);
            }

            if (options.Count > 0)
            {
                return options;
            }

            var has = InFamily.Where(p => f.GetReferences(p.Value)?.Count > 0).Select(p => p.Key).ToList();
            if (f.GetReferences(FamilyInstanceReferenceType.CenterLeftRight)?.Count > 0 || f.GetReferences(FamilyInstanceReferenceType.CenterFrontBack)?.Count > 0)
            {
                has.Insert(0, DimensionWords.Center);
            }

            throw ToolArgs.Invalid("the family '" + f.Symbol.FamilyName + "' has no reference " + face + (has.Count == 0 ? "; it has none at all" : "; it has " + string.Join(", ", has)));
        }

        // ---- openings and slabs ----

        /// <summary>The side of a rectangular opening, found from its middle on the faces of its host. In a wall left and right are as seen from outside.</summary>
        private DimensionOption OfOpening(Opening opening, string? face)
        {
            var wall = opening.Host as Wall;
            var (right, up) = wall != null ? (XYZ.BasisZ.CrossProduct(wall.Orientation), XYZ.BasisZ) : (_view.RightDirection, _view.UpDirection);
            var towards = SideOf(face, right, up) ?? throw ToolArgs.Invalid("an opening needs its side: left, right, top or bottom");
            if (opening.Host == null)
            {
                throw ToolArgs.Invalid("a shaft has no sides of its own: use the opening edges of one floor, or its walls");
            }

            XYZ middle;
            if (opening.IsRectBoundary)
            {
                var corners = opening.BoundaryRect;
                middle = (corners[0] + corners[1]).Multiply(0.5);
            }
            else
            {
                var points = opening.BoundaryCurves.Cast<Curve>().SelectMany(c => new[] { c.GetEndPoint(0), c.GetEndPoint(1) }).ToList();
                middle = new XYZ((points.Min(p => p.X) + points.Max(p => p.X)) / 2, (points.Min(p => p.Y) + points.Max(p => p.Y)) / 2, (points.Min(p => p.Z) + points.Max(p => p.Z)) / 2);
            }

            // The boundary may be drawn on a face or above the slab; the middle has to be inside the host to see its sides.
            var through = wall != null ? HostFrame.Wall(ModelSource.Of(wall.Orientation)) : HostFrame.Slab(new P3(0, 0, 1));
            middle = CreateSleeveKind.ToXyz(HoleMeasure.Of(HostSolids.Faces(ModelSource.Own(_doc), opening.Host), through, ModelSource.Of(middle), HoleMeasure.Anywhere).Middle);
            var side = FlatFaces(opening.Host)
                .Where(f => f.FaceNormal.DotProduct(towards) < -Square && (f.Origin - middle).DotProduct(towards) > 0 && f.Project(middle) != null)
                .OrderBy(f => (f.Origin - middle).DotProduct(towards)).FirstOrDefault();
            return side == null ? throw ToolArgs.Invalid("the opening has no straight side " + face + " (round, or at the edge of its host)") : Plane(face!, side.Origin, side.FaceNormal, side.Reference);
        }

        /// <summary>The top or underside, or the outermost straight edge on one side as the view shows it.</summary>
        private DimensionOption OfSlab(HostObject slab, string? face)
        {
            face ??= DimensionWords.Top;
            var upright = Math.Abs(_view.ViewDirection.Z) > Square; // a plan: top and bottom are edges there
            var towards = SideOf(face, _view.RightDirection, upright ? _view.UpDirection : XYZ.BasisZ) ?? throw ToolArgs.Invalid("a floor, roof or ceiling has the faces left, right, top and bottom, as the view shows them");
            var side = FlatFaces(slab).Where(f => f.FaceNormal.DotProduct(towards) > Square).OrderByDescending(f => f.Origin.DotProduct(towards)).FirstOrDefault();
            return side == null ? throw ToolArgs.Invalid("it has no flat face " + face + " square to this view") : Plane(face, side.Origin, side.FaceNormal, side.Reference);
        }

        private static XYZ? SideOf(string? face, XYZ right, XYZ up) => face switch
        {
            DimensionWords.Left => right.Negate(),
            DimensionWords.Right => right,
            DimensionWords.Top => up,
            DimensionWords.Bottom => up.Negate(),
            _ => null,
        };

        private static IEnumerable<PlanarFace> FlatFaces(Element host) =>
            (host.get_Geometry(new Options { ComputeReferences = true, DetailLevel = ViewDetailLevel.Fine }) ?? Enumerable.Empty<GeometryObject>()).OfType<Solid>().SelectMany(s => s.Faces.OfType<PlanarFace>()).Where(f => f.Reference != null);

        // ---- runs ----

        private Reference CenterLine(Element run, Line axis)
        {
            var lines = (run.get_Geometry(new Options { ComputeReferences = true, IncludeNonVisibleObjects = true, View = _view }) ?? Enumerable.Empty<GeometryObject>()).OfType<Line>()
                .Where(l => l.Reference != null && Math.Abs(l.Direction.DotProduct(axis.Direction)) > Square && axis.Distance(l.Origin) < DimensionPlan.Same);
            return lines.Select(l => l.Reference).FirstOrDefault() ?? axis.Reference ?? new Reference(run);
        }

        // ---- helpers ----

        private DimensionOption Plane(string face, XYZ at, XYZ normal, Reference reference, bool exact = true)
        {
            var option = DimensionOption.Plane(face, ModelSource.Of(at), ModelSource.Of(normal), exact);
            Of[option] = reference;
            return option;
        }

        private DimensionOption Along(XYZ at, XYZ direction, Reference reference)
        {
            var option = DimensionOption.Line(DimensionWords.Center, ModelSource.Of(at), ModelSource.Of(direction));
            Of[option] = reference;
            return option;
        }
    }
}
