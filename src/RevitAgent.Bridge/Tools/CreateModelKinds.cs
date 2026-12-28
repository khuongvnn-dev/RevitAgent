namespace RevitAgent.Bridge.Tools
{
    using System;
    using System.Collections.Generic;
    using System.Linq;
    using Autodesk.Revit.DB;
    using Autodesk.Revit.DB.Electrical;
    using Autodesk.Revit.DB.Mechanical;
    using Autodesk.Revit.DB.Plumbing;
    using Autodesk.Revit.DB.Structure;
    using RevitAgent.Contracts.Bridge;
    using RevitAgent.Contracts.Bridge.Checks;
    using RevitAgent.Contracts.Bridge.Mep;
    using RevitAgent.Contracts.Bridge.Wire;
    using RevitAgent.Contracts.Protocol;

    /// <summary>
    /// The kinds of model_create_elements that stand in the model: walls, pipe, duct, cable tray and conduit routes (drawn by
    /// CreateMepRoutes), levels, grids and family instances. All lengths and points in here are feet from the internal origin.
    /// </summary>
    internal static class CreateModelKinds
    {
        public static readonly Dictionary<string, Func<CreateItem, IEnumerable<Element>>> Handlers = new Dictionary<string, Func<CreateItem, IEnumerable<Element>>>
        {
            { "wall", MakeWalls },
            { "pipe", MakePipes },
            { "duct", MakeDucts },
            { "cable_tray", MakeCableTrays },
            { "conduit", MakeConduits },
            { "level", MakeLevel },
            { "grid", MakeGrid },
            { "family_instance", MakeInstance },
        };

        internal const double Millimeter = 1 / 304.8;
        internal const double MinLength = 1 / 120.0; // Revit refuses an MEP curve shorter than 0.1 inch
        internal const double DefaultHeight = 3000 * Millimeter;
        private const double NearHeight = 1500 * Millimeter; // a wall this much over or under a point is told as near
        private const double GridMargin = 10; // feet above the highest and below the lowest level
        internal const double NoZ = -1e9; // marks a point that was given without z
        private const double Parallel = 1 - 1e-6; // cosine of the angle up to which two directions count as the same
        private const string PassHost = "Pass the id of a wall, floor, ceiling or roof as 'element' to put it on the nearest face.";

        private static IEnumerable<Element> MakeWalls(CreateItem item)
        {
            var doc = item.Doc;
            var type = TypeOf<WallType>(item, ElementTypeGroup.WallType);
            var outside = ReadWall(item, type);
            var (level, points, placement) = (item.Place.Level!, item.Place.Points!, item.Place.Wall!);
            if (outside != null)
            {
                return new[] { MakeWallFace(item, type, level, outside, placement) };
            }

            var z = points[0].Z;
            var heightIsSet = Sets(item, BuiltInParameter.WALL_USER_HEIGHT_PARAM); // read-only on a wall that ends at a level
            var (top, height) = placement.HeightFrom(z, () => LevelAbove(item, level, z), heightIsSet, DefaultHeight);
            item.Place.Height = height;
            var middle = placement.Centers(points);
            var walls = new List<Wall>();
            for (var i = 1; i < middle.Count; i++)
            {
                var line = Line.CreateBound(At(middle[i - 1], level.ProjectElevation), At(middle[i], level.ProjectElevation));
                var wall = Wall.Create(doc, line, type.Id, level.Id, height, z - level.ProjectElevation, placement.Flip, false);
                TrySet(wall, BuiltInParameter.WALL_HEIGHT_TYPE, top?.Id ?? ElementId.InvalidElementId);
                walls.Add(wall);
            }

            WallJoins.Free(item, walls, middle);
            doc.Regenerate(); // the top constraint decides which of the two parameters below can be changed
            WallJoins.Settle(item, walls, middle);
            foreach (var wall in walls)
            {
                TrySet(wall, BuiltInParameter.WALL_TOP_OFFSET, placement.TopOffset);
                TrySet(wall, BuiltInParameter.WALL_USER_HEIGHT_PARAM, height);
            }

            placement.Show(walls);
            if (!heightIsSet && placement.Top == null)
            {
                NoteHeight(item, top, height);
            }

            return walls;
        }

        /// <summary>
        /// What an item says about its walls, without making them: level, points and location line are in its Place then. Returns the outer side of a
        /// wall that is given by the corners of its face, which are in Place.Loops; null for a route.
        /// </summary>
        internal static XYZ? ReadWall(CreateItem item, WallType type)
        {
            var (_, points) = Place(item, 2);
            var corners = points.Select(p => new[] { p.X, p.Y, p.Z }).ToList();
            item.Place.Wall = new WallPlacement(item, type);
            if (WallOutline.IsOne(corners))
            {
                return ReadWallFace(item, new WallOutline(corners), item.Place.Wall);
            }

            NeedSameZ(points, "The base of a wall is level, and the outline of its face needs 3 points");
            return null;
        }

        private static XYZ ReadWallFace(CreateItem item, WallOutline outline, WallPlacement placement)
        {
            if (item.Has("top_level") || item.Has("top_offset"))
            {
                throw ToolArgs.Invalid("'points' of different z are the face of the wall and give its height: leave out top_level and top_offset.");
            }

            if (outline.Off >= 0)
            {
                throw ToolArgs.Invalid("'points' of different z are the corners of the face of one wall, in one vertical plane, but points[" + outline.Off + "] is " + Num(item, outline.Distance)
                    + " beside the plane through points[0] and points[" + outline.Far + "]. For a route of walls give all points the same z, or none.");
            }

            try
            {
                PlanOutline.Check(new List<List<XYZ>> { outline.Face.Select(p => new XYZ(p[0], p[1], 0)).ToList() }, item.Unit!);
            }
            catch (BridgeToolException ex)
            {
                throw ToolArgs.Invalid(ex.Message + " Here the two numbers of a point are the distance along the wall and z.");
            }

            var outside = new XYZ(outline.Outside[0], outline.Outside[1], 0).Multiply(placement.Flip ? -1 : 1);
            var corners = outline.Corners.Select(p => placement.CenterOf(new XYZ(p[0], p[1], p[2]), outside)).ToList();
            (item.Place.Loops, item.Place.Outside) = (new List<List<XYZ>> { corners }, outside);
            return outside;
        }

        /// <summary>One wall from the corners of its face: a gable, or a wall under a sloped roof or a stair.</summary>
        private static Wall MakeWallFace(CreateItem item, WallType type, Level level, XYZ outside, WallPlacement placement)
        {
            var corners = item.Place.Loops![0];
            var wall = Wall.Create(item.Doc, corners.Select((p, i) => (Curve)Line.CreateBound(p, corners[(i + 1) % corners.Count])).ToList(), type.Id, level.Id, false, outside.Negate());
            WallJoins.FreeOutline(item, wall);

            // Revit keeps the shape but not its height: the wall starts at the base offset it has in store for this type, and may end at a level below its base.
            TrySet(wall, BuiltInParameter.WALL_HEIGHT_TYPE, ElementId.InvalidElementId);
            TrySet(wall, BuiltInParameter.WALL_BASE_OFFSET, corners.Min(p => p.Z) - level.ProjectElevation);
            item.Doc.Regenerate();
            if (wall.Orientation.DotProduct(outside) < 0)
            {
                wall.Flip();
            }

            WallJoins.SettleOutline(item, wall);
            placement.Show(new[] { wall });
            item.Notes.Add("'points' have different z: made one wall with them as the corners of its face.");
            var (low, high) = (corners.Min(p => p.Z), corners.Max(p => p.Z));
            if (wall.get_BoundingBox(null) is { } box && (Math.Abs(box.Min.Z - low) > Millimeter || Math.Abs(box.Max.Z - high) > Millimeter))
            {
                item.Notes.Add("Revit shows this wall from z = " + Num(item, box.Min.Z) + " to " + Num(item, box.Max.Z) + ", asked: " + Num(item, low) + " to " + Num(item, high) + ".");
            }

            return wall;
        }

        private static IEnumerable<Element> MakePipes(CreateItem item)
        {
            var type = TypeOf<PipeType>(item, ElementTypeGroup.PipeType);
            var system = SystemOf<PipingSystemType>(item, MEPSystemClassification.SupplyHydronic);
            return CreateMepRoutes.Make(item, (level, a, b) => Pipe.Create(item.Doc, system, type.Id, level, a, b));
        }

        private static IEnumerable<Element> MakeDucts(CreateItem item)
        {
            // The default type must have the profile whose size is given: a round duct has no width.
            var shape = CreateMepRoutes.ShapeOf(item);
            var type = TypeOf<DuctType>(item, ElementTypeGroup.DuctType, t => shape == ConnectorProfileType.Invalid || t.Shape == shape);
            var system = SystemOf<MechanicalSystemType>(item, MEPSystemClassification.SupplyAir);
            return CreateMepRoutes.Make(item, (level, a, b) => Duct.Create(item.Doc, system, type.Id, level, a, b));
        }

        private static IEnumerable<Element> MakeCableTrays(CreateItem item)
        {
            NeedNoSystem(item);
            var type = TypeOf<CableTrayType>(item, ElementTypeGroup.CableTrayType);
            return CreateMepRoutes.Make(item, (level, a, b) => CableTray.Create(item.Doc, type.Id, a, b, level));
        }

        private static IEnumerable<Element> MakeConduits(CreateItem item)
        {
            NeedNoSystem(item);
            var type = TypeOf<ConduitType>(item, ElementTypeGroup.ConduitType);
            return CreateMepRoutes.Make(item, (level, a, b) => Conduit.Create(item.Doc, type.Id, a, b, level));
        }

        private static IEnumerable<Element> MakeLevel(CreateItem item)
        {
            var z = ElevationOf(item);
            var name = FreeName(item, typeof(Level));
            var level = Level.Create(item.Doc, z);
            if (name != null)
            {
                level.Name = name;
            }

            item.Doc.Regenerate(); // later items of the same call build on this level
            level.Elevation += z - level.ProjectElevation; // Elevation counts from the base point its type names, ProjectElevation from the origin
            if (Math.Abs(level.Elevation - z) > Millimeter)
            {
                item.Notes.Add("Revit shows this level at " + Num(item, level.Elevation) + ", counted from the base point of its type; 'elevation' counts from the internal origin.");
            }

            item.Notes.Add("no plan view was made; add one with kind 'view', view_type 'floor_plan'.");
            return new[] { level };
        }

        internal static double ElevationOf(CreateItem item) => item.Length("elevation") ?? throw ToolArgs.Invalid("Missing 'elevation' of the level.");

        internal static List<XYZ> GridLine(CreateItem item)
        {
            var ends = item.Points(2, 2).Select(p => At(p, 0)).ToList();
            NeedLength(ends);
            return ends;
        }

        private static IEnumerable<Element> MakeGrid(CreateItem item)
        {
            var ends = GridLine(item);
            var name = FreeName(item, typeof(Grid));
            var grid = Grid.Create(item.Doc, Line.CreateBound(ends[0], ends[1]));
            if (name != null)
            {
                grid.Name = name;
            }

            item.Doc.Regenerate();
            var levels = Levels(item.Doc);
            if (levels.Count > 0)
            {
                // A plan shows a grid only when the grid's height range crosses its level.
                grid.SetVerticalExtents(levels[0].ProjectElevation - GridMargin, levels[levels.Count - 1].ProjectElevation + GridMargin);
            }

            return new[] { grid };
        }

        private static IEnumerable<Element> MakeInstance(CreateItem item)
        {
            var doc = item.Doc;
            var sizer = OpeningSizer.For(item);
            var symbol = sizer?.Type ?? (FamilySymbol)Find.Type(doc, item.ReqKey("type"), "family type", typeClass: typeof(FamilySymbol));
            var host = HostOf(item);
            CategoryFits(item, symbol);
            InstanceTurner.Allow(item, symbol, null);
            if (!symbol.IsActive)
            {
                symbol.Activate();
                doc.Regenerate();
            }

            var placement = symbol.Family.FamilyPlacementType;
            FamilyInstance instance;
            switch (placement)
            {
                case FamilyPlacementType.OneLevelBased:
                    instance = OnLevel(item, symbol);
                    break;
                case FamilyPlacementType.TwoLevelsBased:
                    instance = BetweenLevels(item, symbol);
                    break;
                case FamilyPlacementType.OneLevelBasedHosted:
                    instance = InHost(item, symbol, host);
                    break;
                case FamilyPlacementType.WorkPlaneBased:
                    instance = OnPlane(item, symbol, host, 1);
                    break;
                case FamilyPlacementType.CurveBased:
                    instance = OnPlane(item, symbol, host, 2);
                    break;
                case FamilyPlacementType.CurveDrivenStructural:
                    var (level, ends) = Place(item, 2, 2);
                    instance = Placed(item, doc.Create.NewFamilyInstance(Line.CreateBound(ends[0], ends[1]), symbol, level, StructuralType.Beam), ends[0], BeamJoins.Reach);
                    BeamJoins.Settle(item, instance, ends);
                    break;
                case FamilyPlacementType.ViewBased:
                    instance = InView(item, symbol, 1);
                    break;
                case FamilyPlacementType.CurveBasedDetail:
                    instance = InView(item, symbol, 2);
                    break;
                default:
                    throw ToolArgs.Invalid("'" + Find.TypeName(symbol) + "' cannot be placed by points (its family placement type is " + placement + "). For a tag use kind 'tag', for a title block kind 'sheet'.");
            }

            if (host != null && !(placement is FamilyPlacementType.OneLevelBasedHosted or FamilyPlacementType.WorkPlaneBased or FamilyPlacementType.CurveBased))
            {
                item.Leave(item.Has("element") ? "element" : "element_items", "this family stands without a host.");
            }

            InstanceTurner.Turn(item, instance);
            sizer?.Settle(instance);
            return new[] { instance };
        }

        /// <summary>A category beside a type only repeats it: right when it is the one of the type, else given for nothing.</summary>
        private static void CategoryFits(CreateItem item, FamilySymbol symbol)
        {
            if (!item.Has("type") || !item.Has("category"))
            {
                return;
            }

            try
            {
                if (ModelTools.ResolveCategory(item.Doc, item.ReqStr("category")).Id == symbol.Category?.Id)
                {
                    return;
                }
            }
            catch (BridgeToolException)
            {
                // no category of this name
            }

            item.Leave("category", "'type' decides it: '" + Find.TypeName(symbol) + "' is of the category " + symbol.Category?.Name + ".");
        }

        /// <summary>A family that stands on a level: equipment, furniture, foundations.</summary>
        private static FamilyInstance OnLevel(CreateItem item, FamilySymbol symbol)
        {
            var (level, points) = Place(item, 1, 1);
            var z = points[0].Z;
            var instance = Placed(item, item.Doc.Create.NewFamilyInstance(At(points[0], z - level.ProjectElevation), symbol, level, StructuralOf(symbol)), points[0]);
            SetHeight(item, instance, z);
            return instance;
        }

        /// <summary>A family between two levels (a column): up to the next level, or 3000 mm high when there is none.</summary>
        private static FamilyInstance BetweenLevels(CreateItem item, FamilySymbol symbol)
        {
            var (level, points) = Place(item, 1, 1);
            var z = points[0].Z;
            var offset = z - level.ProjectElevation;
            var top = LevelAbove(item, level, z);
            var instance = Placed(item, item.Doc.Create.NewFamilyInstance(At(points[0], offset), symbol, level, StructuralOf(symbol)), points[0]);
            TrySet(instance, BuiltInParameter.FAMILY_TOP_LEVEL_PARAM, (top ?? level).Id);
            TrySet(instance, BuiltInParameter.FAMILY_TOP_LEVEL_OFFSET_PARAM, top == null ? offset + DefaultHeight : 0);
            TrySet(instance, BuiltInParameter.FAMILY_BASE_LEVEL_OFFSET_PARAM, offset);
            var height = top == null ? DefaultHeight : top.ProjectElevation - z;
            item.Place.Height = height;
            NoteHeight(item, top, height);
            return instance;
        }

        /// <summary>A family that is cut into or fixed to a host element: door, window, wall light, ceiling diffuser.</summary>
        private static FamilyInstance InHost(CreateItem item, FamilySymbol symbol, Element? host)
        {
            var doc = item.Doc;
            var (level, points) = Place(item, 1, 1, host);
            if (host == null)
            {
                var inWall = IsCategory(symbol, BuiltInCategory.OST_Doors) || IsCategory(symbol, BuiltInCategory.OST_Windows)
                    || symbol.Family.get_Parameter(BuiltInParameter.FAMILY_HOSTING_BEHAVIOR)?.AsInteger() == (int)FamilyHostingBehavior.Wall;
                host = inWall ? WallAt(doc, points[0]) : null;
                if (host != null)
                {
                    item.Place.Found = host.Id;
                    item.Notes.Add("element not given: used the wall " + Ids.Of(host.Id) + " at the point.");
                }

                host ??= InstanceHost.OfKind(item, symbol, points[0]) ?? throw ToolArgs.Invalid(
                    "'" + Find.TypeName(symbol) + "' needs a host"
                    + (InstanceHost.IsOpening(symbol) ? " and no wall contains points[0]" + OverOrUnder(item, points[0]) : InstanceHost.NoneNear(item, symbol) is { } none ? " and " + none + (inWall ? OverOrUnder(item, points[0]) : string.Empty) : string.Empty)
                    + ": pass the id of the host as 'element'.");
            }

            if (!(host is Wall) || InstanceHost.IsOpening(symbol))
            {
                InstanceTurner.Allow(item, symbol, host is Wall ? 0 : (double?)null);
            }

            // In a wall the point is projected onto the axis, and the family stands on or beside the axis.
            var axis = ((host as Wall)?.Location as LocationCurve)?.Curve;
            var place = axis?.Project(At(points[0], axis.GetEndPoint(0).Z))?.XYZPoint ?? points[0];
            var reach = host is Wall wall ? (wall.WallType.Kind == WallKind.Basic ? wall.Width : 1) : Millimeter;
            var instance = Placed(item, doc.Create.NewFamilyInstance(points[0], symbol, host, level, StructuralType.NonStructural), place, reach);
            if (host is Wall)
            {
                if (IsCategory(symbol, BuiltInCategory.OST_Doors) || IsCategory(symbol, BuiltInCategory.OST_Windows))
                {
                    item.Door = new DoorLeaf(item, instance, level, host as Wall);
                }

                var sill = points[0].Z - level.ProjectElevation;
                if (!TrySet(instance, BuiltInParameter.INSTANCE_SILL_HEIGHT_PARAM, sill))
                {
                    SetHeight(item, instance, points[0].Z);
                }

                if (!InstanceHost.IsOpening(symbol))
                {
                    InstanceHost.FaceThePoint(item, instance, (Wall)host, points[0]);
                    InstanceTurner.AllowOnWall(item, symbol, InstanceHost.SideOf(instance, (Wall)host) ?? item.Place.Side);
                }

                if (IsCategory(symbol, BuiltInCategory.OST_Windows) && sill < Millimeter && !Sets(item, BuiltInParameter.INSTANCE_SILL_HEIGHT_PARAM))
                {
                    item.Notes.Add("the sill of this window is on the level; pass 'elevation' = sill height to raise it.");
                }
            }

            return instance;
        }

        /// <summary>
        /// A face- or work-plane-based family, or with two points a line-based one: on the nearest face of <paramref name="host"/>. Without a host
        /// a family made for a face goes on the one at its point, everything else on the plane of the level.
        /// </summary>
        private static FamilyInstance OnPlane(CreateItem item, FamilySymbol symbol, Element? host, int count)
        {
            var create = item.Doc.Create;
            var (level, points) = Place(item, count, count, host);
            host ??= InstanceHost.OfFace(item, symbol, points);
            FamilyInstance instance;
            if (host == null)
            {
                NeedSameZ(points, "A line-based family lies parallel to its level");

                // On the plane of a level such a family has no height that could be changed, so above it it stands free or gets its own plane.
                var onLevel = Math.Abs(points[0].Z - level.ProjectElevation) < Millimeter;
                if (count == 2)
                {
                    instance = Placed(item, AlongLine(item.Doc, symbol, level, points), points[0], end: points[1], advice: PassHost);
                    SetHeight(item, instance, points[0].Z);
                }
                else if (!onLevel && Free(item.Doc, symbol, level, points[0]) is { } free)
                {
                    instance = Placed(item, free, points[0]);
                }
                else
                {
                    var plane = onLevel ? level.GetPlaneReference() : NewPlane(item, points[0]);
                    instance = Placed(item, create.NewFamilyInstance(plane, points[0], InstanceTurner.Direction(item, XYZ.BasisZ), symbol), points[0]);
                    SetHeight(item, instance, points[0].Z);
                }
            }
            else
            {
                var (face, hits) = FaceAt(item, host, points);
                var normal = face.ComputeNormal(hits[0].UVPoint);
                var across = XYZ.BasisZ.CrossProduct(normal); // horizontal, so the family stands upright on a wall
                if (count == 1)
                {
                    if (InstanceTurn.IsVertical(normal.Z))
                    {
                        InstanceTurner.AllowOnWall(item, symbol, normal);
                    }
                    else
                    {
                        InstanceTurner.Allow(item, symbol, normal.Z);
                    }

                    item.Place.Normal = normal;
                }

                FamilyInstance Make() => count == 1
                    ? create.NewFamilyInstance(face, hits[0].XYZPoint, item.Place.Turn != null || across.IsZeroLength() ? InstanceTurner.Direction(item, normal) : across.Normalize(), symbol)
                    : create.NewFamilyInstance(face, Line.CreateBound(hits[0].XYZPoint, hits[1].XYZPoint), symbol);
                try
                {
                    instance = Make();
                }
                catch (Autodesk.Revit.Exceptions.ApplicationException) when (item.Faces.IsKept(host))
                {
                    item.Faces.Forget(); // an earlier item changed the host in a way its measures do not show
                    (face, hits) = FaceAt(item, host, points);
                    instance = Make();
                }

                instance = Placed(item, instance, hits[0].XYZPoint);
                item.Place.Moved = InstanceHost.Moved(item, host, points, face, hits);
                item.Place.Points = hits.Select(h => h.XYZPoint).ToList();
                item.Notes.Add("placed on the nearest face of element " + Ids.Of(host.Id) + ", " + Num(item, hits[0].Distance) + " from points[0].");
            }

            TrySet(instance, BuiltInParameter.INSTANCE_SCHEDULE_ONLY_LEVEL_PARAM, level.Id); // such a family has no level of its own
            return instance;
        }

        /// <summary>
        /// A line-based family without a host. On the plane of a level and on a reference plane Revit refuses the line ("does not coincide with
        /// the input face"), so the family gets the level itself.
        /// </summary>
        private static FamilyInstance AlongLine(Document doc, FamilySymbol symbol, Level level, List<XYZ> points)
        {
            var reason = "Revit gave no reason.";
            try
            {
                if (doc.Create.NewFamilyInstance(Line.CreateBound(points[0], points[1]), symbol, level, StructuralType.NonStructural) is { } instance)
                {
                    return instance;
                }
            }
            catch (Autodesk.Revit.Exceptions.ApplicationException ex)
            {
                reason = ModelEdit.Reason(ex);
            }

            throw new BridgeToolException(GatewayErrorCodes.Conflict, "Revit cannot place '" + Find.TypeName(symbol) + "' along a line without a host: " + reason + " " + PassHost);
        }

        /// <summary>The family without a plane or host at <paramref name="point"/>; null when Revit does not keep it there.</summary>
        private static FamilyInstance? Free(Document doc, FamilySymbol symbol, Level level, XYZ point)
        {
            using (var attempt = ModelEdit.Attempt(doc))
            {
                try
                {
                    var instance = doc.Create.NewFamilyInstance(point, symbol, level, StructuralType.NonStructural);
                    doc.Regenerate();
                    var off = instance?.Location is LocationPoint at ? point - at.Point : null;
                    if (off != null && off.GetLength() > Millimeter / 100)
                    {
                        ElementTransformUtils.MoveElement(doc, instance!.Id, off);
                        doc.Regenerate();
                    }

                    if (instance?.Location is LocationPoint now && now.Point.DistanceTo(point) < Millimeter)
                    {
                        attempt.Commit();
                        return instance;
                    }
                }
                catch (Autodesk.Revit.Exceptions.ApplicationException)
                {
                    // the caller gives it a plane instead
                }

                attempt.RollBack();
                return null;
            }
        }

        /// <summary>A new horizontal reference plane through <paramref name="point"/>, noted in the result.</summary>
        private static Reference NewPlane(CreateItem item, XYZ point)
        {
            var doc = item.Doc;
            var view = new FilteredElementCollector(doc).OfClass(typeof(View)).Cast<View>().First(v => !v.IsTemplate && (v is View3D || v is ViewPlan));
            var plane = doc.Create.NewReferencePlane2(point, point + XYZ.BasisX, point + XYZ.BasisY, view);
            doc.Regenerate();
            item.Notes.Add("made the horizontal reference plane " + Ids.Of(plane.Id) + " at this height to hold the family; pass 'element' to put it on a face instead.");
            return plane.GetReference();
        }

        /// <summary>A 2D family (detail item, symbol) in one view; with two points a line-based one.</summary>
        private static FamilyInstance InView(CreateItem item, FamilySymbol symbol, int count)
        {
            if (!item.Has("view"))
            {
                throw ToolArgs.Invalid("'" + Find.TypeName(symbol) + "' is a 2D family: pass the 'view' to draw it in.");
            }

            var create = item.Doc.Create;
            var view = Find.View(item.Doc, item.Key("view"));
            var points = item.Points(count, count, NoZ).Select(p => InPlaneOf(view, p)).ToList();
            item.Place.Points = points;
            return Placed(
                item,
                count == 1
                    ? create.NewFamilyInstance(points[0], symbol, view)
                    : create.NewFamilyInstance(Line.CreateBound(points[0], points[1]), symbol, view),
                points[0]);
        }

        internal static XYZ InPlaneOf(View view, XYZ p)
        {
            var normal = view.ViewDirection;
            if (Math.Abs(normal.Z) > Parallel)
            {
                return At(p, view.GenLevel?.ProjectElevation ?? 0); // the origin of a plan view has no meaning
            }

            return p.Z == NoZ
                ? throw ToolArgs.Invalid("'points' in the section or elevation '" + view.Name + "' need a z.")
                : p - normal.Multiply((p - view.Origin).DotProduct(normal));
        }

        /// <summary>
        /// The item's level and points. Points without z lie at the level plus <c>elevation</c>; neighbouring points must differ.
        /// </summary>
        internal static (Level Level, List<XYZ> Points) Place(CreateItem item, int min, int max = int.MaxValue, Element? host = null)
        {
            var points = item.Points(min, max, NoZ);
            var withoutZ = points.Count(p => p.Z == NoZ);
            if (withoutZ > 0 && withoutZ < points.Count)
            {
                throw ToolArgs.Invalid("Give z in all 'points' or in none.");
            }

            var level = LevelOf(item, withoutZ > 0 ? 0 : points[0].Z, host);
            if (withoutZ > 0)
            {
                var z = level.ProjectElevation + (item.Length("elevation") ?? 0);
                points = points.Select(p => At(p, z)).ToList();
            }
            else if (item.Has("elevation"))
            {
                throw ToolArgs.Invalid("'elevation' is the height above the level of points without z: leave out either 'elevation' or the z of the points.");
            }
            else if (points[0].Z < level.ProjectElevation - Millimeter)
            {
                item.Notes.Add("points[0] is " + Num(item, level.ProjectElevation - points[0].Z) + " below level '" + level.Name
                    + "': z counts from the internal origin. Leave z out to place points at the level.");
            }

            NeedLength(points);
            (item.Place.Level, item.Place.Points) = (level, points);
            return (level, points);
        }

        private static Level LevelOf(CreateItem item, double z, Element? host)
        {
            var doc = item.Doc;
            if (item.Has("level"))
            {
                return Find.Level(doc, item.Key("level"));
            }

            string why;
            if (host != null && doc.GetElement(host.LevelId) is Level level)
            {
                why = "the level of the host";
            }
            else if (item.Context.IsActive(doc) && doc.ActiveView is ViewPlan plan && plan.GenLevel != null)
            {
                level = plan.GenLevel;
                why = "the level of the active plan view";
            }
            else
            {
                var levels = Levels(doc);
                level = levels.LastOrDefault(l => l.ProjectElevation < z + Millimeter) ?? levels.FirstOrDefault()
                    ?? throw new BridgeToolException(GatewayErrorCodes.NotFound, "The model has no level. Create one first (kind 'level').");
                why = "the nearest level at or below z = " + Num(item, z);
            }

            item.Notes.Add("level not given: used '" + level.Name + "' (" + why + ").");
            return level;
        }

        internal static List<Level> Levels(Document doc) =>
            new FilteredElementCollector(doc).OfClass(typeof(Level)).Cast<Level>().OrderBy(l => l.ProjectElevation).ToList();

        /// <summary>The next storey above something that stands at <paramref name="z"/> on a level; the levels passed over are told.</summary>
        internal static Level? LevelAbove(CreateItem item, Level own, double z)
        {
            var levels = Levels(item.Doc);
            var next = Placing.NextStorey(levels.Select(l => l.ProjectElevation).ToList(), own.ProjectElevation, z, out var skipped);
            if (skipped.Count > 0)
            {
                item.Notes.Add("no top given: passed over " + string.Join(", ", skipped.Select(i => "'" + levels[i].Name + "' (" + Num(item, levels[i].ProjectElevation - own.ProjectElevation) + " above '" + own.Name + "')"))
                    + ", less than " + Num(item, Placing.SameStorey) + " is no storey. To end there pass its name as top_level.");
            }

            return next < 0 ? null : levels[next];
        }

        /// <summary>The type named by <c>type</c>, else the project's default type of this kind, else the first that <paramref name="fits"/>.</summary>
        internal static T TypeOf<T>(CreateItem item, ElementTypeGroup group, Func<T, bool>? fits = null)
            where T : ElementType
        {
            var what = item.ReqStr("kind") + " type";
            if (item.Has("type"))
            {
                return (T)Find.Type(item.Doc, item.Key("type"), what, typeClass: typeof(T));
            }

            var byDefault = item.Doc.GetElement(item.Doc.GetDefaultElementTypeId(group));
            var type = Find.Types(item.Doc, typeClass: typeof(T)).Cast<T>().Where(t => fits == null || fits(t)).OrderByDescending(t => t.Id == byDefault?.Id).FirstOrDefault()
                ?? throw new BridgeToolException(GatewayErrorCodes.NotFound, "No " + what + " in the model suits this item. Add one to the project, or pass another as 'type'.");
            item.Notes.Add("type not given: used '" + Find.TypeName(type) + "'.");
            return type;
        }

        /// <summary>The system type named by <c>system</c>, else that of what the run is joined to, else the one that most runs have.</summary>
        /// <param name="usual">The classification for a model without runs.</param>
        private static ElementId SystemOf<T>(CreateItem item, MEPSystemClassification usual)
            where T : MEPSystemType
        {
            var what = item.ReqStr("kind") + " system type";
            if (item.Has("system"))
            {
                return Find.Type(item.Doc, item.Key("system"), what, typeClass: typeof(T)).Id;
            }

            var types = item.Pieces.Systems(item.Doc, typeof(T) == typeof(PipingSystemType));
            if (types.Count == 0)
            {
                throw new BridgeToolException(GatewayErrorCodes.NotFound, "The model has no " + what + ".");
            }

            var points = item.Points(2);
            var joined = item.Pieces.With(item.IdList("element")).Select(id => item.Doc.GetElement(Ids.Make(id))).Where(e => e != null)
                .Select(e => MepElements.AskedSystem(e, typeof(T) == typeof(PipingSystemType), points)).ToList();
            var (type, why) = MepSystems.Choose(types, joined, usual.ToString());
            item.Notes.Add("system not given: used '" + type.Name + "'" + why + ".");
            return Ids.Make(type.Id);
        }

        private static void NeedNoSystem(CreateItem item)
        {
            if (item.Has("system"))
            {
                throw ToolArgs.Invalid("A " + item.ReqStr("kind") + " has no system type. Leave out 'system'; the service is a text parameter: \"set\": {\""
                    + LabelUtils.GetLabelFor(BuiltInParameter.RBS_CTC_SERVICE_TYPE) + "\": \"...\"}.");
            }
        }

        internal static void NeedLength(List<XYZ> points)
        {
            for (var i = 1; i < points.Count; i++)
            {
                if (points[i].DistanceTo(points[i - 1]) < MinLength)
                {
                    throw ToolArgs.Invalid("points[" + (i - 1) + "] and points[" + i + "] are the same point or closer than 2.6 mm, the shortest length Revit accepts.");
                }
            }
        }

        internal static void NeedSameZ(List<XYZ> points, string why)
        {
            if (points.Any(p => Math.Abs(p.Z - points[0].Z) > Millimeter))
            {
                throw ToolArgs.Invalid(why + ": give all 'points' the same z, or none.");
            }
        }

        /// <summary>The item's <c>name</c>, which no other element of the class may have.</summary>
        internal static string? FreeName(CreateItem item, Type type)
        {
            var name = item.Str("name");
            var owner = name == null ? null : new FilteredElementCollector(item.Doc).OfClass(type).FirstOrDefault(e => string.Equals(e.Name, name, StringComparison.OrdinalIgnoreCase));
            return owner == null
                ? name
                : throw new BridgeToolException(GatewayErrorCodes.Conflict, "The " + item.ReqStr("kind") + " name '" + name + "' is in use (id " + Ids.Of(owner.Id) + "). Pass another 'name'.");
        }

        internal static Element? HostOf(CreateItem item)
        {
            var ids = item.IdList("element");
            return ids.Count > 1
                ? throw ToolArgs.Invalid("'element' must be the id of one host element.")
                : ids.Count == 0 ? null : Find.ById(item.Doc, ids[0], "element");
        }

        /// <summary>The wall whose thickness contains the point, or null.</summary>
        private static Wall? WallAt(Document doc, XYZ point)
        {
            doc.Regenerate(); // a wall made by an earlier item has no bounding box before
            return WallsAt(doc, point, 0.1, 1).FirstOrDefault(); // from 30 mm up: not the wall of the storey below
        }

        /// <summary>The walls whose thickness contains the point in plan, between two heights over it; the nearest axis first.</summary>
        internal static IEnumerable<Wall> WallsAt(Document doc, XYZ point, double from, double to)
        {
            double ToAxis(Wall w)
            {
                var axis = ((LocationCurve)w.Location).Curve;
                return axis.Distance(At(point, axis.GetEndPoint(0).Z));
            }

            var box = new Outline(point + new XYZ(-1, -1, from), point + new XYZ(1, 1, to));
            return new FilteredElementCollector(doc).OfClass(typeof(Wall)).WherePasses(new BoundingBoxIntersectsFilter(box)).Cast<Wall>()
                .Where(w => !w.IsStackedWallMember && w.WallType.Kind != WallKind.Curtain && ToAxis(w) < (w.Width / 2) + Millimeter)
                .OrderBy(ToAxis);
        }

        /// <summary>The wall that is there in plan, but higher or lower: a sill or a level that is off is found by this.</summary>
        private static string OverOrUnder(CreateItem item, XYZ point)
        {
            var near = WallsAt(item.Doc, point, -NearHeight, NearHeight).Select(w => (Id: Ids.Of(w.Id), Box: w.get_BoundingBox(null)))
                .Select(w => (w.Id, IsBelow: point.Z < w.Box.Min.Z, By: Math.Max(w.Box.Min.Z - point.Z, point.Z - w.Box.Max.Z))).Where(w => w.By > Millimeter).OrderBy(w => w.By).FirstOrDefault();
            return near.Id == 0 ? string.Empty
                : " (wall " + near.Id + " is at this place in plan, but the point lies " + Num(item, near.By) + (near.IsBelow ? " below its base" : " above its top") + ")";
        }

        /// <summary>The face of <paramref name="host"/> nearest to the points, with the points projected onto it.</summary>
        internal static (Face Face, List<IntersectionResult> Hits) FaceAt(CreateItem item, Element host, List<XYZ> points) => NearestFace(item.Faces, host, points, item.Place.Flat)
            ?? throw ToolArgs.Invalid("Element " + Ids.Of(host.Id) + " has no face opposite the point(s). Pass a wall, floor, ceiling or roof as 'element' and points beside it; on a wall also pass 'elevation' or z.");

        /// <summary>The same; null when no face lies opposite all points.</summary>
        internal static (Face Face, List<IntersectionResult> Hits)? NearestFace(HostFaces faces, Element host, List<XYZ> points, bool onlyLevel = false)
        {
            var nearest = faces.Of(host)
                .Select(f => (f.Face, Hits: f.Hits(points)!))
                .Where(x => x.Hits != null)
                .Where(x => !onlyLevel || (x.Face.ComputeNormal(x.Hits[0].UVPoint).Z is var up && (up < -0.1 || (up > 0.1 && !(host is Ceiling))))) // sloping ones too; of a thin ceiling the underside
                .Where(x => !(host is Wall) || Math.Abs(x.Face.ComputeNormal(x.Hits[0].UVPoint).Z) < Parallel) // points without z lie at the foot of a wall, on its bottom face
                .OrderBy(x => x.Hits.Max(h => h.Distance))
                .FirstOrDefault();
            return nearest.Face != null ? nearest : ((Face, List<IntersectionResult>)?)null;
        }

        /// <summary>
        /// Corrects the height of a new instance through its elevation or offset parameter: the overloads of NewFamilyInstance
        /// disagree on whether z counts from the origin, from the level or not at all.
        /// </summary>
        private static void SetHeight(CreateItem item, FamilyInstance instance, double z)
        {
            double Missing()
            {
                item.Doc.Regenerate();
                return Ends(instance).Select(p => z - p.Z).FirstOrDefault(); // without a place nothing to correct: the check of Placed tells
            }

            var missing = Missing();
            foreach (var name in new[] { BuiltInParameter.INSTANCE_ELEVATION_PARAM, BuiltInParameter.INSTANCE_FREE_HOST_OFFSET_PARAM })
            {
                if (Math.Abs(missing) > Millimeter / 100 && TrySet(instance, name, (instance.get_Parameter(name)?.AsDouble() ?? 0) + missing))
                {
                    missing = Missing();
                }
            }

            if (Math.Abs(missing) > Millimeter)
            {
                item.Notes.Add("the family stands " + Num(item, Math.Abs(missing)) + (missing > 0 ? " below" : " above") + " the asked height; Revit did not let its elevation be changed.");
            }
        }

        internal static bool TrySet(Element e, BuiltInParameter name, double value) => Writable(e, name) is { } p && p.Set(value);

        internal static bool TrySet(Element e, BuiltInParameter name, ElementId value) => Writable(e, name) is { } p && p.Set(value);

        internal static Parameter? Writable(Element e, BuiltInParameter name)
        {
            var p = e.get_Parameter(name);
            return p == null || p.IsReadOnly ? null : p;
        }

        /// <summary>True when the item's <c>set</c> names this parameter, by its name in Revit's language or its API name.</summary>
        internal static bool Sets(CreateItem item, BuiltInParameter parameter) =>
            item.Key("set") is WireObject set && set.Keys.Any(k =>
                string.Equals(k, LabelUtils.GetLabelFor(parameter), StringComparison.OrdinalIgnoreCase) || (Enum.TryParse(k, true, out BuiltInParameter p) && p == parameter));

        private static bool IsCategory(FamilySymbol symbol, BuiltInCategory category) => symbol.Category != null && Ids.Of(symbol.Category.Id) == (long)category;

        private static StructuralType StructuralOf(FamilySymbol symbol) =>
            IsCategory(symbol, BuiltInCategory.OST_StructuralColumns) ? StructuralType.Column
            : IsCategory(symbol, BuiltInCategory.OST_StructuralFraming) ? StructuralType.Beam
            : IsCategory(symbol, BuiltInCategory.OST_StructuralFoundation) ? StructuralType.Footing
            : StructuralType.NonStructural;

        /// <summary>
        /// The new instance. The call fails when Revit made none, and when the instance has no shape at the end of the call or stands farther
        /// than <paramref name="reach"/> from <paramref name="asked"/> (a line-based one also from <paramref name="end"/>).
        /// </summary>
        private static FamilyInstance Placed(CreateItem item, FamilyInstance? instance, XYZ asked, double reach = Millimeter, XYZ? end = null, string advice = "Create it in a call of its own.")
        {
            if (instance == null)
            {
                throw new BridgeToolException(GatewayErrorCodes.Conflict, "Revit did not place the family at this point and gave no reason.");
            }

            item.Check = () =>
            {
                if (!instance.IsValidObject)
                {
                    return "Revit removed the new family instance again.";
                }

                foreach (var point in end == null ? new[] { asked } : new[] { asked, end })
                {
                    var at = Ends(instance).OrderBy(p => p.DistanceTo(point)).FirstOrDefault();
                    var problem = PlacementCheck.Problem(
                        (point.X, point.Y),
                        at == null ? null : (at.X, at.Y),
                        item.Has("set") ? double.PositiveInfinity : reach, // a value like "Offset from Host" moves it
                        instance.ViewSpecific || instance.get_BoundingBox(null) != null, // a view does not show what lies outside its crop
                        () => HasSolid(instance.Symbol.get_Geometry(new Options())));
                    if (problem != null)
                    {
                        return "Revit made the family instance but did not really place it: " + problem + " (asked " + Text(item, point) + (at == null ? string.Empty : ", Revit shows " + Text(item, at)) + "). " + advice;
                    }
                }

                return null;
            };
            return instance;
        }

        /// <summary>Where an instance stands: one point, or both ends of a line-based one. Empty when Revit knows no place.</summary>
        internal static List<XYZ> Ends(FamilyInstance instance) => instance.Location switch
        {
            LocationCurve line => new List<XYZ> { line.Curve.GetEndPoint(0), line.Curve.GetEndPoint(1) },
            LocationPoint place => new List<XYZ> { InstancePlace.Of(instance, place.Point) },
            _ => new List<XYZ>(),
        };

        private static bool HasSolid(GeometryElement? geometry) =>
            geometry != null && geometry.Any(g => g is Solid { Volume: > 0 } || (g is GeometryInstance nested && HasSolid(nested.SymbolGeometry)));

        internal static void NoteHeight(CreateItem item, Level? top, double height) =>
            item.Notes.Add("default height used: " + Num(item, height) + (top == null ? " (there is no level above)." : ", up to level '" + top.Name + "'."));

        internal static XYZ At(XYZ p, double z) => new XYZ(p.X, p.Y, z);

        /// <summary>A length for a note, in the units of the call.</summary>
        internal static string Num(CreateItem item, double feet) => WireValues.AsString(item.Unit!.FromFeet(feet)) + " " + item.Unit.Name;

        internal static string Text(CreateItem item, XYZ p) => "[" + string.Join(", ", Points.Wire(p, item.Unit!).Select(WireValues.AsString)) + "]";
    }
}
