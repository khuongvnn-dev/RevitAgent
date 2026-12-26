namespace RevitAgent.Bridge.Tools
{
    using System;
    using System.Collections.Generic;
    using System.Linq;
    using Autodesk.Revit.DB;
    using RevitAgent.Contracts.Bridge;
    using RevitAgent.Contracts.Bridge.Checks;
    using RevitAgent.Contracts.Bridge.Wire;

    /// <summary>
    /// The kinds of model_create_elements that are drawn as an outline: floor, ceiling and ground. All lengths and points in here are
    /// feet from the internal origin.
    /// </summary>
    internal static class CreateSlabKinds
    {
        public static readonly Dictionary<string, Func<CreateItem, IEnumerable<Element>>> Handlers = new Dictionary<string, Func<CreateItem, IEnumerable<Element>>>
        {
            { "floor", MakeFloor },
            { "ceiling", MakeCeiling },
            { "ground", MakeGround },
        };

        private const double Millimeter = CreateModelKinds.Millimeter;
        private const double NoZ = CreateModelKinds.NoZ;
        private const double DefaultCeilingHeight = 2400 * Millimeter;

        private static IEnumerable<Element> MakeFloor(CreateItem item)
        {
            var (level, loops) = ReadLoops(item);
            var z = SameZ(item, loops);
            var type = CreateModelKinds.TypeOf<FloorType>(item, ElementTypeGroup.FloorType, t => !t.IsFoundationSlab);
            var floor = Floor.Create(item.Doc, PlanOutline.CurveLoops(loops, level.ProjectElevation), type.Id, level.Id);
            SetOffset(item, floor, BuiltInParameter.FLOOR_HEIGHTABOVELEVEL_PARAM, z - level.ProjectElevation);
            return new[] { floor };
        }

        private static IEnumerable<Element> MakeCeiling(CreateItem item)
        {
            var (level, loops) = ReadLoops(item);
            var z = SameZ(item, loops);
            if (!item.Has("elevation") && item.Points(3, defaultZ: NoZ)[0].Z == NoZ)
            {
                z = level.ProjectElevation + DefaultCeilingHeight;
                if (!CreateModelKinds.Sets(item, BuiltInParameter.CEILING_HEIGHTABOVELEVEL_PARAM))
                {
                    item.Notes.Add("elevation not given: the underside is " + CreateModelKinds.Num(item, DefaultCeilingHeight) + " above level '" + level.Name + "'.");
                }
            }

            var type = CreateModelKinds.TypeOf<CeilingType>(item, ElementTypeGroup.CeilingType);
            var ceiling = Ceiling.Create(item.Doc, PlanOutline.CurveLoops(loops, level.ProjectElevation), type.Id, level.Id);
            SetOffset(item, ceiling, BuiltInParameter.CEILING_HEIGHTABOVELEVEL_PARAM, z - level.ProjectElevation);
            return new[] { ceiling };
        }

#if REVIT2024_OR_GREATER
        private static IEnumerable<Element> MakeGround(CreateItem item)
        {
            var (level, loops) = ReadLoops(item);
            var corners = GroundCorners(loops);

            // No ElementTypeGroup exists for toposolids, so the project has no default to ask for: this takes the first toposolid type.
            var type = CreateModelKinds.TypeOf<ToposolidType>(item, ElementTypeGroup.FloorType);
            var ground = Toposolid.Create(item.Doc, PlanOutline.CurveLoops(loops, level.ProjectElevation), type.Id, level.Id);

            // The flat body lies at the lowest corner: a corner below it could cut through the thickness of the type.
            var low = corners.Min(p => p.Z);
            SetOffset(item, ground, BuiltInParameter.TOPOSOLID_HEIGHTABOVELEVEL_PARAM, low - level.ProjectElevation);
            if (corners.Any(p => p.Z - low > Millimeter))
            {
                RaiseCorners(item, ground, corners, low);
            }

            return new[] { ground };
        }

        /// <summary>The corners of outline and holes with their heights. On flat ground the points of a hole need no z.</summary>
        private static List<XYZ> GroundCorners(List<List<XYZ>> loops)
        {
            var z = loops[0][0].Z;
            var corners = loops.SelectMany(l => l).ToList();
            if (corners.Any(p => p.Z == NoZ) && loops[0].Any(p => Math.Abs(p.Z - z) > Millimeter))
            {
                throw ToolArgs.Invalid("This ground slopes: give the points of 'holes' a z too, the height of the ground at the edge of the hole.");
            }

            return corners.Select(p => p.Z == NoZ ? CreateModelKinds.At(p, z) : p).ToList();
        }

        /// <summary>Lifts each corner of the flat ground from <paramref name="low"/> to its own height, then reads the heights back.</summary>
        private static void RaiseCorners(CreateItem item, Toposolid ground, List<XYZ> corners, double low)
        {
            item.Doc.Regenerate();
            var editor = ground.GetSlabShapeEditor();
            editor.Enable();
            item.Doc.Regenerate();
            foreach (var p in corners)
            {
                if (VertexAt(editor, p) is { } vertex)
                {
                    editor.ModifySubElement(vertex, p.Z - low);
                }
            }

            item.Doc.Regenerate();
            var wrong = corners.Select(p => (Asked: p, Real: VertexAt(editor, p)?.Position)).Where(c => c.Real == null || Math.Abs(c.Real.Z - c.Asked.Z) > Millimeter).ToList();
            if (wrong.Count > 0)
            {
                var (asked, real) = wrong[0];
                item.Notes.Add(wrong.Count + " of " + corners.Count + " corners of the ground do not have the asked height. The first is " + CreateModelKinds.Text(item, asked) + ": "
                    + (real == null ? "Revit made no corner there." : "it is at z = " + CreateModelKinds.Num(item, real.Z) + "."));
            }
        }

        private static SlabShapeVertex? VertexAt(SlabShapeEditor editor, XYZ p) =>
            editor.SlabShapeVertices.Cast<SlabShapeVertex>().FirstOrDefault(v => PlanOutline.Distance(v.Position, p) < Millimeter);
#else
        private static IEnumerable<Element> MakeGround(CreateItem item)
        {
            var (_, loops) = ReadLoops(item);
            var version = "Revit " + item.Doc.Application.VersionNumber;
            if (loops.Count > 1)
            {
                throw ToolArgs.Invalid(version + " makes the ground as a topography surface, which cannot have holes (Revit 2024 and later can). Leave out 'holes'.");
            }

            var outline = loops[0];
            var ground = Autodesk.Revit.DB.Architecture.TopographySurface.Create(item.Doc, outline);
            item.Notes.Add(version + " makes the ground as a topography surface: it has no type, no thickness and no level.");
            if (PlanOutline.HasInwardCorner(outline))
            {
                item.Notes.Add("the outline has an inward corner; a topography surface spans all its points and fills such a corner.");
            }

            return new[] { ground };
        }
#endif

        /// <summary>
        /// The item's level and its checked loops: first the outline, with the real z of its points, then the holes, whose points keep
        /// <see cref="CreateModelKinds.NoZ"/> when they were given without z.
        /// </summary>
        /// <param name="notches">A hole that touches the outline of a flat slab is cut out of it, for the check of a design: the slab may be right. It is an error for a new one.</param>
        internal static (Level Level, List<List<XYZ>> Loops) ReadLoops(CreateItem item, bool notches = false)
        {
            var loops = new List<List<XYZ>> { PlanOutline.Open(item.Points(3, defaultZ: NoZ)) };
            loops.AddRange(Holes(item));
            var cut = notches ? PlanOutline.Notches(loops) : new List<int>();
            PlanOutline.Check(loops, item.Unit!, cut);
            var (level, points) = CreateModelKinds.Place(item, 3);
            loops[0] = PlanOutline.Open(points);
            if (cut.Count > 0)
            {
                _ = SameZ(item, loops);
                loops = PlanOutline.WithoutNotches(loops, cut);
            }

            item.Place.Loops = loops;
            return (level, loops);
        }

        private static IEnumerable<List<XYZ>> Holes(CreateItem item)
        {
            var value = item.Key("holes");
            if (value == null)
            {
                return Enumerable.Empty<List<XYZ>>();
            }

            var holes = value as List<object?> ?? throw ToolArgs.Invalid("'holes' must be a list of outlines: [[[x, y], [x, y], [x, y]], ...].");
            if (holes.Count > 0 && IsPoint(holes[0]))
            {
                holes = new List<object?> { holes }; // one hole, written without the outer brackets
            }

            return holes.Select((hole, i) => PlanOutline.Open(Points.List(hole, item.Unit!, PlanOutline.Name(i + 1), NoZ)));
        }

        private static bool IsPoint(object? value) =>
            value is WireObject || (value is List<object?> list && list.Count > 0 && !(list[0] is List<object?> || list[0] is WireObject));

        /// <summary>The one height of a floor or ceiling.</summary>
        internal static double SameZ(CreateItem item, List<List<XYZ>> loops)
        {
            var z = loops[0][0].Z;
            return loops.SelectMany(l => l).All(p => p.Z == NoZ || Math.Abs(p.Z - z) < Millimeter)
                ? z
                : throw ToolArgs.Invalid("A " + item.ReqStr("kind") + " is flat: give all 'points' and 'holes' the same z, or none.");
        }

        private static void SetOffset(CreateItem item, Element slab, BuiltInParameter name, double offset)
        {
            item.Place.Z = item.Place.Level!.ProjectElevation + offset;
            if (!CreateModelKinds.TrySet(slab, name, offset))
            {
                item.Notes.Add("Revit did not let the height above the level be set to " + CreateModelKinds.Num(item, offset) + "; check the height of this " + item.ReqStr("kind") + ".");
            }
        }
    }

    /// <summary>
    /// Closed outlines in plan, given as their corners in order. Only x and y count here. In a list of loops the first is the outline
    /// and the others are holes in it.
    /// </summary>
    internal static class PlanOutline
    {
        private const double MinEdge = 1 / 120.0; // as for walls and pipes
        private const double Touch = 0.0006; // just above the distance (Application.VertexTolerance) within which Revit takes two points for one

        /// <summary>The name of a loop in the arguments of the caller.</summary>
        internal static string Name(int loop) => loop == 0 ? "points" : "holes[" + (loop - 1) + "]";

        /// <summary>The corners without a last one that repeats the first.</summary>
        internal static List<XYZ> Open(List<XYZ> corners) =>
            corners.Count > 1 && corners[0].DistanceTo(corners[corners.Count - 1]) < Touch ? corners.Take(corners.Count - 1).ToList() : corners;

        /// <summary>Refuses loops from which Revit cannot make a slab, and names the point or edge to correct.</summary>
        /// <param name="notches">The holes that may touch the outline.</param>
        internal static void Check(List<List<XYZ>> loops, LengthUnit unit, ICollection<int>? notches = null)
        {
            for (var i = 0; i < loops.Count; i++)
            {
                CheckLoop(loops, i, unit);
                for (var j = notches?.Contains(i) == true ? 1 : 0; j < i; j++)
                {
                    CheckApart(loops, j, i, unit);
                }
            }
        }

        /// <summary>The numbers of the holes that lie in the outline and touch it.</summary>
        internal static List<int> Notches(List<List<XYZ>> loops) =>
            Enumerable.Range(1, loops.Count - 1).Where(i => Meeting(loops[0], loops[i]) != null && PlanNotch.Cut(InPlan(loops[0]), InPlan(loops[i])) != null).ToList();

        /// <summary>The outline without these holes, then the other holes.</summary>
        internal static List<List<XYZ>> WithoutNotches(List<List<XYZ>> loops, ICollection<int> notches)
        {
            var (z, outline, holes) = (loops[0][0].Z, InPlan(loops[0]), loops.Where((_, i) => i > 0 && !notches.Contains(i)).ToList());
            foreach (var i in notches)
            {
                var left = PlanNotch.Cut(outline, InPlan(loops[i])) ?? new List<List<double[]>>();
                if (left.Count(l => PlanGeometry.SignedArea(l) > 0) != 1)
                {
                    throw ToolArgs.Invalid("'" + Name(i) + "' cuts the outline 'points' in pieces or leaves nothing of it: pass one item for each piece.");
                }

                outline = left[0];
                holes.AddRange(left.Skip(1).Select(l => l.Select(p => new XYZ(p[0], p[1], z)).ToList()));
            }

            return new[] { outline.Select(p => new XYZ(p[0], p[1], z)).ToList() }.Concat(holes).ToList();
        }

        private static List<double[]> InPlan(List<XYZ> loop) => loop.Select(p => new[] { p.X, p.Y }).ToList();

        /// <summary>The loops as horizontal curves at <paramref name="z"/>: the outline counter-clockwise seen from above, the holes clockwise.</summary>
        internal static List<CurveLoop> CurveLoops(List<List<XYZ>> loops, double z) => loops.Select((l, i) => CurveLoopOf(Turned(l, i == 0), z)).ToList();

        internal static CurveLoop CurveLoopOf(List<XYZ> loop, double z)
        {
            var corners = loop.Select(p => new XYZ(p.X, p.Y, z)).ToList();
            return CurveLoop.Create(corners.Select((p, i) => (Curve)Line.CreateBound(p, After(corners, i))).ToList());
        }

        /// <summary>The loop in the asked direction. Reversing it changes the numbers of its edges.</summary>
        internal static List<XYZ> Turned(List<XYZ> loop, bool counterClockwise) => Area(loop) > 0 == counterClockwise ? loop : Enumerable.Reverse(loop).ToList();

        /// <summary>The area in square feet, negative for a clockwise loop.</summary>
        internal static double Area(List<XYZ> loop) => loop.Select((p, i) => Side(loop[0], p, After(loop, i))).Sum() / 2;

        internal static bool HasInwardCorner(List<XYZ> loop)
        {
            var turn = Math.Sign(Area(loop));
            return loop.Where((p, i) => Side(Before(loop, i), p, After(loop, i)) * turn < -Touch).Any();
        }

        internal static bool Contains(List<XYZ> loop, XYZ p)
        {
            var inside = false;
            for (var i = 0; i < loop.Count; i++)
            {
                var (a, b) = (loop[i], After(loop, i));
                if (a.Y > p.Y != b.Y > p.Y && p.X < a.X + ((b.X - a.X) * (p.Y - a.Y) / (b.Y - a.Y)))
                {
                    inside = !inside;
                }
            }

            return inside;
        }

        internal static double Distance(XYZ a, XYZ b) => Math.Sqrt(((a.X - b.X) * (a.X - b.X)) + ((a.Y - b.Y) * (a.Y - b.Y)));

        private static void CheckLoop(List<List<XYZ>> loops, int loop, LengthUnit unit)
        {
            var corners = loops[loop];
            if (corners.Count < 3)
            {
                throw ToolArgs.Invalid("'" + Name(loop) + "' needs at least 3 different points; got " + corners.Count + ".");
            }

            for (var i = 0; i < corners.Count; i++)
            {
                if (Distance(corners[i], After(corners, i)) < MinEdge)
                {
                    throw ToolArgs.Invalid(Show(loops, loop, i, unit) + " and " + Show(loops, loop, i + 1, unit)
                        + " have the same x and y or are closer than 2.6 mm, the shortest edge accepted: leave one of them out.");
                }
            }

            for (var i = 0; i < corners.Count; i++)
            {
                if (Gap(After(corners, i), Before(corners, i), corners[i]) < Touch || Gap(Before(corners, i), corners[i], After(corners, i)) < Touch)
                {
                    throw ToolArgs.Invalid("The outline runs back over itself at " + Show(loops, loop, i, unit) + ": correct or leave out this point.");
                }
            }

            if (Meeting(corners, corners) is { } edges)
            {
                throw ToolArgs.Invalid("'" + Name(loop) + "' crosses or touches itself: " + ShowEdge(loops, loop, edges.A, unit) + " meets "
                    + ShowEdge(loops, loop, edges.B, unit) + ". List the corners in order around the outline.");
            }
        }

        private static void CheckApart(List<List<XYZ>> loops, int first, int second, LengthUnit unit)
        {
            var (a, b) = (loops[first], loops[second]);
            if (Meeting(a, b) is { } edges)
            {
                throw ToolArgs.Invalid("'" + Name(second) + "' crosses or touches '" + Name(first) + "': " + ShowEdge(loops, second, edges.B, unit) + " meets "
                    + ShowEdge(loops, first, edges.A, unit) + ". A hole must lie inside the outline and clear of other holes; a notch in the edge belongs into 'points'.");
            }

            // No edges meet, so one corner stands for the whole loop.
            if (first == 0 && !Contains(a, b[0]))
            {
                throw ToolArgs.Invalid(Show(loops, second, 0, unit) + " is outside the outline 'points'. A hole must lie inside it; a notch in the edge belongs into 'points'.");
            }

            if (first > 0 && (Contains(a, b[0]) || Contains(b, a[0])))
            {
                throw ToolArgs.Invalid("'" + Name(first) + "' and '" + Name(second) + "' lie one inside the other: pass only the larger one.");
            }
        }

        /// <summary>
        /// The first edge of each loop that cross or touch each other, or null. An edge has the number of its first corner. Within one loop
        /// (the same list twice) neighbouring edges do not count.
        /// </summary>
        private static (int A, int B)? Meeting(List<XYZ> a, List<XYZ> b)
        {
            var same = ReferenceEquals(a, b);
            for (var i = 0; i < a.Count; i++)
            {
                for (var j = same ? i + 2 : 0; j < b.Count; j++)
                {
                    if (!(same && i == 0 && j == b.Count - 1) && Meet(a[i], After(a, i), b[j], After(b, j)))
                    {
                        return (i, j);
                    }
                }
            }

            return null;
        }

        private static bool Meet(XYZ a, XYZ b, XYZ c, XYZ d) =>
            (Side(a, b, c) * Side(a, b, d) < 0 && Side(c, d, a) * Side(c, d, b) < 0)
            || Gap(a, c, d) < Touch || Gap(b, c, d) < Touch || Gap(c, a, b) < Touch || Gap(d, a, b) < Touch;

        /// <summary>Twice the area of the triangle: positive when <paramref name="p"/> is to the left of the line from a to b.</summary>
        private static double Side(XYZ a, XYZ b, XYZ p) => ((b.X - a.X) * (p.Y - a.Y)) - ((b.Y - a.Y) * (p.X - a.X));

        /// <summary>The distance from <paramref name="p"/> to the edge from a to b.</summary>
        private static double Gap(XYZ p, XYZ a, XYZ b)
        {
            var (x, y) = (b.X - a.X, b.Y - a.Y);
            var t = Math.Max(0, Math.Min(1, (((p.X - a.X) * x) + ((p.Y - a.Y) * y)) / ((x * x) + (y * y))));
            return Distance(p, new XYZ(a.X + (t * x), a.Y + (t * y), 0));
        }

        private static XYZ After(List<XYZ> loop, int i) => loop[(i + 1) % loop.Count];

        private static XYZ Before(List<XYZ> loop, int i) => loop[(i + loop.Count - 1) % loop.Count];

        /// <summary>A corner as the caller wrote it, for example: points[2] = [5000, 0].</summary>
        private static string Show(List<List<XYZ>> loops, int loop, int corner, LengthUnit unit)
        {
            var i = corner % loops[loop].Count;
            return Name(loop) + "[" + i + "] = [" + string.Join(", ", Points.Wire(loops[loop][i], unit).Take(2).Select(WireValues.AsString)) + "]";
        }

        private static string ShowEdge(List<List<XYZ>> loops, int loop, int edge, LengthUnit unit) =>
            "the edge " + Show(loops, loop, edge, unit) + " to " + Show(loops, loop, edge + 1, unit);
    }
}
