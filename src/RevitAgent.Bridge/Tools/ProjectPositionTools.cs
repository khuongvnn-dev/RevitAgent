namespace RevitAgent.Bridge.Tools
{
    using System;
    using System.Linq;
    using Autodesk.Revit.DB;
    using RevitAgent.Contracts.Bridge.Wire;
    using RevitAgent.Contracts.Protocol;

    /// <summary>
    /// project_set_position: reads or sets what Revit shows on the project base point, that is the angle to true north and the shared
    /// coordinates (the command "Specify Coordinates at Point").
    /// </summary>
    internal static class ProjectPositionTools
    {
        private const string Tool = "project_set_position";
        private const double AngleTolerance = 0.001; // degrees
        private const double LengthTolerance = 1e-5; // feet

        public static object? SetPosition(ToolContext ctx)
        {
            var args = ctx.Args;
            var angle = Number(args, "true_north_angle");
            var eastWest = Number(args, "east_west");
            var northSouth = Number(args, "north_south");
            var elevation = Number(args, "elevation");
            var unit = LengthUnit.Parse(args);
            if (unit == null && (eastWest ?? northSouth ?? elevation) != null)
            {
                throw LengthUnit.Missing("'east_west', 'north_south' and 'elevation'");
            }

            var shown = unit ?? LengthUnit.Feet;
            var change = (angle ?? eastWest ?? northSouth ?? elevation) != null;
            var doc = change ? ModelEdit.TargetDocument(ctx, Tool) : ctx.Document();
            if (doc.IsFamilyDocument)
            {
                throw new BridgeToolException(GatewayErrorCodes.Conflict, "'" + doc.Title + "' is a family. Only a project has a base point with shared coordinates.");
            }

            var basePoint = BasePoint.GetProjectBasePoint(doc);
            var before = Position(doc, basePoint, shown);
            if (!change)
            {
                return Result(doc, basePoint, shown, before);
            }

            return ModelEdit.Run(
                doc,
                Tool,
                () => Move(doc, basePoint, angle, eastWest.HasValue ? shown.ToFeet(eastWest.Value) : null, northSouth.HasValue ? shown.ToFeet(northSouth.Value) : null, elevation.HasValue ? shown.ToFeet(elevation.Value) : null),
                () => Result(doc, basePoint, shown, before));
        }

        /// <summary>
        /// Gives the base point the wanted values (degrees and feet; null = keep). How the sign of ProjectPosition.Angle relates to the
        /// angle Revit shows is not documented: start with the sign that holds now, compare, and turn it round when Revit shows 360 minus the angle.
        /// </summary>
        private static void Move(Document doc, BasePoint basePoint, double? angle, double? eastWest, double? northSouth, double? elevation)
        {
            var location = doc.ActiveProjectLocation;
            var now = location.GetProjectPosition(basePoint.Position);
            var wantedPoint = new XYZ(eastWest ?? now.EastWest, northSouth ?? now.NorthSouth, elevation ?? now.Elevation);
            var shown = ShownAngle(basePoint);
            var wanted = angle ?? shown;
            var radians = Math.IEEERemainder(wanted, 360) * Math.PI / 180;
            var nowDegrees = now.Angle * 180 / Math.PI;
            var first = angle == null ? now.Angle : Gap(nowDegrees, shown) <= Gap(-nowDegrees, shown) ? radians : -radians;
            foreach (var value in new[] { first, -first })
            {
                location.SetProjectPosition(basePoint.Position, new ProjectPosition(wantedPoint.X, wantedPoint.Y, wantedPoint.Z, value));
                doc.Regenerate();
                if (Gap(ShownAngle(basePoint), wanted) <= AngleTolerance)
                {
                    break;
                }
            }

            var result = location.GetProjectPosition(basePoint.Position);
            if (Gap(ShownAngle(basePoint), wanted) > AngleTolerance || new XYZ(result.EastWest, result.NorthSouth, result.Elevation).DistanceTo(wantedPoint) > LengthTolerance)
            {
                throw new BridgeToolException(GatewayErrorCodes.Conflict, "Revit did not take the new position (the base point would show an angle of " +
                    WireValues.AsString(Describe.Round(ShownAngle(basePoint))) + " degrees); nothing was changed.");
            }
        }

        private static WireObject Result(Document doc, BasePoint basePoint, LengthUnit unit, WireObject before)
        {
            var after = Position(doc, basePoint, unit);
            return new WireObject
            {
                { "before", before },
                { "after", after },
                { "units", unit.Name },
                { "site", doc.ActiveProjectLocation.Name },
                { "base_point_id", Ids.Of(basePoint.Id) },
                { "changed", before.ToString() != after.ToString() },
            };
        }

        private static WireObject Position(Document doc, BasePoint basePoint, LengthUnit unit)
        {
            var position = doc.ActiveProjectLocation.GetProjectPosition(basePoint.Position);
            return new WireObject
            {
                { "true_north_angle", Describe.Round(ShownAngle(basePoint)) % 360 },
                { "east_west", unit.FromFeet(position.EastWest) },
                { "north_south", unit.FromFeet(position.NorthSouth) },
                { "elevation", unit.FromFeet(position.Elevation) },
            };
        }

        /// <summary>"Angle to True North" of the base point in degrees, 0 to 360.</summary>
        private static double ShownAngle(BasePoint basePoint)
        {
            var degrees = basePoint.get_Parameter(BuiltInParameter.BASEPOINT_ANGLETON_PARAM).AsDouble() * 180 / Math.PI;
            return ((degrees % 360) + 360) % 360;
        }

        /// <summary>The smallest difference between two angles in degrees.</summary>
        private static double Gap(double a, double b) => Math.Abs(Math.IEEERemainder(a - b, 360));

        private static double? Number(ToolArgs args, string name)
        {
            try
            {
                return WireValues.AsDouble(args.Raw[name]);
            }
            catch (FormatException)
            {
                throw ToolArgs.Invalid("'" + name + "' must be a number" + (name == "true_north_angle" ? " of degrees, for example 48.45." : " in 'units'."));
            }
        }
    }
}
