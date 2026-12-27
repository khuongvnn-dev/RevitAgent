namespace RevitAgent.Bridge.Tools
{
    using System;
    using System.Collections.Generic;
    using System.Linq;
    using Autodesk.Revit.DB;
    using RevitAgent.Bridge.Tools.Checks;
    using RevitAgent.Contracts.Bridge;
    using RevitAgent.Contracts.Bridge.Checks;
    using RevitAgent.Contracts.Bridge.Wire;

    /// <summary>
    /// Finds the wall, floor, ceiling or roof for a family that needs one when the item names none, and sees to it that the family stands on the
    /// side of the wall where its point lies. <see cref="FaceNear"/> decides which face is meant.
    /// </summary>
    internal static class InstanceHost
    {
        private const double SideFrom = 0.25; // of the thickness of the wall: what is nearer to the axis stands in the wall and on no side of it

        private static readonly BuiltInCategory[] AnyHost = { BuiltInCategory.OST_Walls, BuiltInCategory.OST_Floors, BuiltInCategory.OST_Ceilings, BuiltInCategory.OST_Roofs };
        private static readonly BuiltInCategory[] OnlyWalls = { BuiltInCategory.OST_Walls };

        public static bool IsOpening(FamilySymbol symbol) => CategoryOf(symbol) is "OST_Doors" or "OST_Windows";

        /// <summary>
        /// The element whose face is meant by the points of a work-plane-based family; null when it stays on its level. For a family made to lie on a
        /// face that is told in the place of the item. One that is only based on a work plane lies on a level just as well: of these only
        /// sockets, switches and the like look for a wall, because a lamp or a sprinkler of that kind hangs from its plane as it is.
        /// </summary>
        public static Element? OfFace(CreateItem item, FamilySymbol symbol, List<XYZ> points)
        {
            var isMadeForIt = BehaviorOf(symbol) == FamilyHostingBehavior.Face;
            if (!isMadeForIt && !(points.Count == 1 && IsSocket(symbol)))
            {
                return null;
            }

            var found = Nearest(item, points, isMadeForIt ? AnyHost : OnlyWalls, noFloor: IsSocket(symbol) || HangsOnWalls(symbol), out var noSide);
            if (found != null)
            {
                Tell(item, found, noSide);
                return found;
            }

            var near = "within " + CreateModelKinds.Num(item, FaceNear.Reach) + " of the point, so it lies on a horizontal plane";
            if (isMadeForIt)
            {
                item.Place.NoFace = "no wall, floor, ceiling or roof has a face " + near + "; pass a point on the face, or the wall as 'element'.";
            }
            else
            {
                item.Notes.Add("no wall is " + near + ".");
            }

            return null;
        }

        /// <summary>The host of a family that is made for walls, floors, ceilings or roofs and is not cut in like a door; null when none is near.</summary>
        public static Element? OfKind(CreateItem item, FamilySymbol symbol, XYZ point)
        {
            if (IsOpening(symbol) || !(CategoryFor(symbol) is { } category))
            {
                return null;
            }

            var found = Nearest(item, new List<XYZ> { point }, new[] { category }, noFloor: false, out var noSide);
            if (found != null)
            {
                Tell(item, found, noSide);
            }

            return found;
        }

        /// <summary>"no ceiling is within 100 mm of points[0]", for the message about a family without a host; null when its family does not say what it needs.</summary>
        public static string? NoneNear(CreateItem item, FamilySymbol symbol) => CategoryFor(symbol) is { } category
            ? "no " + DesignKinds.Word(category.ToString()) + " is within " + CreateModelKinds.Num(item, FaceNear.Reach) + " of points[0]"
            : null;

        /// <summary>
        /// Turns a family in a wall over when its body stands on the other side of the wall than its point. Revit does not look at the point for
        /// that. A point near the axis of the wall names no side.
        /// </summary>
        public static void FaceThePoint(CreateItem item, FamilyInstance instance, Wall wall, XYZ point)
        {
            if (!(SideAt(wall, point) is { } side))
            {
                return;
            }

            item.Place.Side = side;
            bool Wrong()
            {
                item.Doc.Regenerate();
                return SideOf(instance, wall) is { } now && now.DotProduct(side) < 0;
            }

            if (!Wrong())
            {
                return;
            }

            foreach (var (can, turn) in new (bool, Func<bool>)[] { (instance.CanFlipFacing, instance.flipFacing), (instance.CanRotate, instance.rotate) })
            {
                if (!can || !turn())
                {
                    continue;
                }

                if (!Wrong())
                {
                    return;
                }

                turn(); // it did not help: as before
            }
        }

        /// <summary>
        /// The host as a caller knows it: Revit puts a family into a member of a stacked wall, which is told as the stacked wall itself unless the
        /// member is what was <paramref name="named"/>.
        /// </summary>
        public static long? HostId(FamilyInstance f, ICollection<long>? named = null) => f.Host == null ? default(long?)
            : f.Host is Wall { IsStackedWallMember: true } part && named?.Contains(Ids.Of(part.Id)) != true ? Ids.Of(part.StackedWallOwnerId) : Ids.Of(f.Host.Id);

        /// <summary>What this class and <see cref="InstanceTurner"/> decided, measured on the finished instance.</summary>
        public static void Compare(ReadBack.Case c, Comparison check, FamilyInstance f)
        {
            var place = c.Place;
            if (place.Found is { } found)
            {
                check.Text("host", WireValues.AsString(Ids.Of(found)), HostId(f) is { } host ? WireValues.AsString(host) : null);
            }

            if (place.NoFace != null)
            {
                check.Value("host", false, "a face to stand on", null);
                check.Because(place.NoFace);
            }

            if (place.Normal is { } normal && InstanceTurn.IsVertical(normal.Z))
            {
                var stands = f.GetTransform();
                check.Side("front", ReadBack.Flat(normal), ReadBack.Flat(stands.BasisZ));
                check.Value("upright", stands.BasisY.Z > 0.999, true, stands.BasisY.Z > 0.999);
            }

            if (place.Side is { } side && f.Host is Wall wall && SideOf(f, wall) is { } now && !check.Side("side of its wall", ReadBack.Flat(side), ReadBack.Flat(now)))
            {
                check.Because("the point lies on the other side, and Revit did not let the family be turned over");
            }

            if (place.Turn is { } turn)
            {
                check.Angle("rotation", turn, InstanceTurner.Heading(f));
            }
        }

        private static void Tell(CreateItem item, Element host, bool noSide)
        {
            item.Place.Found = host.Id;
            item.Notes.Add("element not given: used the " + DesignKinds.Word(CategoryOf(host)) + " " + Ids.Of(host.Id) + " at the point"
                + (noSide ? ". The point is in the middle of the wall, so it could not tell the side: put it on the face you mean." : "."));
        }

        private static Element? Nearest(CreateItem item, List<XYZ> points, BuiltInCategory[] categories, bool noFloor, out bool noSide)
        {
            var doc = item.Doc;
            if (doc.IsModifiable) // not in a check, which only reads
            {
                doc.Regenerate(); // a wall made by an earlier item has no shape before
                item.Faces.Forget();
            }

            var reach = new XYZ(FaceNear.Reach, FaceNear.Reach, FaceNear.Reach);
            var low = new XYZ(points.Min(p => p.X), points.Min(p => p.Y), points.Min(p => p.Z)) - reach;
            var high = new XYZ(points.Max(p => p.X), points.Max(p => p.Y), points.Max(p => p.Z)) + reach;
            var hosts = new List<Element>();
            var faces = new List<FaceNear>();
            foreach (var e in new FilteredElementCollector(doc).WhereElementIsNotElementType().WherePasses(new ElementMulticategoryFilter(categories))
                .WherePasses(new BoundingBoxIntersectsFilter(new Outline(low, high))).Where(e => ModelSource.IsBuilt(e) && !(e is Wall { IsStackedWallMember: true })).OrderBy(e => e is Wall ? 0 : 1))
            {
                if ((!(e is Wall) && e.get_BoundingBox(null) is { } box && FaceNear.IsNeedless(faces, noFloor, box.Max.Z, low.Z + FaceNear.Reach))
                    || !(CreateModelKinds.NearestFace(item.Faces, e, points) is { } nearest))
                {
                    continue;
                }

                var normals = nearest.Hits.Select(h => nearest.Face.ComputeNormal(h.UVPoint)).ToList();
                var off = nearest.Hits.Select((h, i) => (points[i] - h.XYZPoint).DotProduct(normals[i])).OrderByDescending(Math.Abs).First();
                hosts.Add(e);
                faces.Add(new FaceNear(e is Wall, off, e is Wall { WallType: { Kind: not WallKind.Curtain } } wall ? wall.Width : 0, !(e is Wall) && normals[0].Z > 0.1));
            }

            var index = FaceNear.Choose(faces, noFloor);
            noSide = index >= 0 && faces[index].HasNoSide;
            return index < 0 ? null : hosts[index];
        }

        /// <summary>The side of the wall on which the body of the instance stands; null when it stands in the wall.</summary>
        private static XYZ? SideOf(FamilyInstance instance, Wall wall)
        {
            var (volume, sum) = (0.0, XYZ.Zero);
            foreach (var solid in HostSolids.Solids(instance))
            {
                try
                {
                    sum += solid.ComputeCentroid().Multiply(solid.Volume);
                    volume += solid.Volume;
                }
                catch (Autodesk.Revit.Exceptions.ApplicationException)
                {
                    return null; // known only in part: no judgement
                }
            }

            return volume > 0 ? SideAt(wall, sum.Divide(volume)) : null;
        }

        private static XYZ? SideAt(Wall wall, XYZ point)
        {
            if (wall.WallType.Kind == WallKind.Curtain || !(wall.Location is LocationCurve { Curve: { } axis }) || !(axis.Project(CreateModelKinds.At(point, axis.GetEndPoint(0).Z)) is { } foot))
            {
                return null;
            }

            var way = point - foot.XYZPoint;
            var flat = new XYZ(way.X, way.Y, 0);
            return flat.GetLength() > wall.Width * SideFrom ? flat.Normalize() : null;
        }

        private static BuiltInCategory? CategoryFor(FamilySymbol symbol) => BehaviorOf(symbol) switch
        {
            FamilyHostingBehavior.Wall => BuiltInCategory.OST_Walls,
            FamilyHostingBehavior.Floor => BuiltInCategory.OST_Floors,
            FamilyHostingBehavior.Ceiling => BuiltInCategory.OST_Ceilings,
            FamilyHostingBehavior.Roof => BuiltInCategory.OST_Roofs,
            _ => null,
        };

        private static FamilyHostingBehavior? BehaviorOf(FamilySymbol symbol) =>
            symbol.Family.get_Parameter(BuiltInParameter.FAMILY_HOSTING_BEHAVIOR) is { StorageType: StorageType.Integer } p ? (FamilyHostingBehavior)p.AsInteger() : (FamilyHostingBehavior?)null;

        private static bool IsSocket(FamilySymbol symbol) => CategoryOf(symbol) is "OST_ElectricalFixtures" or "OST_ElectricalEquipment" or "OST_LightingDevices" or "OST_DataDevices"
            or "OST_CommunicationDevices" or "OST_FireAlarmDevices" or "OST_SecurityDevices" or "OST_NurseCallDevices" or "OST_TelephoneDevices";

        /// <summary>Lamps, grilles and sprinklers: a point near a wall and near the floor means the wall.</summary>
        private static bool HangsOnWalls(FamilySymbol symbol) => !IsOpening(symbol) && DesignKinds.HostDecidesHeight(CategoryOf(symbol));

        private static string? CategoryOf(Element e) => e.Category == null ? null : Ids.BuiltInCategoryName(e.Category.Id);
    }
}
