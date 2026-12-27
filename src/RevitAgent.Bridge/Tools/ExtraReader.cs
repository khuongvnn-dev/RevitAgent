namespace RevitAgent.Bridge.Tools
{
    using System;
    using System.Collections.Generic;
    using System.Linq;
    using Autodesk.Revit.DB;
    using RevitAgent.Bridge.Tools.Checks;
    using RevitAgent.Contracts.Bridge.Checks;

    /// <summary>
    /// Asks the finished elements whether the properties that nothing used are true of them; <see cref="Extras"/> judges. What is not true, or what
    /// no element can tell, is counted as a difference and named in a note.
    /// </summary>
    internal static class ExtraReader
    {
        public static void Settle(ReadBack.Case c)
        {
            var extras = c.Item.Extras;
            if (extras.Count == 0)
            {
                return;
            }

            var elements = c.Elements.Where(e => e != null).ToList();
            var ignored = new List<string>();
            foreach (var name in extras)
            {
                var value = c.Item.Key(name);
                if (!LeftOut.Asks(name, value))
                {
                    ignored.Add(name);
                }
                else if (Extras.Judge(new LeftOut(name, value, "ignored: this " + c.Kind + " has no use for it"), elements.Select(e => Try(e, name)), c.Item.Unit?.ToFeet(1)) is { } left)
                {
                    ignored.Add(name);
                    c.Item.LeftOut.Add(left);
                }
            }

            if (ignored.Count > 0)
            {
                c.Item.Notes.Add("ignored, not used for this item: '" + string.Join("', '", ignored) + "'.");
            }
        }

        private static ExtraFact? Try(Element e, string name)
        {
            try
            {
                return Of(e, name);
            }
            catch (Autodesk.Revit.Exceptions.ApplicationException)
            {
                return null; // this element cannot tell
            }
        }

        private static ExtraFact? Of(Element e, string name)
        {
            var type = e as ElementType ?? e.Document.GetElement(e.GetTypeId()) as ElementType;
            switch (name)
            {
                case "name":
                    return new ExtraFact(new[] { Describe.SafeName(e) }.Concat(TypeNames(type)).Concat(new[] { SystemName(e), Mark(e) }));
                case "number":
                    return new ExtraFact(new[] { (e as ViewSheet)?.SheetNumber, (e as SpatialElement)?.Number, Mark(e) });
                case "type":
                    return new ExtraFact(e is Family family
                        ? family.GetFamilySymbolIds().Select(id => e.Document.GetElement(id)).OfType<ElementType>().SelectMany(TypeNames).Concat(new[] { family.Name })
                        : TypeNames(type));
                case "path":
                    return new ExtraFact(new[] { e is Family file ? file.Name : (type as FamilySymbol)?.FamilyName });
                case "category":
                    return (e as Family)?.FamilyCategory is { } own ? CategoryFact(own) : e.Category is { } category ? CategoryFact(category) : null;
                case "level":
                    return Named(LevelOf(e));
                case "system":
                    var systemType = SystemType(e);
                    return new ExtraFact(new[] { systemType?.Name, systemType == null ? null : Id(systemType.Id), systemType == null ? null : Find.TypeName(systemType), SystemName(e) }
                        .Concat(new[] { e.get_Parameter(BuiltInParameter.RBS_SYSTEM_CLASSIFICATION_PARAM)?.AsString() }));
                case "view":
                    return e.ViewSpecific ? Named(e.Document.GetElement(e.OwnerViewId)) : null;
                case "sheet":
                    return e.ViewSpecific && e.Document.GetElement(e.OwnerViewId) is ViewSheet sheet ? new ExtraFact(new[] { sheet.SheetNumber, sheet.Name, Id(sheet.Id) }) : null;
                case "element":
                    return e is FamilyInstance { Host: { } host } instance ? new ExtraFact(new[] { InstanceHost.HostId(instance)?.ToString(System.Globalization.CultureInfo.InvariantCulture), Id(host.Id) }) : null;
                case "material":
                    var materials = e.GetMaterialIds(false).Select(id => e.Document.GetElement(id)).Where(m => m != null).ToList();
                    return new ExtraFact(materials.SelectMany(m => new[] { m.Name, Id(m.Id) }), materials.Count == 0 ? null : string.Join(", ", materials.Select(m => m.Name).Take(5)));
                case "thickness":
                    return Feet((e as Wall)?.Width ?? (type as HostObjAttributes)?.GetCompoundStructure()?.GetWidth());
                case "width":
                    return Feet((e as Wall)?.Width ?? Length(e, Widths) ?? (type == null ? null : Length(type, Widths)));
                case "height":
                    return Feet(Length(e, Heights) ?? (type == null ? null : Length(type, Heights)));
                case "diameter":
                    return Feet(Length(e, Diameters) ?? (type == null ? null : Length(type, Diameters)));
                case "elevation":
                    return Lowest(e) is { } z && LevelOf(e) is { } level ? new ExtraFact(z - level.ProjectElevation) : null;
                default:
                    return null;
            }
        }

        private static readonly BuiltInParameter[] Widths = { BuiltInParameter.FAMILY_WIDTH_PARAM, BuiltInParameter.RBS_CURVE_WIDTH_PARAM, BuiltInParameter.RBS_CABLETRAY_WIDTH_PARAM };

        private static readonly BuiltInParameter[] Heights = { BuiltInParameter.WALL_USER_HEIGHT_PARAM, BuiltInParameter.RBS_CURVE_HEIGHT_PARAM, BuiltInParameter.RBS_CABLETRAY_HEIGHT_PARAM, BuiltInParameter.FAMILY_HEIGHT_PARAM };

        private static readonly BuiltInParameter[] Diameters = { BuiltInParameter.RBS_PIPE_DIAMETER_PARAM, BuiltInParameter.RBS_CURVE_DIAMETER_PARAM, BuiltInParameter.RBS_CONDUIT_DIAMETER_PARAM };

        private static IEnumerable<string?> TypeNames(ElementType? type) => type == null ? new string?[0] : new[] { Find.TypeName(type), type.Name, type.FamilyName, Id(type.Id) };

        private static string? SystemName(Element e) => e.get_Parameter(BuiltInParameter.RBS_SYSTEM_NAME_PARAM)?.AsString();

        private static ElementType? SystemType(Element e) =>
            (e.get_Parameter(BuiltInParameter.RBS_PIPING_SYSTEM_TYPE_PARAM) ?? e.get_Parameter(BuiltInParameter.RBS_DUCT_SYSTEM_TYPE_PARAM))?.AsElementId() is { } id ? e.Document.GetElement(id) as ElementType : null;

        private static string? Mark(Element e) => e.get_Parameter(BuiltInParameter.ALL_MODEL_MARK)?.AsString();

        /// <summary>The level of the element; of a family without one that of its host.</summary>
        private static Level? LevelOf(Element e) => LevelReader.LevelOf(e) ?? (e is FamilyInstance { Host: { } host } ? host as Level ?? LevelReader.LevelOf(host) : null);

        /// <summary>The height of the point or of the lower end of the line where it stands.</summary>
        private static double? Lowest(Element e) => e is FamilyInstance instance ? CreateModelKinds.Ends(instance).Select(p => (double?)p.Z).DefaultIfEmpty(null).Min()
            : e.Location is LocationPoint place ? place.Point.Z
            : e.Location is LocationCurve { Curve: { IsBound: true } line } ? Math.Min(line.GetEndPoint(0).Z, line.GetEndPoint(1).Z) : (double?)null;

        private static ExtraFact? Named(Element? e) => e == null ? null : new ExtraFact(new[] { e.Name, Id(e.Id) });

        private static ExtraFact CategoryFact(Category category) => new ExtraFact(new[] { category.Name, Ids.BuiltInCategoryName(category.Id), Id(category.Id) });

        private static ExtraFact? Feet(double? feet) => feet is { } known ? new ExtraFact(known) : null;

        private static double? Length(Element e, IEnumerable<BuiltInParameter> names) =>
            names.Select(n => e.get_Parameter(n)).Where(p => p is { StorageType: StorageType.Double, HasValue: true }).Select(p => (double?)p!.AsDouble()).FirstOrDefault();

        private static string Id(ElementId id) => Ids.Of(id).ToString(System.Globalization.CultureInfo.InvariantCulture);
    }
}
