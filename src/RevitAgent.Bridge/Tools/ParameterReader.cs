namespace RevitAgent.Bridge.Tools
{
    using System;
    using Autodesk.Revit.DB;
    using RevitAgent.Contracts.Bridge;
    using RevitAgent.Contracts.Bridge.Wire;

    /// <summary>
    /// Reads parameter values in a uniform shape: <c>value</c> = raw API value (doubles in Revit internal
    /// units, e.g. feet), <c>display</c> = Revit's formatted string in project units, and for measurable
    /// doubles <c>display_number</c> = the value converted to the project's display unit, with <c>unit</c> (in Revit's language) and
    /// <c>unit_id</c> (the same everywhere), and <c>metric</c> + <c>metric_unit</c> when the project's unit is another one. A yes/no
    /// parameter also has <c>yes_no</c>. <c>has_value</c> false: the parameter is empty, and a 0 in <c>value</c> means nothing.
    /// </summary>
    internal static class ParameterReader
    {
        public static string StorageName(StorageType st)
        {
            switch (st)
            {
                case StorageType.String: return "string";
                case StorageType.Integer: return "integer";
                case StorageType.Double: return "double";
                case StorageType.ElementId: return "element_id";
                default: return "none";
            }
        }

        /// <summary>What Revit has instead of a number for a flow or pressure that it could not calculate; other code would fail as a whole on it.</summary>
        public const string NotCalculated = "not calculated";

        /// <summary>Why the parameter gives no value now, in a few words: Revit is calculating it, or has no finite number for it. Null for all others.</summary>
        public static string? NoValue(Parameter p) =>
            NetworkCalculation.Short(p) ?? (p.StorageType == StorageType.Double && !QueryValue.IsFinite(p.AsDouble()) ? NotCalculated : null);

        public static object? RawValue(Parameter p)
        {
            if (NoValue(p) != null)
            {
                return null;
            }

            switch (p.StorageType)
            {
                case StorageType.String: return p.AsString();
                case StorageType.Integer: return p.AsInteger();
                case StorageType.Double: return p.AsDouble();
                case StorageType.ElementId: return Ids.OrNull(p.AsElementId());
                default: return null;
            }
        }

        public static string? Display(Parameter p)
        {
            try
            {
                return NoValue(p) != null ? null : p.StorageType == StorageType.String ? p.AsString() : p.AsValueString();
            }
            catch (Exception)
            {
                return null;
            }
        }

        public static ForgeTypeId? DisplayUnit(Parameter p, Document doc)
        {
            try
            {
                return Spec(p) is { } spec ? doc.GetUnits().GetFormatOptions(spec).GetUnitTypeId() : null;
            }
            catch (Exception)
            {
                return null;
            }
        }

        /// <summary>What a measured parameter measures (length, area, air flow); null for every other one.</summary>
        public static ForgeTypeId? Spec(Parameter p)
        {
            if (p.StorageType != StorageType.Double)
            {
                return null;
            }

            try
            {
                var spec = p.Definition?.GetDataType();
                return spec == null || spec.Empty() || !UnitUtils.IsMeasurableSpec(spec) ? null : spec;
            }
            catch (Exception)
            {
                return null;
            }
        }

        public static bool IsYesNo(Parameter p)
        {
            try
            {
                return p.StorageType == StorageType.Integer && p.Definition?.GetDataType() == SpecTypeId.Boolean.YesNo;
            }
            catch (Exception)
            {
                return false;
            }
        }

        /// <summary>Compact field value used by model_query_elements.</summary>
        public static WireObject Field(Parameter p, Document doc)
        {
            if (NoValue(p) is { } why)
            {
                return new WireObject { { "value", null }, { "display", null }, { "storage", StorageName(p.StorageType) }, { "note", why } };
            }

            var o = new WireObject
            {
                { "value", RawValue(p) },
                { "display", Display(p) },
                { "storage", StorageName(p.StorageType) },
            };
            if (!p.HasValue)
            {
                o["has_value"] = false;
            }

            AddUnit(o, p, doc);
            return o;
        }

        /// <summary>Full description used by model_get_element.</summary>
        public static WireObject Full(Parameter p, Document doc)
        {
            var def = p.Definition;
            var why = NoValue(p);
            var o = new WireObject
            {
                { "name", def?.Name },
                { "storage", StorageName(p.StorageType) },
                { "value", RawValue(p) },
                { "display", Display(p) },
                { "has_value", why == null && p.HasValue },
                { "read_only", p.IsReadOnly },
            };
            if (why == null)
            {
                AddUnit(o, p, doc);
            }
            else
            {
                o["note"] = why;
            }

            if (def is InternalDefinition internalDef && internalDef.BuiltInParameter != BuiltInParameter.INVALID)
            {
                o["builtin"] = internalDef.BuiltInParameter.ToString();
            }

            if (p.IsShared)
            {
                o["shared_guid"] = p.GUID.ToString();
            }

            try
            {
                var dataType = def?.GetDataType();
                if (dataType != null && !dataType.Empty())
                {
                    o["data_type"] = dataType.TypeId;
                }
            }
            catch (Exception)
            {
            }

            var group = GroupLabel(def);
            if (group != null)
            {
                o["group"] = group;
            }

            if (p.StorageType == StorageType.ElementId)
            {
                var target = p.AsElementId();
                if (target != null && target != ElementId.InvalidElementId)
                {
                    var e = doc.GetElement(target);
                    if (e != null)
                    {
                        o["element_name"] = Describe.SafeName(e);
                    }
                }
            }

            return o;
        }

        private static void AddUnit(WireObject o, Parameter p, Document doc)
        {
            if (IsYesNo(p) && p.HasValue)
            {
                o["yes_no"] = p.AsInteger() != 0;
            }

            var unit = DisplayUnit(p, doc);
            if (unit == null)
            {
                return;
            }

            try
            {
                o["display_number"] = Describe.Round(UnitUtils.ConvertFromInternalUnits(p.AsDouble(), unit));
                o["unit"] = LabelUtils.GetLabelForUnit(unit);
                o["unit_id"] = UnitNames.Of(unit.TypeId);
                if (p.HasValue && Quantity.Of(doc, Spec(p)!) is { IsMetric: false } q && q.InMetric(p.AsDouble()) is { } metric)
                {
                    o["metric"] = Describe.Round(metric);
                    o["metric_unit"] = q.MetricSymbol;
                }
            }
            catch (Exception)
            {
            }
        }

        private static string? GroupLabel(Definition? def)
        {
            if (def == null)
            {
                return null;
            }

            try
            {
#if REVIT2024_OR_GREATER
                var g = def.GetGroupTypeId();
                return g == null || g.Empty() ? null : LabelUtils.GetLabelForGroup(g);
#else
                return LabelUtils.GetLabelFor(def.ParameterGroup);
#endif
            }
            catch (Exception)
            {
                return null;
            }
        }

        /// <summary>Looks a parameter up by display name, or by BuiltInParameter name (e.g. LEVEL_ELEV).</summary>
        public static Parameter? Lookup(Element e, string name) => BuiltIn(e, name) ?? e.LookupParameter(name);

        /// <summary>The parameter with the BuiltInParameter name <paramref name="name"/>; null when it is no such name or the element has none.</summary>
        public static Parameter? BuiltIn(Element e, string name) =>
            name.IndexOf('_') > 0 && name.ToUpperInvariant() == name && Enum.TryParse(name, false, out BuiltInParameter bip) && Enum.IsDefined(typeof(BuiltInParameter), bip)
                ? e.get_Parameter(bip)
                : null;
    }
}
