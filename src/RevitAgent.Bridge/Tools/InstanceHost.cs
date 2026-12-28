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
        private static readonly BuiltInCategory[] LevelHosts = { BuiltInCategory.OST_Floors, BuiltInCategory.OST_Ceilings, BuiltInCategory.OST_Roofs };

        public static bool IsOpening(FamilySymbol symbol) => CategoryOf(symbol) is "OST_Doors" or "OST_Windows";

        /// <summary>
        /// The element whose face is meant by the points of a work-plane-based family; null when it stays on its level. Only sockets, switches and
        /// lamps look for a wall (<see cref="FaceNear.SeeksWall"/>); that a lamp or socket made for a face has none is told in the place of the
        /// item, and so it is for an air terminal without a ceiling. Everything else made for a face lies flat. What is only based on a work plane lies on a level just as well: of these only
        /// sockets and the like look for a wall, because a lamp or a sprinkler of that kind hangs from its plane as it is.
        /// </summary>
        public static Element? OfFace(CreateItem item, FamilySymbol symbol, List<XYZ> points)
        {
            var isMadeForIt = BehaviorOf(symbol) == FamilyHostingBehavior.Face;
            if (!isMadeForIt && !(points.Count == 1 && FaceNear.IsSocket(CategoryOf(symbol))))
            {
                return null;
            }

            if (!FaceNear.SeeksWall(CategoryOf(symbol)))
            {
                return LevelFace(item, points, FaceNear.Hangs(CategoryOf(symbol)));
            }

            if (Nearest(item, points, isMadeForIt ? AnyHost : OnlyWalls, noFloor: true) is { } found)
            {
                Tell(item, found.Host, found.Face.HasNoSide);
                return found.Host;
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

        /// <summary>The floor, roof or ceiling on whose level face a sink, a basin or the like lies; null for the plane of its level. A wall beside it is only told.</summary>
        /// <param name="hangs">An air terminal or a sprinkler: without a face it is not as asked.</param>
        private static Element? LevelFace(CreateItem item, List<XYZ> points, bool hangs)
        {
            var wall = Nearest(item, points, OnlyWalls, noFloor: false);
            var found = Nearest(item, points, LevelHosts, noFloor: false, onlyLevel: true, hangs);
            if (found is { } level)
            {
                item.Place.Flat = true;
                Tell(item, level.Host, noSide: false);
            }
            else if (hangs)
            {
                item.Place.NoFace = "no ceiling, floor or roof has a face within " + CreateModelKinds.Num(item, FaceNear.Reach) + " of the point, so it lies on a horizontal plane; pass a point on the face, or its host as 'element'.";
            }

            if (wall is { } near)
            {
                var z = points[0].Z - (found is { } on ? (on.Face.LooksUp ? on.Face.Off : -on.Face.Off) : 0);
                item.Notes.Add(FaceNear.LiesFlat(CreateModelKinds.Num(item, z), Ids.Of(near.Host.Id), near.Face.Off < 0 ? null : CreateModelKinds.Num(item, near.Face.Off)));
            }

            return found?.Host;
        }

        /// <summary>The host of a family that is made for walls, floors, ceilings or roofs and is not cut in like a door; null when none is near.</summary>
        public static Element? OfKind(CreateItem item, FamilySymbol symbol, XYZ point)
        {
            if (IsOpening(symbol) || !(CategoryFor(symbol) is { } category))
            {
                return null;
            }

            var found = Nearest(item, new List<XYZ> { point }, new[] { category }, noFloor: false);
            if (found is { } host)
            {
                Tell(item, host.Host, host.Face.HasNoSide);
            }

            return found?.Host;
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
        /// The first point that the nearest face of its host moved farther than such a face explains: the point lies in a hole of the wall, past its
        /// end, or far from it. Null when all are where they were asked.
        /// </summary>
        public static (XYZ Asked, XYZ Got, string Why)? Moved(CreateItem item, Element host, List<XYZ> points, Face face, List<IntersectionResult> hits)
        {
            var hasHeight = item.Has("elevation") || DesignReader.HasZ(item.Key("points"));
            for (var i = 0; i < points.Count; i++)
            {
                var normal = face.ComputeNormal(hits[i].UVPoint);
                var isBroad = IsBroad(host, points[i], normal);
                if (Math.Abs(normal.Z) > 0.1 && isBroad && !hasHeight)
                {
                    continue; // the ceiling gives the height, nobody asked for another
                }

                var near = new FaceNear(host is Wall, (points[i] - hits[i].XYZPoint).DotProduct(normal), Thickness(host));
                if (!near.Explains(isBroad))
                {
                    var by = CreateModelKinds.Num(item, hits[i].Distance);
                    return (points[i], hits[i].XYZPoint, isBroad
                        ? "the nearest face of its host is " + by + " from the point: pass a point on the face, or another 'element'."
                        : "the face at the point is cut away or ends before it, so the family went " + by + " sideways onto the edge there: look for a hole or for another family at this place, or pass another point.");
                }
            }

            return null;
        }

        /// <summary>
        /// Where a family of a design stands on this host in a finished model. The family itself, or another one, can have cut the face away at its
        /// point: then the plane of the face counts and not the side of the hole.
        /// </summary>
        public static List<XYZ> OnFace(CreateItem item, Element host, List<XYZ> points)
        {
            var nearest = CreateModelKinds.NearestFace(item.Faces, host, points, item.Place.Flat);
            if (nearest is { } found && Moved(item, host, points, found.Face, found.Hits) == null)
            {
                return found.Hits.Select(h => h.XYZPoint).ToList();
            }

            var planes = points.Select(p => OnPlane(item, host, p)).ToList();
            if (nearest == null && planes.Contains(null))
            {
                CreateModelKinds.FaceAt(item, host, points); // says why there is no face
            }

            return points.Select((p, i) => planes[i] ?? p).ToList();
        }

        /// <summary>The point on the plane of the nearest broad side of the host, whether the face is there or cut away; null when none is near.</summary>
        private static XYZ? OnPlane(CreateItem item, Element host, XYZ point)
        {
            var found = new List<(FaceNear Face, P3 Foot)>();
            foreach (var face in item.Faces.Of(host).Select(s => s.Face).OfType<PlanarFace>().Where(f => IsBroad(host, point, f.FaceNormal)))
            {
                var outline = face.GetBoundingBox();
                if (FaceNear.OnPlane(
                    ModelSource.Of(point), ModelSource.Of(face.Origin), ModelSource.Of(face.FaceNormal), ModelSource.Of(face.XVector), ModelSource.Of(face.YVector), (outline.Min.U, outline.Min.V), (outline.Max.U, outline.Max.V)) is { } at)
                {
                    found.Add((new FaceNear(host is Wall, at.Off, Thickness(host)), at.Foot));
                }
            }

            var index = FaceNear.Choose(found.Select(f => f.Face).ToList(), noFloor: false);
            return index < 0 ? null : new XYZ(found[index].Foot.X, found[index].Foot.Y, found[index].Foot.Z);
        }

        /// <summary>The broad side of a wall and not its end or the side of a hole; the upper or lower side of a floor, ceiling or roof and not its edge.</summary>
        private static bool IsBroad(Element host, XYZ point, XYZ normal)
        {
            var axis = host is Wall ? (host.Location as LocationCurve)?.Curve : null;
            var along = axis?.Project(CreateModelKinds.At(point, axis.GetEndPoint(0).Z)) is { } foot ? normal.DotProduct(axis!.ComputeDerivatives(foot.Parameter, false).BasisX.Normalize()) : 0;
            return FaceNear.IsBroad(host is Wall, IsSlab(host), normal.Z, along);
        }

        private static bool IsSlab(Element host) => host is Floor || host is Ceiling || host is RoofBase;

        /// <summary>How deep in its host a point may lie: anywhere in a wall, a column or a solid.</summary>
        private static double Thickness(Element host) => host is Wall wall ? (wall.WallType.Kind == WallKind.Curtain ? 0 : wall.Width) : IsSlab(host) ? 0 : double.PositiveInfinity;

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

            if (place.Moved is { } moved)
            {
                check.Point("point", new[] { moved.Asked.X, moved.Asked.Y, moved.Asked.Z }, new[] { moved.Got.X, moved.Got.Y, moved.Got.Z });
                check.Because(moved.Why);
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

        /// <param name="onlyLevel">Only faces count on which something can lie or from which it can hang, level or sloping.</param>
        private static (Element Host, FaceNear Face)? Nearest(CreateItem item, List<XYZ> points, BuiltInCategory[] categories, bool noFloor, bool onlyLevel = false, bool hangs = false)
        {
            var doc = item.Doc;
            if (doc.IsModifiable) // not in a check, which only reads
            {
                doc.Regenerate(); // a wall made by an earlier item has no shape before, and a host that was cut has its old one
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
                    || !(CreateModelKinds.NearestFace(item.Faces, e, points, onlyLevel) is { } nearest))
                {
                    continue;
                }

                var normals = nearest.Hits.Select(h => nearest.Face.ComputeNormal(h.UVPoint)).ToList();
                var off = nearest.Hits.Select((h, i) => (points[i] - h.XYZPoint).DotProduct(normals[i])).OrderByDescending(Math.Abs).First();
                hosts.Add(e);
                faces.Add(new FaceNear(e is Wall, off, e is Wall { WallType: { Kind: not WallKind.Curtain } } wall ? wall.Width : 0, !(e is Wall) && normals[0].Z > 0.1, e is Ceiling));
            }

            var index = onlyLevel ? FaceNear.ChooseLevel(faces, hangs) : FaceNear.Choose(faces, noFloor);
            return index < 0 ? ((Element, FaceNear)?)null : (hosts[index], faces[index]);
        }

        /// <summary>The side of the wall on which the body of the instance stands; null when it stands in the wall.</summary>
        internal static XYZ? SideOf(FamilyInstance instance, Wall wall)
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

        private static string? CategoryOf(Element e) => e.Category == null ? null : Ids.BuiltInCategoryName(e.Category.Id);
    }
}
