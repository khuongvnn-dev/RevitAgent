namespace RevitAgent.Bridge.Tools
{
    using System;
    using System.Collections.Generic;
    using System.Linq;
    using Autodesk.Revit.DB;
    using RevitAgent.Contracts.Bridge;
    using RevitAgent.Contracts.Bridge.Wire;
    using RevitAgent.Contracts.Protocol;
    using RevitException = Autodesk.Revit.Exceptions.ApplicationException;

    /// <summary>
    /// What family_read tells about a loaded family besides its names, without opening the family: part type, the sizes of its types, its
    /// lookup tables, and its connectors when an instance stands in the model. Lengths in millimetres, angles in degrees.
    /// </summary>
    internal static class FamilyDetails
    {
        private const int MaxParameters = 40;
        private const int MaxTables = 3;
        private const int MaxRows = 2000;

        private static readonly HashSet<BuiltInParameter> Texts = new HashSet<BuiltInParameter>
        {
            BuiltInParameter.ALL_MODEL_MANUFACTURER, BuiltInParameter.ALL_MODEL_MODEL, BuiltInParameter.ALL_MODEL_URL, BuiltInParameter.ALL_MODEL_DESCRIPTION,
        };

        /// <summary>"Default Elevation": every family has it, and it is no size.</summary>
        private static readonly HashSet<BuiltInParameter> Hidden = new HashSet<BuiltInParameter>
        {
            BuiltInParameter.FAMILY_FREEINST_DEFAULT_ELEVATION, BuiltInParameter.FAMILY_WPB_DEFAULT_ELEVATION,
        };

        /// <summary>The name of the PartType, the same in every language; null when the family has none.</summary>
        public static string? Part(Family family)
        {
            if (!(family.get_Parameter(BuiltInParameter.FAMILY_CONTENT_PART_TYPE)?.AsInteger() is { } value))
            {
                return null;
            }

            var part = (PartType)Enum.ToObject(typeof(PartType), value);
            return Enum.IsDefined(typeof(PartType), part) ? part.ToString() : null;
        }

        /// <summary>Adds parameters, tables and connectors to the row of a family. A part Revit does not give is named in <c>details_error</c>.</summary>
        public static void Add(WireObject row, Document doc, Family family, IReadOnlyList<FamilySymbol> types, IReadOnlyDictionary<ElementId, FamilyInstance> instances)
        {
            row["parameters"] = new List<object?>();
            try
            {
                row["parameters"] = Parameters(types);
                row["tables"] = Tables(doc, family);
                if (instances.TryGetValue(family.Id, out var instance) && instance.MEPModel?.ConnectorManager?.Connectors is { } connectors)
                {
                    row["connectors"] = FamilyFacts.Connectors(connectors.Cast<Connector>().Select(c => (c.Domain.ToString(), Shape(c)))).Cast<object?>().ToList();
                }
            }
            catch (RevitException ex)
            {
                row["details_error"] = ModelEdit.Reason(ex);
            }
        }

        /// <summary>One instance of each family that has one, found in a single pass through their categories.</summary>
        public static Dictionary<ElementId, FamilyInstance> Instances(Document doc, IReadOnlyCollection<Family> families)
        {
            var found = new Dictionary<ElementId, FamilyInstance>();
            var categories = families.Select(f => f.FamilyCategory?.Id).OfType<ElementId>().Distinct().ToList();
            if (categories.Count == 0)
            {
                return found;
            }

            var wanted = new HashSet<ElementId>(families.Select(f => f.Id));
            foreach (var instance in new FilteredElementCollector(doc).WherePasses(new ElementMulticategoryFilter(categories)).OfClass(typeof(FamilyInstance)).Cast<FamilyInstance>())
            {
                var family = instance.Symbol?.Family?.Id;
                if (family != null && wanted.Remove(family))
                {
                    found[family] = instance;
                    if (wanted.Count == 0)
                    {
                        break;
                    }
                }
            }

            return found;
        }

        /// <summary>The type parameters that hold a size, a switch or the maker, with one value for each of <paramref name="types"/>.</summary>
        private static List<object?> Parameters(IReadOnlyList<FamilySymbol> types)
        {
            var found = new Dictionary<ElementId, (WireObject Row, List<object?> Values)>();
            var rows = new List<object?>();
            for (var i = 0; i < types.Count; i++)
            {
                foreach (Parameter p in types[i].Parameters)
                {
                    var builtin = (p.Definition as InternalDefinition)?.BuiltInParameter ?? BuiltInParameter.INVALID;
                    if (!p.HasValue || Hidden.Contains(builtin) || !(Value(p, builtin) is var (kind, value)))
                    {
                        continue;
                    }

                    if (!found.TryGetValue(p.Id, out var parameter))
                    {
                        if (found.Count == MaxParameters)
                        {
                            continue;
                        }

                        parameter = (new WireObject { { "name", p.Definition!.Name }, { "kind", kind } }, Enumerable.Repeat((object?)null, types.Count).ToList());
                        if (builtin != BuiltInParameter.INVALID)
                        {
                            parameter.Row["builtin"] = builtin.ToString();
                        }

                        parameter.Row["values"] = parameter.Values;
                        found[p.Id] = parameter;
                        rows.Add(parameter.Row);
                    }

                    parameter.Values[i] = value;
                }
            }

            return rows;
        }

        private static (string Kind, object Value)? Value(Parameter p, BuiltInParameter builtin)
        {
            switch (p.StorageType)
            {
                case StorageType.Double:
                    var spec = p.Definition.GetDataType();
                    var (kind, unit) = Unit(spec);
                    return unit == null ? ((string, object)?)null : (kind, Math.Round(UnitUtils.ConvertFromInternalUnits(p.AsDouble(), unit), 4));
                case StorageType.Integer when p.Definition.GetDataType() == SpecTypeId.Boolean.YesNo:
                    return (FamilyFacts.YesNo, p.AsInteger() != 0);
                case StorageType.String when Texts.Contains(builtin) && p.AsString() is { } text && text.Trim().Length > 0:
                    return (FamilyFacts.Text, text.Trim());
                default:
                    return null;
            }
        }

        /// <summary>Millimetres for every kind of length (of a building, a pipe size, a section), degrees for an angle, else no unit.</summary>
        private static (string Kind, ForgeTypeId? Unit) Unit(ForgeTypeId? spec)
        {
            if (spec == null || spec.Empty() || !UnitUtils.IsMeasurableSpec(spec))
            {
                return (FamilyFacts.Number, null);
            }

            return UnitUtils.IsValidUnit(spec, UnitTypeId.Millimeters) ? (FamilyFacts.Length, UnitTypeId.Millimeters)
                : UnitUtils.IsValidUnit(spec, UnitTypeId.Degrees) ? (FamilyFacts.Angle, UnitTypeId.Degrees)
                : (FamilyFacts.Number, (ForgeTypeId?)null);
        }

        private static List<object?> Tables(Document doc, Family family)
        {
            using (var manager = FamilySizeTableManager.GetFamilySizeTableManager(doc, family.Id))
            {
                return manager == null ? new List<object?>() : manager.GetAllSizeTableNames().Take(MaxTables).Select(name =>
                {
                    using (var table = manager.GetSizeTable(name))
                    {
                        return (object?)Table(name, table);
                    }
                }).ToList();
            }
        }

        private static WireObject Table(string name, FamilySizeTable table)
        {
            var columns = Enumerable.Range(0, Math.Min(table.NumberOfColumns, FamilyFacts.MaxColumns)).Select(c =>
            {
                using (var header = table.GetColumnHeader(c))
                {
                    var (kind, unit) = Unit(header.GetSpecTypeId());
                    return (header.Name, Kind: kind, From: header.GetUnitTypeId(), To: unit);
                }
            }).ToList();
            var rows = Enumerable.Range(0, Math.Min(table.NumberOfRows, MaxRows)).Select(r => (IReadOnlyList<double?>)columns.Select((column, c) =>
            {
                var number = FamilyFacts.CellNumber(table.AsValueString(r, c));
                return number.HasValue && column.To != null ? Math.Round(UnitUtils.Convert(number.Value, column.From, column.To), 4) : number;
            }).ToList()).ToList();
            return FamilyFacts.SizeTable(name, columns.Select(c => ((string?)c.Name, c.Kind)).ToList(), rows, table.NumberOfRows);
        }

        /// <summary>An electrical connector has no shape and says so with an exception.</summary>
        private static string Shape(Connector connector)
        {
            try
            {
                return connector.Shape.ToString();
            }
            catch (RevitException)
            {
                return ConnectorProfileType.Invalid.ToString();
            }
        }
    }
}
