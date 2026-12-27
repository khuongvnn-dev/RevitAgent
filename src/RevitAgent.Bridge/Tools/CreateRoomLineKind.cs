namespace RevitAgent.Bridge.Tools
{
    using System;
    using System.Collections.Generic;
    using System.Linq;
    using Autodesk.Revit.DB;
    using RevitAgent.Contracts.Bridge.Wire;
    using RevitAgent.Contracts.Protocol;

    /// <summary>The kind room_separation of model_create_elements: lines that bound rooms where no wall stands. Lengths in here are feet from the internal origin.</summary>
    internal static class CreateRoomLineKind
    {
        public const string Kind = "room_separation";

        public static readonly Dictionary<string, Func<CreateItem, IEnumerable<Element>>> Handlers = new Dictionary<string, Func<CreateItem, IEnumerable<Element>>>
        {
            { Kind, MakeLines },
        };

        private static readonly ViewType[] Plans = { ViewType.FloorPlan, ViewType.EngineeringPlan, ViewType.CeilingPlan };

        /// <summary>Compares the ends of every line after the commit, and fills the rows.</summary>
        public static void Compare(ReadBack.Case c)
        {
            var points = c.Place.Points!;
            for (var i = 0; i < c.Elements.Count && i + 1 < points.Count; i++)
            {
                if (c.Elements[i] is CurveElement line)
                {
                    var (check, curve) = (c.Check(line), line.GeometryCurve);
                    check.Point("start", Flat(points[i]), Flat(curve.GetEndPoint(0)));
                    check.Point("end", Flat(points[i + 1]), Flat(curve.GetEndPoint(1)));
                    c.Item.Rows.Add(new WireObject { { "line", Ids.Of(line.Id) }, { "level", (c.Doc.GetElement(line.LevelId) as Level ?? c.Place.Level)?.Name }, { "length", Math.Round(c.Item.Unit!.FromFeet(curve.Length), 3) } });
                }
            }
        }

        private static IEnumerable<Element> MakeLines(CreateItem item)
        {
            var doc = item.Doc;
            var (level, points) = CreateModelKinds.Place(item, 2);
            var z = level.ProjectElevation;
            if (points.Any(p => Math.Abs(p.Z - z) > CreateModelKinds.Millimeter))
            {
                item.Notes.Add("the lines lie on level '" + level.Name + "', where they bound rooms; the height of the points does not count.");
            }

            doc.Regenerate(); // an earlier item may have made the view
            var phase = doc.Phases.Cast<Phase>().LastOrDefault()?.Id; // rooms of this tool go into the last phase
            var plan = new FilteredElementCollector(doc).OfClass(typeof(ViewPlan)).Cast<ViewPlan>()
                .Where(v => !v.IsTemplate && v.GenLevel?.Id == level.Id && Plans.Contains(v.ViewType))
                .OrderByDescending(v => v.get_Parameter(BuiltInParameter.VIEW_PHASE)?.AsElementId() == phase).ThenBy(v => Array.IndexOf(Plans, v.ViewType))
                .FirstOrDefault()
                ?? throw new BridgeToolException(
                    GatewayErrorCodes.NotFound,
                    "Revit draws room separation lines in a plan view of their level, and level '" + level.Name + "' has none. Put an item {\"kind\": \"view\", \"view_type\": \"floor_plan\", \"level\": \"" + level.Name + "\"} before this one.");
            var curves = new CurveArray();
            for (var i = 1; i < points.Count; i++)
            {
                curves.Append(Line.CreateBound(CreateModelKinds.At(points[i - 1], z), CreateModelKinds.At(points[i], z)));
            }

            var lines = doc.Create.NewRoomBoundaryLines(SketchPlane.Create(doc, level.Id), curves, plan).Cast<Element>().ToList();
            return lines.Count == curves.Size ? lines
                : throw new BridgeToolException(GatewayErrorCodes.Conflict, "Revit made " + lines.Count + " of " + curves.Size + " room separation lines and gave no reason.");
        }

        private static double[] Flat(XYZ p) => new[] { p.X, p.Y };
    }
}
