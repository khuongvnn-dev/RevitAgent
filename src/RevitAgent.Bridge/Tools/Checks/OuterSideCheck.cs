namespace RevitAgent.Bridge.Tools.Checks
{
    using System;
    using System.Collections.Generic;
    using System.Linq;
    using Autodesk.Revit.DB;
    using RevitAgent.Contracts.Bridge.Checks;
    using RevitAgent.Contracts.Bridge.ShopDrawing;
    using RevitAgent.Contracts.Bridge.Wire;
    using RevitException = Autodesk.Revit.Exceptions.ApplicationException;

    /// <summary>
    /// Part of hosts_levels: walls whose outer side faces the inside of the building. Only a wall with the open side of the plan on one hand
    /// and a closed face on the other is judged; everything else is counted with the reason. The decision is in <see cref="WallPlan"/>.
    /// </summary>
    internal static class OuterSideCheck
    {
        private const double Gap = 300 / 304.8; // narrower than any door
        private const double Beside = 1000 / 304.8;

        private const string NotStraight = "not a straight wall";
        internal const string NotCut = "not cut 1200 mm above a level: a parapet, a low wall or one between two storeys";
        private const string Double = "another wall stands within 1000 mm on its open side";
        private const string Unread = "Revit gave an error for it";

        /// <summary>The walls in the scope that are inside out, with where their outer side faces and where the outside is.</summary>
        public static List<(Wall Wall, List<(string Name, object? Value)> Facts)> Run(CheckRun run, IEnumerable<double> levels, CheckResult result)
        {
            var found = new List<(Wall Wall, List<(string Name, object? Value)> Facts)>();
            var notJudged = new SortedDictionary<string, int>(StringComparer.Ordinal);
            void Not(string why) => notJudged[why] = notJudged.TryGetValue(why, out var n) ? n + 1 : 1;

            var walls = new List<Wall>();
            foreach (var wall in run.Elements.OfType<Wall>().Where(w => !w.IsStackedWallMember && w.WallType.Kind != WallKind.Curtain))
            {
                try
                {
                    if (WallSides.Matters(wall) && OuterSideText.NotForOutside(wall.WallType.Function.ToString()) is { } inside)
                    {
                        Not(inside);
                    }
                    else if (WallSides.Matters(wall))
                    {
                        walls.Add(wall);
                    }
                }
                catch (RevitException)
                {
                    Not(Unread);
                }
            }

            if (walls.Count == 0 && notJudged.Count == 0)
            {
                return found;
            }

            var sides = Sides(run, walls, levels, result, out var beside);
            if (result.Stopped)
            {
                return found; // half of the storeys tell nothing
            }

            var (judged, same, withoutRoom) = (0, 0, new List<long>());
            foreach (var wall in walls)
            {
                if (!(wall.Location is LocationCurve { Curve: Line { IsBound: true } line }))
                {
                    Not(NotStraight);
                    continue;
                }

                var side = sides.TryGetValue(Ids.Of(wall.Id), out var all) ? OuterSide.Together(all) : OuterSide.Unknown(NotCut);
                if (side.Side == null || beside.Contains(Ids.Of(wall.Id)))
                {
                    Not(side.Why ?? Double);
                    if (side.Why == OuterSide.NoRoom)
                    {
                        withoutRoom.Add(Ids.Of(wall.Id));
                    }

                    continue;
                }

                judged++;
                var left = XYZ.BasisZ.CrossProduct(line.Direction).Normalize();
                var (outside, faces) = (side.Side == OuterSide.Left ? left : left.Negate(), wall.Orientation);
                if (faces.DotProduct(outside) >= 0)
                {
                    continue;
                }

                if (!WallSides.IsLayered(wall))
                {
                    same++; // nobody can see it
                    continue;
                }

                found.Add((wall, new List<(string Name, object? Value)>
                {
                    ("level", LevelReader.LevelOf(wall)?.Name), ("outer_side", OuterSideText.Pair(faces.X, faces.Y)), ("outside", OuterSideText.Pair(outside.X, outside.Y)),
                }));
            }

            var summary = new WireObject { { "judged", judged }, { "inside_out", found.Count } };
            if (same > 0)
            {
                summary["inside_out_but_same_layers"] = same;
            }

            if (notJudged.Count > 0)
            {
                var why = new WireObject();
                foreach (var entry in notJudged.OrderByDescending(n => n.Value))
                {
                    why[entry.Key] = entry.Value;
                }

                summary["not_judged"] = why;
            }

            result.Summary["outer_sides"] = summary;
            if (OuterSideText.WithoutRoom(withoutRoom) is { } note)
            {
                result.Notes.Add(note);
            }

            if (found.Count > 0)
            {
                result.Notes.Add(OuterSideText.Inside + ": the outer side of the wall ('outer_side') faces the closed side of the plan, 'outside' is the open one. Turn it with model_transform_elements flip_facing.");
            }

            return found;
        }

        /// <summary>For each wall what every storey it stands in says; <paramref name="beside"/> has the walls with another one close before them.</summary>
        internal static Dictionary<long, List<OuterSide>> Sides(CheckRun run, List<Wall> walls, IEnumerable<double> levels, CheckResult result, out HashSet<long> beside)
        {
            var sides = new Dictionary<long, List<OuterSide>>();
            beside = new HashSet<long>();
            if (walls.Count == 0)
            {
                return sides;
            }

            var asked = new HashSet<long>(walls.Select(w => Ids.Of(w.Id)));
            var standing = run.Sources.SelectMany(StandingWall.Of).ToList();
            if (!(Columns(run, result) is { } columns))
            {
                return sides;
            }

            var rooms = run.Sources.SelectMany(Rooms).ToList();
            foreach (var z in WallPlan.Cuts(levels))
            {
                if (result.StopIfOver(run.Clock))
                {
                    break;
                }

                var edges = new List<RoomEdge>();
                var own = new List<(long Id, int Index)>();
                foreach (var wall in standing.Where(w => w.Low < z && w.High > z))
                {
                    if (wall.Source.Link == null && wall.IsStraight && asked.Contains(Ids.Of(wall.Wall.Id)))
                    {
                        own.Add((Ids.Of(wall.Wall.Id), edges.Count));
                    }

                    edges.AddRange(wall.Edges);
                }

                if (own.Count == 0)
                {
                    continue;
                }

                edges.AddRange(columns.Where(c => c.Low < z && c.High > z).Select(c => c.Edge));
                var plan = new WallPlan(edges, Gap, rooms.Where(r => r.Low < z && r.High > z).Select(r => r.At).ToList());
                foreach (var (id, index) in own)
                {
                    if (!sides.TryGetValue(id, out var all))
                    {
                        sides[id] = all = new List<OuterSide>();
                    }

                    var side = plan.Of(index);
                    all.Add(side);
                    if (side.Side != null && plan.HasNeighbour(index, side.Side, Beside))
                    {
                        beside.Add(id);
                    }
                }
            }

            return sides;
        }

        /// <summary>
        /// Columns close the outline between two walls; each counts as the box of its body, drawn along the longer side. Read once for the call;
        /// null when the time was over before the last one.
        /// </summary>
        private static List<(double Low, double High, RoomEdge Edge)>? Columns(CheckRun run, CheckResult result)
        {
            if (run.Columns != null)
            {
                return run.Columns;
            }

            var columns = new List<(double Low, double High, RoomEdge Edge)>();
            var categories = new List<BuiltInCategory> { BuiltInCategory.OST_Columns, BuiltInCategory.OST_StructuralColumns };
            foreach (var source in run.Sources)
            {
                foreach (var column in new FilteredElementCollector(source.Doc).WherePasses(new ElementMulticategoryFilter(categories)).WhereElementIsNotElementType().Where(ModelSource.IsBuilt))
                {
                    if (result.StopIfOver(run.Clock))
                    {
                        return null;
                    }

                    if (source.BodyOf(column) is { } b)
                    {
                        var (x, y, m) = (b.Max.X - b.Min.X, b.Max.Y - b.Min.Y, b.Middle);
                        var half = x >= y ? new P3(x / 2, 0, 0) : new P3(0, y / 2, 0);
                        columns.Add((b.Min.Z, b.Max.Z, new RoomEdge(Ids.Of(column.Id), "column", m - half, m + half, Math.Min(x, y))));
                    }
                }
            }

            return run.Columns = columns;
        }

        /// <summary>The places of the rooms and spaces, each with the height it takes.</summary>
        private static IEnumerable<(double Low, double High, P3 At)> Rooms(ModelSource source)
        {
            foreach (var space in new FilteredElementCollector(source.Doc).OfClass(typeof(SpatialElement)))
            {
                var height = space is Autodesk.Revit.DB.Architecture.Room room ? room.UnboundedHeight : space is Autodesk.Revit.DB.Mechanical.Space mep ? mep.UnboundedHeight : 0;
                if (height > 0 && space.Location is LocationPoint { Point: { } point })
                {
                    var at = source.Point(point);
                    yield return (at.Z, at.Z + height, at);
                }
            }
        }
    }
}
