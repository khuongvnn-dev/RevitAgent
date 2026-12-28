namespace RevitAgent.Bridge.Tools
{
    using System;
    using System.Collections.Generic;
    using System.Linq;
    using Autodesk.Revit.DB;
    using Autodesk.Revit.DB.Architecture;
    using RevitAgent.Bridge.Tools.Checks;
    using RevitAgent.Contracts.Bridge.Checks;
    using RevitAgent.Contracts.Bridge.ShopDrawing;
    using RevitAgent.Contracts.Bridge.Wire;
    using RevitAgent.Contracts.Protocol;
    using RevitException = Autodesk.Revit.Exceptions.ApplicationException;

    /// <summary>
    /// The kinds room and space of model_create_elements: at a point, or in every enclosed region of a level that has none yet. Revit also takes a
    /// room where no walls close around it, or where another room is; both have no area, so they are refused here.
    /// </summary>
    internal static class CreateRoomKind
    {
        public const string Room = "room";
        public const string Space = "space";

        public static readonly Dictionary<string, Func<CreateItem, IEnumerable<Element>>> Handlers = new Dictionary<string, Func<CreateItem, IEnumerable<Element>>>
        {
            { Room, MakeRooms },
            { Space, MakeRooms },
        };

        private const double SquareMeter = 1 / (0.3048 * 0.3048);
        private const double CubicMeter = SquareMeter / 0.3048;
        private const double AboveFloor = 1; // feet: where a point is looked up in the rooms that are there

        private static IEnumerable<Element> MakeRooms(CreateItem item)
        {
            var doc = item.Doc;
            var (kind, all) = (item.ReqStr("kind").ToLowerInvariant(), item.Flag("all"));
            if (all && (item.Has("points") || item.Has("number")))
            {
                throw ToolArgs.Invalid("'all' takes every enclosed region of the level: leave out points and number (Revit counts on from the last number).");
            }

            var phase = doc.Phases.Cast<Phase>().LastOrDefault() ?? throw new BridgeToolException(GatewayErrorCodes.NotFound, "The model has no phase, so it takes no " + kind + ".");
            var level = all ? Find.Level(doc, item.ReqKey("level")) : LevelOf(item);
            item.Place.Level = level;
            doc.Regenerate(); // for the rooms of earlier items; walls and lines before them are committed by now (RoomSteps)
            var made = all ? InAllRegions(item, kind, level, phase) : new List<SpatialElement> { AtPoint(item, kind, level, phase) };
            foreach (var room in made)
            {
                SetHeight(item, room, level);
                foreach (var (name, parameter) in new[] { ("name", BuiltInParameter.ROOM_NAME), ("number", BuiltInParameter.ROOM_NUMBER) })
                {
                    if (item.Str(name) is { } value)
                    {
                        room.get_Parameter(parameter).Set(value);
                    }
                }
            }

            doc.Regenerate();
            var volumes = AreaVolumeSettings.GetAreaVolumeSettings(doc).ComputeVolumes;
            item.Rows.AddRange(made.Select(r => Row(item, r, volumes)));
            if (made.Count > 0 && !volumes)
            {
                item.Notes.Add("no volume: this model computes areas only (Room & Space > Area and Volume Computations).");
            }

            return made;
        }

        /// <summary>Compares names, heights and whether Revit still finds a closed region after the commit.</summary>
        public static void Compare(ReadBack.Case c)
        {
            foreach (var room in c.Elements.OfType<SpatialElement>())
            {
                var check = c.Check(room);
                check.Text("enclosed", "true", room.Area > 0 ? "true" : "false");
                foreach (var (name, parameter) in new[] { ("name", BuiltInParameter.ROOM_NAME), ("number", BuiltInParameter.ROOM_NUMBER) })
                {
                    if (c.Item.Str(name) is { } asked)
                    {
                        check.Text(name, asked, room.get_Parameter(parameter)?.AsString());
                    }
                }

                if (c.Item.Length("top_offset") is { } offset && !c.SetMovesIt)
                {
                    check.Length("top_offset", offset, room.get_Parameter(BuiltInParameter.ROOM_UPPER_OFFSET)?.AsDouble());
                }

                if (c.Item.Length("elevation") is { } low && !c.SetMovesIt)
                {
                    check.Length("elevation", low, room.get_Parameter(BuiltInParameter.ROOM_LOWER_OFFSET)?.AsDouble());
                }

                if (c.SetMovesIt)
                {
                    c.Gaps?.Add("a value in 'set' decides the height", "top_offset");
                }

                ReadBack.LevelOf(c, check, room);
            }
        }

        internal static Level LevelOf(CreateItem item)
        {
            // 'elevation' is the base of the room here, not the height of the point.
            var point = item.Points(1, 1, CreateModelKinds.NoZ)[0];
            return item.Has("level") ? Find.Level(item.Doc, item.Key("level")) // the z of the point does not count then
                : point.Z == CreateModelKinds.NoZ && item.Has("elevation") ? throw ToolArgs.Invalid("pass 'level' together with 'elevation'.")
                : CreateModelKinds.Place(item, 1, 1).Level;
        }

        private static SpatialElement AtPoint(CreateItem item, string kind, Level level, Phase phase)
        {
            var (doc, at) = (item.Doc, item.Points(1, 1)[0]);
            if (Existing(doc, kind, CreateModelKinds.At(at, level.ProjectElevation), phase) is { } there)
            {
                throw new BridgeToolException(
                    GatewayErrorCodes.Conflict,
                    "the region at this point has the " + kind + " " + Ids.Of(there.Id) + " ('" + there.Name + "') already, and a second one would have no area. Change that one with model_set_values, or take a point in another region.");
            }

            var uv = new UV(at.X, at.Y);
            SpatialElement? room = kind == Room ? doc.Create.NewRoom(level, uv) : doc.Create.NewSpace(level, phase, uv);
            doc.Regenerate();
            if (room is { Area: <= 0 } && room.GetBoundarySegments(new SpatialElementBoundaryOptions())?.Count > 0)
            {
                throw new BridgeToolException(GatewayErrorCodes.Conflict, "the region at this point has a " + kind + " already (perhaps one with another base height), and a second one would have no area. Look for it with model_query_elements.");
            }

            if (room == null || room.Area <= 0)
            {
                throw new BridgeToolException(
                    GatewayErrorCodes.Conflict,
                    "no closed walls around the point on level '" + level.Name + "', so the " + kind + " would have no area: " + RoomGaps.Explain(ModelSource.Of(at), Edges(doc, level), CheckUnit.Of(item.Unit!.Name)!)
                        + ". Close the gap with a wall, or in an open plan with kind room_separation; or take a point inside closed walls.");
            }

            return room;
        }

        private static List<SpatialElement> InAllRegions(CreateItem item, string kind, Level level, Phase phase)
        {
            var doc = item.Doc;
            var made = new List<SpatialElement>();
            int had = 0, failed = 0;
            foreach (var region in doc.get_PlanTopology(level, phase).Circuits.Cast<PlanCircuit>().ToList())
            {
                try
                {
                    if (kind == Room ? region.IsRoomLocated : Existing(doc, kind, Inside(region, level), phase) != null)
                    {
                        had++;
                        continue;
                    }

                    SpatialElement? room = kind == Room ? doc.Create.NewRoom(null, region) : doc.Create.NewSpace(level, phase, region.GetPointInside());
                    if (room != null)
                    {
                        made.Add(room);
                    }
                }
                catch (RevitException)
                {
                    failed++; // Revit gives no point inside a sliver, or the level has no plan view
                }
            }

            doc.Regenerate();
            var empty = made.Where(r => r.Area <= 0).ToList();
            if (empty.Count > 0)
            {
                doc.Delete(empty.Select(r => r.Id).ToList());
                made = made.Except(empty).ToList();
            }

            item.Notes.Add(made.Count + " " + kind + "(s) made on '" + level.Name + "'; " + had + " region(s) had one already"
                + (failed + empty.Count == 0 ? "." : ", " + (failed + empty.Count) + " took none (slivers, or the level has no plan view: make one with kind view)."));
            var small = made.Where(r => r.Area < SquareMeter).Select(r => Ids.Of(r.Id)).ToList();
            if (small.Count > 0)
            {
                item.Notes.Add("under 1 m2, probably shafts or cavities between walls: " + string.Join(", ", small.Take(20)) + (small.Count > 20 ? " and " + (small.Count - 20) + " more" : string.Empty) + ".");
            }

            return made;
        }

        private static XYZ Inside(PlanCircuit region, Level level)
        {
            var uv = region.GetPointInside();
            return new XYZ(uv.U, uv.V, level.ProjectElevation);
        }

        private static SpatialElement? Existing(Document doc, string kind, XYZ at, Phase phase)
        {
            var p = at + XYZ.BasisZ.Multiply(AboveFloor);
            return kind == Room ? doc.GetRoomAtPoint(p, phase) : doc.GetSpaceAtPoint(p, phase);
        }

        private static void SetHeight(CreateItem item, SpatialElement room, Level level)
        {
            bool Set(BuiltInParameter name, double value) => CreateModelKinds.TrySet(room, name, value);
            var top = item.Has("top_level") ? Find.Level(item.Doc, item.Key("top_level")) : null;
            var (low, high) = (item.Length("elevation"), item.Length("top_offset") ?? (top == null ? (double?)null : 0));
            if ((top != null && !CreateModelKinds.TrySet(room, BuiltInParameter.ROOM_UPPER_LEVEL, top.Id)) || (high != null && !Set(BuiltInParameter.ROOM_UPPER_OFFSET, high.Value)) || (low != null && !Set(BuiltInParameter.ROOM_LOWER_OFFSET, low.Value)))
            {
                throw ToolArgs.Invalid("Revit does not take this height: the top (top_level + top_offset) must lie above the base ('" + level.Name + "' + elevation).");
            }
        }

        private static WireObject Row(CreateItem item, SpatialElement room, bool volumes)
        {
            var metric = item.Unit == null || item.Unit.Name is "mm" or "cm" or "m";
            var (length, unit) = (CheckUnit.Of(item.Unit?.Name ?? "mm")!, metric ? "m" : "ft");
            var row = new WireObject
            {
                { "id", Ids.Of(room.Id) },
                { "number", room.Number },
                { "name", room.get_Parameter(BuiltInParameter.ROOM_NAME)?.AsString() },
                { "enclosed", room.Area > 0 },
                { "area_" + unit + "2", Math.Round(metric ? room.Area / SquareMeter : room.Area, 3) },
                { "perimeter", length.Length(room.Perimeter) },
            };
            var (height, volume) = room switch
            {
                Room r => (r.UnboundedHeight, r.Volume),
                Autodesk.Revit.DB.Mechanical.Space s => (s.UnboundedHeight, s.Volume),
                _ => (0.0, 0.0),
            };
            row["height"] = length.Length(height);
            row["volume_" + unit + "3"] = volumes ? (object)Math.Round(metric ? volume / CubicMeter : volume, 3) : null;
            return row;
        }

        /// <summary>The walls and separation lines that stand on the height at which the level computes its rooms, also those of links.</summary>
        private static List<RoomEdge> Edges(Document doc, Level level)
        {
            var z = level.ProjectElevation + (level.get_Parameter(BuiltInParameter.LEVEL_ROOM_COMPUTATION_HEIGHT)?.AsDouble() ?? 0) + Penetrations.Touch;
            var edges = new List<RoomEdge>();
            foreach (var source in ModelSource.All(doc, new List<RevitLinkInstance>()))
            {
                var counts = source.Link == null || IsOn(doc.GetElement(source.Link.GetTypeId()));
                foreach (var wall in new FilteredElementCollector(source.Doc).OfClass(typeof(Wall)).Cast<Wall>().Where(ModelSource.IsBuilt))
                {
                    if (wall.Location is LocationCurve { Curve: { } axis } && source.BoxOf(wall) is { } box && box.Min.Z <= z && box.Max.Z >= z)
                    {
                        Add(source, wall, source.Link == null ? "wall" : "linked wall", axis, wall.Width, counts && IsOn(wall));
                    }
                }

                foreach (var line in new FilteredElementCollector(source.Doc).OfCategory(BuiltInCategory.OST_RoomSeparationLines).OfClass(typeof(CurveElement)).Cast<CurveElement>())
                {
                    if (Math.Abs(source.Point(line.GeometryCurve.GetEndPoint(0)).Z - level.ProjectElevation) < 1)
                    {
                        Add(source, line, "separation line", line.GeometryCurve, 0, counts);
                    }
                }
            }

            return edges;

            void Add(ModelSource source, Element e, string what, Curve curve, double width, bool counts)
            {
                var points = curve is Line ? new[] { curve.GetEndPoint(0), curve.GetEndPoint(1) } : curve.Tessellate().ToArray();
                for (var i = 1; i < points.Length; i++)
                {
                    edges.Add(new RoomEdge(Ids.Of(e.Id), what, source.Point(points[i - 1]), source.Point(points[i]), width, counts));
                }
            }

            static bool IsOn(Element e) => e.get_Parameter(BuiltInParameter.WALL_ATTR_ROOM_BOUNDING)?.AsInteger() != 0;
        }
    }
}
