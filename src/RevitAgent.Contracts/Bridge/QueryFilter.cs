namespace RevitAgent.Contracts.Bridge
{
    using System;
    using System.Collections.Generic;
    using System.Globalization;
    using System.Linq;
    using System.Text.RegularExpressions;
    using RevitAgent.Contracts.Bridge.Wire;
    using RevitAgent.Contracts.Protocol;

    /// <summary>The arguments filters, group_by and totals of model_query_elements, read and checked before any element is.</summary>
    internal sealed class QueryRequest
    {
        /// <summary>Words of group_by that are no parameter names.</summary>
        public static readonly string[] Properties = { "type", "level", "category", "system" };

        private QueryRequest(IReadOnlyList<QueryFilter> filters, IReadOnlyList<string> groupBy, IReadOnlyList<string> totals) =>
            (Filters, GroupBy, Totals) = (filters, groupBy, totals);

        public IReadOnlyList<QueryFilter> Filters { get; }

        public IReadOnlyList<string> GroupBy { get; }

        public IReadOnlyList<string> Totals { get; }

        /// <summary>The caller asks for groups or totals.</summary>
        public bool Summarize => GroupBy.Count + Totals.Count > 0;

        public bool UsesMemberPaths => GroupBy.Concat(Totals).Concat(Filters.Select(f => f.Name)).Any(MemberPath.IsMemberPath);

        /// <exception cref="BridgeToolException">VALIDATION_FAILED, with what to pass instead.</exception>
        public static QueryRequest Read(WireObject args) =>
            new QueryRequest(QueryFilter.ReadAll(args["filters"]), Names(args, "group_by"), Names(args, "totals"));

        internal static BridgeToolException Invalid(string message) => new BridgeToolException(GatewayErrorCodes.ValidationFailed, message);

        /// <summary>A name that reads one value of an element; a list of members (@*) is none.</summary>
        internal static void CheckPath(string name, string argument)
        {
            if (!MemberPath.IsMemberPath(name))
            {
                return;
            }

            var path = MemberPath.TryParse(name, out var error) ?? throw Invalid("'" + name + "' in '" + argument + "': " + error);
            if (path.ListMembers)
            {
                throw Invalid("'" + name + "' in '" + argument + "' lists members instead of reading one; use it in 'fields'.");
            }
        }

        private static IReadOnlyList<string> Names(WireObject args, string argument)
        {
            var given = args[argument];
            var names = new List<string>();
            foreach (var item in given as List<object?> ?? (given == null ? new List<object?>() : new List<object?> { given }))
            {
                if (!(item is string text) || string.IsNullOrWhiteSpace(text))
                {
                    throw Invalid("'" + argument + "' must be a list of names: parameters or @members" +
                        (argument == "group_by" ? ", or " + string.Join(", ", Properties) : string.Empty) + ".");
                }

                CheckPath(text, argument);
                if (!names.Contains(text.Trim()))
                {
                    names.Add(text.Trim());
                }
            }

            return names;
        }
    }

    /// <summary>
    /// One filter of model_query_elements. A measured number is compared as a number: in the project's unit, or in the unit that the
    /// caller names ("300 mm", or 300 with units mm). The text Revit shows is rounded and never decides it.
    /// </summary>
    internal sealed class QueryFilter
    {
        public static readonly string[] Ops = { "equals", "not_equals", "contains", "gt", "gte", "lt", "lte", "exists" };

        private readonly string _text;
        private readonly bool _fromText;
        private readonly double? _number;
        private readonly string? _unit;
        private readonly string? _unclear;
        private readonly bool? _yes;
        private readonly bool _without; // exists with the value false: elements that have no value
        private int _tried;
        private int _missing;
        private int _notNumbers;
        private bool _comparedShownNumber;

        private QueryFilter(string name, string op, object? value, string? units)
        {
            Name = name;
            Op = op;
            _text = (WireValues.AsString(value) ?? string.Empty).Trim();
            _fromText = value is string;
            if (value is bool yes)
            {
                _yes = yes;
            }
            else if (NumberText.TryRead(_text, out var number, out var unit, out _unclear))
            {
                (_number, _unit) = (number, unit);
            }

            _yes ??= YesNo(_text);
            _without = op == "exists" && _yes == false;
            if (units != null)
            {
                if (!UnitNames.IsWord(units))
                {
                    throw Bad("does not know the unit '" + units + "'; use one such as mm, m, m2, m3, deg, in, ft.");
                }

                if (_number == null)
                {
                    throw Bad("has units '" + units + "', so its value must be a number (got '" + _text + "')" + (_unclear == null ? "." : ": " + _unclear + "."));
                }

                if (_unit != null && !string.Equals(_unit, units.Trim(), StringComparison.OrdinalIgnoreCase))
                {
                    throw Bad("names two units, '" + _unit + "' and '" + units + "'.");
                }

                _unit = units.Trim();
            }

            if (IsOrder && _number == null && !(_text.Any(char.IsDigit) && _unclear == null))
            {
                throw Bad("needs a numeric value, or a text with a unit such as \"300 mm\" (got '" + _text + "')" + (_unclear == null ? "." : ": " + _unclear + "."));
            }
        }

        public string Name { get; }

        public string Op { get; }

        private bool IsOrder => Op is "gt" or "gte" or "lt" or "lte";

        public static IReadOnlyList<QueryFilter> ReadAll(object? given)
        {
            var result = new List<QueryFilter>();
            foreach (var item in given as List<object?> ?? (given == null ? new List<object?>() : new List<object?> { given }))
            {
                if (!(item is WireObject f))
                {
                    throw QueryRequest.Invalid("Each entry of 'filters' must be an object {name, op, value}.");
                }

                var unknown = f.Keys.Where(k => !(k is "name" or "op" or "value" or "units")).ToList();
                if (unknown.Count > 0)
                {
                    throw QueryRequest.Invalid("A filter has no '" + string.Join("', '", unknown) + "'. It takes name, op, value and units.");
                }

                var name = WireValues.AsString(f["name"])?.Trim();
                if (string.IsNullOrEmpty(name))
                {
                    throw QueryRequest.Invalid("A filter is missing 'name' (parameter name, e.g. \"Elevation\" or LEVEL_ELEV).");
                }

                QueryRequest.CheckPath(name!, "filters");
                var op = (WireValues.AsString(f["op"]) ?? "equals").Trim().ToLowerInvariant();
                if (Array.IndexOf(Ops, op) < 0)
                {
                    throw QueryRequest.Invalid("Filter op '" + op + "' is not supported. Use one of: " + string.Join(", ", Ops) + ".");
                }

                if (f["value"] is WireObject || f["value"] is List<object?>)
                {
                    throw QueryRequest.Invalid("Filter on '" + name + "' needs one text or number as its 'value', not a list or an object.");
                }

                if (f["value"] == null && op != "exists")
                {
                    throw QueryRequest.Invalid("Filter on '" + name + "' needs a 'value'.");
                }

                var units = WireValues.AsString(f["units"]);
                result.Add(new QueryFilter(name!, op, f["value"], string.IsNullOrWhiteSpace(units) || op == "exists" ? null : units));
            }

            return result;
        }

        /// <param name="actual">What the element has under <see cref="Name"/>; null when it has no such parameter.</param>
        public bool Matches(QueryValue? actual)
        {
            _tried++;
            if (actual == null)
            {
                _missing++;
                return Op == "not_equals" || _without;
            }

            switch (Op)
            {
                case "exists":
                    return actual.Exists != _without;
                case "equals":
                    return Same(actual);
                case "not_equals":
                    return !Same(actual);
                case "contains":
                    _comparedShownNumber |= actual.Kind == QueryKind.Number;
                    return actual.Text != null && actual.Text.IndexOf(_text, StringComparison.OrdinalIgnoreCase) >= 0;
                default:
                    return InOrder(actual);
            }
        }

        /// <summary>What the caller should know about how this filter worked; null when there is nothing to tell.</summary>
        public string? Note()
        {
            if (_tried > 0 && _missing == _tried)
            {
                return "Filter '" + Name + "': none of the " + _tried + " elements it was tried on has it, nor has their type. " +
                    "Names are those of Revit's language; a BuiltInParameter name works in every language.";
            }

            if (_notNumbers > 0)
            {
                return "Filter '" + Name + "' " + Op + ": left out " + _notNumbers + " elements where it is a text and not a number.";
            }

            return _comparedShownNumber ? "Filter '" + Name + "' contains: compared with the rounded text Revit shows; use equals, gt, lt for numbers." : null;
        }

        private static bool? YesNo(string text)
        {
            switch (text.ToLowerInvariant())
            {
                case "true":
                case "yes":
                case "on":
                case "1":
                    return true;
                case "false":
                case "no":
                case "off":
                case "0":
                    return false;
                default:
                    return null;
            }
        }

        private static double Tolerance(double wanted) => 1e-6 * Math.Max(1.0, Math.Abs(wanted));

        private bool Same(QueryValue actual)
        {
            var sameText = actual.Text != null && string.Equals(actual.Text.Trim(), _text, StringComparison.OrdinalIgnoreCase);
            switch (actual.Kind)
            {
                case QueryKind.Number when !_text.Any(char.IsDigit):
                    return sameText && actual.IsWord; // the area of a room can be "Not Enclosed"
                case QueryKind.Number:
                    var (is_, wanted) = Numbers(actual);
                    return Math.Abs(is_ - wanted) <= Tolerance(wanted);
                case QueryKind.YesNo when _yes != null:
                    return _yes == (actual.Number != 0);
                case QueryKind.Whole:
                case QueryKind.Choice:
                    return sameText || (_unit == null && _number == actual.Number);
                case QueryKind.Reference:
                    return sameText || (_unit == null && _number != null && actual.Id == _number);
                case QueryKind.Text:
                    return sameText || (_unit == null && _number is { } n && PlainNumber(actual.Text) is { } m && Math.Abs(m - n) <= Tolerance(n));
                default:
                    return sameText;
            }
        }

        private bool InOrder(QueryValue actual)
        {
            double is_, wanted;
            switch (actual.Kind)
            {
                case QueryKind.Number:
                    (is_, wanted) = Numbers(actual);
                    break;
                case QueryKind.Whole:
                case QueryKind.Choice:
                case QueryKind.YesNo:
                    (is_, wanted) = (actual.Number, Plain());
                    break;
                case QueryKind.Reference when actual.Id != null:
                    (is_, wanted) = (actual.Id.Value, Plain());
                    break;
                case QueryKind.Text when PlainNumber(actual.Text) is { } number:
                    (is_, wanted) = (number, Plain());
                    break;
                case QueryKind.None:
                    return false; // no value is not 0
                default:
                    _notNumbers++;
                    return false;
            }

            var difference = is_ - wanted;
            var tolerance = Tolerance(wanted);
            return Op switch
            {
                "gt" => difference > tolerance,
                "gte" => difference >= -tolerance,
                "lt" => difference < -tolerance,
                _ => difference <= tolerance,
            };
        }

        /// <summary>The number of the element and the wanted one, in the same unit.</summary>
        private (double Actual, double Wanted) Numbers(QueryValue actual)
        {
            var quantity = actual.Quantity;
            if (_unclear != null)
            {
                throw Bad(_unclear + ".");
            }

            if (_number == null)
            {
                // 9' 2", 1:100: Revit reads what it writes itself.
                return quantity?.Parse(_text) is { } raw && actual.Unit != null
                    ? (actual.Number, quantity.FromInternal(raw, actual.Unit))
                    : throw Bad("needs a number" + (actual.Unit == null ? string.Empty : " in " + actual.Unit) + " or a text with a unit such as \"300 mm\" (got '" + _text + "').");
            }

            if (_unit == null)
            {
                if (_fromText && quantity is { DecimalComma: true } && Regex.IsMatch(_text, @"^[+-]?[1-9]\d{0,2}\.\d{3}$"))
                {
                    throw Bad("got the text '" + _text + "', which can be a decimal number or thousands in this project: pass a JSON number.");
                }

                return (actual.Number, _number.Value);
            }

            if (quantity == null)
            {
                throw Bad("got the unit '" + _unit + "', but Revit gives " + (actual.Unit == QueryValue.Internal ? "a member path in its internal units (feet, square feet, radians)" : "this number without a unit") + ": pass a plain number.");
            }

            var unit = UnitNames.Meant(_unit, quantity.Units)
                ?? throw Bad("got the unit '" + _unit + "', which it cannot have. Units of it: " + UnitNames.WordsFor(quantity.Units) + "; or a plain number in " + actual.Unit + ".");
            return (quantity.FromInternal(actual.Raw, unit), _number.Value);
        }

        /// <summary>
        /// The wanted number in Revit's internal unit, for a filter that Revit applies itself (a schedule). Read as for a comparison: the unit
        /// is the one that the caller names, else that of the project.
        /// </summary>
        public double Raw(IQuantity quantity, string projectUnit)
        {
            (double Actual, double Wanted) At(double raw) => Numbers(QueryValue.OfNumber(raw, quantity.FromInternal(raw, projectUnit), projectUnit, quantity: quantity));
            var (zero, wanted) = At(0);
            return (wanted - zero) / (At(1).Actual - zero); // a temperature does not start at 0
        }

        private double Plain() => _number != null && _unit == null
            ? _number.Value
            : throw Bad((_unclear ?? "got '" + _text + "', but it has no unit") + ": pass a plain number.");

        private static double? PlainNumber(string? text) =>
            double.TryParse(text, NumberStyles.Float, CultureInfo.InvariantCulture, out var number) ? number : (double?)null;

        private BridgeToolException Bad(string what) => QueryRequest.Invalid("Filter '" + Op + "' on '" + Name + "' " + what);
    }

    /// <summary>Names of parameters that are answered also where Revit has no such parameter.</summary>
    internal static class ParameterNames
    {
        private static readonly string[] Family = { "Family Name", "ALL_MODEL_FAMILY_NAME", "SYMBOL_FAMILY_NAME_PARAM" };

        /// <param name="label">What Revit calls it in its language.</param>
        public static bool IsFamilyName(string name, string label) => Family.Contains(name.Trim(), StringComparer.OrdinalIgnoreCase) || string.Equals(name.Trim(), label, StringComparison.OrdinalIgnoreCase);
    }
}
