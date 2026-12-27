namespace RevitAgent.Bridge.Tools
{
    using System;
    using System.Collections.Generic;
    using System.Linq;
    using Autodesk.Revit.DB;
    using RevitAgent.Contracts.Bridge;
    using RevitAgent.Contracts.Bridge.Mep;
    using RevitAgent.Contracts.Bridge.Wire;

    /// <summary>
    /// Read-only member paths for model_query_elements ("@GetBoxCenter", "@ViewId.Scale", "@BoundingBox(owner)", "@*").
    /// The allowlist policy, parser and walker are pure BCL in Contracts (MemberPaths.cs, linked as source); this file adds
    /// what needs the Revit API: the BoundingBox descriptor, ElementId resolution and the converters. Never opens a
    /// transaction and never calls a setter (ADR-008).
    /// </summary>
    internal static class MemberReader
    {
        /// <summary>Time budget for all member paths of one call, checked between evaluations.</summary>
        public static readonly TimeSpan Budget = TimeSpan.FromSeconds(30);

        public const string UnitsNote =
            "@ values: lengths in feet with mm alongside, plain numbers (unit internal) in feet, square feet or radians; viewport and sheet values (GetBoxCenter, GetBoxOutline, GetLabelOutline, " +
            "BoundingBox(owner) on a sheet) are paper space, so mm = paper mm; per-field errors are {error:{code, message}}.";

        /// <summary>One reader per tool call (shared budget and parse cache).</summary>
        public static MemberPathReader ForCall(ToolContext ctx, Document doc) =>
            new MemberPathReader(MemberReadPolicy.Revit, new RevitMemberHost(ctx, doc), new MemberPathBudget(Budget));
    }

    /// <summary>The Revit part of the member-path walker.</summary>
    internal sealed class RevitMemberHost : MemberHost
    {
        private static readonly MemberEntry[] BoundingBoxEntries =
        {
            new MemberEntry("BoundingBox", "descriptor", "BoundingBoxXYZ"),
            new MemberEntry("BoundingBox(owner)", "descriptor", "BoundingBoxXYZ"),
            new MemberEntry("BoundingBox(active)", "descriptor", "BoundingBoxXYZ"),
        };

        private readonly ToolContext _ctx;
        private readonly Document _doc;

        public RevitMemberHost(ToolContext ctx, Document doc)
        {
            _ctx = ctx;
            _doc = doc;
        }

        public override bool TryDescriptor(object target, MemberSegment segment, out object? value)
        {
            value = null;
            if (!(target is Element e) || !string.Equals(segment.Name, MemberPath.BoundingBoxDescriptor, StringComparison.Ordinal))
            {
                return false;
            }

            View? view = null;
            if (segment.Argument == "owner")
            {
                var ownerId = e.OwnerViewId;
                if (ownerId == null || ownerId == ElementId.InvalidElementId)
                {
                    throw new MemberPathFault(MemberPathErrors.Null, "Element " + Ids.Of(e.Id) + " has no owner view (a model element): use @BoundingBox.");
                }

                view = e.Document.GetElement(ownerId) as View
                    ?? throw new MemberPathFault(MemberPathErrors.NotFound, "The owner view " + Ids.Of(ownerId) + " of element " + Ids.Of(e.Id) + " is not a view in this document.");
            }
            else if (segment.Argument == "active")
            {
                var uiDoc = _ctx.App.ActiveUIDocument;
                if (uiDoc == null || !uiDoc.Document.Equals(e.Document))
                {
                    throw new MemberPathFault(MemberPathErrors.Null, "@BoundingBox(active) needs the element's document to be the active document.");
                }

                view = uiDoc.ActiveView;
            }

            value = e.get_BoundingBox(view);
            if (value == null)
            {
                throw new MemberPathFault(
                    MemberPathErrors.Null,
                    "@" + segment + " of element " + Ids.Of(e.Id) + " is null" + (view == null ? "." : " (not visible in view " + Ids.Of(view.Id) + ")."));
            }

            return true;
        }

        public override IEnumerable<MemberEntry> Descriptors(object target) => target is Element ? BoundingBoxEntries : Array.Empty<MemberEntry>();

        public override bool TryResolveId(object value, out object? resolved)
        {
            resolved = null;
            if (!(value is ElementId id))
            {
                return false;
            }

            if (id == ElementId.InvalidElementId)
            {
                throw new MemberPathFault(MemberPathErrors.Null, "The element id on this path is InvalidElementId (-1): there is no element to read.");
            }

            resolved = _doc.GetElement(id)
                ?? throw new MemberPathFault(MemberPathErrors.NotFound, "Element id " + Ids.Of(id) + " is not an element in '" + _doc.Title + "'" + (Ids.Of(id) < 0 ? " (a built-in category or parameter id?)." : "."));
            return true;
        }

        public override bool IsElement(Type type) => typeof(Element).IsAssignableFrom(type) || type == typeof(ElementId);

        public override string? WhyNotNow(object target, System.Reflection.MemberInfo member) =>
            MepCalculated.IsMember(member.DeclaringType?.Name, member.Name) || (MepCalculated.Enumerations.Contains(member.Name) && target is Element e && NetworkCalculation.Avoids(e))
                ? NetworkCalculation.WhyNot(_doc)
                : null;

        public override bool TryConvert(object value, MemberPathReader reader, int depth, out object? converted)
        {
            converted = Convert(value);
            return converted != null;
        }

        private static WireObject Xyz(XYZ p) => new WireObject
        {
            { "x", MemberUnits.Feet(p.X) },
            { "y", MemberUnits.Feet(p.Y) },
            { "z", MemberUnits.Feet(p.Z) },
            { "mm", new WireObject { { "x", MemberUnits.Mm(p.X) }, { "y", MemberUnits.Mm(p.Y) }, { "z", MemberUnits.Mm(p.Z) } } },
        };

        /// <summary>A unit direction: no millimetres.</summary>
        private static WireObject Direction(XYZ p) => (WireObject)MemberDirection.Of(Describe.Xyz(p))!;

        private static WireObject Uv(UV p) => new WireObject
        {
            { "u", MemberUnits.Feet(p.U) },
            { "v", MemberUnits.Feet(p.V) },
            { "mm", new WireObject { { "u", MemberUnits.Mm(p.U) }, { "v", MemberUnits.Mm(p.V) } } },
        };

        private static WireObject Box(XYZ min, XYZ max)
        {
            return new WireObject
            {
                { "min", Xyz(min) },
                { "max", Xyz(max) },
                { "size", Xyz(max - min) },
            };
        }

        private static WireObject TransformValue(Transform t) => new WireObject
        {
            { "origin", Xyz(t.Origin) },
            { "basis_x", Direction(t.BasisX) },
            { "basis_y", Direction(t.BasisY) },
            { "basis_z", Direction(t.BasisZ) },
            { "rotation_deg", MemberUnits.RotationDeg(t.BasisX.X, t.BasisX.Y) },
            { "scale", Describe.Round(t.Scale) },
            { "is_identity", t.IsIdentity },
        };

        private static WireObject CurveValue(Curve c)
        {
            var o = new WireObject { { "class", c.GetType().Name }, { "is_bound", c.IsBound } };
            if (c.IsBound)
            {
                o["start"] = Xyz(c.GetEndPoint(0));
                o["end"] = Xyz(c.GetEndPoint(1));
                o["length"] = MemberUnits.Feet(c.Length);
                o["length_mm"] = MemberUnits.Mm(c.Length);
            }

            switch (c)
            {
                case Arc arc:
                    o["center"] = Xyz(arc.Center);
                    o["radius"] = MemberUnits.Feet(arc.Radius);
                    o["radius_mm"] = MemberUnits.Mm(arc.Radius);
                    break;
                case Line line when !line.IsBound:
                    o["origin"] = Xyz(line.Origin);
                    o["direction"] = Direction(line.Direction);
                    break;
            }

            return o;
        }

        private object? Convert(object value)
        {
            switch (value)
            {
                case XYZ p:
                    return Xyz(p);
                case UV uv:
                    return Uv(uv);
                case BoundingBoxXYZ bb:
                    var box = Box(bb.Min, bb.Max);
                    box["enabled"] = bb.Enabled;
                    var t = bb.Transform;
                    box["transform"] = new WireObject
                    {
                        { "origin", Xyz(t.Origin) },
                        { "basis_x", Direction(t.BasisX) },
                        { "rotation_deg", MemberUnits.RotationDeg(t.BasisX.X, t.BasisX.Y) },
                    };
                    return box;
                case BoundingBoxUV buv:
                    return new WireObject
                    {
                        { "min", Uv(buv.Min) },
                        { "max", Uv(buv.Max) },
                        { "size", Uv(new UV(buv.Max.U - buv.Min.U, buv.Max.V - buv.Min.V)) },
                    };
                case Outline outline:
                    return Box(outline.MinimumPoint, outline.MaximumPoint);
                case Transform transform:
                    return TransformValue(transform);
                case Curve curve:
                    return CurveValue(curve);
                case ElementId id:
                    return IdValue(id);
                case Element e:
                    return new WireObject
                    {
                        { "id", Ids.Of(e.Id) },
                        { "name", Describe.SafeName(e) },
                        { "class", e.GetType().Name },
                        { "category", e.Category?.Name },
                    };
                case Category category:
                    return Describe.Category(category);
                case Parameter parameter:
                    return ParameterReader.Field(parameter, _doc);
                case Connector connector:
                    return ConnectorValue(connector);
                case ForgeTypeId forgeTypeId:
                    return forgeTypeId.TypeId;
                default:
                    return null;
            }
        }

        /// <summary>
        /// A connector of a pipe, duct, fitting or equipment. Revit throws for what a connector does not have (the radius of a
        /// rectangular one, the state of a logical one), so such a value is left out.
        /// </summary>
        private static WireObject ConnectorValue(Connector c)
        {
            var o = new WireObject { { "id", c.Id }, { "kind", c.ConnectorType.ToString() }, { "domain", c.Domain.ToString() } };
            void Add(string name, Func<object?> read)
            {
                try
                {
                    if (read() is { } value)
                    {
                        o[name] = value;
                    }
                }
                catch (Autodesk.Revit.Exceptions.ApplicationException)
                {
                    // this kind of connector has no such value
                }
            }

            Add("connected", () => c.IsConnected);
            Add("shape", () => c.Shape.ToString());
            Add("diameter_mm", () => c.Shape == ConnectorProfileType.Round ? MemberUnits.Mm(2 * c.Radius) : (object?)null);
            Add("width_mm", () => c.Shape == ConnectorProfileType.Round ? (object?)null : MemberUnits.Mm(c.Width));
            Add("height_mm", () => c.Shape == ConnectorProfileType.Round ? (object?)null : MemberUnits.Mm(c.Height));
            Add("origin", () => Xyz(c.Origin));
            return o;
        }

        private WireObject IdValue(ElementId id)
        {
            var value = Ids.Of(id);
            var o = new WireObject { { "id", value } };
            if (id == ElementId.InvalidElementId)
            {
                o["name"] = null;
                return o;
            }

            var target = _doc.GetElement(id);
            if (target != null)
            {
                o["name"] = Describe.SafeName(target);
            }
            else if (value < 0)
            {
                o["builtin"] = Ids.BuiltInCategoryName(id);
            }

            return o;
        }
    }
}
