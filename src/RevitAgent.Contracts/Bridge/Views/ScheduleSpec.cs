namespace RevitAgent.Contracts.Bridge.Views
{
    using System;
    using System.Collections.Generic;
    using System.Linq;
    using RevitAgent.Contracts.Bridge.Wire;

    /// <summary>One condition of a schedule, in the words of model_query_elements.</summary>
    internal sealed class ScheduleCondition
    {
        private readonly QueryFilter _filter;

        private ScheduleCondition(QueryFilter filter, object? value, string? unit) => (_filter, Name, Op, Value, Unit) = (filter, filter.Name, filter.Op, value, unit);

        public string Name { get; }

        /// <summary>One of <see cref="ScheduleSpec.Ops"/>.</summary>
        public string Op { get; }

        public object? Value { get; }

        /// <summary>The unit of a number; null for the unit of the project, or for the one in the text of the value.</summary>
        public string? Unit { get; }

        /// <summary>Reads the value with the units and words of model_query_elements; the error says what is wrong with it.</summary>
        public static ScheduleCondition Read(string name, string op, object? value, string? unit) =>
            new ScheduleCondition(QueryFilter.ReadAll(new WireObject { { "name", name }, { "op", op }, { "value", value }, { "units", unit } })[0], value, string.IsNullOrEmpty(unit) ? null : unit);

        /// <summary>The number in Revit's internal unit, for a field that measures something.</summary>
        public double Raw(IQuantity quantity, string projectUnit) => _filter.Raw(quantity, projectUnit);
    }

    /// <summary>
    /// The columns, filters, groups and totals of a schedule as an item of model_create_elements asks for them. Compiled into the Bridge as
    /// linked source; plain C# for net48 and net8+.
    /// </summary>
    internal sealed class ScheduleSpec
    {
        /// <summary>Revit takes at most four fields to sort and group by.</summary>
        public const int MostSorted = 4;

        /// <summary>Revit takes at most eight filters.</summary>
        public const int MostFilters = 8;

        public static readonly string[] Ops = { "equals", "not_equals", "contains", "gt", "gte", "lt", "lte", "exists" };

        private static readonly string[] FilterKeys = { "name", "op", "value", "units" };

        /// <summary>The columns in their order.</summary>
        public List<string> Fields { get; private set; } = new List<string>();

        public List<ScheduleCondition> Filters { get; private set; } = new List<ScheduleCondition>();

        public List<string> GroupBy { get; private set; } = new List<string>();

        public List<(string Name, bool Descending)> SortBy { get; private set; } = new List<(string Name, bool Descending)>();

        /// <summary>The columns that are added up, per group and at the end.</summary>
        public List<string> Totals { get; private set; } = new List<string>();

        /// <summary>One row per element; false: one row per group.</summary>
        public bool Itemized { get; private set; } = true;

        /// <summary>What filters, groups and sorts without a column of its own: Revit needs it as a hidden field.</summary>
        public List<string> Hidden => Filters.Select(f => f.Name).Concat(GroupBy).Concat(SortBy.Select(s => s.Name)).Distinct(StringComparer.OrdinalIgnoreCase)
            .Where(n => !Fields.Contains(n, StringComparer.OrdinalIgnoreCase)).ToList();

        /// <param name="value">Gives the value of a property of the item.</param>
        /// <param name="problems">Gets what is wrong; the result must not be used then.</param>
        public static ScheduleSpec Read(Func<string, object?> value, List<string> problems)
        {
            var spec = new ScheduleSpec { Fields = Names(value, "fields", problems), GroupBy = Names(value, "group_by", problems), Totals = Names(value, "totals", problems) };
            if (spec.Fields.Count == 0)
            {
                problems.Add("needs fields: the names of its columns, as Revit shows them (Count is the number of elements)");
            }

            foreach (var sorted in Names(value, "sort_by", problems))
            {
                var descending = sorted.EndsWith(" desc", StringComparison.OrdinalIgnoreCase);
                spec.SortBy.Add((descending ? sorted.Substring(0, sorted.Length - 5).Trim() : sorted, descending));
            }

            foreach (var (what, names) in new[] { ("fields", spec.Fields), ("group_by and sort_by", spec.GroupBy.Concat(spec.SortBy.Select(s => s.Name)).ToList()), ("totals", spec.Totals) })
            {
                if (names.GroupBy(n => n, StringComparer.OrdinalIgnoreCase).FirstOrDefault(g => g.Count() > 1) is { } twice)
                {
                    problems.Add("'" + twice.Key + "' is twice in " + what);
                }
            }

            if (spec.GroupBy.Count + spec.SortBy.Count > MostSorted)
            {
                problems.Add("group_by and sort_by take " + MostSorted + " fields together, as Revit does");
            }

            if (spec.Totals.FirstOrDefault(t => !spec.Fields.Contains(t, StringComparer.OrdinalIgnoreCase)) is { } noColumn)
            {
                problems.Add("totals '" + noColumn + "' must be in fields");
            }

            if (value("itemized") is { } itemized)
            {
                try
                {
                    spec.Itemized = WireValues.AsBool(itemized) ?? true;
                }
                catch (FormatException)
                {
                    problems.Add("itemized must be true or false");
                }
            }

            spec.ReadFilters(value("filters"), problems);
            return spec;
        }

        private void ReadFilters(object? value, List<string> problems)
        {
            var given = value as List<object?> ?? (value == null ? new List<object?>() : new List<object?> { value });
            if (given.Count > MostFilters)
            {
                problems.Add("takes " + MostFilters + " filters, as Revit does");
            }

            for (var i = 0; i < given.Count; i++)
            {
                var what = "filters[" + i + "]";
                if (!(given[i] is WireObject filter) || !(WireValues.AsString(filter["name"])?.Trim() is { Length: > 0 } name))
                {
                    problems.Add(what + " must be {name, op, value}");
                    continue;
                }

                var unknown = filter.Keys.Where(k => !FilterKeys.Contains(k)).ToList();
                var op = WireValues.AsString(filter["op"])?.Trim().ToLowerInvariant() ?? (filter["value"] == null ? "exists" : "equals");
                if (unknown.Count > 0)
                {
                    problems.Add(what + " has unknown " + string.Join(", ", unknown) + "; allowed: " + string.Join(", ", FilterKeys));
                }
                else if (!Ops.Contains(op))
                {
                    problems.Add(what + ".op must be one of " + string.Join(", ", Ops));
                }
                else if (op != "exists" && (filter["value"] == null || filter["value"] is WireObject || filter["value"] is List<object?>))
                {
                    problems.Add(what + " needs value, one text, number, true or false");
                }
                else
                {
                    try
                    {
                        Filters.Add(ScheduleCondition.Read(name, op, filter["value"], WireValues.AsString(filter["units"])?.Trim()));
                    }
                    catch (BridgeToolException ex)
                    {
                        problems.Add(what + ": " + ex.Message.TrimEnd('.'));
                    }
                }
            }
        }

        private static List<string> Names(Func<string, object?> value, string key, List<string> problems)
        {
            var given = value(key);
            var list = given as List<object?> ?? (given == null ? new List<object?>() : new List<object?> { given });
            if (list.All(n => n is string s && s.Trim().Length > 0))
            {
                return list.Select(n => ((string)n!).Trim()).ToList();
            }

            problems.Add(key + " must list names of fields");
            return new List<string>();
        }
    }
}
