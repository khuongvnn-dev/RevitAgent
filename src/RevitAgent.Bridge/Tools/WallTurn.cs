namespace RevitAgent.Bridge.Tools
{
    using System;
    using System.Collections.Generic;
    using System.Linq;
    using Autodesk.Revit.DB;
    using RevitAgent.Contracts.Bridge.Checks;

    /// <summary>
    /// flip_facing of a wall: its layers change sides, the wall stays. Revit turns a wall about its Location Line, so one whose line is a face
    /// would jump by its thickness: for the turn the line is the middle of the wall, or of its core when the line belongs to the core. Where the
    /// body and the core were before is kept, to tell what moved.
    /// </summary>
    internal sealed class WallTurn
    {
        private const int CoreCenterline = 1;
        private const int CoreExterior = 4;

        private readonly ElementId _id;
        private readonly XYZ _outside;
        private readonly double? _middle;
        private readonly double? _coreAside;
        private readonly List<(ElementId Id, XYZ Facing)> _inserts;

        /// <summary>Reads the wall before it is turned.</summary>
        public WallTurn(Wall wall)
        {
            (_id, _outside, _middle) = (wall.Id, wall.Orientation, Middle(wall, wall.Orientation));
            _coreAside = CoreAside(wall.WallType);
            _inserts = wall.FindInserts(true, false, false, false).Select(id => wall.Document.GetElement(id)).OfType<FamilyInstance>().Select(f => (f.Id, f.FacingOrientation)).ToList();
        }

        public static void Turn(Wall wall)
        {
            var line = CreateModelKinds.Writable(wall, BuiltInParameter.WALL_KEY_REF_PARAM);
            var was = line?.AsInteger() ?? 0;
            if (was <= CoreCenterline)
            {
                wall.Flip();
                return;
            }

            line!.Set(was >= CoreExterior ? CoreCenterline : 0);
            wall.Document.Regenerate();
            wall.Flip();
            wall.Document.Regenerate();
            line.Set(was);
        }

        /// <summary>What moved with the turn, for the notes; null when nothing did.</summary>
        public string? Moved(Document doc)
        {
            if (!(doc.GetElement(_id) is Wall wall) || !(_middle is { } before) || !(Middle(wall, _outside) is { } after))
            {
                return null;
            }

            // The core lies on the other side of the middle now.
            var body = after - before;
            return OuterSideText.Moved(body, _coreAside is { } aside ? body - (2 * aside) : (double?)null);
        }

        /// <summary>The doors and windows that look to the other side now.</summary>
        public IEnumerable<long> Turned(Document doc) =>
            _inserts.Where(i => doc.GetElement(i.Id) is FamilyInstance now && now.FacingOrientation.DotProduct(i.Facing) < 0).Select(i => Ids.Of(i.Id));

        /// <summary>How far the middle of the core lies outside of the middle of the wall; null when the type does not tell.</summary>
        private static double? CoreAside(WallType type)
        {
            if (type.Kind != WallKind.Basic || !(type.GetCompoundStructure() is { } layers) || !layers.IsVerticallyHomogeneous())
            {
                return null;
            }

            var (outer, _, inner) = WallPlacement.Layers(type);
            return (inner - outer) / 2;
        }

        /// <summary>Where the middle of the body of a straight wall lies along <paramref name="across"/>; null when it has no flat faces.</summary>
        private static double? Middle(Wall wall, XYZ across)
        {
            if (wall.WallType.Kind != WallKind.Basic)
            {
                return null;
            }

            var faces = new[] { ShellLayerType.Exterior, ShellLayerType.Interior }.SelectMany(side => HostObjectUtils.GetSideFaces(wall, side)).Select(wall.GetGeometryObjectFromReference)
                .OfType<PlanarFace>().Where(f => Math.Abs(f.FaceNormal.DotProduct(across)) > 0.999).Select(f => f.Origin.DotProduct(across)).ToList();
            return faces.Count < 2 ? (double?)null : (faces.Min() + faces.Max()) / 2;
        }
    }
}
