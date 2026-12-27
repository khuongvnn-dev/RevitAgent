namespace RevitAgent.Contracts.Bridge
{
    using System;
    using System.Collections.Generic;
    using System.Globalization;
    using System.Linq;
    using System.Text.RegularExpressions;
    using RevitAgent.Contracts.Bridge.Wire;

    /// <summary>
    /// The short answer of model_query_elements ("format": "table"): one row per element, one plain value per cell, each unit once in
    /// the name of its column. A number is in the metric unit, or in the one its field asks for ("Length [m]"); a point is [x, y, z] in
    /// mm. Plain C#, filled by the Bridge.
    /// </summary>
    internal sealed class QueryTable
    {
        public const string Note = "A number is in the unit in brackets behind the name of its column; points are [x,y,z] in mm, rounded to 0.1 (paper mm for what lies on a sheet). null: empty, or the element has no such value.";

        private const int MaxErrorIds = 5;

        private static readonly Regex Wish = new Regex(@"^(?<name>.*[^\s\[])\s*\[(?<unit>[^\[\]]+)\]$", RegexOptions.CultureInvariant);

        private readonly List<Column> _columns;
        private readonly List<object?> _rows = new List<object?>();
        private readonly List<Problem> _problems = new List<Problem>();
        private readonly List<string> _notes = new List<string>();

        private QueryTable(IEnumerable<string> fields) => _columns = fields.Distinct().Select(f => new Column(f)).ToList();

        public int Count => _rows.Count;

        /// <summary>The time for member paths is used up: no more rows, the ones so far are complete.</summary>
        public bool Stopped { get; private set; }

        /// <summary>The table a call asks for; null when it wants the full answer.</summary>
        /// <exception cref="BridgeToolException">VALIDATION_FAILED, with what to pass instead.</exception>
        public static QueryTable? For(object? format, IEnumerable<string> fields)
        {
            switch (format)
            {
                case null:
                    return null;
                case string word when string.Equals(word.Trim(), "table", StringComparison.OrdinalIgnoreCase):
                    return new QueryTable(fields);
                default:
                    throw QueryRequest.Invalid("'format' can only be 'table'. Leave it out for the full answer.");
            }
        }

        /// <summary>Adds the row of one element. A row that runs out of time is left out as a whole (<see cref="Stopped"/>).</summary>
        /// <param name="value">Reads a parameter; null when neither the element nor its type has it.</param>
        /// <param name="path">Reads a member path: {value, type} or {error: {code, message}}.</param>
        public void Add(long id, string? name, Func<string, QueryValue?> value, Func<string, WireObject> path)
        {
            var row = new List<object?> { id, name };
            foreach (var column in _columns)
            {
                object? cell;
                if (!column.IsPath)
                {
                    cell = OfParameter(column, id, value(column.Name) ?? (column.Unit == null ? null : value(column.Field)));
                }
                else
                {
                    var read = path(column.Name);
                    var error = read["error"] as WireObject;
                    var code = error?["code"] as string;
                    if (code == MemberPathErrors.BudgetExceeded)
                    {
                        Stopped = true;
                        return;
                    }

                    column.Found = true; // a member that is not there is an error of its own
                    if (read["truncated"] is true)
                    {
                        RememberCut(column, id, read["count"]);
                    }

                    if (code == MemberPathErrors.Calculating)
                    {
                        column.Late ??= error!["message"] as string;
                        row.Add(null);
                        continue;
                    }

                    column.NotCalculated |= read["note"] is string;
                    cell = error == null ? Flat(column, id, read["mm"] ?? read["value"], read["mm"] == null ? QueryValue.Internal : "mm")
                        : code == MemberPathErrors.Null ? null
                        : Fail(column, id, code ?? "failed", error["message"] as string);
                }

                row.Add(cell);
            }

            _rows.Add(row);
        }

        /// <summary>Adds columns, rows and the list of errors to the answer.</summary>
        public void WriteTo(WireObject result)
        {
            result["columns"] = new object?[] { "id", "name" }.Concat(_columns.Select(c => c.Title)).ToList();
            result["rows"] = _rows;
            if (_problems.Count > 0)
            {
                result["errors"] = _problems.Select(p => (object?)new WireObject
                {
                    { "column", p.Column.Title },
                    { "error", p.Code },
                    { "cells", p.Cells },
                    { "ids", p.Ids },
                    { "message", p.Message },
                }).ToList();
            }

            result["units_note"] = Note;
        }

        /// <param name="offset">Where this page began.</param>
        public IEnumerable<string> Notes(int offset)
        {
            if (Stopped)
            {
                yield return "The time for @ members was used up after " + Count + " rows. These are complete; " +
                    (Count > 0 ? "go on with offset " + (offset + Count) + "." : "ask for fewer @ members.");
            }

            foreach (var c in _columns.Where(c => Count > 0 && !c.Found))
            {
                yield return "Field '" + c.Field + "': none of the listed elements has it, nor has their type.";
            }

            foreach (var c in _columns.Where(c => c.Late != null))
            {
                yield return "'" + c.Field + "' was not read and is null: " + c.Late;
            }

            foreach (var c in _columns.Where(c => c.NotCalculated))
            {
                yield return "'" + c.Field + "': null where it is not calculated (Revit has no finite number for it).";
            }

            foreach (var n in _notes)
            {
                yield return n;
            }
        }

        private static double Tenth(object? mm) => Math.Round(WireValues.AsDouble(mm) ?? 0, 1, MidpointRounding.AwayFromZero) + 0.0; // + 0.0 makes 0 of -0

        private object? OfParameter(Column column, long id, QueryValue? v)
        {
            column.Found |= v != null;
            switch (v?.Kind)
            {
                case null:
                case QueryKind.None:
                    return null;
                case QueryKind.Number when v.IsWord:
                    return v.Text; // the area of a room that is "Not Enclosed"
                case QueryKind.Number when column.Unit != null:
                    var units = v.Quantity?.Units ?? new string[0];
                    var unit = UnitNames.Meant(column.Unit, units) ?? throw QueryRequest.Invalid(
                        "'" + column.Field + "': the parameter has no unit '" + column.Unit + "'. " +
                        (units.Count == 0 ? "It is a number without a unit: leave the brackets out." : "Use one of: " + UnitNames.WordsFor(units) + "."));
                    return Measured(column, id, QueryTotals.Round(v.Quantity!.FromInternal(v.Raw, unit)), column.Unit);
                case QueryKind.Number:
                    return Measured(column, id, QueryTotals.Round(v.Metric ?? v.Number), v.Metric == null ? v.Unit : v.MetricUnit);
                case QueryKind.Whole:
                    return (long)v.Number;
                case QueryKind.YesNo:
                    return v.Number != 0;
                case QueryKind.Reference:
                    return v.Text ?? "id " + v.Id!.Value.ToString(CultureInfo.InvariantCulture);
                default:
                    return v.Text;
            }
        }

        /// <summary>What a member path gave (MemberReader, MemberPathReader.Convert), without its keys.</summary>
        /// <param name="numbers">The unit of plain numbers.</param>
        private object? Flat(Column column, long id, object? value, string numbers = QueryValue.Internal)
        {
            switch (value)
            {
                case List<object?> values: // one value of each item of a list
                    return values.Select(v => Flat(column, id, v, numbers)).ToList();
                case WireObject o when o["error"] is WireObject error:
                    return Fail(column, id, error["code"] as string ?? "failed", error["message"] as string);
                case double or float or decimal:
                    return Measured(column, id, QueryTotals.Round(Convert.ToDouble(value, CultureInfo.InvariantCulture)), numbers);
                case WireObject o when Point(o) is { } point:
                    return o.ContainsKey("mm") ? Measured(column, id, point, "mm") : point; // a direction has no unit
                case WireObject o when o.ContainsKey("items") && o["items"] is List<object?> items:
                    if (o["truncated"] is true)
                    {
                        RememberCut(column, id, o["count"]);
                    }

                    return items.Select(i => Flat(column, id, i)).ToList();
                case WireObject o when o.ContainsKey("domain") && o.ContainsKey("kind"):
                    return Measured(column, id, Connector(o), "mm: x,y,z,size,connected");
                case WireObject o when o["min"] is WireObject min && o["max"] is WireObject max && Point(min) is { } low && Point(max) is { } high:
                    if (o["transform"] is WireObject t && IsMoved(t))
                    {
                        Remember("'" + column.Field + "': min and max are in the box's own moved or turned coordinates. Without format the answer has its transform.");
                    }

                    return Measured(column, id, new List<object?> { low, high }, "mm: min,max");
                case WireObject o when o["start"] is WireObject start && o["end"] is WireObject end && Point(start) is { } from && Point(end) is { } to:
                    var ends = new List<object?> { from, to };
                    if (o["class"] as string != "Line")
                    {
                        ends.Add(o["class"]); // not straight
                    }

                    return Measured(column, id, ends, "mm: start,end");
                case WireObject o when o.ContainsKey("storage"):
                    return OfParameterField(column, id, o);
                case WireObject o when o["id"] is long target:
                    return o["name"] ?? o["builtin"] ?? (target == -1 ? null : "id " + target.ToString(CultureInfo.InvariantCulture));
                case WireObject o:
                    return Fail(column, id, "object", "A " + (o["class"] as string ?? "value") + " does not fit into a cell. Read one of its members, or leave format out.");
                default:
                    return value;
            }
        }

        private object? OfParameterField(Column column, long id, WireObject o)
        {
            if (o["has_value"] is false)
            {
                return null;
            }

            if (o["metric"] is double metric)
            {
                return Measured(column, id, QueryTotals.Round(metric), o["metric_unit"] as string);
            }

            if (o["display_number"] is double number && o["unit_id"] is string unit)
            {
                return Measured(column, id, QueryTotals.Round(number), UnitNames.Metric(new[] { unit })?.Symbol ?? unit);
            }

            return o["yes_no"] ?? o["display"] ?? o["value"];
        }

        /// <summary>[x, y, z] in mm to 0.1, [u, v] likewise, or a direction as it is; null for anything else.</summary>
        private static List<object?>? Point(WireObject o)
        {
            var keys = o.ContainsKey("x") && o.ContainsKey("y") && o.ContainsKey("z") ? new[] { "x", "y", "z" }
                : o.ContainsKey("u") && o.ContainsKey("v") ? new[] { "u", "v" }
                : null;
            return keys == null ? null
                : o["mm"] is WireObject mm ? keys.Select(k => (object?)Tenth(mm[k])).ToList()
                : keys.Select(k => o[k]).ToList();
        }

        /// <summary>[x, y, z, size, connected]; the size of a round one is its diameter, else [width, height].</summary>
        private static List<object?> Connector(WireObject o)
        {
            var cells = o["origin"] is WireObject origin && Point(origin) is { } at ? at : new List<object?> { null, null, null };
            cells.Add(o.ContainsKey("diameter_mm") ? Tenth(o["diameter_mm"])
                : o.ContainsKey("width_mm") ? new List<object?> { Tenth(o["width_mm"]), Tenth(o["height_mm"]) }
                : null);
            cells.Add(o["connected"]);
            return cells;
        }

        private static bool IsMoved(WireObject transform)
        {
            var origin = transform["origin"] as WireObject;
            var x = transform["basis_x"] as WireObject;
            return new[] { origin?["x"], origin?["y"], origin?["z"], x?["y"], x?["z"], transform["rotation_deg"] }.Any(n => Math.Abs(WireValues.AsDouble(n) ?? 0) > 1e-6);
        }

        /// <summary>A column has one unit, the one of its first number; a number with another unit is an error, not a wrong number.</summary>
        private object? Measured(Column column, long id, object? cell, string? unit)
        {
            unit = unit is null or UnitNames.General or "fixed" ? string.Empty : unit; // "fixed" is a plain number with fixed decimals
            column.Shown ??= unit;
            return column.Shown == unit ? cell : Fail(column, id, "other_unit", WireJson.Serialize(cell) + " is in '" + unit + "', the column in '" + column.Shown + "'.");
        }

        private void RememberCut(Column column, long id, object? count) =>
            Remember("'" + column.Field + "': only the first " + MemberPathReader.MaxItems + " items are in a cell; element " + id.ToString(CultureInfo.InvariantCulture) + " has " + count + ".");

        private void Remember(string note)
        {
            if (_notes.Count < 10 && !_notes.Contains(note))
            {
                _notes.Add(note);
            }
        }

        /// <summary>The short text of a cell that could not be read; the first message and the first ids go into the list of errors.</summary>
        private string Fail(Column column, long id, string code, string? message)
        {
            var problem = _problems.FirstOrDefault(p => p.Column == column && p.Code == code);
            if (problem == null)
            {
                _problems.Add(problem = new Problem(column, code, message));
            }

            problem.Cells++;
            if (problem.Ids.Count < MaxErrorIds && !problem.Ids.Contains(id))
            {
                problem.Ids.Add(id);
            }

            return "error: " + code;
        }

        private sealed class Column
        {
            /// <exception cref="BridgeToolException">A member path that has no single value, or asks for a unit.</exception>
            public Column(string field)
            {
                Field = Name = field.Trim();
                var wish = Wish.Match(Field);
                if (wish.Success && UnitNames.IsWord(wish.Groups["unit"].Value))
                {
                    (Name, Unit) = (wish.Groups["name"].Value, wish.Groups["unit"].Value.Trim());
                }

                IsPath = MemberPath.IsMemberPath(Name);
                if (!IsPath)
                {
                    return;
                }

                if (Unit != null)
                {
                    throw QueryRequest.Invalid("'" + Field + "': only parameters can be asked for in a unit. Points of @ members are in mm, their plain numbers in Revit's " + QueryValue.Internal + ".");
                }

                var path = MemberPath.TryParse(Name, out var error) ?? throw QueryRequest.Invalid(
                    "'" + Name + "' in 'fields': " + error + (Name.Contains("GetEndPoint") ? " Both ends are in the cell of the curve itself, e.g. @Location.Curve." : string.Empty));
                if (path.ListMembers)
                {
                    throw QueryRequest.Invalid("'" + Name + "' lists members, which do not fit into a table. Leave format out for it.");
                }
            }

            /// <summary>Why Revit was not asked for it: it may be calculating it.</summary>
            public string? Late { get; set; }

            public bool NotCalculated { get; set; }

            /// <summary>As the caller wrote it.</summary>
            public string Field { get; }

            /// <summary>Without the unit.</summary>
            public string Name { get; }

            /// <summary>The unit the caller asks for.</summary>
            public string? Unit { get; }

            public bool IsPath { get; }

            public bool Found { get; set; }

            /// <summary>The unit of the numbers in the column; null before the first one, empty when they have none.</summary>
            public string? Shown { get; set; }

            public string Title => string.IsNullOrEmpty(Shown) ? Name : Name + " [" + Shown + "]";
        }

        private sealed class Problem
        {
            public Problem(Column column, string code, string? message) => (Column, Code, Message) = (column, code, message);

            public Column Column { get; }

            public string Code { get; }

            public string? Message { get; }

            public int Cells { get; set; }

            public List<object?> Ids { get; } = new List<object?>();
        }
    }
}
