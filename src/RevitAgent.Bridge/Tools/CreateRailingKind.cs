namespace RevitAgent.Bridge.Tools
{
    using System;
    using System.Collections.Generic;
    using System.Linq;
    using Autodesk.Revit.DB;
    using Autodesk.Revit.DB.Architecture;
    using RevitAgent.Bridge.Tools.Checks;
    using RevitAgent.Contracts.Bridge.Checks;
    using RevitAgent.Contracts.Bridge.ShopDrawing;
    using RevitAgent.Contracts.Bridge.Wire;
    using RevitAgent.Contracts.Protocol;

    /// <summary>
    /// The kind railing of model_create_elements: along a level path, which may lie on a host, or on all sides of a stair or ramp that has none.
    /// Lengths in here are feet from the internal origin.
    /// </summary>
    internal static class CreateRailingKind
    {
        public const string Kind = "railing";

        public static readonly Dictionary<string, Func<CreateItem, IEnumerable<Element>>> Handlers = new Dictionary<string, Func<CreateItem, IEnumerable<Element>>>
        {
            { Kind, MakeRailings },
        };

        /// <summary>The railing type with this id or name, for kind family_type; null when there is none.</summary>
        public static RailingType? TypeNamed(Document doc, object? key)
        {
            var text = WireValues.AsString(key)?.Trim();
            return Find.Types(doc, typeClass: typeof(RailingType)).Cast<RailingType>()
                .FirstOrDefault(t => new[] { t.Name, Find.TypeName(t), Ids.Of(t.Id).ToString(System.Globalization.CultureInfo.InvariantCulture) }.Contains(text, StringComparer.OrdinalIgnoreCase));
        }

        /// <summary>Compares path, height and level after the commit, and fills the rows with what Revit built.</summary>
        public static void Compare(ReadBack.Case c)
        {
            var unit = CheckUnit.Of(c.Item.Unit!.Name)!;
            var asked = c.Place.Points == null ? null : new RailingPath(c.Place.Points.Select(ModelSource.Of).ToList());
            foreach (var railing in c.Elements.OfType<Railing>())
            {
                var (check, path) = (c.Check(railing), railing.GetPath().ToList());
                var (offset, length) = (railing.get_Parameter(BuiltInParameter.STAIRS_RAILING_HEIGHT_OFFSET)?.AsDouble(), path.Sum(p => p.Length));
                var level = c.Doc.GetElement(railing.get_Parameter(BuiltInParameter.STAIRS_RAILING_BASE_LEVEL_PARAM)?.AsElementId() ?? railing.LevelId) as Level;
                if (asked != null)
                {
                    check.Length("path_length", asked.Length, length);
                    if (!asked.Closed && path.Count > 0)
                    {
                        check.Point("start", Flat(c.Place.Points![0]), Flat(path[0].GetEndPoint(0)));
                        check.Point("end", Flat(c.Place.Points[c.Place.Points.Count - 1]), Flat(path[path.Count - 1].GetEndPoint(1)));
                    }

                    if (!railing.HasHost && level != null)
                    {
                        check.Text("level", c.Place.Level!.Name, level.Name);
                        if (!c.SetMovesIt)
                        {
                            check.Length("elevation", c.Place.Points![0].Z - c.Place.Level.ProjectElevation, offset);
                        }
                    }
                }

                var type = c.Doc.GetElement(railing.GetTypeId()) as RailingType;
                var hasTop = type != null && type.get_Parameter(BuiltInParameter.RAILING_SYSTEM_HAS_TOP_RAIL)?.AsInteger() != 0;
                var ofType = hasTop ? type!.TopRailHeight : (double?)null;
                var top = c.Doc.GetElement(railing.TopRail)?.get_BoundingBox(null)?.Max.Z;
                var row = new WireObject
                {
                    { "railing", Ids.Of(railing.Id) }, { "type", type == null ? null : Find.TypeName(type) }, { "path_length", unit.Length(length) }, { "segments", path.Count }, { "top_rail_height", InUnit(ofType) },
                };
                if (railing.HasHost)
                {
                    row["host"] = Ids.Of(railing.HostId); // it carries the railing up and down, so there is no one height above the path
                    row["top_rail_z"] = InUnit(top);
                }
                else
                {
                    var measured = top - level?.ProjectElevation - offset;
                    row["top_rail_measured"] = InUnit(measured);
                    if (RailingPath.HeightNote(ofType, measured, unit) is { } note)
                    {
                        c.Item.Notes.Add(note);
                    }
                }

                c.Item.Rows.Add(row);
            }

            object? InUnit(double? feet) => feet == null ? null : (object)unit.Length(feet.Value);
        }

        private static IEnumerable<Element> MakeRailings(CreateItem item)
        {
            _ = item.Unit ?? throw LengthUnit.Missing("the path of a railing");
            var (type, host) = (CreateModelKinds.TypeOf<RailingType>(item, ElementTypeGroup.StairsRailingType), HostOf(item));
            return item.Has("points") ? new Element[] { Along(item, type, host) }
                : OnAllSides(item, type, host ?? throw ToolArgs.Invalid("a railing needs 'points', its path, or 'element': a stair or ramp without railings."));
        }

        private static Element? HostOf(CreateItem item)
        {
            if (!item.Has("element") && !item.Has("element_items"))
            {
                return null;
            }

            var ids = item.IdList("element");
            if (ids.Count != 1)
            {
                throw ToolArgs.Invalid(ids.Count > 1
                    ? "a railing has one host: pass one id in 'element', and one item per railing."
                    : "'element_items' names an item that has made nothing yet: a stair is built at the end of its call, with railings of its own. Change those, or pass its id in the next call.");
            }

            return item.Doc.GetElement(Ids.Make(ids[0])) ?? throw new BridgeToolException(GatewayErrorCodes.NotFound, "No element with id " + ids[0] + " in '" + item.Doc.Title + "'.");
        }

        private static Railing Along(CreateItem item, RailingType type, Element? host)
        {
            var (doc, unit) = (item.Doc, CheckUnit.Of(item.Unit!.Name)!);
            var (level, points) = CreateModelKinds.Place(item, 2, host: host);
            var path = new RailingPath(points.Select(ModelSource.Of).ToList());
            if (path.Problem(unit) is { } problem)
            {
                throw ToolArgs.Invalid(problem + ".");
            }

            XYZ OnLevel(P3 p) => new XYZ(p.X, p.Y, level.ProjectElevation);
            var loop = CurveLoop.Create(path.Segments.Select(s => (Curve)Line.CreateBound(OnLevel(s.From), OnLevel(s.To))).ToList());
            if (!Railing.IsValidPathForRailing(loop))
            {
                throw ToolArgs.Invalid("Revit takes no railing along this path: it must be one unbroken line in which at most two segments meet at a point.");
            }

            var railing = Railing.Create(doc, loop, type.Id, level.Id) ?? throw new BridgeToolException(GatewayErrorCodes.Conflict, "Revit made no railing along this path and gave no reason.");
            var offset = points[0].Z - level.ProjectElevation;
            if (Math.Abs(offset) > CreateModelKinds.Millimeter / 100 && !CreateModelKinds.TrySet(railing, BuiltInParameter.STAIRS_RAILING_HEIGHT_OFFSET, offset))
            {
                throw ToolArgs.Invalid("Revit does not let this railing stand " + CreateModelKinds.Num(item, offset) + " above level '" + level.Name + "'. Leave out the height, or pass a level at this height.");
            }

            if (host != null)
            {
                if (!railing.RailingCanBeHostedByElement(host.Id))
                {
                    throw ToolArgs.Invalid("element " + Ids.Of(host.Id) + " (" + host.Category?.Name + ") carries no railing: the host is a stair, ramp, floor, slab edge, wall or roof. Without 'element' the railing stands on its level.");
                }

                railing.HostId = host.Id;
            }

            return railing;
        }

        /// <summary>Railings on both sides of a stair or ramp, as Revit itself makes them for a new stair.</summary>
        private static IEnumerable<Element> OnAllSides(CreateItem item, RailingType type, Element host)
        {
            var doc = item.Doc;
            if (!Railing.IsValidHostForNewRailing(doc, host.Id))
            {
                var there = host is Stairs stairs ? stairs.GetAssociatedRailings().ToList()
                    : new FilteredElementCollector(doc).OfClass(typeof(Railing)).Cast<Railing>().Where(r => r.HostId == host.Id).Select(r => r.Id).ToList();
                throw new BridgeToolException(GatewayErrorCodes.Conflict, there.Count == 0
                    ? "element " + Ids.Of(host.Id) + " (" + host.Category?.Name + ") gets no railings on its sides, only a stair or ramp does: pass 'points', the path."
                    : "element " + Ids.Of(host.Id) + " has railings already: " + string.Join(", ", there.Select(Ids.Of)) + ". Give them another Type with model_set_values, delete them first, or pass 'points' for one more.");
            }

            var made = Railing.Create(doc, host.Id, type.Id, RailingPlacementPosition.Treads);
            return made.Count > 0 ? made.Select(id => doc.GetElement(id)).ToList()
                : throw new BridgeToolException(GatewayErrorCodes.Conflict, "Revit made no railing on element " + Ids.Of(host.Id) + " and gave no reason. Pass 'points', the path.");
        }

        private static double[] Flat(XYZ p) => new[] { p.X, p.Y };
    }
}
