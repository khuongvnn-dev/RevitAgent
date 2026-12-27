namespace RevitAgent.Contracts.Bridge.Checks
{
    using System;
    using System.Collections.Generic;
    using System.Linq;

    /// <summary>
    /// The corners of one edge of a face. Revit draws a curve with as many pieces as a display needs: a circle of 30 mm gets so few that its corners
    /// could be those of a polygon. So a bent edge gets pieces by how far it turns, whatever its size.
    /// </summary>
    public static class EdgePoints
    {
        private const double Turn = Math.PI / 12; // at most 15 degrees per piece: 24 pieces for a circle, one for each ray of a Surround

        /// <summary>The corners in order, without the end of the edge: that is the start of the next one.</summary>
        /// <param name="drawn">The points Revit draws it with, both ends included; they stay when they are close enough.</param>
        /// <param name="turns">How far the edge turns, in radians: 0 = straight, null = not known, taken as a full turn.</param>
        /// <param name="at">The point of the true curve at a part of its way, from 0 to 1.</param>
        public static IEnumerable<P3> Of(IReadOnlyList<P3> drawn, double? turns, Func<double, P3> at)
        {
            var pieces = (int)Math.Ceiling(((turns ?? 2 * Math.PI) / Turn) - 1e-6); // a hair less, so that a half circle does not get 13
            return pieces < drawn.Count ? drawn.Take(drawn.Count - 1) : Enumerable.Range(0, pieces).Select(i => at((double)i / pieces));
        }
    }
}
