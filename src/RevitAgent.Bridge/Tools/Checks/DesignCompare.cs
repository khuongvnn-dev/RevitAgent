namespace RevitAgent.Bridge.Tools.Checks
{
    using System;
    using System.Collections.Generic;
    using System.IO;
    using System.Linq;
    using Autodesk.Revit.DB;
    using RevitAgent.Bridge.Tools;
    using RevitAgent.Contracts.Bridge;
    using RevitAgent.Contracts.Bridge.Checks;
    using RevitAgent.Contracts.Bridge.Mep;
    using RevitAgent.Contracts.Bridge.Wire;
    using RevitAgent.Contracts.Protocol;
    using Room = Autodesk.Revit.DB.Architecture.Room;

    /// <summary>
    /// Compares one item of a design with the elements that answer for it. What the read-back of model_create_elements knows about a kind is used
    /// from there; here is what differs for a model that somebody else made: pieces, joined ends, values that nobody has written.
    /// </summary>
    internal sealed class DesignCompare
    {
        private const int MaxHops = 4;
        private const int MaxCorners = 3;
        private const int MaxPlans = 6;

        private static readonly Dictionary<ElementId, int> NoItems = new Dictionary<ElementId, int>();
        private static readonly CreateTools.Made[] NothingMade = new CreateTools.Made[0];

        private readonly CheckRun _run;
        private readonly DesignReader _reader;
        private readonly DesignMatch _match;
        private readonly Dictionary<ElementId, IReadOnlyList<ViewPlan>> _plans = new Dictionary<ElementId, IReadOnlyList<ViewPlan>>();
        private readonly Dictionary<ElementId, DoorSwing> _swings = new Dictionary<ElementId, DoorSwing>();
        private readonly SwingPlans _swingPlans;

        public DesignCompare(CheckRun run, DesignReader reader, DesignMatch match)
        {
            (_run, _reader, _match) = (run, reader, match);
            _swingPlans = new SwingPlans(run, _swings);
        }

        /// <summary>What was made and undone for the comparison; null when nothing was.</summary>
        public string? Note => _swingPlans.Note;

        private Document Doc => _run.Doc;

        private Comparison New() => DesignKinds.Compare(_reader.Unit?.Name);

        /// <summary>What became of each part of the item.</summary>
        public List<DesignVerdict> Judge(DesignItem item)
        {
            if (item.Lacks != null)
            {
                return new List<DesignVerdict> { new DesignVerdict(DesignReport.Missing) { Because = item.Lacks } };
            }

            return item.Kind == "insulation" ? Insulation(item)
                : DesignRailings.IsOnSides(item) ? new List<DesignVerdict> { OnSides(item) }
                : item.Parts.Count == 0 ? new List<DesignVerdict> { Resource(item) }
                : item.Parts.Select(p => Judge(item, p)).ToList();
        }

        private DesignVerdict Judge(DesignItem item, DesignPart part)
        {
            var things = _match.Of(part);
            if (things.Count == 0)
            {
                return new DesignVerdict(DesignReport.Missing, part.Segment)
                {
                    Because = _match.TakenBy(part) is { } taken ? "element " + taken.Thing.Id + " at this place answers for items[" + taken.For.Item + "]"
                        : item.Raw["type"] != null && item.Type == null && !part.Solid ? "the model has no type '" + WireValues.AsString(item.Raw["type"]) + "'"
                        : null,
                };
            }

            var ids = things.Select(t => t.Id).ToList();
            var elements = ids.Select(i => Doc.GetElement(Ids.Make(i))).ToList();
            var inPlace = !things[0].Solid && !elements.All(e => IsBuiltAs(item.Kind, e));
            if (_match.IsWrongKind(part) || inPlace)
            {
                var word = DesignKinds.Word(things[0].Category);
                var wrong = new DesignVerdict(DesignReport.WrongKind, part.Segment)
                {
                    Design = part.Solid ? "plain solid" : part.Categories.Count == 0 ? item.Kind.Replace('_', ' ') : DesignKinds.Word(part.Categories.First()),
                    Model = things[0].Solid ? "plain solid (" + word + ")" : inPlace && !_match.IsWrongKind(part) ? "in-place family (" + word + ")" : word,
                };
                wrong.Ids.AddRange(ids);
                return wrong;
            }

            var check = New();
            var asked = _reader.Again(item, Doc.GetElement(elements[0].GetTypeId()) as ElementType);
            var c = new ReadBack.Case(Doc, new CreateTools.Made(item.Index, item.Kind, elements.Select(e => e.Id).ToList(), asked), NoItems, NothingMade)
            {
                Design = check,
                HasHeight = item.HasHeight,
                SetNames = SetNames(item, elements[0]),
                Gaps = item.Gaps,
            };
            foreach (var e in elements)
            {
                Type(check, item, e);
            }

            var known = check.Count;
            Place(c, item, part, elements);
            if (check.Count == known)
            {
                item.Gaps.Add(
                    "found at its place, but Revit does not say its outline, height or slope (an extrusion roof, a stair of another kind)",
                    "points", DesignGaps.Z, "elevation", "level", "top_level", "slope", "slope_edges", "overhang", "holes", "width", "risers", "parts", "rotation");
            }

            if (item.HasHeight && c.SetMovesIt && !(item.Kind is "wall" or "solid"))
            {
                item.Gaps.Add("a value in 'set' decides the height", "elevation", DesignGaps.Z);
            }

            if (item.Raw["level"] != null && item.Prepared["level"] == null)
            {
                check.Text("level", WireValues.AsString(item.Raw["level"]), LevelReader.LevelOf(elements[0])?.Name);
            }

            var whole = elements.Where(e => !IsStub(e)).ToList();
            foreach (var e in whole.Count > 0 ? whole : elements)
            {
                Values(check, item, e);
            }

            return DesignVerdict.Of(check, part.Segment, ids);
        }

        /// <summary>False for a family that was modelled in place, or a solid, under the category of a system family.</summary>
        private static bool IsBuiltAs(string kind, Element e)
        {
            switch (kind)
            {
                case "wall": return e is Wall { Location: LocationCurve };
                case "pipe":
                case "duct":
                case "cable_tray":
                case "conduit": return MepElements.IsRun(e);
                case "floor": return e is Floor;
                case "ceiling": return e is Ceiling;
                case "roof": return e is RoofBase;
                case CreateRoofStairKinds.Stair: return e is Autodesk.Revit.DB.Architecture.Stairs;
                case "family_instance":
                case "inline_part": return e is FamilyInstance;
                case CreateRailingKind.Kind: return e is Autodesk.Revit.DB.Architecture.Railing;
                case CreateRoomLineKind.Kind: return e is CurveElement;
                default: return true;
            }
        }

        private void Place(ReadBack.Case c, DesignItem item, DesignPart part, List<Element> elements)
        {
            switch (item.Kind)
            {
                case "wall":
                    Walls(c, item, part, elements.Cast<Wall>().ToList());
                    break;
                case "pipe":
                case "duct":
                case "cable_tray":
                case "conduit":
                    Run(c, item, part, elements.Cast<MEPCurve>().ToList());
                    break;
                case "grid":
                    DesignLine.Compare(c.Design!, part.From, part.To, elements.Cast<Grid>().Select(g => new DesignPiece(ModelSource.Of(g.Curve.GetEndPoint(0)), ModelSource.Of(g.Curve.GetEndPoint(1)))));
                    ReadBack.Named(c);
                    break;
                case "floor":
                case "ceiling":
                    Slab(c, (HostObject)elements[0]);
                    break;
                case CreateRailingKind.Kind:
                    DesignRailings.Compare(c, item, elements.Cast<Autodesk.Revit.DB.Architecture.Railing>().ToList(), TopRail(item, elements[0]));
                    break;
                case CreateRoomLineKind.Kind:
                    DesignLine.Compare(c.Design!, part.From, part.To, elements.Cast<CurveElement>().Select(l => new DesignPiece(ModelSource.Of(l.GeometryCurve.GetEndPoint(0)), ModelSource.Of(l.GeometryCurve.GetEndPoint(1)))));
                    if (c.Item.Has("level"))
                    {
                        c.Design!.Text("level", c.Place.Level!.Name, LevelReader.LevelOf(elements[0])?.Name);
                    }

                    break;
                case "solid":
                    ReadBack.Compare(c);
                    ReadBack.Named(c);
                    DesignDetails.Materials(c, item, elements[0]);
                    break;
                case "roof":
                    ReadBack.Compare(c);
                    DesignDetails.RoofHoles(c, elements[0] as FootPrintRoof);
                    break;
                case CreateRoofStairKinds.Stair:
                    ReadBack.Compare(c);
                    DesignDetails.StairLevels(c, (Autodesk.Revit.DB.Architecture.Stairs)elements[0]);
                    break;
                case CreateRoomKind.Room:
                case CreateRoomKind.Space:
                    ARoom(c, (SpatialElement)elements[0]);
                    break;
                case "inline_part":
                    InlinePart(c, (FamilyInstance)elements[0]);
                    break;
                case "family_instance":
                    Family(c, item, elements[0]);
                    break;
                default:
                    ReadBack.Compare(c);
                    break;
            }
        }

        /// <summary>Both railings of a stair or ramp: those that no other item asks for by their path.</summary>
        private DesignVerdict OnSides(DesignItem item)
        {
            var check = New();
            return DesignRailings.OnSides(item, Doc, check, r => !_match.IsClaimed(Ids.Of(r.Id)), r =>
            {
                Type(check, item, r);
                Values(check, item, r);
            });
        }

        /// <summary>How high the top rail has to be: a value in 'set', else what the type of the item says.</summary>
        private double? TopRail(DesignItem item, Element railing)
        {
            if (item.Raw["set"] is WireObject set)
            {
                foreach (var entry in set)
                {
                    if (ParameterOf(railing, entry.Key) is { } p && Ids.Of(p.Id) == (long)BuiltInParameter.RAILING_SYSTEM_TOP_RAIL_HEIGHT_PARAM)
                    {
                        return NumberOf(Writer(), p, entry.Value);
                    }
                }
            }

            return DesignRailings.HeightOf(item.Type);
        }

        // ---- walls and slabs ----

        private void Walls(ReadBack.Case c, DesignItem item, DesignPart part, List<Wall> walls)
        {
            var (check, place, line) = (c.Design!, c.Place, c.Place.Wall!);
            var face = place.Loops?[0];
            var (from, to) = face != null ? DesignReader.EndsOf(face) : (line.Centers(place.Points!)[part.Segment], line.Centers(place.Points!)[part.Segment + 1]);
            var pieces = walls.Select(w =>
            {
                var axis = (LocationCurve)w.Location;
                return new DesignPiece(ModelSource.Of(axis.Curve.GetEndPoint(0)), ModelSource.Of(axis.Curve.GetEndPoint(1)), Give(w, axis, 0), Give(w, axis, 1));
            }).ToList();
            DesignLine.Compare(check, ModelSource.Of(from), ModelSource.Of(to), pieces);
            if (face != null)
            {
                Gable(c, walls[0], face, pieces.Max(p => Math.Max(p.GiveFrom, p.GiveTo)));
                if (c.Item.Has("flip") || (_reader.Outside(part) != null && !WallSides.IsSame(walls[0].WallType)))
                {
                    check.Side("outer side", ReadBack.Flat(place.Outside!), ReadBack.Flat(walls[0].Orientation));
                }
            }

            if (line.Top == null && c.Item.Has("top_offset"))
            {
                item.Gaps.Add("it counts from 'top_level': name that level", "top_offset");
            }

            foreach (var wall in walls)
            {
                var foot = ReadBack.Above(wall, wall.LevelId, BuiltInParameter.WALL_BASE_OFFSET);
                var isBaseSet = c.SetNames.Any(n => n != null && n.StartsWith("WALL_BASE", StringComparison.Ordinal));
                if (isBaseSet)
                {
                    item.Gaps.Add("a value in 'set' decides the height", "elevation", DesignGaps.Z);
                }
                else if (face == null && c.HasHeight)
                {
                    check.Length("base (z)", from.Z, foot);
                }

                if (line.Top is { } top)
                {
                    var end = Doc.GetElement(wall.get_Parameter(BuiltInParameter.WALL_HEIGHT_TYPE)?.AsElementId() ?? ElementId.InvalidElementId) as Level;
                    check.Text("top_level", top.Name, end?.Name ?? "unconnected");
                    check.Length("top (z)", top.ProjectElevation + line.TopOffset, end != null ? end.ProjectElevation + (ReadBack.Number(wall, BuiltInParameter.WALL_TOP_OFFSET) ?? 0) : foot + ReadBack.Number(wall, BuiltInParameter.WALL_USER_HEIGHT_PARAM));
                }

                if (face == null && (c.Item.Has("location_line") || c.Item.Has("flip") || (_reader.Outside(part) != null && !WallSides.IsSame(wall.WallType))))
                {
                    ReadBack.OuterFace(c, check, wall, place.Points![part.Segment], place.Points[part.Segment + 1]);
                }

                ReadBack.LevelOf(c, check, wall);
            }
        }

        /// <summary>How far Revit may have moved this end along the wall to close the corner with what it joined there.</summary>
        private static double Give(Wall wall, LocationCurve axis, int end)
        {
            var others = axis.get_ElementsAtJoin(end).Cast<Element>().OfType<Wall>().Where(w => w.Id != wall.Id).ToList();
            return others.Count == 0 ? 0 : (others.Max(w => w.Width) + wall.Width) / 2;
        }

        private static void Gable(ReadBack.Case c, Wall wall, List<XYZ> corners, double give)
        {
            var check = c.Design!;
            if (!(wall.get_BoundingBox(null) is { } box) || c.SetMovesIt)
            {
                return;
            }

            var same = check.Length("lowest z", corners.Min(p => p.Z), box.Min.Z) & check.Length("highest z", corners.Max(p => p.Z), box.Max.Z);
            if (!same || check.Differs.Count > 0 || !(wall.Location is LocationCurve { Curve: Line axis }))
            {
                return; // its corners are all off then
            }

            var points = HostObjectUtils.GetSideFaces(wall, ShellLayerType.Exterior).Select(wall.GetGeometryObjectFromReference).OfType<Face>()
                .SelectMany(f => f.GetEdgesAsCurveLoops()).SelectMany(l => l).Select(e => e.GetEndPoint(0)).ToList();
            double Along(XYZ p) => (p - axis.Origin).DotProduct(axis.Direction);
            foreach (var corner in corners.Where(_ => points.Count > 0))
            {
                var near = points.OrderBy(p => Math.Max(Math.Abs(Along(p) - Along(corner)) - give, 0) + Math.Abs(p.Z - corner.Z)).First();
                if (Math.Abs(Along(near) - Along(corner)) > give + check.Places || Math.Abs(near.Z - corner.Z) > check.Places)
                {
                    var onLine = near + (corner - near) - axis.Direction.Multiply(Along(corner) - Along(near));
                    check.Point("corner", Full(corner), Full(new XYZ(onLine.X, onLine.Y, near.Z)));
                }
            }
        }

        private static void Slab(ReadBack.Case c, HostObject slab)
        {
            var sketch = c.Doc.GetElement(slab is Floor floor ? floor.SketchId : ((Ceiling)slab).SketchId) as Sketch;
            var drawn = sketch?.Profile.Cast<CurveArray>().Select(l => l.Cast<Curve>().SelectMany(s => s is Line ? new[] { s.GetEndPoint(0) } : s.Tessellate().Skip(1).ToArray()).Select(Flat).ToList())
                .Where(l => l.Count > 2).OrderByDescending(l => Math.Abs(PlanGeometry.SignedArea(l))).ToList();
            if (drawn == null || drawn.Count == 0)
            {
                ReadBack.Compare(c); // by its faces
                return;
            }

            var check = c.Design!;
            var loops = c.Place.Loops!.Select(l => (IReadOnlyList<double[]>)l.Select(Flat).ToList()).ToList();
            var known = check.Differs.Count;
            ReadBack.CompareExtents(check, loops[0], PlanGeometry.Extents(drawn[0]));
            check.Area("area", PlanGeometry.Area(loops), PlanGeometry.Area(drawn.Select(l => (IReadOnlyList<double[]>)l).ToList()), PlanGeometry.Perimeter(loops));
            if (check.Differs.Count == known)
            {
                var corners = drawn.SelectMany(l => l).ToList();
                foreach (var (corner, near) in loops.SelectMany(l => l).Select(p => (p, corners.OrderBy(q => Apart(p, q)).First())).Where(p => Apart(p.p, p.Item2) > check.Places).Take(MaxCorners))
                {
                    check.Point("corner", corner, near);
                }
            }

            if (c.Place.Z is { } z && !c.SetMovesIt)
            {
                var ceiling = c.Kind == "ceiling";
                var box = slab.get_BoundingBox(null);
                check.Length(
                    ceiling ? "underside (z)" : "top (z)",
                    z,
                    ReadBack.Above(slab, slab.LevelId, ceiling ? BuiltInParameter.CEILING_HEIGHTABOVELEVEL_PARAM : BuiltInParameter.FLOOR_HEIGHTABOVELEVEL_PARAM) ?? (ceiling ? box?.Min.Z : box?.Max.Z));
            }

            ReadBack.LevelOf(c, check, slab);
        }

        // ---- runs ----

        private void Run(ReadBack.Case c, DesignItem item, DesignPart part, List<MEPCurve> runs)
        {
            var (check, route) = (c.Design!, c.Place.Route!);
            var pieces = runs.Select(MepReadBack.Piece).ToList();
            var heights = !c.SetMovesIt;
            MepCompare.Segment(route, part.Segment, pieces, MepJoiner.Tolerance(c.Item), heights, MepElements.Units(c.Item), _ => check);

            P3 At(Vec v) => new P3(v.X, v.Y, heights ? v.Z : 0);
            var (from, to) = (At(route.Corners[part.Segment]), At(route.Corners[part.Segment + 1]));
            if ((to - from).Length > DesignMatcher.Millimeter)
            {
                var parts = runs.SelectMany(MepElements.JoinedTo).Distinct().Select(Doc.GetElement).OfType<FamilyInstance>().Select(f => f.get_BoundingBox(null)).Where(b => b != null).Select(b => b.Min.DistanceTo(b.Max));
                var fitting = parts.Concat(new[] { (2.5 * pieces.Max(p => Math.Max(p.Size.Width, p.Size.Height))) + (100 * DesignMatcher.Millimeter) }).Max();
                DesignLine.Uncovered(check, from, to, pieces.Select(p => (At(p.Start), At(p.End), p.StartJoined, p.EndJoined)), fitting);
            }

            if (!heights)
            {
                item.Gaps.Add("its height was not compared", "slope");
            }

            foreach (var run in runs)
            {
                MepReadBack.System(c, run);
                ReadBack.LevelOf(c, check, run);
            }

            if (part.Segment == 0)
            {
                Connections(c, item.Parts.Where(p => !_match.IsWrongKind(p)).SelectMany(_match.Of).Select(t => t.Id));
            }
        }

        /// <summary>The item names what it is joined to: that must be within reach through fittings.</summary>
        private void Connections(ReadBack.Case c, IEnumerable<long> own)
        {
            var named = c.Item.Has("element") ? new ToolArgs(new WireObject { { "element", c.Item.Key("element") } }).IdList("element").Select(id => ("element " + id, new List<long> { id })) : Enumerable.Empty<(string, List<long>)>();
            var items = c.Item.Has("element_items") ? c.Item.IdList("element_items").Select(i => ("items[" + i + "]", _reader.Answers.TryGetValue(i, out var ids) ? ids : new List<long>())) : Enumerable.Empty<(string, List<long>)>();
            var asked = named.Concat(items).ToList();
            if (asked.Count == 0)
            {
                return;
            }

            var seen = new HashSet<ElementId>(own.Select(Ids.Make));
            var edge = seen.ToList();
            for (var hop = 0; hop < MaxHops && edge.Count > 0; hop++)
            {
                edge = edge.SelectMany(id => MepElements.JoinedTo(Doc.GetElement(id))).Where(seen.Add).Where(id => MepElements.IsFitting(Doc.GetElement(id))).ToList(); // another run or a machine is an end
            }

            foreach (var (name, ids) in asked)
            {
                c.Design!.Text("connection with " + name, "connected", ids.Any(i => seen.Contains(Ids.Make(i))) ? "connected" : "not connected");
            }
        }

        private void InlinePart(ReadBack.Case c, FamilyInstance part)
        {
            var ends = MepElements.Ends(part);
            var line = ends.Count == 0 ? null : MepInline.Pair(CreateMepKinds.PartEnds(part, ends[0].Domain));
            var middle = line == null ? (part.Location as LocationPoint)?.Point : MepElements.P((line.Value.First.At + line.Value.Second.At) * 0.5);
            c.Design!.Point("point", Full(c.Place.Points![0]), middle == null ? null : Full(middle), c.MovedAlong(XYZ.BasisZ));
            if (c.Item.Has("element") || c.Item.Has("element_items"))
            {
                Connections(c, new[] { Ids.Of(part.Id) });
            }
        }

        private List<DesignVerdict> Insulation(DesignItem item)
        {
            var asked = item.Asked;
            var runs = asked.IdList("element");
            var (check, found, bare) = (New(), new List<long>(), 0);
            foreach (var id in runs)
            {
                var around = InsulationLiningBase.GetInsulationIds(Doc, Ids.Make(id)).Select(Doc.GetElement).OfType<InsulationLiningBase>().ToList();
                bare += around.Count == 0 ? 1 : 0;
                foreach (var insulation in around)
                {
                    found.Add(Ids.Of(insulation.Id));
                    if (asked.Length("thickness") is { } thickness)
                    {
                        check.Length("thickness", thickness, insulation.Thickness);
                    }

                    if (item.Raw["type"] != null)
                    {
                        Type(check, item, insulation);
                    }
                }
            }

            if (found.Count == 0)
            {
                return new List<DesignVerdict> { new DesignVerdict(DesignReport.Missing) { Because = runs.Count == 0 ? "what it goes around is not in the model" : "nothing around " + string.Join(", ", runs.Take(5)) } };
            }

            check.Quantity("runs with insulation", runs.Count, runs.Count - bare, 0, null);
            return new List<DesignVerdict> { DesignVerdict.Of(check, 0, found) };
        }

        // ---- families and rooms ----

        private void Family(ReadBack.Case c, DesignItem item, Element e)
        {
            var check = c.Design!;
            if (!(e is FamilyInstance f))
            {
                return;
            }

            if (OpeningSizer.NotSeen(c.Item, f) is { } unsaid)
            {
                item.Gaps.Add(unsaid, "sizes");
            }

            if (c.Item.Has(DoorSwing.OpensTo) || c.Item.Has(DoorSwing.HingeAt))
            {
                if ((Doc.GetElement(f.LevelId) as Level ?? c.Place.Level) is { } level)
                {
                    var leaf = DoorLeaf.Look(c.Item, f, level, f.Host as Wall, PlansOf, _swings, _swingPlans.Look);
                    c.Item.Door = leaf.CanCompare ? leaf : null;
                    leaf.Tell(item.Gaps);
                }
                else
                {
                    item.Gaps.Add("it has no level, so there is no plan to see it in", DoorSwing.OpensTo, DoorSwing.HingeAt);
                }
            }

            if (DesignThings.CurtainOf(f)?.Location is LocationCurve { Curve: { } line })
            {
                var (asked, got) = (c.Place.Points![0], DesignThings.PlaceOf(f));
                OpeningSizer.Compare(c, f);
                check.Point("place along the wall", Flat(line.Project(CreateModelKinds.At(asked, line.GetEndPoint(0).Z))?.XYZPoint ?? asked), got == null ? null : Flat(got));
                if (c.SetMovesIt)
                {
                    item.Gaps.Add("a panel of a curtain wall has no level of its own, and its height was not compared", "level");
                }
                else
                {
                    check.Length("sill (z)", asked.Z, got?.Z);
                }

                var wallId = Ids.Of(DesignThings.CurtainOf(f)!.Id);
                if (!c.Item.IdList("element").Contains(wallId))
                {
                    item.Gaps.Add("it is a panel of the curtain wall " + wallId + ", which is not what was named", "element", "element_items");
                }

                c.Item.Door?.Compare(check);
                return;
            }

            ReadBack.Compare(c);
            if (f.Symbol.Family.FamilyPlacementType == FamilyPlacementType.OneLevelBasedHosted && f.Host is Wall { Location: LocationCurve { Curve: Line axis } } wall)
            {
                var off = c.Place.Points![0] - axis.Origin;
                var beside = Math.Abs((off.X * axis.Direction.Y) - (off.Y * axis.Direction.X));
                if (beside > (wall.WallType.Kind == WallKind.Basic ? wall.Width : 1) + check.Places)
                {
                    check.Length("distance from its wall", 0, beside); // it stands in the next wall
                }
            }
        }

        /// <summary>
        /// The plans of a level, to see how its doors open. One can hide what another shows (a category, the cut height,
        /// the crop), so there are several, floor plans first.
        /// </summary>
        private IReadOnlyList<ViewPlan> PlansOf(ElementId level)
        {
            if (!_plans.TryGetValue(level, out var plans))
            {
                _plans[level] = plans = new FilteredElementCollector(Doc).OfClass(typeof(ViewPlan)).Cast<ViewPlan>().Where(v => !v.IsTemplate && v.GenLevel?.Id == level)
                    .OrderBy(v => v.ViewType == ViewType.FloorPlan ? 0 : 1).ThenBy(v => Ids.Of(v.Id)).Take(MaxPlans).ToList();
            }

            return plans;
        }

        private static void ARoom(ReadBack.Case c, SpatialElement space)
        {
            ReadBack.Compare(c);
            var check = c.Design!;
            if (c.Item.Has("top_level"))
            {
                var top = space is Room room ? room.UpperLimit : (space as Autodesk.Revit.DB.Mechanical.Space)?.UpperLimit;
                check.Text("top_level", Find.Level(c.Doc, c.Item.Key("top_level")).Name, top?.Name);
            }

            var asked = Flat(c.Place.Points![0]);
            if (DesignThings.Outline(space) is { } outline && !PlanGeometry.Contains(outline, asked) && space.Location is LocationPoint at)
            {
                check.Point("point", asked, Flat(at.Point));
                check.Because("the asked point lies outside this room");
            }
        }

        // ---- types and values ----

        /// <summary>A material, a type or a family: it has no place, only its name.</summary>
        private DesignVerdict Resource(DesignItem item)
        {
            var name = WireValues.AsString(item.Raw["name"]) ?? (item.Kind == "family" ? Path.GetFileNameWithoutExtension(WireValues.AsString(item.Raw["path"]) ?? string.Empty) : string.Empty);
            var e = Named(item, name);
            if (e == null)
            {
                return new DesignVerdict(DesignReport.Missing) { Because = "the model has no " + item.Kind.Replace('_', ' ') + " '" + name + "'" };
            }

            var check = New();
            check.Text("name", name, name);
            if (LayerWords.AreGiven(item.Raw["layers"]) && e is HostObjAttributes layered)
            {
                Layers(check, item, layered);
            }

            if (e is ElementType type)
            {
                DesignDetails.CopyOf(check, item, type, _reader.Unit ?? LengthUnit.Millimeters);
            }

            if (e is Material material)
            {
                ReadBack.Compare(new ReadBack.Case(Doc, new CreateTools.Made(item.Index, item.Kind, new List<ElementId> { e.Id }, item.Asked), NoItems, NothingMade) { Design = check });
                if (WireValues.AsDouble(item.Raw["transparency"]) is { } transparency)
                {
                    check.Quantity("transparency", transparency, material.Transparency, 0, "%");
                }
            }

            Values(check, item, e);
            return DesignVerdict.Of(check, 0, new[] { Ids.Of(e.Id) });
        }

        private Element? Named(DesignItem item, string name)
        {
            bool IsNamed(Element e) => e is ElementType type ? DesignNames.Answers(name, type.FamilyName, type.Name, Ids.Of(type.Id)) && !DesignNames.Same(name, type.FamilyName) || DesignNames.Same(name, type.Name) : DesignNames.Same(name, Describe.SafeName(e));
            IEnumerable<Element> all;
            switch (item.Kind)
            {
                case "material":
                    all = new FilteredElementCollector(Doc).OfClass(typeof(Material));
                    break;
                case "family":
                    all = new FilteredElementCollector(Doc).OfClass(typeof(Family));
                    break;
                case "family_type":
                    // What it was copied from can be renamed or gone: then every type that can be a copy counts.
                    var source = WireValues.AsString(item.Raw["type"]);
                    all = item.Type != null
                        ? Find.Types(Doc).Where(t => t.GetType() == item.Type.GetType()).OrderBy(t => t.FamilyName == item.Type.FamilyName ? 0 : 1)
                        : Find.Types(Doc).Where(t => IsNamed(t) && t.CanBeCopied)
                            .OrderBy(t => DesignNames.CopyRank(source, t.FamilyName, t is FamilySymbol, t is Autodesk.Revit.DB.Architecture.RailingType))
                            .ThenBy(t => item.Raw["set"] is WireObject set && set.Keys.Any(k => ParameterOf(t, k) == null) ? 1 : 0);
                    break;
                case "layered_type":
                    all = CreateResourceKinds.LayeredClasses.SelectMany(t => Find.Types(Doc, typeClass: t)).OrderBy(t => item.Type == null || t.GetType() == item.Type.GetType() ? 0 : 1);
                    break;
                case "mep_type":
                    all = Find.Types(Doc, typeClass: typeof(MEPCurveType)).OrderBy(t => item.Type == null || t.GetType() == item.Type.GetType() ? 0 : 1);
                    break;
                default:
                    throw new BridgeToolException(GatewayErrorCodes.ValidationFailed, "the check design does not know this kind yet: look with model_query_elements");
            }

            return all.FirstOrDefault(IsNamed);
        }

        private void Layers(Comparison check, DesignItem item, HostObjAttributes type)
        {
            var asked = (item.Raw["layers"] as List<object?> ?? new List<object?> { item.Raw["layers"] }).OfType<WireObject>().ToList();
            var layers = type.GetCompoundStructure()?.GetLayers();
            if (!check.Quantity("layers", asked.Count, layers?.Count, 0, null))
            {
                return;
            }

            for (var i = 0; i < asked.Count; i++)
            {
                if (WireValues.AsDouble(asked[i]["thickness"]) is { } thickness)
                {
                    var feet = thickness == 0 ? 0 : (_reader.Unit ?? throw LengthUnit.Missing("the thickness of 'layers'")).ToFeet(thickness);
                    check.Length("layers[" + i + "] thickness", feet, layers![i].Width);
                }

                if (WireValues.AsString(asked[i]["function"]) is { } function)
                {
                    check.Text("layers[" + i + "] function", function, CreateResourceKinds.IsFunction(function, layers![i].Function) ? function : layers[i].Function.ToString().ToLowerInvariant());
                }

                if (asked[i]["material"] is { } material)
                {
                    var got = Doc.GetElement(layers![i].MaterialId);
                    var text = WireValues.AsString(material);
                    check.Text("layers[" + i + "] material", text, got != null && text == WireValues.AsString(Ids.Of(got.Id)) ? text : got?.Name);
                }
            }
        }

        /// <summary>The type by its name. When it is another one that the model has too, also how the sizes of the two differ.</summary>
        private void Type(Comparison check, DesignItem item, Element e)
        {
            if (item.Raw["type"] == null || item.Kind is "solid" || !(Doc.GetElement(e.GetTypeId()) is ElementType type))
            {
                return;
            }

            var text = WireValues.AsString(item.Raw["type"]);
            if (item.Kind == "family_instance" && item.Raw["sizes"] != null)
            {
                // The size decides which type of the family it is, also one made for it, and is compared itself.
                var family = item.Type?.FamilyName ?? text;
                check.Text("family", family, DesignNames.Answers(text, type.FamilyName, type.Name, Ids.Of(type.Id)) ? family : type.FamilyName);
                return;
            }

            if (item.Type?.Id == type.Id || DesignNames.Answers(text, type.FamilyName, type.Name, Ids.Of(type.Id)))
            {
                check.Text("type", text, text);
                return;
            }

            check.Text("type", item.Type == null ? text : Find.TypeName(item.Type), Find.TypeName(type));
            if (item.Type == null)
            {
                check.Because(item.Kind == "insulation" ? null : "the model has no type of this name");
                return;
            }

            void Size(string what, double? asked, double? got)
            {
                if (asked != null && got != null)
                {
                    check.Length(what, asked.Value, got);
                }
            }

            Size("width", OpeningSizer.SizeOf(item.Type, isWidth: true), OpeningSizer.SizeOf(type, isWidth: true));
            Size("height", OpeningSizer.SizeOf(item.Type, isWidth: false), OpeningSizer.SizeOf(type, isWidth: false));
            Size("thickness", (item.Type as HostObjAttributes)?.GetCompoundStructure()?.GetWidth(), (type as HostObjAttributes)?.GetCompoundStructure()?.GetWidth());
        }

        private List<string?> SetNames(DesignItem item, Element e) =>
            item.Raw["set"] is WireObject set ? set.Keys.Select(k => (ParameterOf(e, k)?.Definition as InternalDefinition)?.BuiltInParameter.ToString()).ToList() : new List<string?>();

        /// <summary>A parameter of the element, else of its type: the width of a door is a value of its type.</summary>
        private Parameter? ParameterOf(Element e, string key) =>
            ParameterWriter.Lookup(e, key.Trim()) ?? (Doc.GetElement(e.GetTypeId()) is { } type ? ParameterWriter.Lookup(type, key.Trim()) : null);

        private void Values(Comparison check, DesignItem item, Element e)
        {
            if (!(item.Raw["set"] is WireObject set))
            {
                return;
            }

            var writer = Writer();
            foreach (var entry in set)
            {
                var (key, value, text) = (entry.Key, entry.Value, WireValues.AsString(entry.Value));
                var p = ParameterOf(e, key);
                if (p == null && ParameterWriter.Late(e, key) is { } late)
                {
                    item.Gaps.Add("'" + key + "' in 'set' was not compared: " + late);
                    continue;
                }

                if (p == null)
                {
                    var shown = ParameterWriter.Read(Doc, e, key); // name, type, pinned
                    check.Text(key, text, shown);
                    if (shown == null)
                    {
                        check.Because("neither the element nor its type has a parameter of this name");
                    }

                    continue;
                }

                if (ParameterReader.NoValue(p) is { } why)
                {
                    item.Gaps.AddSet(key, why);
                    continue;
                }

                if (p.StorageType == StorageType.Double && NumberOf(writer, p, value) is { } number)
                {
                    if (_reader.Unit != null && ParameterWriter.IsLength(p))
                    {
                        check.Length(key, number, p.AsDouble()); // in the units of the call, like every other length of the answer
                    }
                    else
                    {
                        AskedValue.CompareNumber(check, Doc, key, p, number);
                    }

                    continue;
                }

                var now = ParameterReader.Display(p);
                var named = p.StorageType == StorageType.ElementId ? Doc.GetElement(p.AsElementId()) : null;
                var same = DesignNames.SameValue(value, ParameterReader.IsYesNo(p), now, ParameterReader.RawValue(p), named == null ? null : Describe.SafeName(named), named is ElementType type ? Find.TypeName(type) : null);
                check.Text(key, same ? now : text, now);
            }
        }

        /// <summary>Reads what the caller means; it writes nothing here.</summary>
        private ParameterWriter Writer() => new ParameterWriter(Doc, _reader.Unit is { } unit ? unit.ToFeet : (Func<double, double>?)null);

        private static double? NumberOf(ParameterWriter writer, Parameter p, object? value)
        {
            try
            {
                return value == null ? null : writer.Number(p, value);
            }
            catch (BridgeToolException)
            {
                return null; // no number: compared as text
            }
        }

        /// <summary>A short piece at an elbow, which has the size of the other run there.</summary>
        private static bool IsStub(Element e) =>
            e is MEPCurve run && MepElements.IsRun(run) && MepElements.Nominal(run) is var size && MepElements.Axis(run).Length < (3 * Math.Max(size.Width, size.Height)) + (100 * DesignMatcher.Millimeter);

        private static double Apart(double[] a, double[] b) => Math.Sqrt(((a[0] - b[0]) * (a[0] - b[0])) + ((a[1] - b[1]) * (a[1] - b[1])));

        private static double[] Flat(XYZ p) => new[] { p.X, p.Y };

        private static double[] Full(XYZ p) => new[] { p.X, p.Y, p.Z == CreateModelKinds.NoZ ? double.NaN : p.Z };
    }
}
