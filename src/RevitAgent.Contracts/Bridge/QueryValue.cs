namespace RevitAgent.Contracts.Bridge
{
    using System;
    using System.Collections.Generic;
    using System.Globalization;
    using System.Linq;
    using RevitAgent.Contracts.Bridge.Wire;

    /// <summary>What kind of value an element has under a name. It decides how filters compare it and whether totals add it up.</summary>
    internal enum QueryKind
    {
        /// <summary>The parameter is there and empty.</summary>
        None,

        /// <summary>A measured or plain decimal number.</summary>
        Number,

        /// <summary>A whole number that counts something.</summary>
        Whole,

        YesNo,

        /// <summary>An entry of a list, which Revit stores as a number: Detail Level is 3, shown as "Fine".</summary>
        Choice,

        Text,

        /// <summary>Another element: a level, a type, a material.</summary>
        Reference,

        /// <summary>A point, a box and so on, from a member path.</summary>
        Other,
    }

    /// <summary>What only Revit knows about a measured number: its units, and how to read a text such as 9' 2".</summary>
    internal interface IQuantity
    {
        /// <summary>Plain names of the units it can have (<see cref="UnitNames.Of"/>).</summary>
        IReadOnlyList<string> Units { get; }

        /// <summary>The project writes 2,5 and not 2.5.</summary>
        bool DecimalComma { get; }

        double FromInternal(double raw, string unit);

        /// <summary>The internal value of a text as Revit reads it in this project; null when it cannot.</summary>
        double? Parse(string text);
    }

    /// <summary>One value of one element, as filters, groups and totals of model_query_elements see it. Plain C#, filled by the Bridge.</summary>
    internal sealed class QueryValue
    {
        /// <summary>The unit of a plain number from a member path: Revit gives no unit with it.</summary>
        public const string Internal = "internal (ft, ft2, ft3, rad)";

        /// <summary>The parameter is there and has no value.</summary>
        public static readonly QueryValue Nothing = new QueryValue(QueryKind.None, false);

        private Func<string?>? _shown;
        private string? _text;

        private QueryValue(QueryKind kind, bool exists = true) => (Kind, Exists) = (kind, exists);

        public QueryKind Kind { get; }

        /// <summary>Revit says that the parameter has a value (an empty text is one).</summary>
        public bool Exists { get; }

        /// <summary>The number in the project's unit; 1 or 0 for yes or no; the stored number of a choice.</summary>
        public double Number { get; private set; }

        /// <summary>The number in Revit's internal unit.</summary>
        public double Raw { get; private set; }

        /// <summary>Plain name of the unit of <see cref="Number"/>; null when it has none.</summary>
        public string? Unit { get; private set; }

        public double? Metric { get; private set; }

        public string? MetricUnit { get; private set; }

        public IQuantity? Quantity { get; private set; }

        public long? Id { get; private set; }

        /// <summary>The value of kind Other.</summary>
        public object? Json { get; private set; }

        /// <summary>The text Revit shows: rounded, in the language of Revit, with the separators of the project.</summary>
        public string? Text
        {
            get
            {
                if (_shown != null)
                {
                    _text = _shown();
                    _shown = null;
                }

                return _text;
            }
        }

        /// <summary>Revit shows a word where a number would be 0: the area of a room that is "Not Enclosed". That is no quantity.</summary>
        public bool IsWord => Kind == QueryKind.Number && Raw == 0 && Text is { } text && text.Any(char.IsLetter) && !text.Any(char.IsDigit);

        public static QueryValue OfNumber(double raw, double number, string? unit = null, double? metric = null, string? metricUnit = null, IQuantity? quantity = null, Func<string?>? shown = null) =>
            !IsFinite(raw)
                ? Nothing
                : new QueryValue(QueryKind.Number) { Raw = raw, Number = number, Unit = unit, Metric = metric, MetricUnit = metricUnit, Quantity = quantity, _shown = shown };

        /// <summary>False for NaN and the infinite: Revit has them for a flow that it could not calculate, and fails on them itself.</summary>
        public static bool IsFinite(double value) => !double.IsNaN(value) && !double.IsInfinity(value);

        /// <summary>A stored whole number: a count when Revit shows that number, else an entry of a list.</summary>
        public static QueryValue OfInteger(long value, string? shown)
        {
            var digits = new string((shown ?? string.Empty).Where(char.IsDigit).ToArray());
            var isCount = string.IsNullOrWhiteSpace(shown) || digits == Math.Abs((decimal)value).ToString(CultureInfo.InvariantCulture);
            return new QueryValue(isCount ? QueryKind.Whole : QueryKind.Choice)
            {
                Raw = value,
                Number = value,
                _text = string.IsNullOrWhiteSpace(shown) ? value.ToString(CultureInfo.InvariantCulture) : shown,
            };
        }

        public static QueryValue OfYesNo(bool yes, string? shown = null) =>
            new QueryValue(QueryKind.YesNo) { Raw = yes ? 1 : 0, Number = yes ? 1 : 0, Unit = "yes", _text = shown ?? (yes ? "Yes" : "No") };

        /// <param name="exists">Revit says that the parameter has a value.</param>
        public static QueryValue OfText(string? text, bool exists = true) =>
            new QueryValue(string.IsNullOrWhiteSpace(text) ? QueryKind.None : QueryKind.Text, exists) { _text = text };

        /// <param name="id">Null when it refers to nothing; Revit can show a text for that ("Unconnected").</param>
        public static QueryValue OfReference(long? id, string? shown, bool exists = true) =>
            new QueryValue(id == null && string.IsNullOrWhiteSpace(shown) ? QueryKind.None : QueryKind.Reference, exists) { Id = id, _text = shown };

        /// <summary>What a member path gave: numbers without a unit, a reference as {id, name}, a collection as the number of its items.</summary>
        public static QueryValue OfMember(object? value)
        {
            switch (value)
            {
                case null:
                    return Nothing;
                case bool yes:
                    return OfYesNo(yes);
                case string text:
                    return OfText(text);
                case double or float or decimal:
                    var number = Convert.ToDouble(value, CultureInfo.InvariantCulture);
                    return OfNumber(number, number, Internal);
                case int or long or short or byte or sbyte or ushort or uint:
                    return OfInteger(Convert.ToInt64(value, CultureInfo.InvariantCulture), null);
                case WireObject o when o.ContainsKey("items") && o["count"] is int count:
                    return OfInteger(count, null);
                case WireObject o when o.ContainsKey("name") && o["id"] is long id:
                    return OfReference(id == -1 ? (long?)null : id, o["name"] as string);
                default:
                    return new QueryValue(QueryKind.Other) { Json = value, _text = WireJson.Serialize(value) };
            }
        }

        /// <summary>A whole answer of the member path reader. A list of values stays a list: it is a key, but no number.</summary>
        public static QueryValue OfRead(WireObject read) =>
            OfMember(read["value"] is List<object?> && read["mm"] is { } mm ? new WireObject { { "mm", mm } } : read["value"]);

        /// <summary>The value as the key of a group.</summary>
        public object? ToKey()
        {
            switch (Kind)
            {
                case QueryKind.None:
                    return null;
                case QueryKind.Number when IsWord:
                    return Text;
                case QueryKind.Number:
                    var o = new WireObject { { "number", QueryTotals.Round(Number) }, { "unit", Unit ?? "none" } };
                    if (Metric != null)
                    {
                        o["metric"] = QueryTotals.Round(Metric.Value);
                        o["metric_unit"] = MetricUnit;
                    }

                    return o;
                case QueryKind.Whole:
                    return (long)Number;
                case QueryKind.YesNo:
                    return Number != 0;
                case QueryKind.Reference:
                    return new WireObject { { "id", Id }, { "name", Text } };
                case QueryKind.Other:
                    return Json;
                default:
                    return Text;
            }
        }

        /// <summary>Two values are in one group when this is the same: numbers after rounding, so that 100 mm made of feet is one size.</summary>
        public string Identity()
        {
            switch (Kind)
            {
                case QueryKind.None:
                    return string.Empty;
                case QueryKind.Number when !IsWord:
                    return "number " + QueryTotals.Round(Number).ToString("R", CultureInfo.InvariantCulture) + " " + Unit;
                case QueryKind.Whole:
                case QueryKind.YesNo:
                    return Kind + " " + Number.ToString("R", CultureInfo.InvariantCulture);
                case QueryKind.Reference when Id != null:
                    return "id " + Id.Value.ToString(CultureInfo.InvariantCulture);
                default:
                    return "text " + Text;
            }
        }
    }
}
