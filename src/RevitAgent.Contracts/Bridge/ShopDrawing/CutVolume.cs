namespace RevitAgent.Contracts.Bridge.ShopDrawing
{
    using System;
    using System.Collections.Generic;
    using System.Globalization;
    using RevitAgent.Contracts.Bridge.Checks;

    /// <summary>
    /// What an opening by its outline took from its host, in volumes of the real bodies: two slopes with a ridge between them, thick layers and a
    /// tapered slab count as they are. In cubic feet.
    /// </summary>
    internal sealed class CutVolume
    {
        private const double Edge = 1.5 * HoleMeasure.Tolerance; // how far the edge may be off, as in OutlineProbe
        private const double Noise = 1e-6;

        /// <param name="before">The host before it was cut.</param>
        /// <param name="inside">Of that what lies in the plumb prism of the outline.</param>
        /// <param name="outside">Of that what lies outside of it: only to see whether Revit computed both parts right.</param>
        /// <param name="after">The host now.</param>
        /// <param name="left">What of the host is still in the prism.</param>
        public CutVolume(double before, double inside, double outside, double after, double left) => (Before, Inside, Outside, After, Left) = (before, inside, outside, after, left);

        private double Before { get; }

        private double Inside { get; }

        private double Outside { get; }

        private double After { get; }

        private double Left { get; }

        /// <summary>False: the numbers contradict each other, so nothing can be said with them.</summary>
        /// <param name="outline">Its corners in plan.</param>
        public bool IsSound(IReadOnlyList<double[]> outline) =>
            Inside > Noise && Left >= 0 && After >= 0 && Math.Abs(Inside + Outside - Before) <= Allowed(outline) && Left <= Inside + Allowed(outline);

        /// <summary>What is wrong with the opening; null when the host is gone in the outline and nowhere else.</summary>
        public string? Wrong(IReadOnlyList<double[]> outline)
        {
            var allowed = Allowed(outline);
            if (Left > allowed)
            {
                return "the host is still solid in a part of the outline (" + Percent(Left) + " of it)";
            }

            var more = Before - After - (Inside - Left);
            return more > allowed ? "more of the host is gone than the outline (" + Percent(more) + " more)"
                : more < -allowed ? "less of the host is gone than the outline (" + Percent(-more) + " less)" : null;
        }

        /// <summary>A strip of the width <see cref="Edge"/> along the outline, as deep as the host is there on average.</summary>
        private double Allowed(IReadOnlyList<double[]> outline)
        {
            var loops = new[] { outline };
            return Noise + (PlanGeometry.Perimeter(loops) * Edge * Inside / Math.Max(PlanGeometry.Area(loops), Noise));
        }

        private string Percent(double part) => (part / Inside * 100).ToString("0.#", CultureInfo.InvariantCulture) + " %";
    }
}
