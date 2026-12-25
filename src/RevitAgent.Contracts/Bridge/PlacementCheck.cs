namespace RevitAgent.Contracts.Bridge
{
    using System;

    /// <summary>
    /// Whether a new family instance really stands in the model. Revit can return an instance without any error that has neither a place nor
    /// a shape; it then reads as standing at the origin. Compiled into the Bridge as linked source; plain C# for net48 and net8+.
    /// </summary>
    public static class PlacementCheck
    {
        /// <summary>What is wrong with the instance, or null.</summary>
        /// <param name="asked">Where it was asked for, in plan. (Its height can be fixed by the family; the tool notes that itself.)</param>
        /// <param name="at">Where Revit shows it; null when it knows no place.</param>
        /// <param name="reach">How far from the asked place it may stand: a door lies on the axis of its wall.</param>
        /// <param name="hasShape">Revit shows a bounding box.</param>
        /// <param name="typeHasShape">The type has a solid. A family that only draws lines in views has none, and no bounding box either.</param>
        public static string? Problem((double X, double Y) asked, (double X, double Y)? at, double reach, bool hasShape, Func<bool> typeHasShape)
        {
            if (at is { } p && Math.Sqrt(((p.X - asked.X) * (p.X - asked.X)) + ((p.Y - asked.Y) * (p.Y - asked.Y))) > reach)
            {
                return hasShape ? "it stands at another place" : "it has no shape and no place";
            }

            return !hasShape && (at == null || typeHasShape()) ? "it has no shape" : null;
        }
    }
}
