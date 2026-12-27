namespace RevitAgent.Bridge.Tools
{
    using System;
    using System.Collections.Generic;
    using System.Linq;
    using Autodesk.Revit.DB;
    using Autodesk.Revit.DB.Electrical;
    using Autodesk.Revit.DB.Mechanical;
    using Autodesk.Revit.DB.Plumbing;
    using RevitAgent.Contracts.Bridge;
    using RevitAgent.Contracts.Bridge.Wire;

    /// <summary>
    /// Where the walls, pipes, ducts, trays and families near a change stood before it. Revit joins walls, stretches connected pipes and
    /// deletes what loses its host, all without a word; this finds the elements that nobody named and that are no longer what they were.
    /// </summary>
    internal sealed class Neighbours
    {
        private const double Near = 3; // feet around the change
        private const double AnyHeight = 30000; // feet: points may have no z yet
        private const int MaxElements = 5000; // reading a place takes about a hundredth of a millisecond

        private static readonly List<Type> Classes = new List<Type>
        {
            typeof(Wall), typeof(Pipe), typeof(Duct), typeof(FlexPipe), typeof(FlexDuct), typeof(CableTray), typeof(Conduit), typeof(FamilyInstance),
        };

        /// <summary>The kinds that Revit joins to what is there. A new floor or chair moves nothing.</summary>
        private static readonly string[] Joining = { "wall", "pipe", "duct", "cable_tray", "conduit", "family_instance", "fitting", "inline_part", "cap" };

        private readonly Document _doc;
        private readonly List<(ElementId Id, string? Name, List<XYZ> Place)> _before = new List<(ElementId Id, string? Name, List<XYZ> Place)>();

        private Neighbours(Document doc) => _doc = doc;

        /// <summary>Around the points of the items that are about to be made.</summary>
        public static Neighbours OfItems(Document doc, List<object?> items, LengthUnit? unit)
        {
            var points = new List<XYZ>();
            var joined = new List<ElementId>();
            foreach (var item in items.OfType<WireObject>().Where(i => Joining.Contains((i["kind"] as string)?.Trim().ToLowerInvariant())))
            {
                try
                {
                    if (item["points"] != null)
                    {
                        points.AddRange(Points.List(item["points"], unit ?? LengthUnit.Feet, "points"));
                    }

                    if (!((item["kind"] as string)!.Trim().ToLowerInvariant() is "wall" or "family_instance"))
                    {
                        // The runs and the equipment to join: 'notes' and 'connections' tell what became of them, here it is about what hangs on them.
                        var named = new ToolArgs(item).IdList("element").Select(id => doc.GetElement(Ids.Make(id))).Where(e => e != null).ToList();
                        joined.AddRange(named.Select(e => e.Id));
                        points.AddRange(named.Select(BoxOf).OfType<BoundingBoxXYZ>().SelectMany(b => new[] { b.Min, b.Max }));
                    }
                }
                catch (BridgeToolException)
                {
                    // the handler of the item says what is wrong with it
                }
            }

            return In(doc, points, joined);
        }

        /// <summary>Around elements whose values are about to change.</summary>
        public static Neighbours Of(Document doc, IReadOnlyCollection<Element> elements)
        {
            var corners = elements.Where(e => !(e is ElementType) && !e.ViewSpecific).Select(BoxOf).OfType<BoundingBoxXYZ>().SelectMany(b => new[] { b.Min, b.Max }).ToList();
            return In(doc, corners, elements.Select(e => e.Id).ToList());
        }

        /// <summary>Around <paramref name="points"/>, without the elements the caller changes himself and what is hosted by them.</summary>
        public static Neighbours In(Document doc, IReadOnlyCollection<XYZ> points, ICollection<ElementId> without)
        {
            var near = new Neighbours(doc);
            if (points.Count > 0)
            {
                try
                {
                    near.Read(points, without);
                }
                catch (Autodesk.Revit.Exceptions.ApplicationException)
                {
                    near._before.Clear(); // the call itself does not depend on them
                }
            }

            return near;
        }

        private void Read(IReadOnlyCollection<XYZ> points, ICollection<ElementId> without)
        {
            var region = new Outline(
                new XYZ(points.Min(p => p.X) - Near, points.Min(p => p.Y) - Near, -AnyHeight),
                new XYZ(points.Max(p => p.X) + Near, points.Max(p => p.Y) + Near, AnyHeight));
            var named = new HashSet<ElementId>(without);
            foreach (var e in new FilteredElementCollector(_doc).WherePasses(new ElementMulticlassFilter(Classes)).WherePasses(new BoundingBoxIntersectsFilter(region))
                .Where(e => !e.ViewSpecific && !named.Contains(e.Id) && !((e as FamilyInstance)?.Host is { } host && named.Contains(host.Id))).Take(MaxElements))
            {
                _before.Add((e.Id, Describe.SafeName(e), PlaceOf(e)));
            }
        }

        private static BoundingBoxXYZ? BoxOf(Element e)
        {
            try
            {
                return e.get_BoundingBox(null);
            }
            catch (Autodesk.Revit.Exceptions.ApplicationException)
            {
                return null;
            }
        }

        /// <summary>The ones that moved, got another length or are gone, with what they were and are.</summary>
        public List<WireObject> Changes(string? unit)
        {
            var changed = new List<WireObject>();
            foreach (var (id, name, was) in _before)
            {
                var row = new WireObject { { "id", Ids.Of(id) }, { "name", name } };
                if (!(_doc.GetElement(id) is { } e))
                {
                    row["deleted"] = true;
                    changed.Add(row);
                    continue;
                }

                var now = PlaceOf(e);
                var check = new Comparison(unit);
                for (var i = 0; i < Math.Min(was.Count, now.Count); i++)
                {
                    check.Point(was.Count == 1 ? "point" : i == 0 ? "start" : "end", Wire(was[i]), Wire(now[i]));
                }

                if (check.Differs.Count > 0)
                {
                    row[ReadBackReport.Changes] = check.AsChanges();
                    if (e is Wall wall && wall.SketchId != ElementId.InvalidElementId)
                    {
                        row["note"] = "this wall has an outline of its own, which Revit moves along when it draws an end to another wall: compare it with model_check 'design', or look at it";
                    }

                    changed.Add(row);
                }
            }

            return changed;
        }

        /// <summary>Both ends of its line or its point; empty for an element without a place of its own.</summary>
        internal static List<XYZ> PlaceOf(Element e)
        {
            try
            {
                switch (e.Location)
                {
                    case LocationCurve { Curve: { IsBound: true } curve }:
                        return new List<XYZ> { curve.GetEndPoint(0), curve.GetEndPoint(1) };
                    case LocationPoint at:
                        return new List<XYZ> { at.Point };
                }
            }
            catch (Autodesk.Revit.Exceptions.ApplicationException)
            {
                // a family without a place, such as a panel of a curtain wall
            }

            return new List<XYZ>();
        }

        private static double[] Wire(XYZ p) => new[] { p.X, p.Y, p.Z };
    }
}
