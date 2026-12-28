namespace RevitAgent.Bridge.Tools
{
    using System;
    using Autodesk.Revit.DB;
    using RevitAgent.Bridge.Tools.Checks;
    using RevitAgent.Contracts.Bridge.Checks;

    /// <summary>Where a family instance with one point stands. The z of Revit's location point is not always true: <see cref="Standing"/>.</summary>
    internal static class InstancePlace
    {
        public static XYZ Of(FamilyInstance instance, XYZ point) => CreateModelKinds.At(point, Height(instance, point.Z));

        /// <summary>The height from the internal origin.</summary>
        public static double Height(FamilyInstance instance, double z)
        {
            var foot = Foot(instance);
            if (foot != null || Math.Abs(z) > CreateModelKinds.Millimeter)
            {
                return Standing.Height(z, foot, null, null);
            }

            var level = LevelReader.LevelOf(instance);
            var offset = ReadBack.Number(instance, BuiltInParameter.INSTANCE_ELEVATION_PARAM) ?? ReadBack.Number(instance, BuiltInParameter.INSTANCE_FREE_HOST_OFFSET_PARAM) ?? 0;
            return Standing.Height(z, null, level?.ProjectElevation + offset, instance.get_BoundingBox(null) is { } box ? (box.Min.Z, box.Max.Z) : ((double, double)?)null);
        }

        /// <summary>The base level with the base offset of a family between two levels, a column; null for every other one.</summary>
        public static double? Foot(FamilyInstance instance) => instance.Symbol?.Family?.FamilyPlacementType == FamilyPlacementType.TwoLevelsBased
            ? ReadBack.Above(instance, instance.get_Parameter(BuiltInParameter.FAMILY_BASE_LEVEL_PARAM)?.AsElementId(), BuiltInParameter.FAMILY_BASE_LEVEL_OFFSET_PARAM)
            : null;
    }
}
