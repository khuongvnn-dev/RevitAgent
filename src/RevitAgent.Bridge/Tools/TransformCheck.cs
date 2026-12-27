namespace RevitAgent.Bridge.Tools
{
    using System;
    using System.Collections.Generic;
    using System.Linq;
    using Autodesk.Revit.DB;
    using RevitAgent.Contracts.Bridge;
    using RevitAgent.Contracts.Bridge.Wire;

    /// <summary>
    /// Whether moved, turned and copied elements stand where the call wanted them. Remembers their places before the call and what the call
    /// should do to each, and compares when Revit is done with its joins and constraints.
    /// </summary>
    internal sealed class TransformCheck
    {
        private readonly Document _doc;
        private readonly List<Asked> _asked = new List<Asked>();
        private readonly Neighbours _others;

        /// <param name="change">What the call does to a point of the element.</param>
        /// <param name="copy">The elements themselves should stay as they are.</param>
        public TransformCheck(Document doc, IReadOnlyCollection<ElementId> ids, Func<Element, Transform> change, bool copy = false)
        {
            _doc = doc;
            var corners = new List<XYZ>();
            foreach (var e in ids.Select(id => doc.GetElement(id)))
            {
                try
                {
                    var move = change(e);
                    _asked.Add(new Asked(e.Id, e.Category?.Id, PlaceOf(e, move).Select(move.OfPoint).ToList(), AxisOf(e) is { } axis ? move.OfVector(axis) : null));
                    if (!e.ViewSpecific && e.get_BoundingBox(null) is { } box)
                    {
                        corners.AddRange(new[] { box.Min, box.Max, move.OfPoint(box.Min), move.OfPoint(box.Max) });
                    }
                }
                catch (Exception ex) when (ex is BridgeToolException || ex is Autodesk.Revit.Exceptions.ApplicationException)
                {
                    // it has no place that could be compared; when it cannot be moved or turned either, the call itself says so
                }
            }

            _others = Neighbours.In(doc, corners, copy ? new List<ElementId>() : ids.ToList());
        }

        /// <summary>After a move or a turn: the elements themselves.</summary>
        public void AddTo(WireObject result, LengthUnit unit) =>
            Report(result, _asked.Select(a => (Element: _doc.GetElement(a.Id), Asked: a)).Where(p => p.Element != null).ToList(), unit);

        /// <summary>After a copy. Revit does not say which copy belongs to which element, so each goes to the nearest place that is still free.</summary>
        public void AddTo(WireObject result, IEnumerable<ElementId> copies, LengthUnit unit)
        {
            var free = _asked.Where(a => a.Place.Count > 0).ToList();
            var pairs = new List<(Element Element, Asked Asked)>();
            foreach (var copy in copies.Select(id => _doc.GetElement(id)).Where(e => e != null))
            {
                var place = PlaceOf(copy, Transform.Identity);
                var mine = free.Where(a => a.Category == copy.Category?.Id && a.Place.Count == place.Count).OrderBy(a => a.Place.Zip(place, (p, q) => p.DistanceTo(q)).Sum()).FirstOrDefault();
                if (mine != null)
                {
                    free.Remove(mine);
                    pairs.Add((copy, mine));
                }
            }

            Report(result, pairs, unit);
        }

        private void Report(WireObject result, List<(Element Element, Asked Asked)> pairs, LengthUnit unit)
        {
            ReadBackReport.Attach(result, pairs.Select(pair => (Ids.Of(pair.Element.Id), Compare(pair.Element, pair.Asked, unit))).ToList());
            ReadBackReport.AddOthers(result, _others.Changes(unit.Name));
        }

        private Comparison Compare(Element e, Asked asked, LengthUnit unit)
        {
            var check = new Comparison(unit.Name);
            var place = PlaceOf(e, Transform.Identity);
            for (var i = 0; i < Math.Min(place.Count, asked.Place.Count); i++)
            {
                check.Point(place.Count == 1 ? "point" : i == 0 ? "start" : "end", Wire(asked.Place[i]), Wire(place[i]));
            }

            if (asked.Axis is { } axis && AxisOf(e) is { } now && Math.Abs(axis.Z) < 0.9 && Math.Abs(now.Z) < 0.9)
            {
                check.Angle("rotation", PlanGeometry.Heading(Wire(axis)), PlanGeometry.Heading(Wire(now)));
            }

            return check;
        }

        /// <summary>
        /// The place of the element, else the middle of its box. A box is parallel to the axes, so its middle turns with the element only by
        /// right angles; for other turns such an element is not compared.
        /// </summary>
        private List<XYZ> PlaceOf(Element e, Transform move)
        {
            var place = e is Grid { Curve: { IsBound: true } line } ? new List<XYZ> { line.GetEndPoint(0), line.GetEndPoint(1) } : Neighbours.PlaceOf(e);
            if (place.Count > 0)
            {
                return place;
            }

            var other = (e as IndependentTag)?.TagHeadPosition ?? (e as TextElement)?.Coord ?? (e is Level level ? new XYZ(0, 0, level.ProjectElevation) : null);
            if (other == null && (Math.Abs(move.BasisX.X) < 1e-9 || Math.Abs(move.BasisX.Y) < 1e-9)
                && e.get_BoundingBox(e.ViewSpecific ? _doc.GetElement(e.OwnerViewId) as View : null) is { } box)
            {
                other = (box.Min + box.Max) / 2;
            }

            return other == null ? new List<XYZ>() : new List<XYZ> { other };
        }

        private static XYZ? AxisOf(Element e) => (e as Instance)?.GetTransform().BasisX;

        private static double[] Wire(XYZ p) => new[] { p.X, p.Y, p.Z };

        /// <summary>Where one element should be after the call.</summary>
        private sealed class Asked
        {
            public Asked(ElementId id, ElementId? category, List<XYZ> place, XYZ? axis)
            {
                Id = id;
                Category = category;
                Place = place;
                Axis = axis;
            }

            public ElementId Id { get; }

            public ElementId? Category { get; }

            public List<XYZ> Place { get; }

            public XYZ? Axis { get; }
        }
    }
}
