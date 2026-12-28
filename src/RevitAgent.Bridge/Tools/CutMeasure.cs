namespace RevitAgent.Bridge.Tools
{
    using System;
    using System.Collections.Generic;
    using System.Linq;
    using Autodesk.Revit.DB;
    using RevitAgent.Bridge.Tools.Checks;
    using RevitAgent.Contracts.Bridge.ShopDrawing;
    using RevitException = Autodesk.Revit.Exceptions.ApplicationException;

    /// <summary>
    /// The volumes of a floor, roof or ceiling before and after a plumb opening is cut into it, from its real bodies; what they mean is decided in
    /// <see cref="CutVolume"/>. Revit cannot intersect every body: then there is no answer, and the places along the outline have to tell.
    /// </summary>
    internal sealed class CutMeasure
    {
        private const double Margin = 1; // feet above and below the host

        private readonly Element _host;
        private readonly List<XYZ> _outline;
        private readonly (double Whole, double Inside, double Outside)? _before;

        /// <summary>Before the cut.</summary>
        public CutMeasure(Element host, List<XYZ> outline)
        {
            (_host, _outline) = (host, outline);
            _before = Volumes();
        }

        /// <summary>After the cut. False: it could not be measured. <paramref name="wrong"/>: null when the opening is as asked.</summary>
        public bool TryJudge(out string? wrong)
        {
            wrong = null;
            var outline = _outline.Select(p => new[] { p.X, p.Y }).ToList();
            if (!(_before is { } before) || !(Volumes() is { } after))
            {
                return false;
            }

            var cut = new CutVolume(before.Whole, before.Inside, before.Outside, after.Whole, after.Inside);
            if (!cut.IsSound(outline))
            {
                return false;
            }

            wrong = cut.Wrong(outline);
            return true;
        }

        private (double Whole, double Inside, double Outside)? Volumes()
        {
            try
            {
                var solids = HostSolids.Solids(_host);
                if (solids.Count == 0 || !(_host.get_BoundingBox(null) is { } box))
                {
                    return null;
                }

                var prism = GeometryCreationUtilities.CreateExtrusionGeometry(
                    new List<CurveLoop> { PlanOutline.CurveLoopOf(PlanOutline.Turned(_outline, counterClockwise: true), box.Min.Z - Margin) }, XYZ.BasisZ, box.Max.Z - box.Min.Z + (2 * Margin));
                double Of(BooleanOperationsType what) => solids.Sum(s => BooleanOperationsUtils.ExecuteBooleanOperation(s, prism, what)?.Volume ?? 0);
                return (solids.Sum(s => s.Volume), Of(BooleanOperationsType.Intersect), Of(BooleanOperationsType.Difference));
            }
            catch (RevitException)
            {
                return null; // told by the return value: the caller measures in another way
            }
        }
    }
}
