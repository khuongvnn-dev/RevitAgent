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
    /// lookup tables, and, when instances stand in the model, their connectors and the sizes set on each of them. Lengths in millimetres, angles in degrees.
    /// </summary>
    internal static class FamilyDetails
    {
        // What is over these limits is named in not_all: the gateway must not say that a size is missing when it was only not read.
        private const int MaxParameters = 200;
        private const int MaxTables = 10;
        private const int MaxRows = 5000;
        private const int MaxInstances = 300;
        private const int MaxInstanceParameters = 20;

        private static readonly HashSet<BuiltInParameter> Texts = new HashSet<BuiltInParameter>
        {
            BuiltInParameter.ALL_MODEL_MANUFACTURER, BuiltInParameter.ALL_MODEL_MODEL, BuiltInParameter.ALL_MODEL_URL, BuiltInParameter.ALL_MODEL_DESCRIPTION,
        };

        /// <summary>"Default Elevation", and the place of an instance: nearly every family has them, and they are no size.</summary>
        private static readonly HashSet<BuiltInParameter> Hidden = new HashSet<BuiltInParameter>
        {
            BuiltInParameter.FAMILY_FREEINST_DEFAULT_ELEVATION, BuiltInParameter.FAMILY_WPB_DEFAULT_ELEVATION,
            BuiltInParameter.INSTANCE_ELEVATION_PARAM, BuiltInParameter.INSTANCE_FREE_HOST_OFFSET_PARAM, BuiltInParameter.INSTANCE_MOVES_WITH_GRID_PARAM,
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

        /// <summary>How often a family is placed, and the first of its instances.</summary>
        public sealed class Placed
        {
            public int Count { get; set; }

            public List<FamilyInstance> Instances { get; } = new List<FamilyInstance>();
        }

        /// <summary>Adds parameters, tables and what the instances tell to the row of a family. A part Revit does not give is named in <c>details_error</c>, what was left out in <c>not_all</c>.</summary>
        public static void Add(WireObject row, Document doc, Family family, IReadOnlyList<FamilySymbol> types, IReadOnlyDictionary<ElementId, Placed> instances)
        {
            instances.TryGetValue(family.Id, out var placed);
            row["instances"] = placed?.Count ?? 0;
            row["parameters"] = new List<object?>();
            var cut = new List<object?>();
            row["not_all"] = cut;
            try
            {
                row["parameters"] = Parameters(types, cut);
                row["tables"] = Tables(doc, family, cut);
                if (placed != null)
                {
                    row["on_instances"] = OnInstances(placed.Instances);
                    if (NetworkCalculation.Avoids(placed.Instances[0]))
                    {
                        row["details_error"] = "on_instances has only the parameters of the category: " + NetworkCalculation.Short(doc);
                    }

                    if (placed.Instances[0].MEPModel?.ConnectorManager?.Connectors is { } connectors)
                    {
                        row["connectors"] = FamilyFacts.Connectors(connectors.Cast<Connector>().Select(c => (c.Domain.ToString(), Shape(c)))).Cast<object?>().ToList();
                    }
                }
            }
            catch (RevitException ex)
            {
                row["details_error"] = ModelEdit.Reason(ex);
            }
        }

        /// <summary>The instances of each family that has some, found in a single pass through their categories.</summary>
        public static Dictionary<ElementId, Placed> Instances(Document doc, IReadOnlyCollection<Family> families)
        {
            var found = new Dictionary<ElementId, Placed>();
            var categories = families.Select(f => f.FamilyCategory?.Id).OfType<ElementId>().Distinct().ToList();
            if (categories.Count == 0)
            {
                return found;
            }

            var familyOf = families.SelectMany(f => f.GetFamilySymbolIds().Select(type => (Type: type, Family: f.Id))).ToDictionary(x => x.Type, x => x.Family);
            foreach (var instance in new FilteredElementCollector(doc).WherePasses(new ElementMulticategoryFilter(categories)).OfClass(typeof(FamilyInstance)).Cast<FamilyInstance>())
            {
                if (!familyOf.TryGetValue(instance.GetTypeId(), out var family))
                {
                    continue;
                }

                if (!found.TryGetValue(family, out var placed))
                {
                    found[family] = placed = new Placed();
                }

                placed.Count++;
                if (placed.Instances.Count < MaxInstances)
                {
                    placed.Instances.Add(instance);
                }
            }

            return found;
        }

        /// <summary>The sizes and switches that can be set on each instance, with the values in use.</summary>
        private static List<object?> OnInstances(IReadOnlyList<FamilyInstance> instances)
        {
            var rows = new List<object?>();
            foreach (var p in ParameterReader.All(instances[0]).Where(p => !p.IsReadOnly).OrderBy(p => p.StorageType == StorageType.Double ? 0 : 1))
            {
                var builtin = (p.Definition as InternalDefinition)?.BuiltInParameter ?? BuiltInParameter.INVALID;
                if (Hidden.Contains(builtin) || Texts.Contains(builtin) || !(Value(p, builtin) is var (kind, _)))
                {
                    continue;
                }

                var values = instances.Select(i => i.get_Parameter(p.Definition)).Where(x => x != null && x.HasValue).Select(x => Value(x!, builtin)?.Value);
                rows.Add(FamilyFacts.InUse(p.Definition!.Name, kind, values.OfType<object>().Select(v => v is bool on ? (on ? 1 : 0) : (double)v)));
                if (rows.Count == MaxInstanceParameters)
                {
                    break;
                }
            }

            return rows;
        }

        /// <summary>The type parameters that hold a size, a switch or the maker, with one value for each of <paramref name="types"/>.</summary>
        private static List<object?> Parameters(IReadOnlyList<FamilySymbol> types, List<object?> cut)
        {
            var over = new HashSet<ElementId>();
            var found = new Dictionary<ElementId, (WireObject Row, List<object?> Values)>();
            var rows = new List<object?>();
            for (var i = 0; i < types.Count; i++)
            {
                foreach (var p in ParameterReader.All(types[i]))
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
                            over.Add(p.Id);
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

            AddCut(cut, "parameters", found.Count, found.Count + over.Count);
            return rows;
        }

        private static (string Kind, object Value)? Value(Parameter p, BuiltInParameter builtin)
        {
            switch (p.StorageType)
            {
                case StorageType.Double when ParameterReader.NoValue(p) != null:
                    return null;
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

        private static void AddCut(List<object?> cut, string what, int read, int all)
        {
            if (FamilyFacts.Cut(what, read, all) is { } text)
            {
                cut.Add(text);
            }
        }

        private static List<object?> Tables(Document doc, Family family, List<object?> cut)
        {
            using (var manager = FamilySizeTableManager.GetFamilySizeTableManager(doc, family.Id))
            {
                if (manager == null)
                {
                    return new List<object?>();
                }

                var names = manager.GetAllSizeTableNames().ToList();
                AddCut(cut, "lookup tables", Math.Min(names.Count, MaxTables), names.Count);
                return names.Take(MaxTables).Select(name =>
                {
                    using (var table = manager.GetSizeTable(name))
                    {
                        AddCut(cut, "rows of table " + name, Math.Min(table.NumberOfRows, MaxRows), table.NumberOfRows);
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
