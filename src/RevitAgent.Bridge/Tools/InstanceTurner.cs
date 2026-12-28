namespace RevitAgent.Bridge.Tools
{
    using System;
    using Autodesk.Revit.DB;
    using RevitAgent.Contracts.Bridge;
    using RevitAgent.Contracts.Bridge.Checks;
    using RevitAgent.Contracts.Bridge.Wire;
    using RevitAgent.Contracts.Protocol;

    /// <summary>Turns a new family instance by 'rotation' and measures the turn; <see cref="InstanceTurn"/> says what the number means and what cannot be turned.</summary>
    internal static class InstanceTurner
    {
        private const string Property = "rotation";

        /// <summary>Reads 'rotation' and refuses the item when this instance cannot have one. To ask again when the face it stands on is known.</summary>
        /// <param name="normalZ">The z of the normal of that face, 0 in a wall; null when it stands on a level or in a view.</param>
        public static void Allow(CreateItem item, FamilySymbol symbol, double? normalZ)
        {
            if (!(item.Number(Property) is { } degrees))
            {
                return;
            }

            var refusal = InstanceTurn.Refusal(symbol.Family.FamilyPlacementType.ToString(), InstanceHost.IsOpening(symbol), normalZ);
            if (refusal != null && !InstanceTurn.IsNone(degrees))
            {
                throw Refused(symbol, degrees, refusal);
            }

            item.Place.Turn = refusal == null ? degrees : (double?)null;
        }

        /// <summary>
        /// The same for what hangs on a wall. The wall gives its direction, so 'rotation' is accepted when it says the same, and refused with the right
        /// number when it does not.
        /// </summary>
        /// <param name="outward">The way out of the wall on the side of the family; null when that is not known.</param>
        public static void AllowOnWall(CreateItem item, FamilySymbol symbol, XYZ? outward)
        {
            item.Place.Turn = null;
            if (!(item.Number(Property) is { } degrees))
            {
                return;
            }

            var given = outward == null ? (double?)null : InstanceTurn.OfWall(outward.X, outward.Y);
            if (given is { } same && InstanceTurn.IsSame(degrees, same))
            {
                return;
            }

            var told = given == null ? string.Empty : " On this side the wall gives " + given.Value.ToString(System.Globalization.CultureInfo.InvariantCulture) + ".";
            if (!InstanceTurn.IsNone(degrees))
            {
                throw Refused(symbol, degrees, InstanceTurn.Refusal(symbol.Family.FamilyPlacementType.ToString(), false, 0) + told);
            }

            if (given != null)
            {
                item.Notes.Add("rotation 0 not used: the wall gives the direction." + told);
            }
        }

        private static BridgeToolException Refused(FamilySymbol symbol, double degrees, string why) =>
            ToolArgs.Invalid("'" + Find.TypeName(symbol) + "' cannot be turned by " + degrees.ToString(System.Globalization.CultureInfo.InvariantCulture) + " degrees: " + why);

        /// <summary>The direction for the x axis of a family on a face that is not upright, or on a level plane.</summary>
        public static XYZ Direction(CreateItem item, XYZ normal)
        {
            var way = InstanceTurn.InFace(new P3(normal.X, normal.Y, normal.Z), item.Place.Turn ?? 0);
            return new XYZ(way.X, way.Y, way.Z);
        }

        /// <summary>Turns the instance about its insertion point until its measured heading is the asked one.</summary>
        public static void Turn(CreateItem item, FamilyInstance instance)
        {
            if (!(item.Place.Turn is { } asked))
            {
                return;
            }

            var doc = item.Doc;
            doc.Regenerate();
            var left = Left(asked, instance);
            if (left is { } degrees && Math.Abs(degrees) > Comparison.AngleTolerance / 10)
            {
                var at = (instance.Location as LocationPoint)?.Point ?? item.Place.Points![0];
                try
                {
                    ElementTransformUtils.RotateElement(doc, instance.Id, Line.CreateBound(at, at + Up(instance)), degrees * Math.PI / 180);
                    doc.Regenerate();
                }
                catch (Autodesk.Revit.Exceptions.ApplicationException ex)
                {
                    throw NotTurned(instance, asked, ModelEdit.Reason(ex));
                }

                left = Left(asked, instance);
            }

            if (left == null || Math.Abs(left.Value) > Comparison.AngleTolerance)
            {
                throw NotTurned(instance, asked, left == null ? "its x axis points up or down" : "Revit gave no error, but it is still " + Math.Round(Math.Abs(left.Value), 2) + " degrees off");
            }
        }

        /// <summary>The 'rotation' of a design against the instance in the model. What model_create_elements would refuse to turn is not compared.</summary>
        public static void CompareDesign(ReadBack.Case c, Comparison check, FamilyInstance f)
        {
            if (!(c.Item.Number(Property) is { } asked))
            {
                return;
            }

            var placement = f.Symbol.Family.FamilyPlacementType;
            var wall = placement == FamilyPlacementType.OneLevelBasedHosted ? f.Host as Wall : null;
            var normal = placement == FamilyPlacementType.WorkPlaneBased ? f.GetTransform().BasisZ : wall != null ? InstanceHost.SideOf(f, wall) : null;
            var normalZ = wall != null ? 0 : normal?.Z;
            if (InstanceTurn.Refusal(placement.ToString(), InstanceHost.IsOpening(f.Symbol), normalZ) is not { } refusal)
            {
                InstanceTurn.CompareDesign(check, asked, Heading(f));
            }
            else if (!InstanceTurn.IsNone(asked) && normal != null && !InstanceHost.IsOpening(f.Symbol))
            {
                InstanceTurn.CompareDesign(check, asked, InstanceTurn.OfWall(normal.X, normal.Y));
            }
            else if (!InstanceTurn.IsNone(asked))
            {
                c.Gaps?.Add(refusal, Property);
            }
        }

        /// <summary>The heading of the instance in degrees, seen from above or in the view it is drawn in; null when it has none.</summary>
        public static double? Heading(FamilyInstance instance)
        {
            var axis = instance.GetTransform().BasisX;
            return ViewOf(instance) is { } view
                ? InstanceTurn.Heading(axis.DotProduct(view.RightDirection), axis.DotProduct(view.UpDirection), instance.HandFlipped)
                : InstanceTurn.Heading(axis.X, axis.Y, instance.HandFlipped);
        }

        private static double? Left(double asked, FamilyInstance instance) => Heading(instance) is { } now ? InstanceTurn.Left(asked, now) : (double?)null;

        private static XYZ Up(FamilyInstance instance) => ViewOf(instance) is { } view ? view.RightDirection.CrossProduct(view.UpDirection) : XYZ.BasisZ;

        private static View? ViewOf(FamilyInstance instance) => instance.ViewSpecific ? instance.Document.GetElement(instance.OwnerViewId) as View : null;

        private static BridgeToolException NotTurned(FamilyInstance instance, double asked, string why) => new BridgeToolException(
            GatewayErrorCodes.Conflict,
            "Revit did not turn '" + Find.TypeName(instance.Symbol) + "' to " + asked.ToString(System.Globalization.CultureInfo.InvariantCulture) + " degrees here: " + why + ". Leave out 'rotation', or pass another host or place.");
    }
}
