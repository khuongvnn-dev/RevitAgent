namespace RevitAgent.Bridge.Tools.Checks
{
    using System;
    using System.Collections.Generic;
    using System.Linq;
    using Autodesk.Revit.DB;
    using Autodesk.Revit.DB.Architecture;
    using RevitAgent.Contracts.Bridge.Checks;
    using RevitException = Autodesk.Revit.Exceptions.ApplicationException;

    /// <summary>The elements of a model as the check of a design compares them: where they lie, how high, and what they are.</summary>
    internal static class DesignThings
    {
        /// <summary>
        /// Everything of the categories that the parts ask for or can be mistaken for. Stops when the time is over; an element that Revit cannot
        /// read is told to <paramref name="result"/>.
        /// </summary>
        public static List<DesignThing> Near(CheckRun run, IReadOnlyList<DesignPart> parts, CheckResult result)
        {
            var wanted = new HashSet<string>(parts.SelectMany(p => p.Categories));
            if (parts.Any(p => p.Categories.Count == 0))
            {
                wanted.UnionWith(DesignKinds.AnyFamily);
            }

            wanted.UnionWith(DesignKinds.Related(wanted));
            var categories = wanted.Select(c => Enum.TryParse(c, out BuiltInCategory known) && Enum.IsDefined(typeof(BuiltInCategory), known) ? known : BuiltInCategory.INVALID) // not every version has all of them
                .Where(c => c != BuiltInCategory.INVALID).ToList();
            var things = new List<DesignThing>();
            if (categories.Count == 0)
            {
                return things;
            }

            var scope = run.ScopeGiven ? new HashSet<long>(run.Elements.Select(e => Ids.Of(e.Id))) : null;
            var types = new Dictionary<ElementId, (string? Family, string? Type)>();
            foreach (var e in new FilteredElementCollector(run.Doc).WhereElementIsNotElementType().WherePasses(new ElementMulticategoryFilter(categories)))
            {
                if (result.StopIfOver(run.Clock))
                {
                    break;
                }

                if (!IsOne(e))
                {
                    continue;
                }

                result.Try<RevitException>("reading where it is", Ids.Of(e.Id), () =>
                {
                    if (Of(e, run.Sources[0]) is { } thing)
                    {
                        if (!types.TryGetValue(e.GetTypeId(), out var type))
                        {
                            var known = run.Doc.GetElement(e.GetTypeId()) as ElementType;
                            types[e.GetTypeId()] = type = (known?.FamilyName, known?.Name);
                        }

                        (thing.Family, thing.Type, thing.TypeId) = (type.Family, type.Type, Ids.Of(e.GetTypeId()));
                        thing.InScope = scope == null || scope.Contains(thing.Id);
                        thing.Level = () => LevelReader.LevelOf(e)?.Name;
                        things.Add(thing);
                    }
                });
            }

            return things.OrderBy(t => t.Id).ToList();
        }

        /// <summary>Null for an element that has no place.</summary>
        public static DesignThing? Of(Element e, ModelSource source)
        {
            var category = e.Category == null ? string.Empty : Ids.BuiltInCategoryName(e.Category.Id) ?? e.Category.Name;
            var id = Ids.Of(e.Id);
            var box = e is DatumPlane ? null : source.BoxOf(e);
            switch (e)
            {
                case Level level:
                    var at = new P3(0, 0, level.ProjectElevation);
                    return new DesignThing(id, category, DesignForm.Point, at, at) { Name = level.Name };
                case Grid { Curve: Line line } grid:
                    return new DesignThing(id, category, DesignForm.Line, Flat(line.GetEndPoint(0)), Flat(line.GetEndPoint(1))) { Name = grid.Name };
                case SpatialElement space:
                    return Room(space, id, category, box);
                case Stairs stairs when Path(stairs) is { } path:
                    return With(new DesignThing(id, category, DesignForm.Line, ModelSource.Of(path.From), ModelSource.Of(path.To)), box, box?.Min.Z);
                case Wall wall when wall.Location is LocationCurve { Curve: Line axis }:
                    var foot = ReadBack.Above(wall, wall.LevelId, BuiltInParameter.WALL_BASE_OFFSET);
                    return With(new DesignThing(id, category, DesignForm.Line, ModelSource.Of(axis.GetEndPoint(0)), ModelSource.Of(axis.GetEndPoint(1))), box, foot);
                case Railing railing when PathOf(railing) is { Count: > 1 } path:
                    var straight = path.Count == 2;
                    var (first, last) = straight ? (path[0], path[1]) : (new P3(path.Min(p => p.X), path.Min(p => p.Y), 0), new P3(path.Max(p => p.X), path.Max(p => p.Y), 0));
                    var rail = With(new DesignThing(id, category, straight ? DesignForm.Line : DesignForm.Area, first, last), box, railing.HasHost ? box?.Min.Z : HeightOf(railing) ?? box?.Min.Z);
                    rail.Path = path;
                    return rail;
                case CurveElement { GeometryCurve: Line drawn }:
                    return new DesignThing(id, category, DesignForm.Line, ModelSource.Of(drawn.GetEndPoint(0)), ModelSource.Of(drawn.GetEndPoint(1)));
                case MEPCurve run when MepElements.IsRun(run):
                    var middle = MepElements.Axis(run);
                    return With(new DesignThing(id, category, DesignForm.Line, ModelSource.Of(middle.GetEndPoint(0)), ModelSource.Of(middle.GetEndPoint(1))), box, null);
                case FamilyInstance { Location: LocationCurve { Curve: Line beam } } member:
                    var baseOf = InstancePlace.Foot(member);
                    var along = With(new DesignThing(id, category, DesignForm.Line, ModelSource.Of(beam.GetEndPoint(0)), ModelSource.Of(beam.GetEndPoint(1))), box, baseOf);
                    along.Foot = baseOf == null ? (P3?)null : along.From.Z <= along.To.Z ? along.From : along.To; // a slanted column
                    return along;
                case FamilyInstance panel when CurtainOf(panel) != null && PlaceOf(panel) is { } place:
                    return With(new DesignThing(id, category, DesignForm.Point, ModelSource.Of(place), ModelSource.Of(place)), box, place.Z);
                case FamilyInstance { Location: LocationPoint point } standing:
                    var stands = InstancePlace.Of(standing, point.Point);
                    return With(new DesignThing(id, category, DesignForm.Point, ModelSource.Of(stands), ModelSource.Of(stands)), box, stands.Z);
                default:
                    return box == null ? null : Body(e, id, category, box.Value);
            }
        }

        /// <summary>The corners of a railing in plan, the first one again at the end when it is closed.</summary>
        public static List<P3> PathOf(Railing railing)
        {
            var curves = railing.GetPath().ToList();
            return curves.Take(1).Select(c => c.GetEndPoint(0)).Concat(curves.SelectMany(c => c is Line ? new[] { c.GetEndPoint(1) } : c.Tessellate().Skip(1))).Select(Flat).ToList();
        }

        /// <summary>The height from the internal origin at which a railing without a host stands.</summary>
        public static double? HeightOf(Railing railing) => ReadBack.Above(railing, LevelReader.LevelOf(railing)?.Id, BuiltInParameter.STAIRS_RAILING_HEIGHT_OFFSET);

        /// <summary>The curtain wall that a door is a panel of: such a door has no point of its own. Null for any other element.</summary>
        public static Wall? CurtainOf(Element? e) => e is FamilyInstance { Location: null, Host: Wall { WallType: { Kind: WallKind.Curtain } } wall } ? wall : null;

        /// <summary>Where a door stands that is a panel of a curtain wall: the middle of its box on the line of the wall, at the foot of the wall.</summary>
        public static XYZ? PlaceOf(FamilyInstance panel)
        {
            if (!(CurtainOf(panel) is { Location: LocationCurve { Curve: { } axis } } wall) || !(ModelSource.Own(panel.Document).BodyOf(panel) is { } box))
            {
                return null;
            }

            var middle = axis.Project(CreateModelKinds.At(new XYZ(box.Middle.X, box.Middle.Y, 0), axis.GetEndPoint(0).Z))?.XYZPoint;
            return middle == null ? null : CreateModelKinds.At(middle, ReadBack.Above(wall, wall.LevelId, BuiltInParameter.WALL_BASE_OFFSET) ?? box.Min.Z);
        }

        /// <summary>Not a part of another element, which its item does not ask for.</summary>
        private static bool IsOne(Element e) =>
            !e.ViewSpecific && ModelSource.IsBuilt(e) && !(e is FamilyInstance { SuperComponent: not null }) && !(e is Wall { IsStackedWallMember: true });

        private static DesignThing Body(Element e, long id, string category, Box box) => new DesignThing(id, category, DesignForm.Area, box.Min, box.Max)
        {
            Box = box,
            Solid = e is DirectShape,
            Low = e is Floor || !(e is DirectShape || e is HostObject || e is FamilyInstance || e is Stairs) ? box.Max.Z // the ground too: its surface counts
                : e is RoofBase ? ReadBack.Above(e, e.LevelId, BuiltInParameter.ROOF_LEVEL_OFFSET_PARAM) ?? box.Min.Z
                : IsGround(e) ? box.Max.Z : box.Min.Z,
            High = box.Max.Z,
        };

        private static bool IsGround(Element e) =>
#if REVIT2024_OR_GREATER
            e is Toposolid;
#else
            e is TopographySurface;
#endif

        private static DesignThing? Room(SpatialElement space, long id, string category, Box? box)
        {
            if (!(space.Location is LocationPoint { Point: { } at }))
            {
                return null; // in the schedule only
            }

            var thing = box == null
                ? new DesignThing(id, category, DesignForm.Point, ModelSource.Of(at), ModelSource.Of(at))
                : new DesignThing(id, category, DesignForm.Area, box.Value.Min, box.Value.Max) { Box = box.Value };
            thing.Name = space.Number;
            thing.Outline = () => Outline(space);
            return thing;
        }

        /// <summary>The outer boundary of a room in plan; null when nothing closes it.</summary>
        public static IReadOnlyList<double[]>? Outline(SpatialElement space)
        {
            var loops = space.GetBoundarySegments(new SpatialElementBoundaryOptions());
            var corners = loops?.Select(l => l.SelectMany(s => s.GetCurve() is Line line ? new[] { line.GetEndPoint(0) } : s.GetCurve().Tessellate().ToArray()).Select(p => new[] { p.X, p.Y }).ToList()).Where(l => l.Count > 2).ToList();
            return corners == null || corners.Count == 0 ? null : corners.OrderByDescending(l => Math.Abs(Contracts.Bridge.PlanGeometry.SignedArea(l))).First();
        }

        private static (XYZ From, XYZ To)? Path(Stairs stairs)
        {
            if (stairs.GetStairsRuns().Select(stairs.Document.GetElement).OfType<StairsRun>().FirstOrDefault() is { } run && run.GetStairsPath().ToList() is { Count: > 0 } path)
            {
                return (path[0].GetEndPoint(0), path[path.Count - 1].GetEndPoint(1));
            }

            return null;
        }

        private static DesignThing With(DesignThing thing, Box? box, double? low)
        {
            if (box is { } known)
            {
                (thing.Box, thing.High) = (known, known.Max.Z);
            }

            thing.Low = low ?? thing.Low;
            return thing;
        }

        private static P3 Flat(XYZ p) => new P3(p.X, p.Y, 0);
    }
}
