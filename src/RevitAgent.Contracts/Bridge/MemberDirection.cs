namespace RevitAgent.Contracts.Bridge
{
    using System;
    using System.Collections.Generic;
    using System.Linq;
    using RevitAgent.Contracts.Bridge.Wire;

    /// <summary>
    /// Points and directions are the same type in the Revit API (XYZ, UV), and it gives no unit with them. Which one a member path read
    /// is decided by the name of its last member, never by the numbers: a point one foot from the origin is still a point.
    /// </summary>
    internal static class MemberDirection
    {
        /// <summary>
        /// How the API ends the name of a direction. RevitApiMembersTests holds this against every XYZ and UV member of Revit 2022-2026.
        /// Not here: forces and moments (ForceVector), and the Tangents of a spline, which are derivatives.
        /// </summary>
        private static readonly string[] Endings =
        {
            "Orientation", "OrientationVector", "Direction", "Normal", "Normals", "Axis", "BasisX", "BasisY", "BasisZ", "BasisU", "BasisV",
            "XVec", "YVec", "ZVec", "XVector", "YVector", "ZVector", "XDir", "YDir", "ZDir", "StartTangent", "EndTangent",
            "GetPositiveOffsetDirectionForToOtherRebarConstraint",
        };

        private static readonly string[][] Axes = { new[] { "x", "y", "z" }, new[] { "u", "v" } };

        /// <summary>True when the member is a direction: it has no length, so no millimetres.</summary>
        /// <param name="member">The name as the API writes it.</param>
        public static bool Is(string member) => Endings.Any(e => member.EndsWith(e, StringComparison.Ordinal));

        /// <summary>
        /// The converted value of such a member, or a list of them: only the numbers, rounded to 6 decimals and without -0. Anything that is
        /// no vector (TextOrientation is a word) is returned as it is.
        /// </summary>
        public static object? Of(object? value)
        {
            if (!(value is WireObject o))
            {
                return value;
            }

            if (o["items"] is List<object?> items)
            {
                return new WireObject { { "items", items.Select(Of).ToList() }, { "count", o["count"] }, { "truncated", o["truncated"] } };
            }

            var axes = Array.Find(Axes, names => names.All(o.ContainsKey));
            if (axes == null)
            {
                return value;
            }

            var direction = new WireObject();
            foreach (var axis in axes)
            {
                direction[axis] = QueryTotals.Round(WireValues.AsDouble(o[axis]) ?? 0);
            }

            return direction;
        }
    }
}
