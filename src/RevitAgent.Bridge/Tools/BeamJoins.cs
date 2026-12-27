namespace RevitAgent.Bridge.Tools
{
    using System;
    using System.Collections.Generic;
    using System.Linq;
    using Autodesk.Revit.DB;
    using Autodesk.Revit.DB.Structure;
    using RevitAgent.Bridge.Tools.Checks;
    using RevitAgent.Contracts.Bridge;
    using RevitAgent.Contracts.Bridge.Checks;
    using RevitException = Autodesk.Revit.Exceptions.ApplicationException;

    /// <summary>
    /// The ends of beams and braces. Revit joins an end that lies in a wall and draws the beam up to the far face, with or without moving its
    /// line, so the body is measured as well; 'join': false keeps Revit from joining. <see cref="BeamEnds"/> judges and explains.
    /// </summary>
    internal static class BeamJoins
    {
        /// <summary>An end may stand this far (feet) from its point and still be this beam: a join moves it to the middle of a wall.</summary>
        public const double Reach = 2;

        private const string Join = "join";
        private const double Level = 1; // feet above and below the end of a beam where a wall counts as being there

        private static readonly BuiltInCategory[] Holding = { BuiltInCategory.OST_StructuralColumns, BuiltInCategory.OST_Columns, BuiltInCategory.OST_StructuralFraming };

        /// <summary>Does what 'join' says to a new beam between two points.</summary>
        public static FamilyInstance Settle(CreateItem item, FamilyInstance beam, IReadOnlyList<XYZ> ends)
        {
            if (!item.Has(Join) || item.Flag(Join))
            {
                return beam;
            }

            try
            {
                StructuralFramingUtils.DisallowJoinAtEnd(beam, 0);
                StructuralFramingUtils.DisallowJoinAtEnd(beam, 1);
                item.Doc.Regenerate();
                if (beam.Location is LocationCurve line && (line.Curve.GetEndPoint(0).DistanceTo(ends[0]) > Comparison.LengthTolerance || line.Curve.GetEndPoint(1).DistanceTo(ends[1]) > Comparison.LengthTolerance))
                {
                    line.Curve = Line.CreateBound(ends[0], ends[1]); // Revit had joined it already
                }
            }
            catch (RevitException ex)
            {
                throw ToolArgs.Invalid("'join': false does not work for '" + Find.TypeName(beam.Symbol) + "', it is for structural framing: " + ModelEdit.Reason(ex));
            }

            item.Place.NoJoin = true;
            return beam;
        }

        public static void Compare(ReadBack.Case c, Comparison check, FamilyInstance beam)
        {
            var asked = c.Place.Points!;
            var ways = c.MovedAlong(XYZ.BasisZ);
            if (!((beam.Location as LocationCurve)?.Curve is { } line))
            {
                check.Point("start", Full(asked[0]), null);
                return;
            }

            if (c.Place.NoJoin)
            {
                var free = !StructuralFramingUtils.IsJoinAllowedAtEnd(beam, 0) && !StructuralFramingUtils.IsJoinAllowedAtEnd(beam, 1);
                check.Value(Join, free, false, !free);
            }

            var corners = HostSolids.Solids(beam).SelectMany(s => s.Edges.Cast<Edge>()).SelectMany(e => e.Tessellate()).Select(ModelSource.Of);
            var body = line is Line ? BeamEnds.Past(ModelSource.Of(asked[0]), ModelSource.Of(asked[1]), corners, out var slack) : NoBody(out slack);
            var isLevel = Math.Abs(asked[0].Z - asked[1].Z) < CreateModelKinds.Millimeter; // an offset in 'set' moves its body up then, and not along its line
            var isMeasured = (ways.Count == 0 || isLevel) && !c.Item.Values.Any(v => IsLength(v.Value.BuiltIn));
            var isCut = JoinGeometryUtils.GetJoinedElements(c.Doc, beam).Count > 0;
            var turned = line.GetEndPoint(1).DistanceTo(asked[0]) < line.GetEndPoint(0).DistanceTo(asked[0]) ? 1 : 0;
            for (var i = 0; i < 2; i++)
            {
                var (word, end) = (i == 0 ? "start" : "end", i ^ turned);
                var got = line.GetEndPoint(end);
                var past = isMeasured && body is { } b ? (i == 0 ? b.Start : b.End) : 0;
                var joined = JoinedAt(beam, end);
                var wall = joined.Count > 0 ? null : CreateModelKinds.WallsAt(c.Doc, asked[i], -Level, Level).Concat(CreateModelKinds.WallsAt(c.Doc, got, -Level, Level)).FirstOrDefault();
                var isSame = check.Point(word, Full(asked[i]), Full(got), ways);
                var outward = ModelSource.Of(asked[i]) - ModelSource.Of(asked[1 - i]);
                var isHeld = isCut || joined.Count > 0 || wall != null;
                var corner = past > check.Places + slack && !c.Place.NoJoin ? Corner(joined, asked[i], outward) : 0;
                var held = !isHeld && -past > check.Places + slack ? HeldAt(c.Doc, beam, asked[i], outward) : 0;
                if (isSame && BeamEnds.Body(check, word, past, slack, isHeld, corner, held))
                {
                    if (corner > 0)
                    {
                        c.Item.Notes.Add(BeamEnds.AtCorner(word, past, joined.Select(e => Name(c, e)), feet => CheckUnit.Of(c.Item.Unit!.Name)!.Text(feet)));
                    }

                    continue;
                }

                check.Because(BeamEnds.Why(
                    BeamEnds.Longer(ModelSource.Of(asked[i]), ModelSource.Of(asked[1 - i]), ModelSource.Of(got)),
                    past - slack,
                    joined.Select(e => Name(c, e)).ToList(),
                    wall == null ? null : Name(c, wall),
                    c.Place.NoJoin,
                    feet => CheckUnit.Of(c.Item.Unit!.Name)!.Text(feet)));
            }
        }

        private static (double Start, double End)? NoBody(out double slack)
        {
            slack = 0;
            return null;
        }

        /// <summary>A value in 'set' that makes the body longer or shorter on purpose.</summary>
        private static bool IsLength(string? parameter) =>
            parameter != null && new[] { "EXTENSION", "CUTBACK", "SETBACK" }.Any(w => parameter.IndexOf(w, StringComparison.Ordinal) >= 0);

        /// <summary>The width of the beams that this end meets in a corner; 0 when a wall, a column or a curved beam is among what it is joined to.</summary>
        private static double Corner(List<Element> joined, XYZ asked, P3 outward)
        {
            var others = joined.Where(e => e.Category != null && Ids.Of(e.Category.Id) == (long)BuiltInCategory.OST_StructuralFraming && WayOf(e) != null)
                .Select(e => (Line: ((LocationCurve)e.Location).Curve, Corners: Corners(e)))
                .Select(o => (ModelSource.Of(o.Line.GetEndPoint(0)), ModelSource.Of(o.Line.GetEndPoint(1)), (IReadOnlyCollection<P3>)o.Corners)).ToList();
            return others.Count == joined.Count ? BeamEnds.Corner(ModelSource.Of(asked), outward, others) : 0;
        }

        /// <summary>
        /// How far the beam may end before the point because of a column or a beam that stands there. Revit cuts a steel beam back at a flange or a
        /// web without naming the two as joined.
        /// </summary>
        private static double HeldAt(Document doc, FamilyInstance beam, XYZ asked, P3 outward)
        {
            var reach = new XYZ(CreateModelKinds.Millimeter, CreateModelKinds.Millimeter, Level);
            return new FilteredElementCollector(doc).OfClass(typeof(FamilyInstance)).WherePasses(new ElementMulticategoryFilter(Holding))
                .WherePasses(new BoundingBoxIntersectsFilter(new Outline(asked - reach, asked + reach)))
                .Where(e => e.Id != beam.Id && ModelSource.IsBuilt(e))
                .Select(e => WayOf(e) is { } way ? BeamEnds.HeldByBeam(ModelSource.Of(asked), outward, way, Corners(e))
                    : e.Location is LocationPoint ? BeamEnds.HeldByColumn(ModelSource.Of(asked), outward, Corners(e)) : 0)
                .DefaultIfEmpty(0).Max();
        }

        private static P3? WayOf(Element e) => e.Location is LocationCurve { Curve: Line line } ? ModelSource.Of(line.Direction) : (P3?)null;

        private static List<P3> Corners(Element e) => HostSolids.Solids(e).SelectMany(HostSolids.Corners).Select(ModelSource.Of).ToList();

        private static List<Element> JoinedAt(FamilyInstance beam, int end)
        {
            try
            {
                return ((LocationCurve)beam.Location).get_ElementsAtJoin(end).Cast<Element>().Where(e => e != null && e.Id != beam.Id).GroupBy(e => e.Id).Select(g => g.First()).ToList();
            }
            catch (RevitException)
            {
                return new List<Element>(); // Revit does not tell: the wall at this end is looked for
            }
        }

        private static string Name(ReadBack.Case c, Element e) => DesignKinds.Word(e.Category == null ? "element" : Ids.BuiltInCategoryName(e.Category.Id)) + " " + c.Names(new List<ElementId> { e.Id });

        private static double[] Full(XYZ p) => new[] { p.X, p.Y, p.Z };
    }
}
