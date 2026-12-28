namespace RevitAgent.Contracts.Bridge.Checks
{
    using System;

    /// <summary>
    /// The 'rotation' of a family instance: degrees, counter-clockwise seen from above, from +x to the x axis with which the family was drawn. An
    /// instance that Revit just placed stands at 0. For a family drawn in a view "from above" is "on the screen".
    /// </summary>
    internal static class InstanceTurn
    {
        private const double DesignTolerance = 1; // degrees: a model that was turned by hand
        private const double Vertical = 0.01; // the z of the normal of a face that stands upright
        private const double Smallest = 1e-6;

        /// <summary>Whether this turn leaves the instance as it is: 0, 360, -720.</summary>
        public static bool IsNone(double degrees) => Math.Abs(Left(degrees, 0)) < 1e-9;

        public static bool IsVertical(double normalZ) => Math.Abs(normalZ) < Vertical;

        /// <summary>
        /// The 'rotation' that a wall gives to what hangs on it, from the way out of the wall: the family is drawn with its front to -y, so 0 looks to
        /// -y, 90 to +x. In degrees from 0 to 360.
        /// </summary>
        public static double OfWall(double outX, double outY) => Math.Round(((Math.Atan2(outX, -outY) * 180 / Math.PI) + 360) % 360, 2) % 360;

        /// <summary>Whether two turns are the same to one degree.</summary>
        public static bool IsSame(double asked, double given) => Math.Abs(Left(asked, given)) <= DesignTolerance;

        /// <summary>Why an instance cannot be turned as seen from above, for the message about the item; null when it can.</summary>
        /// <param name="placement">The name of its FamilyPlacementType.</param>
        /// <param name="isOpening">A door or a window.</param>
        /// <param name="normalZ">The z of the normal of the face it stands on, 0 in a wall; null when it stands on a level or in a view.</param>
        public static string? Refusal(string placement, bool isOpening, double? normalZ)
        {
            const string leave = ": leave out 'rotation'";
            switch (placement)
            {
                case "CurveDrivenStructural":
                    return "its two points give its direction" + leave + ". Its section turns about its own line with \"set\": {\"STRUCTURAL_BEND_DIR_ANGLE\": degrees}.";
                case "CurveBased":
                case "CurveBasedDetail":
                    return "its two points give its direction" + leave + ".";
            }

            if (!(normalZ is { } z) || !IsVertical(z))
            {
                return null;
            }

            return isOpening
                ? "a door or window stands as its wall does" + leave + "; 'opens_to' and 'hinge_at' say how it opens."
                : "it stands on or in a wall or another upright face, which gives its direction" + leave + ".";
        }

        /// <summary>
        /// The heading of the x axis of the family in degrees; null when that axis points up or down. A flip of the hand mirrors the axis but
        /// does not turn the family, so it is taken back.
        /// </summary>
        public static double? Heading(double x, double y, bool handFlipped) =>
            Math.Sqrt((x * x) + (y * y)) < Smallest ? (double?)null : handFlipped ? PlanGeometry.Heading(new[] { -x, -y }) : PlanGeometry.Heading(new[] { x, y });

        /// <summary>
        /// Compares the turn of an instance in a finished model with the one a design asks for. A family that looks the same after half a turn is not
        /// excused: its connectors or its front can be on the other side.
        /// </summary>
        public static bool CompareDesign(Comparison check, double asked, double? now)
        {
            var angles = check.Angles;
            check.Angles = Math.Max(angles, DesignTolerance);
            try
            {
                return check.Angle("rotation", asked, now);
            }
            finally
            {
                check.Angles = angles;
            }
        }

        /// <summary>How far to turn from <paramref name="now"/> to <paramref name="asked"/>, the short way: more than -180 up to 180 degrees.</summary>
        public static double Left(double asked, double now)
        {
            var left = (asked - now) % 360;
            return left > 180 ? left - 360 : left <= -180 ? left + 360 : left;
        }

        /// <summary>The direction in a face with this normal that has the heading <paramref name="degrees"/> seen from above. The face must not be upright.</summary>
        public static P3 InFace(P3 normal, double degrees)
        {
            var (x, y) = (Math.Cos(degrees * Math.PI / 180), Math.Sin(degrees * Math.PI / 180));
            return new P3(x, y, -((normal.X * x) + (normal.Y * y)) / normal.Z).Unit();
        }
    }
}
