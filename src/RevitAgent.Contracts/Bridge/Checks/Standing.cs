namespace RevitAgent.Contracts.Bridge.Checks
{
    using System;

    /// <summary>How high a family instance stands. Revit gives z = 0 for the location point of some of them, above all of structural columns.</summary>
    internal static class Standing
    {
        private const double Same = 1 / 304.8;

        /// <param name="z">Of the location point, in feet as everything here.</param>
        /// <param name="foot">The base level with the base offset of a family between two levels; null for every other one. It is what Revit builds from.</param>
        /// <param name="onLevel">The level with the offset from it, as the parameters say; null when the instance has no level.</param>
        /// <param name="body">The lowest and the highest z of its body.</param>
        public static double Height(double z, double? foot, double? onLevel, (double Low, double High)? body)
        {
            if (foot is { } known)
            {
                return known;
            }

            // Only a zero that neither the parameters nor the body agree with: a family can well stand at 0 below a body that hangs higher.
            return Math.Abs(z) < 1e-6 && onLevel is { } level && Math.Abs(level) > Same && body is { } b && (z < b.Low - Same || z > b.High + Same) ? level : z;
        }
    }
}
