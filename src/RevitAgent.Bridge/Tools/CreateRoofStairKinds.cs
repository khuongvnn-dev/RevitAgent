namespace RevitAgent.Bridge.Tools
{
    using System;
    using System.Collections.Generic;
    using System.Linq;
    using Autodesk.Revit.DB;
    using Autodesk.Revit.DB.Architecture;
    using RevitAgent.Contracts.Bridge.Wire;
    using RevitAgent.Contracts.Protocol;
    using static RevitAgent.Bridge.Tools.CreateModelKinds;

    /// <summary>The kinds roof and stair of model_create_elements. All lengths and points in here are feet from the internal origin.</summary>
    internal static class CreateRoofStairKinds
    {
        internal const string Stair = "stair";

        public static readonly Dictionary<string, Func<CreateItem, IEnumerable<Element>>> Handlers = new Dictionary<string, Func<CreateItem, IEnumerable<Element>>>
        {
            { "roof", MakeRoof },
            { Stair, PlanStair },
        };

        private const double DefaultSlope = 30; // degrees
        private const double MinArea = 0.01; // square feet

        // ---- roof ----

        private static IEnumerable<Element> MakeRoof(CreateItem item)
        {
            var doc = item.Doc;
            var type = TypeOf<RoofType>(item, ElementTypeGroup.RoofType);
            var (level, edges, rise, overhang) = ReadRoof(item);
            var footprint = new CurveArray();
            foreach (var ring in item.Place.Loops!)
            {
                AddEdges(footprint, ring, level.ProjectElevation);
            }

            var roof = Footprint(doc, footprint, level, type, out var lines);
            for (var i = 0; i < lines.Size; i++) // in the order of the footprint: the outline first, then the holes
            {
                var line = lines.get_Item(i);
                roof.set_DefinesSlope(line, edges.Contains(i));
                if (edges.Contains(i))
                {
                    roof.set_SlopeAngle(line, rise); // a ratio, not an angle
                }
            }

            var drop = overhang * rise;
            if (!TrySet(roof, BuiltInParameter.ROOF_LEVEL_OFFSET_PARAM, item.Place.Z!.Value - level.ProjectElevation))
            {
                throw new BridgeToolException(GatewayErrorCodes.Conflict, "Revit does not let the height of this roof be changed.");
            }

            if (overhang > 0)
            {
                item.Notes.Add("overhang: every edge moved out by " + Num(item, overhang) + (drop > 0
                    ? "; the eave lies " + Num(item, drop) + " below 'points', so that the sloping sides pass through the height of 'points' at the original outline."
                    : "; a flat roof keeps the height of 'points'."));
            }

            return new[] { roof };
        }

        /// <summary>What an item says about its roof: outline with overhang, eave and slope are in its Place then. Nothing is made.</summary>
        internal static (Level Level, HashSet<int> Edges, double Rise, double Overhang) ReadRoof(CreateItem item)
        {
            var (level, points) = Place(item, 3);
            NeedSameZ(points, "The wall plate under a roof is level");
            var outline = Ring(points, "points");
            var edges = SlopeEdges(item, outline.Count);
            var rise = edges.Count == 0 ? 0 : Math.Tan(Slope(item) * Math.PI / 180);
            var overhang = item.Length("overhang") ?? 0;
            item.Place.Loops = new[] { Grow(outline, overhang) }.Concat(Holes(item)).ToList();

            // The slope starts at the eave, so the eave goes down by what the roof rises across the overhang.
            (item.Place.Z, item.Place.Count, item.Place.Degrees) = (outline[0].Z - (overhang * rise), edges.Count, Math.Atan(rise) * 180 / Math.PI);
            return (level, edges, rise, overhang);
        }

        private static FootPrintRoof Footprint(Document doc, CurveArray footprint, Level level, RoofType type, out ModelCurveArray lines)
        {
            lines = new ModelCurveArray(); // Revit fills this array and refuses null, although the parameter is an out
            try
            {
                return doc.Create.NewFootPrintRoof(footprint, level, type, out lines);
            }
            catch (Autodesk.Revit.Exceptions.ApplicationException ex)
            {
                throw ToolArgs.Invalid("Revit refused the outline: " + ModelEdit.Reason(ex) + " 'points' and each of 'holes' must be a closed loop whose edges do not cross or touch each other or another loop.");
            }
        }

        private static double Slope(CreateItem item)
        {
            var slope = Number(item, "slope");
            if (slope == null)
            {
                item.Notes.Add("slope not given: used " + DefaultSlope + " degrees.");
                return DefaultSlope;
            }

            return slope > 0 && slope < 90
                ? slope.Value
                : throw ToolArgs.Invalid("'slope' is an angle in degrees, more than 0 and less than 90. For a flat roof pass \"slope_edges\": [].");
        }

        /// <summary>The numbers of the outline edges that slope; edge i runs from points[i] to the next point.</summary>
        private static HashSet<int> SlopeEdges(CreateItem item, int count)
        {
            if (!item.Has("slope_edges"))
            {
                item.Notes.Add("slope_edges not given: all " + count + " edges slope (hip roof). Two opposite edges make a gable roof, [] a flat one.");
                return new HashSet<int>(Enumerable.Range(0, count));
            }

            var edges = item.IdList("slope_edges");
            return edges.All(e => e >= 0 && e < count)
                ? new HashSet<int>(edges.Select(e => (int)e))
                : throw ToolArgs.Invalid("'slope_edges' must list edge numbers from 0 to " + (count - 1) + "; edge 0 runs from points[0] to points[1].");
        }

        private static List<List<XYZ>> Holes(CreateItem item)
        {
            if (!item.Has("holes"))
            {
                return new List<List<XYZ>>();
            }

            var holes = item.Key("holes") as List<object?> ?? throw ToolArgs.Invalid("'holes' must be a list of outlines [[[x, y], ...], ...].");
            return holes.Select((h, i) => Ring(Points.List(h, item.Unit!, "holes[" + i + "]"), "holes[" + i + "]")).ToList();
        }

        /// <summary>The corners of a closed outline, without a repeated first point at the end.</summary>
        private static List<XYZ> Ring(List<XYZ> points, string what)
        {
            var ring = points.Count > 1 && Flat(points[0]).DistanceTo(Flat(points[points.Count - 1])) < Millimeter ? points.Take(points.Count - 1).ToList() : points;
            if (ring.Count < 3)
            {
                throw ToolArgs.Invalid("'" + what + "' must be an outline of at least 3 different points [[x, y], ...]; got " + ring.Count + ".");
            }

            for (var i = 0; i < ring.Count; i++)
            {
                if (Flat(ring[i]).DistanceTo(Flat(ring[(i + 1) % ring.Count])) < Millimeter)
                {
                    throw ToolArgs.Invalid(what + "[" + i + "] and the next point are the same.");
                }
            }

            return Math.Abs(Area(ring)) > MinArea ? ring : throw ToolArgs.Invalid("'" + what + "' encloses no area.");
        }

        /// <summary>The outline with every edge moved outwards; corner i stays corner i, so the edge numbers keep their meaning.</summary>
        private static List<XYZ> Grow(List<XYZ> ring, double distance)
        {
            if (distance < 0)
            {
                throw ToolArgs.Invalid("'overhang' must not be negative.");
            }

            if (distance < Millimeter)
            {
                return ring;
            }

            var count = ring.Count;
            var right = Area(ring) > 0 ? 1 : -1; // outside is on the right of the edges of a counter-clockwise outline
            XYZ Edge(List<XYZ> r, int i) => Flat(r[(i + 1) % count] - r[i % count]);
            XYZ Outwards(int i)
            {
                var along = Edge(ring, i).Normalize();
                return new XYZ(along.Y * right, -along.X * right, 0);
            }

            var grown = new List<XYZ>();
            for (var i = 0; i < count; i++)
            {
                var (before, after) = (Outwards(i + count - 1), Outwards(i));
                var bend = 1 + before.DotProduct(after);
                if (bend < 0.01)
                {
                    throw ToolArgs.Invalid("points[" + i + "] is too sharp a corner for an overhang. Leave out 'overhang' or change the outline.");
                }

                grown.Add(ring[i] + (before + after).Multiply(distance / bend));
            }

            for (var i = 0; i < count; i++)
            {
                if (Edge(grown, i).DotProduct(Edge(ring, i)) <= 0)
                {
                    throw ToolArgs.Invalid("The overhang closes the recess at edge " + i + " of 'points'. Pass a smaller 'overhang', or an outline without this recess.");
                }
            }

            return grown;
        }

        private static void AddEdges(CurveArray curves, List<XYZ> ring, double z)
        {
            for (var i = 0; i < ring.Count; i++)
            {
                curves.Append(Line.CreateBound(At(ring[i], z), At(ring[(i + 1) % ring.Count], z)));
            }
        }

        /// <summary>The enclosed area seen from above, positive for a counter-clockwise outline.</summary>
        private static double Area(List<XYZ> ring) =>
            ring.Select((p, i) => (A: p - ring[0], B: ring[(i + 1) % ring.Count] - ring[0])).Sum(e => (e.A.X * e.B.Y) - (e.B.X * e.A.Y)) / 2;

        private static XYZ Flat(XYZ p) => At(p, 0);

        // ---- stair ----

        /// <summary>Checks and sizes the stair inside the transaction of the call, where the levels of earlier items exist; <see cref="BuildStair"/> makes it later.</summary>
        internal static IEnumerable<Element> PlanStair(CreateItem item)
        {
            var type = TypeOf<StairsType>(item, ElementTypeGroup.StairsType);
            var (level, points) = Foot(item);
            NeedSameZ(points, "The foot of a stair is level");
            var foot = points[0];
            var top = Find.Level(item.Doc, item.ReqKey("top_level"));
            var height = top.ProjectElevation - foot.Z;
            if (height < Millimeter || top.ProjectElevation < level.ProjectElevation + Millimeter)
            {
                throw ToolArgs.Invalid("top_level '" + top.Name + "' (z = " + Num(item, top.ProjectElevation) + ") must be above the foot of the stair (z = " + Num(item, foot.Z)
                    + ") and above its base level '" + level.Name + "'. A straight run climbs from points[0] to points[1].");
            }

            var risers = Risers(item, type, height);
            var width = item.Length("width");
            if (width == null)
            {
                item.Notes.Add("width not given: used " + Num(item, type.MinRunWidth) + ", the minimum run width of the type.");
            }
            else if (width <= 0)
            {
                throw ToolArgs.Invalid("'width' must be more than 0.");
            }

            var length = (risers - 1) * type.MinTreadDepth; // the last riser ends at the top level, it has no tread
            var end = foot + (points[1] - foot).Normalize().Multiply(length);
            var asked = foot.DistanceTo(points[1]);
            if (Math.Abs(asked - length) > Millimeter)
            {
                item.Notes.Add("the points are " + Num(item, asked) + " apart, but " + (risers - 1) + " treads of " + Num(item, type.MinTreadDepth) + " are " + Num(item, length)
                    + " long: kept points[0] and the direction, the run ends at " + Text(item, end) + ".");
            }

            var place = item.Place;
            (place.Points, place.Height, place.Width, place.Count) = (new List<XYZ> { foot, end }, height, width ?? type.MinRunWidth, risers);
            item.Later = failures => BuildStair(item, type, level, top, Line.CreateBound(foot, end), risers, width ?? type.MinRunWidth, failures);
            return Enumerable.Empty<Element>();
        }

        /// <summary>Like Place, but points with z start at the level below them; the level of the active plan may lie above or a storey lower.</summary>
        private static (Level Level, List<XYZ> Points) Foot(CreateItem item)
        {
            var points = item.Points(2, 2, NoZ);
            if (item.Has("level") || points.Any(p => p.Z == NoZ))
            {
                return Place(item, 2, 2);
            }

            NeedLength(points);
            var level = Levels(item.Doc).LastOrDefault(l => l.ProjectElevation < points[0].Z + Millimeter)
                ?? throw ToolArgs.Invalid("There is no level at or below points[0]. Pass the base level as 'level'.");
            item.Notes.Add("level not given: used '" + level.Name + "' (the nearest level at or below points[0]).");
            return (level, points);
        }

        private static int Risers(CreateItem item, StairsType type, double height)
        {
            var least = Math.Max(2, (int)Math.Ceiling((height / type.MaxRiserHeight) - 1e-6));
            var given = Number(item, "risers");
            if (given == null)
            {
                item.Notes.Add("risers not given: used " + least + ", the fewest the type allows for this height.");
                return least;
            }

            return given >= least && given <= 1000 && given == Math.Floor(given.Value)
                ? (int)given.Value
                : throw ToolArgs.Invalid("'risers' must be a whole number of at least " + least + ": the height is " + Num(item, height) + " and '" + Find.TypeName(type)
                    + "' allows risers up to " + Num(item, type.MaxRiserHeight) + ". Pass more risers or another 'type'.");
        }

        private static List<ElementId> BuildStair(CreateItem item, StairsType type, Level level, Level top, Line path, int risers, double width, ModelEdit.FailureCollector failures)
        {
            var doc = item.Doc;
            ElementId id;
            using (var scope = new StairsEditScope(doc, "RevitAgent: stair"))
            {
                id = scope.Start(level.Id, top.Id);
                try
                {
                    ModelEdit.InTransaction(doc, "stair", () => AddRun(doc, id, type, level, path, risers, width), failures);
                    scope.Commit(failures);
                }
                finally
                {
                    if (scope.IsActive)
                    {
                        scope.Cancel(); // an open edit mode would block the rollback of the group, and every later command
                    }
                }
            }

            if (!(doc.GetElement(id) is Stairs stairs) || stairs.GetStairsRuns().Count == 0)
            {
                throw new BridgeToolException(GatewayErrorCodes.Conflict, "Revit refused the stair. " + failures.ErrorText());
            }

            if (item.Has("set") || item.Source != null)
            {
                ModelEdit.InTransaction(
                    doc,
                    "stair values",
                    () =>
                    {
                        item.ApplySet(new[] { stairs });
                        SourceStore.Write(stairs.GetAssociatedRailings().Append(stairs.Id).Select(e => doc.GetElement(e)), item.Source);
                    },
                    failures);
            }

            return Report(item, stairs);
        }

        private static void AddRun(Document doc, ElementId id, StairsType type, Level level, Line path, int risers, double width)
        {
            var stairs = (Stairs)doc.GetElement(id);
            stairs.ChangeTypeId(type.Id);
            var offset = path.GetEndPoint(0).Z - level.ProjectElevation;
            if (Math.Abs(offset) > Millimeter / 100 && !TrySet(stairs, BuiltInParameter.STAIRS_BASE_OFFSET, offset))
            {
                throw new BridgeToolException(GatewayErrorCodes.Conflict, "Revit does not let the stair start above or below its base level. Pass points without z, or another 'level'.");
            }

            doc.Regenerate(); // type and height decide the count and depth that Revit suggests, so they come first
            stairs.DesiredRisersNumber = risers;
            stairs.ActualTreadDepth = type.MinTreadDepth;
            StairsRun.CreateStraightRun(doc, id, path, StairsRunJustification.Center).ActualRunWidth = width;
        }

        /// <summary>Notes what Revit built; returns the stair and the railings that Revit adds to every new stair.</summary>
        private static List<ElementId> Report(CreateItem item, Stairs stairs)
        {
            item.Notes.Add(stairs.ActualRisersNumber + " risers of " + Num(item, stairs.ActualRiserHeight) + ", treads of " + Num(item, stairs.ActualTreadDepth) + "."
                + (stairs.ActualRisersNumber == stairs.DesiredRisersNumber
                    ? string.Empty
                    : " The stair needs " + stairs.DesiredRisersNumber + " risers to reach its top level: check it."));
            var railings = stairs.GetAssociatedRailings().ToList();
            item.Notes.Add(railings.Count == 0
                ? "Revit added no railings."
                : "Revit added " + railings.Count + " railing(s) by itself, as it does for a new stair; they were kept." + (item.Has("set") ? " 'set' went to the stair only." : string.Empty));
            return new[] { stairs.Id }.Concat(railings).ToList();
        }

        internal static double? Number(CreateItem item, string name)
        {
            try
            {
                return WireValues.AsDouble(item.Key(name));
            }
            catch (FormatException)
            {
                throw ToolArgs.Invalid("'" + name + "' must be a number.");
            }
        }
    }
}
