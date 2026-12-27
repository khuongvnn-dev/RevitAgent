namespace RevitAgent.Bridge.Tools
{
    using System;
    using System.Collections.Generic;
    using System.Linq;
    using Autodesk.Revit.DB;
    using Autodesk.Revit.DB.Architecture;
    using RevitAgent.Bridge.Tools.Checks;
    using RevitAgent.Contracts.Bridge;
    using RevitAgent.Contracts.Bridge.Checks;
    using RevitAgent.Contracts.Bridge.Wire;

    /// <summary>
    /// Reads the new elements of model_create_elements after the commit, when Revit has joined, cleaned up and moved whatever it wanted, and
    /// compares them with what the items asked for. Only reads; <see cref="Comparison"/> decides what differs.
    /// </summary>
    internal static class ReadBack
    {
        private const double Unknown = double.NaN;

        private static readonly Dictionary<string, Action<Case>> Kinds = new Dictionary<string, Action<Case>>
        {
            { "wall", Walls },
            { "pipe", MepReadBack.Route },
            { "duct", MepReadBack.Route },
            { "cable_tray", MepReadBack.Route },
            { "conduit", MepReadBack.Route },
            { "level", ALevel },
            { "grid", AGrid },
            { "family_instance", Instance },
            { "floor", Slab },
            { "ceiling", Slab },
            { "ground", Ground },
            { "roof", Roof },
            { CreateRoofStairKinds.Stair, Stair },
            { "solid", ASolid },
            { "material", AMaterial },
            { "layered_type", LayeredType },
            { "family_type", Named },
            { "view", Named },
            { "sheet", Sheet },
            { "viewport", OnSheet },
            { "tag", Tags },
            { "text", AText },
            { "inline_part", MepReadBack.InlinePart },
            { "insulation", MepReadBack.Insulation },
            { "mep_type", MepReadBack.Type },
            { "hanger", CreateHangerKind.Compare },
            { CreateOpeningKind.Opening, CreateOpeningKind.Compare },
            { CreateDimensionKind.Dimension, CreateDimensionKind.Compare },
            { CreateRoomKind.Room, CreateRoomKind.Compare },
            { CreateRoomKind.Space, CreateRoomKind.Compare },
            { CreateRoomLineKind.Kind, CreateRoomLineKind.Compare },
            { CreateRailingKind.Kind, CreateRailingKind.Compare },
            { CreateScheduleKind.Kind, CreateScheduleKind.Compare },
            { CreateCircuitKind.Kind, CreateCircuitKind.Compare },
            { CreateDistributionKind.Kind, CreateDistributionKind.Compare },
        };

        /// <summary>One comparison per element of every item. Reading never fails the call: the elements are made by now.</summary>
        public static List<(long Id, Comparison Check)> Created(Document doc, IReadOnlyList<CreateTools.Made> made)
        {
            var itemOf = made.SelectMany(m => m.Ids.Select(id => (Id: id, m.Item))).GroupBy(x => x.Id).ToDictionary(g => g.Key, g => g.First().Item);
            var checks = new List<(long, Comparison)>();
            foreach (var m in made)
            {
                var one = new Case(doc, m, itemOf, made);
                try
                {
                    ExtraReader.Settle(one);
                    if (one.Elements.FirstOrDefault(e => e != null) is { } first && m.Asked.LeftOut.Count > 0)
                    {
                        LeftOut.Compare(one.Check(first), m.Asked.LeftOut); // first: only some differences of an element are told
                    }

                    JoinOrders.Compare(one); // early, because only some differences of an element are told
                    if (Kinds.TryGetValue(m.Kind, out var read))
                    {
                        read(one);
                    }

                    MepReadBack.StayConnected(one);
                    MepReadBack.Joints(one);
                    foreach (var (id, value) in m.Asked.Values)
                    {
                        if (one.Holder(id, value) is { } e)
                        {
                            value.Compare(one.Check(e), e);
                        }
                    }
                }
                catch (Exception ex)
                {
                    m.Notes.Add("made, but not compared with what was asked: " + ModelEdit.Reason(ex));
                }

                checks.AddRange(one.Checks);
            }

            return checks;
        }

        /// <summary>Compares elements that are in the model already with an item that asks for them, by the rules of its kind.</summary>
        public static void Compare(Case c) => Kinds[c.Kind](c);

        /// <summary>
        /// Runs a comparison after the commit. The model is changed by then, so whatever goes wrong here becomes a note and never an error:
        /// an error would tell the caller that nothing was changed.
        /// </summary>
        public static void Try(WireObject result, Action compare)
        {
            try
            {
                compare();
            }
            catch (Exception ex)
            {
                var notes = (result["notes"] as System.Collections.IEnumerable ?? new List<object?>()).Cast<object?>().ToList();
                notes.Add("The change is made, but it could not be compared with what was asked: " + ModelEdit.Reason(ex));
                result["notes"] = notes;
            }
        }

        // ---- walls ----

        private static void Walls(Case c)
        {
            var place = c.Place;
            var line = place.Wall!;
            var points = place.Points!;
            if (place.Loops != null)
            {
                Gable(c, place.Loops[0]);
                return;
            }

            // Revit is asked for the middle of the wall and should keep that line. Should it keep the line of the caller instead, the ends are
            // compared with that one: which side of it the wall stands on is seen at its outer face.
            var middle = line.Centers(points);
            var first = ((c.Elements.FirstOrDefault() as Wall)?.Location as LocationCurve)?.Curve.GetEndPoint(0);
            var asked = first != null && first.DistanceTo(points[0]) < first.DistanceTo(middle[0]) ? points : middle;
            for (var i = 0; i + 1 < points.Count && i < c.Elements.Count; i++)
            {
                if (!(c.Elements[i] is Wall wall) || !(wall.Location is LocationCurve axis))
                {
                    continue;
                }

                var check = c.Check(wall);
                Ends(c, check, wall, axis, asked[i], asked[i + 1]);
                foreach (var end in new[] { i == 0 ? asked[i] : null, i + 2 == points.Count ? asked[i + 1] : null }.OfType<XYZ>().Where(_ => c.Place.NoJoin))
                {
                    WallJoins.Compare(check, wall, end);
                }

                if (!c.SetMovesIt)
                {
                    check.Length("base (z)", points[0].Z, Above(wall, wall.LevelId, BuiltInParameter.WALL_BASE_OFFSET));
                    check.Length("height", place.Height!.Value, Number(wall, BuiltInParameter.WALL_USER_HEIGHT_PARAM));
                    if (line.Top != null)
                    {
                        check.Text("top_level", line.Top.Name, NameOf(c, wall.get_Parameter(BuiltInParameter.WALL_HEIGHT_TYPE)?.AsElementId()));
                    }
                }

                OuterFace(c, check, wall, points[i], points[i + 1]);
                LevelOf(c, check, wall);
            }
        }

        /// <summary>Where the wall starts and ends. What a join at a corner takes from its location line, or adds to it, is a note and no difference.</summary>
        /// <param name="isCorner">False when the join moved more than the end, so that nothing of it is right.</param>
        private static void Ends(Case c, Comparison check, Wall wall, LocationCurve axis, XYZ from, XYZ to, bool isCorner = true)
        {
            double Give(int end) => isCorner ? WallJoins.Give(wall, axis, end) : 0;
            var moved = DesignLine.Ends(
                check, ModelSource.Of(from), ModelSource.Of(to), ModelSource.Of(axis.Curve.GetEndPoint(0)), ModelSource.Of(axis.Curve.GetEndPoint(1)), Give(0), Give(1), end => c.JoinedAt(wall, axis, end));
            if (moved > check.Places)
            {
                c.Item.Notes.Add("where Revit joined it to other walls the location line ends up to " + CreateModelKinds.Num(c.Item, moved) + " off along the wall: the corner, no difference (\"join\": false keeps the ends as asked).");
            }
        }

        /// <summary>The outer side of the wall, and how far its face lies from the line of the caller: this shows whether location_line did what it says.</summary>
        internal static void OuterFace(Case c, Comparison check, Wall wall, XYZ from, XYZ to)
        {
            if (wall.WallType.Kind == WallKind.Curtain && !c.Item.Has("flip"))
            {
                return; // nobody asked for a side, and Revit turns one that it embeds in another wall
            }

            var line = c.Place.Wall!;
            var left = XYZ.BasisZ.CrossProduct(to - from).Normalize();
            var outside = line.Flip ? left.Negate() : left;
            if (!check.Side("outer side", Flat(outside), Flat(wall.Orientation)) || wall.WallType.Kind != WallKind.Basic)
            {
                return;
            }

            var face = HostObjectUtils.GetSideFaces(wall, ShellLayerType.Exterior).Select(wall.GetGeometryObjectFromReference).OfType<PlanarFace>()
                .Where(f => Math.Abs(f.FaceNormal.DotProduct(outside)) > 0.999).ToList();
            if (face.Count > 0)
            {
                check.Length("outer face from the points", line.Depth, (face[0].Origin - from).DotProduct(outside));
            }
            else
            {
                c.Gaps?.Add("Revit gives this wall no flat outer face to measure from", "location_line");
            }
        }

        /// <summary>A wall made from the corners of its face.</summary>
        private static void Gable(Case c, List<XYZ> corners)
        {
            if (!(c.Elements.FirstOrDefault() is Wall wall))
            {
                return;
            }

            var check = c.Check(wall);
            if (wall.get_BoundingBox(null) is { } box && !c.SetMovesIt)
            {
                check.Length("lowest z", corners.Min(p => p.Z), box.Min.Z);
                check.Length("highest z", corners.Max(p => p.Z), box.Max.Z);
            }

            var isThere = Outline(c, check, wall, corners);
            if (wall.Location is LocationCurve axis)
            {
                var along = axis.Curve.GetEndPoint(1) - axis.Curve.GetEndPoint(0);
                var sorted = corners.OrderBy(p => p.DotProduct(along)).ToList();
                Ends(c, check, wall, axis, sorted[0], sorted[sorted.Count - 1], isThere);
                foreach (var end in new[] { sorted[0], sorted[sorted.Count - 1] }.Where(_ => c.Place.NoJoin))
                {
                    WallJoins.Compare(check, wall, end);
                }
            }

            if (wall.WallType.Kind != WallKind.Curtain || c.Item.Has("flip"))
            {
                check.Side("outer side", Flat(c.Place.Outside!), Flat(wall.Orientation));
            }

            LevelOf(c, check, wall);
        }

        /// <summary>
        /// Whether the outline of a wall made from the corners of its face is where they are, measured on its body: Revit can move the whole outline along
        /// the wall when it joins an end, and no height tells that. False when it is not there.
        /// </summary>
        internal static bool Outline(Case c, Comparison check, Wall wall, List<XYZ> corners)
        {
            var outline = WallJoins.OutlineOf(corners);
            if (!(WallJoins.Measure(wall, outline, c.SetMovesIt, check.Places) is { } match))
            {
                const string NoShape = "Revit gives this wall neither a body nor a sketch to measure";
                if (c.Design == null)
                {
                    check.Value("outline", false, "points", null);
                    check.Because(NoShape);
                }

                c.Gaps?.Add(NoShape, "points");
                return c.Design != null;
            }

            var joined = wall.Location is LocationCurve axis ? new[] { 0, 1 }.SelectMany(end => WallJoins.JoinedAt(wall, axis, end)).Select(e => e.Id).Distinct().ToList() : new List<ElementId>();
            var because = joined.Count == 0 ? null : "Revit joined its ends to " + c.Names(joined) + " and moved it with them. \"join\": false keeps the ends as asked";
            OutlineCut Cut(string what, ElementId id) => new OutlineCut(
                what + c.Names(new List<ElementId> { id }),
                c.Doc.GetElement(id)?.get_BoundingBox(null) is { } box ? ViewBoxes.Corners(box).Select(outline.On).ToList() : new List<double[]>());
            var cuts = JoinGeometryUtils.GetJoinedElements(c.Doc, wall).Select(id => Cut("the joined element ", id))
                .Concat(wall.FindInserts(true, true, true, true).Select(id => Cut("the opening ", id))).ToList();
            var points = c.Place.Points!.Take(corners.Count).Select(p => new[] { p.X, p.Y, p.Z }).ToList();
            Action<string> tell = c.Item.Notes.Add; // the check of a design has no notes for an item: what is cut off a wall that stands right is no difference there
            return match.Tell(check, points, outline.Way, because, cuts, tell, feet => CreateModelKinds.Num(c.Item, Math.Round(feet, 5)));
        }

        // ---- slabs, roofs and stairs ----

        private static void Slab(Case c)
        {
            if (!(c.Elements.FirstOrDefault() is HostObject slab))
            {
                return;
            }

            var check = c.Check(slab);
            var loops = c.Place.Loops!.Select(l => (IReadOnlyList<double[]>)l.Select(Flat).ToList()).ToList();
            var faces = Faces(slab, bottom: c.Kind == "ceiling");
            if (faces.Count == 0)
            {
                CompareBox(check, slab, loops[0]);
                c.Gaps?.Add("Revit gives this " + c.Kind + " no level face to measure", "holes");
            }
            else
            {
                var corners = faces.SelectMany(f => f.GetEdgesAsCurveLoops()).SelectMany(l => l).Select(e => Flat(e.GetEndPoint(0))).ToList();
                CompareExtents(check, loops[0], PlanGeometry.Extents(corners));
                if (!check.Area("area", PlanGeometry.Area(loops), faces.Sum(f => f.Area), PlanGeometry.Perimeter(loops)))
                {
                    check.Because(c.JoinedWith(slab));
                }
            }

            if (c.Place.Z is { } z && !c.SetMovesIt)
            {
                check.Length(c.Kind == "ceiling" ? "underside (z)" : "top (z)", z, faces.Count > 0 ? faces[0].Origin.Z : HeightByBox(slab, c.Kind == "ceiling"));
            }

            LevelOf(c, check, slab);
        }

        private static double? HeightByBox(Element e, bool bottom) => e.get_BoundingBox(null) is { } box ? (bottom ? box.Min.Z : box.Max.Z) : (double?)null;

        /// <summary>The level faces on the upper or lower side; empty when Revit has none, as for a ceiling without thickness.</summary>
        private static List<PlanarFace> Faces(HostObject slab, bool bottom)
        {
            try
            {
                return (bottom ? HostObjectUtils.GetBottomFaces(slab) : HostObjectUtils.GetTopFaces(slab)).Select(slab.GetGeometryObjectFromReference).OfType<PlanarFace>().ToList();
            }
            catch (Autodesk.Revit.Exceptions.ApplicationException)
            {
                return new List<PlanarFace>();
            }
        }

        private static void Ground(Case c)
        {
            if (c.Elements.FirstOrDefault() is { } ground)
            {
                var outline = c.Place.Loops![0];
                CompareBox(c.Check(ground), ground, outline.Select(Flat).ToList());
                c.Gaps?.Add("only the outline and the height of a ground are measured", "holes");
                if (!c.SetMovesIt)
                {
                    c.Check(ground).Length("highest z", outline.Max(p => p.Z), HeightByBox(ground, bottom: false));
                }

                if (c.Design != null)
                {
                    LevelOf(c, c.Design, ground);
                }
            }
        }

        private static void Roof(Case c)
        {
            if (!(c.Elements.FirstOrDefault() is FootPrintRoof roof))
            {
                return; // the check of a design says that nothing was compared
            }

            var check = c.Check(roof);
            var outline = c.Place.Loops![0].Select(Flat).ToList();
            if (c.Design == null)
            {
                CompareBox(check, roof, outline);
            }
            else
            {
                // An eave that is cut square to the slope reaches farther than its sketch: whichever of both is as asked counts.
                var drawn = roof.GetProfiles().Cast<ModelCurveArray>().SelectMany(l => l.Cast<ModelCurve>()).SelectMany(l => l.GeometryCurve.Tessellate()).Select(Flat).ToList();
                var trial = new Comparison(null) { Places = check.Places };
                CompareExtents(trial, outline, drawn.Count == 0 ? null : PlanGeometry.Extents(drawn));
                if (trial.Differs.Count == 0)
                {
                    CompareExtents(check, outline, PlanGeometry.Extents(drawn));
                }
                else
                {
                    CompareBox(check, roof, outline);
                }
            }

            if (c.Place.Z is { } z && !c.SetMovesIt)
            {
                check.Length("eave (z)", z, Above(roof, roof.LevelId, BuiltInParameter.ROOF_LEVEL_OFFSET_PARAM));
            }

            if (c.Design != null || !c.SetMovesIt)
            {
                Slopes(c, check, roof);
            }

            LevelOf(c, check, roof);
        }

        private static void Slopes(Case c, Comparison check, FootPrintRoof roof)
        {
            var slopes = roof.GetProfiles().Cast<ModelCurveArray>().SelectMany(l => l.Cast<ModelCurve>()).Where(l => roof.get_DefinesSlope(l))
                .Select(l => Math.Atan(roof.get_SlopeAngle(l)) * 180 / Math.PI).ToList(); // Revit keeps rise over run
            if (c.Names("slope_edges"))
            {
                check.Quantity("sloping edges", c.Place.Count!.Value, slopes.Count, 0, null);
            }

            if (slopes.Count > 0 && c.Names("slope"))
            {
                check.Angle("slope", c.Place.Degrees, slopes.OrderByDescending(s => Math.Abs(s - c.Place.Degrees)).First());
            }
            else if (c.Place.Count > 0)
            {
                c.Gaps?.Add("no edge of this roof defines a slope (it is flat, or has a slope arrow)", "slope");
            }
        }

        private static void Stair(Case c)
        {
            if (!(c.Elements.FirstOrDefault() is Stairs stairs))
            {
                return;
            }

            var (check, place) = (c.Check(stairs), c.Place);
            if (c.Names("risers"))
            {
                check.Quantity("risers", place.Count!.Value, stairs.ActualRisersNumber, 0, null);
            }

            if (!c.SetMovesIt)
            {
                check.Length("height", place.Height!.Value, stairs.ActualRisersNumber * stairs.ActualRiserHeight);
            }

            if (c.Doc.GetElement(stairs.GetStairsRuns().First()) is StairsRun run)
            {
                if (c.Names("width"))
                {
                    check.Length("width", place.Width!.Value, run.ActualRunWidth);
                }

                var path = run.GetStairsPath().ToList();
                check.Point("start", Flat(place.Points![0]), Flat(path[0].GetEndPoint(0)));
                check.Point("end", Flat(place.Points[1]), Flat(path[path.Count - 1].GetEndPoint(1)));
            }
        }

        // ---- families and solids ----

        private static void Instance(Case c)
        {
            if (!(c.Elements.FirstOrDefault() is FamilyInstance f))
            {
                return;
            }

            var (check, points, at) = (c.Check(f), c.Place.Points!, CreateModelKinds.Ends(f));
            var kind = f.Symbol.Family.FamilyPlacementType;
            OpeningSizer.Compare(c, f);
            if (kind == FamilyPlacementType.OneLevelBasedHosted && (f.Host as Wall)?.Location is LocationCurve { Curve: { } axis })
            {
                // The family stands on or beside the axis, so only its place along the wall is as asked.
                XYZ OnAxis(XYZ p) => axis is Line line
                    ? line.Origin + line.Direction.Multiply((p - line.Origin).DotProduct(line.Direction))
                    : axis.Project(CreateModelKinds.At(p, axis.GetEndPoint(0).Z)).XYZPoint;
                check.Point("place along the wall", Flat(OnAxis(points[0])), at.Count == 0 ? null : Flat(OnAxis(at[0])));
                if (f.get_Parameter(BuiltInParameter.INSTANCE_SILL_HEIGHT_PARAM) == null)
                {
                    c.Gaps?.Add("this family has no sill height", "elevation", DesignGaps.Z);
                }
                else if (!c.SetMovesIt)
                {
                    check.Length("sill (z)", points[0].Z, Above(f, f.LevelId, BuiltInParameter.INSTANCE_SILL_HEIGHT_PARAM));
                }

                if (c.Design == null)
                {
                    InsideItsWall(c, check, f); // the check hosts_levels asks this of every door
                }
            }
            else if (kind == FamilyPlacementType.OneLevelBasedHosted)
            {
                check.Point("point", Flat(points[0]), at.Count == 0 ? null : Flat(at[0]));
                c.Gaps?.Add("its floor or ceiling decides the height of this family", "elevation", DesignGaps.Z);
            }
            else if (kind == FamilyPlacementType.TwoLevelsBased)
            {
                check.Point("point", Flat(points[0]), at.Count == 0 ? null : Flat(at.OrderBy(p => p.Z).First())); // of a slanted one its foot
                if (!c.SetMovesIt)
                {
                    var foot = InstancePlace.Foot(f);
                    check.Length("base (z)", points[0].Z, foot);
                    if (c.Design == null) // an item has no word for this height, it is a default
                    {
                        check.Length("height", c.Place.Height!.Value, Above(f, f.get_Parameter(BuiltInParameter.FAMILY_TOP_LEVEL_PARAM)?.AsElementId(), BuiltInParameter.FAMILY_TOP_LEVEL_OFFSET_PARAM) - foot);
                    }
                }
            }
            else if (kind == FamilyPlacementType.CurveDrivenStructural && c.Design == null)
            {
                BeamJoins.Compare(c, check, f);
            }
            else
            {
                // An offset in 'set' moves a family away from its face, which for a wall is sideways and not up.
                var ways = c.MovedAlong(kind is FamilyPlacementType.WorkPlaneBased or FamilyPlacementType.CurveBased ? f.GetTotalTransform().BasisZ : XYZ.BasisZ);
                for (var i = 0; i < points.Count; i++)
                {
                    var asked = Full(points[i]);
                    var near = at.Select(Full).OrderBy(p => Comparison.Distance(asked, p, ways)).FirstOrDefault();
                    if (c.Design != null && c.Place.Given is { } given && at.Any(p => FaceNear.StandsThere(ModelSource.Of(given[i]), ModelSource.Of(p), c.HasHeight)))
                    {
                        continue;
                    }

                    check.Point(points.Count == 1 ? "point" : i == 0 ? "start" : "end", asked, near, ways);
                }
            }

            var isNamed = c.Item.Has("element") || c.Item.Has("element_items");
            if (isNamed && kind is FamilyPlacementType.OneLevelBasedHosted or FamilyPlacementType.WorkPlaneBased or FamilyPlacementType.CurveBased && c.Item.IdList("element") is { Count: > 0 } hosts)
            {
                var host = InstanceHost.HostId(f, hosts);
                check.Text("host", WireValues.AsString(host != null && hosts.Contains(host.Value) ? host.Value : hosts[0]), host == null ? null : WireValues.AsString(host.Value));
            }
            else if (isNamed)
            {
                c.Gaps?.Add("this family stands without a host, or what is named is not in the model", "element", "element_items");
            }

            if (c.Design == null)
            {
                InstanceHost.Compare(c, check, f);
            }
            else
            {
                InstanceTurner.CompareDesign(c, check, f);
            }

            LevelOf(c, check, f);
            c.Item.Door?.Compare(check);
        }

        /// <summary>Revit puts a door into a wall that is too low or too short for it without a word.</summary>
        private static void InsideItsWall(Case c, Comparison check, FamilyInstance f)
        {
            var wall = (Wall)f.Host;
            if (!HostLevelCheck.IsInsert(f) || wall.WallType.Kind == WallKind.Curtain)
            {
                return;
            }

            var outside = HostLevelCheck.OutsideWall(ModelSource.Own(c.Doc), f, wall, out _);
            foreach (var (what, by) in outside)
            {
                check.Length(what, 0, by);
                check.Because(Placing.HowToGetInside(what, CheckUnit.Of(c.Item.Unit!.Name)!.Text(by), Ids.Of(wall.Id), outside.Select(o => o.What)));
            }
        }

        private static void ASolid(Case c)
        {
            if (!(c.Elements.FirstOrDefault() is { } solid) || c.Place.Parts is not { } parts)
            {
                return;
            }

            var check = c.Check(solid);
            if (SolidMeasure.Volume(parts) is { } volume)
            {
                check.Volume("volume", volume, Volume(solid.get_Geometry(new Options())), SolidMeasure.Tolerance(parts));
            }

            if (SolidMeasure.Extents(parts, Full(c.Place.Points![0]), c.Place.Degrees) is { } asked && solid.get_BoundingBox(null) is { } box)
            {
                check.Point("lowest corner", asked.Low, Full(box.Min));
                check.Point("highest corner", asked.High, Full(box.Max));
            }
            else
            {
                c.Gaps?.Add("a solid with a round part has no corners to measure", "points", DesignGaps.Z, "elevation", "rotation");
            }
        }

        private static double Volume(GeometryElement? geometry) =>
            (geometry ?? Enumerable.Empty<GeometryObject>()).Sum(g => g is Solid s ? s.Volume : g is GeometryInstance nested ? Volume(nested.GetInstanceGeometry()) : 0);

        // ---- datums and resources ----

        private static void ALevel(Case c)
        {
            if (c.Elements.FirstOrDefault() is Level level)
            {
                if (!c.SetMovesIt)
                {
                    c.Check(level).Length("elevation", c.Item.Length("elevation")!.Value, level.ProjectElevation);
                }

                Named(c);
            }
        }

        private static void AGrid(Case c)
        {
            if (c.Elements.FirstOrDefault() is Grid grid)
            {
                var ends = c.Item.Points(2, 2);
                c.Check(grid).Point("start", Flat(ends[0]), Flat(grid.Curve.GetEndPoint(0)));
                c.Check(grid).Point("end", Flat(ends[1]), Flat(grid.Curve.GetEndPoint(1)));
                Named(c);
            }
        }

        internal static void Named(Case c)
        {
            if (c.Elements.FirstOrDefault() is { } e && c.Item.Str("name") is { } name)
            {
                c.Check(e).Text("name", name, Describe.SafeName(e));
            }
        }

        private static void AMaterial(Case c)
        {
            Named(c);
            if (c.Elements.FirstOrDefault() is Material material && c.Item.Key("color") is List<object?> color)
            {
                c.Check(material).Text("color", string.Join(", ", color.Select(WireValues.AsString)), material.Color.Red + ", " + material.Color.Green + ", " + material.Color.Blue);
            }
        }

        private static void LayeredType(Case c)
        {
            Named(c);
            if (c.Elements.FirstOrDefault() is HostObjAttributes type && c.Place.Width is { } width) // null: the copied type has no layers either
            {
                var layers = type.GetCompoundStructure();
                c.Check(type).Length("thickness", width, layers?.GetWidth());
                c.Check(type).Quantity("layers", c.Place.Count!.Value, layers?.LayerCount, 0, null);
            }
        }

        // ---- drawings ----

        private static void Sheet(Case c)
        {
            Named(c);
            if (c.Elements.FirstOrDefault() is ViewSheet sheet && c.Item.Str("number") is { } number)
            {
                c.Check(sheet).Text("number", number, sheet.SheetNumber);
            }
        }

        private static void OnSheet(Case c)
        {
            if (c.Elements.FirstOrDefault() is { } e && c.Item.Has("points"))
            {
                var at = e is Viewport port ? port.GetBoxCenter() : (e as ScheduleSheetInstance)?.Point;
                c.Check(e).Point("point", Flat(c.Item.Points(1, 1)[0]), at == null ? null : Flat(at));
            }
        }

        private static void Tags(Case c)
        {
            if (!c.Item.Has("points"))
            {
                return;
            }

            var heads = c.Item.Points(c.Elements.Count, c.Elements.Count);
            for (var i = 0; i < heads.Count; i++)
            {
                if (c.Elements[i] is { } tag)
                {
                    InItsView(c, tag, heads[i], (tag as IndependentTag)?.TagHeadPosition ?? (tag as SpatialElementTag)?.TagHeadPosition);
                }
            }
        }

        private static void AText(Case c)
        {
            if (c.Elements.FirstOrDefault() is TextNote note)
            {
                c.Check(note).Text("text", c.Item.Str("text"), note.Text);
                InItsView(c, note, c.Item.Points(1, 1)[0], note.Coord);
            }
        }

        /// <summary>Compares two places in a view; how deep they lie in it has no meaning.</summary>
        private static void InItsView(Case c, Element e, XYZ asked, XYZ? got)
        {
            var normal = (c.Doc.GetElement(e.OwnerViewId) as View)?.ViewDirection ?? XYZ.BasisZ;
            var flat = Math.Abs(normal.Z) > 0.999;
            var seen = got == null ? null : got + normal.Multiply((asked - got).DotProduct(normal));
            c.Check(e).Point("point", flat ? Flat(asked) : Full(asked), seen == null ? null : flat ? Flat(seen) : Full(seen));
        }

        // ---- shared ----

        private static void CompareBox(Comparison check, Element e, IReadOnlyList<double[]> outline)
        {
            var box = e.get_BoundingBox(null);
            CompareExtents(check, outline, box == null ? ((double[], double[])?)null : (Flat(box.Min), Flat(box.Max)));
        }

        internal static void CompareExtents(Comparison check, IReadOnlyList<double[]> outline, (double[] Low, double[] High)? got)
        {
            var (low, high) = PlanGeometry.Extents(outline);
            check.Point("smallest x, y", low, got?.Low);
            check.Point("largest x, y", high, got?.High);
        }

        /// <summary>
        /// Only for a level the caller named: a chosen one is in the notes. For an element that has none of its own the level only says from where
        /// its height counts, so it is compared with the height.
        /// </summary>
        internal static void LevelOf(Case c, Comparison check, Element e)
        {
            if (!c.Item.Has("level") || !(c.Place.Level is { } asked))
            {
                return;
            }

            if (((e as MEPCurve)?.ReferenceLevel ?? c.Doc.GetElement(e.LevelId) as Level ?? (c.Design == null ? null : LevelReader.LevelOf(e))) is { } level)
            {
                check.Text("level", asked.Name, level.Name);
            }
            else if (c.SetMovesIt)
            {
                c.Gaps?.Add("Revit gives this element no level, and its height was not compared either", "level");
            }
        }

        private static string? NameOf(Case c, ElementId? id) => id == null ? null : c.Doc.GetElement(id)?.Name;

        /// <summary>The height from the internal origin of an offset above a level; null when the element lacks one of them.</summary>
        internal static double? Above(Element e, ElementId? level, BuiltInParameter offset) =>
            level != null && e.Document.GetElement(level) is Level l && Number(e, offset) is { } value ? l.ProjectElevation + value : (double?)null;

        internal static double? Number(Element e, BuiltInParameter name) => e.get_Parameter(name)?.AsDouble();

        internal static double[] Flat(XYZ p) => new[] { p.X, p.Y };

        private static double[] Full(XYZ p) => new[] { p.X, p.Y, p.Z == CreateModelKinds.NoZ ? Unknown : p.Z };

        /// <summary>One item with the elements Revit made of it.</summary>
        internal sealed class Case
        {
            private readonly Dictionary<ElementId, int> _itemOf;
            private readonly IReadOnlyList<CreateTools.Made> _all;
            private readonly Dictionary<ElementId, Comparison> _checks = new Dictionary<ElementId, Comparison>();

            public Case(Document doc, CreateTools.Made made, Dictionary<ElementId, int> itemOf, IReadOnlyList<CreateTools.Made> all)
            {
                Doc = doc;
                Item = made.Asked;
                Kind = made.Kind;
                Elements = made.Ids.Select(id => doc.GetElement(id)).ToList();
                _itemOf = itemOf;
                _all = all;
            }

            public Document Doc { get; }

            public CreateItem Item { get; }

            public string Kind { get; }

            public AskedPlace Place => Item.Place;

            /// <summary>In the order the handler returned them; null for one that Revit removed.</summary>
            public List<Element> Elements { get; }

            /// <summary>
            /// Set by the check of a design, for elements that this call did not make: the one comparison of the whole item, with the tolerances of
            /// a design. What the item does not name is not compared then.
            /// </summary>
            public Comparison? Design { get; set; }

            /// <summary>With <see cref="Design"/>: the API names of the parameters in 'set', which nobody has written here.</summary>
            public IReadOnlyList<string?> SetNames { get; set; } = new string?[0];

            /// <summary>With <see cref="Design"/>: takes what the item asks for and nothing is compared with.</summary>
            public DesignGaps? Gaps { get; set; }

            /// <summary>With <see cref="Design"/>: false when the item says nothing about the height.</summary>
            public bool HasHeight { get; set; } = true;

            /// <summary>True for what has to be compared though the item may only have got a default for it.</summary>
            public bool Names(string property) => Design == null || Item.Has(property);

            /// <summary>A value in 'set' decides the height, so the one of the points no longer counts.</summary>
            public bool SetMovesIt => !HasHeight || BuiltIns.Any(Comparison.MovesUpOrDown);

            private IEnumerable<string?> BuiltIns => Design == null ? Item.Values.Select(v => v.Value.BuiltIn) : SetNames;

            /// <summary>The ways in which the values in 'set' moved an element that stands on a face with this normal; none without such a value.</summary>
            public List<double[]> MovedAlong(XYZ normal) => Comparison.WaysOf(BuiltIns, Full(normal));

            public IEnumerable<(long, Comparison)> Checks => _checks.Select(p => (Ids.Of(p.Key), p.Value));

            public Comparison Check(Element e)
            {
                if (Design != null)
                {
                    return Design;
                }

                if (!_checks.TryGetValue(e.Id, out var check))
                {
                    _checks[e.Id] = check = new Comparison(Item.Unit?.Name);
                }

                return check;
            }

            /// <summary>
            /// The element that has a value of 'set' now. Of a run that a joint cut in pieces it is a piece that still has the value: the one at
            /// an elbow of two sizes gets the other size.
            /// </summary>
            public Element? Holder(ElementId id, AskedValue value)
            {
                bool Has(Element e)
                {
                    var trial = new Comparison(null);
                    value.Compare(trial, e);
                    return trial.Differs.Count == 0;
                }

                var pieces = Item.Pieces.With(new[] { Ids.Of(id) }).Select(i => Doc.GetElement(Ids.Make(i))).Where(e => e != null).ToList();
                return pieces.Count < 2 ? pieces.FirstOrDefault() : pieces.FirstOrDefault(Has) ?? pieces[0];
            }

            /// <summary>How far an end of these runs may have been moved: the largest tolerance of this item and of the items that joined one of them.</summary>
            public double ToleranceOf(IEnumerable<Element> runs)
            {
                var ids = new HashSet<ElementId>(runs.Select(r => r.Id));
                return _all.Where(m => m.Asked.Around.Any(ids.Contains)).Select(m => MepJoiner.Tolerance(m.Asked)).Concat(new[] { MepJoiner.Tolerance(Item) }).Max();
            }

            /// <summary>Which walls Revit joined to this end: a join makes a wall longer or shorter.</summary>
            public string? JoinedAt(Wall wall, LocationCurve axis, int end)
            {
                var others = WallJoins.JoinedAt(wall, axis, end).Select(e => e.Id).Distinct().ToList();
                return others.Count == 0 ? null : "Revit joined this end to " + Names(others) + ". \"join\": false keeps the asked ends";
            }

            public string? JoinedWith(Element e)
            {
                var others = JoinGeometryUtils.GetJoinedElements(Doc, e).ToList();
                return others.Count == 0 ? null : "its geometry is joined with " + Names(others);
            }

            internal string Names(List<ElementId> ids) => string.Join(", ", ids.Take(5).Select(id => Ids.Of(id) + (_itemOf.TryGetValue(id, out var item) ? " (items[" + item + "])" : string.Empty)));
        }
    }
}
