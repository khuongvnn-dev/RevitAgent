namespace RevitAgent.Contracts.Bridge.Checks
{
    using System;
    using System.Collections.Generic;
    using System.Globalization;
    using System.Linq;
    using System.Text.RegularExpressions;
    using RevitAgent.Contracts.Bridge.Wire;

    /// <summary>What a value says about a requirement.</summary>
    public enum Verdict
    {
        Passed,
        Failed,

        /// <summary>The value and the requirement cannot be compared, e.g. a text with a number.</summary>
        NotComparable,
    }

    /// <summary>
    /// One row of the requirement table a caller gives to model_check rules: the elements it is for, a parameter, and what its value must be. A
    /// filter is the same thing used to choose elements. The gateway reads the table to answer mistakes at once, the Bridge to judge the values.
    /// </summary>
    public sealed class Requirement
    {
        public static readonly string[] Ops = { "equals", "not_equals", "contains", "gt", "gte", "lt", "lte", "exists", "one_of", "between" };

        /// <summary>Values of <c>unit</c>, and the name each has in Revit's UnitTypeId.</summary>
        public static readonly IReadOnlyDictionary<string, string> Units = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase)
        {
            { "mm", "Millimeters" }, { "cm", "Centimeters" }, { "m", "Meters" }, { "in", "Inches" }, { "ft", "Feet" },
            { "m2", "SquareMeters" }, { "ft2", "SquareFeet" }, { "m3", "CubicMeters" }, { "ft3", "CubicFeet" }, { "l", "Liters" },
            { "deg", "Degrees" }, { "%", "Percentage" }, { "m/s", "MetersPerSecond" }, { "l/s", "LitersPerSecond" }, { "m3/h", "CubicMetersPerHour" },
            { "pa", "Pascals" }, { "w", "Watts" }, { "kw", "Kilowatts" }, { "c", "Celsius" },
        };

        private static readonly string[] RuleKeys = { "name", "category", "filters", "parameter", "op", "value", "unit" };
        private static readonly string[] FilterKeys = { "name", "parameter", "op", "value", "unit" };
        private static readonly Regex NumberWithUnit = new Regex(@"^\s*([-+]?\d+(?:\.\d+)?)\s*([A-Za-z%][A-Za-z0-9/]*)\s*$");

        private readonly List<string> _texts = new List<string>();
        private readonly List<double?> _numbers = new List<double?>();

        private Requirement(string name, string parameter, string op)
        {
            Name = name;
            Parameter = parameter;
            Op = op;
        }

        public string Name { get; }

        /// <summary>OST_ name or display name; null: every element of the scope.</summary>
        public string? Category { get; private set; }

        public List<Requirement> Filters { get; } = new List<Requirement>();

        public string Parameter { get; }

        public string Op { get; }

        /// <summary>One of <see cref="Units"/>; null: numbers are in the unit in which the project shows the parameter.</summary>
        public string? Unit { get; private set; }

        /// <summary>The requirement in words: "Diameter gte 50 mm".</summary>
        public string Text => Parameter + " " + Op + (Op == "exists" ? string.Empty : " " + string.Join(Op == "between" ? " and " : ", ", _texts) + (Unit == null ? string.Empty : " " + Unit));

        /// <summary>The mistakes in a table written as JSON text; empty when it can be used. For the gateway.</summary>
        public static List<string> Problems(string json)
        {
            var problems = new List<string>();
            Read(WireJson.Parse(json), problems);
            return problems;
        }

        internal static List<Requirement> Read(object? table, List<string> problems)
        {
            var rows = table is WireObject single ? new List<object?> { single } : table as List<object?> ?? new List<object?>();
            if (rows.Count == 0)
            {
                problems.Add("rules must be a list of objects");
            }

            return rows.Select((r, i) => ReadOne(r, "rules[" + i + "]", false, problems)).Where(r => r != null).Select(r => r!).ToList();
        }

        /// <summary>
        /// Judges a value: where both are numbers only the numbers count, because Revit rounds what it shows (374.5 as "375"); else the text it
        /// shows, in any case of letters.
        /// </summary>
        /// <param name="text">What Revit shows; null or blank when the parameter has no value.</param>
        public Verdict Judge(string? text, double? number)
        {
            var empty = string.IsNullOrWhiteSpace(text) && number == null;
            switch (Op)
            {
                case "exists":
                    return Of(!empty);
                case "equals":
                    return empty ? Verdict.Failed : Is(0);
                case "not_equals":
                    var same = empty ? Verdict.Failed : Is(0);
                    return same == Verdict.NotComparable ? same : Of(same == Verdict.Failed);
                case "one_of":
                    var all = empty ? new List<Verdict>() : Enumerable.Range(0, _texts.Count).Select(Is).ToList();
                    return all.Contains(Verdict.Passed) ? Verdict.Passed : all.Contains(Verdict.NotComparable) ? Verdict.NotComparable : Verdict.Failed;
                case "contains":
                    return Of(text != null && text.IndexOf(_texts[0], StringComparison.OrdinalIgnoreCase) >= 0);
            }

            if (empty)
            {
                return Verdict.Failed; // no value cannot be at least 50 mm
            }

            if (!(number is { } n))
            {
                return Verdict.NotComparable;
            }

            var limit = _numbers[0]!.Value;
            switch (Op)
            {
                case "gt":
                    return Of(n > limit + Slack(limit));
                case "gte":
                    return Of(n >= limit - Slack(limit));
                case "lt":
                    return Of(n < limit - Slack(limit));
                case "lte":
                    return Of(n <= limit + Slack(limit));
                default: // between
                    return Of(n >= limit - Slack(limit) && n <= _numbers[1]!.Value + Slack(_numbers[1]!.Value));
            }

            Verdict Is(int i)
            {
                if (_numbers[i] is { } b && number is { } a)
                {
                    return Of(Math.Abs(a - b) <= Slack(b));
                }

                if (Unit == null || _numbers[i] == null)
                {
                    return Of(string.Equals(text?.Trim(), _texts[i].Trim(), StringComparison.OrdinalIgnoreCase));
                }

                // 100 l/s was asked for and the value is not in that unit: "100" of something else is no answer, the text "100 l/s" is.
                return string.Equals(text?.Replace(" ", string.Empty), _texts[i].Trim() + Unit, StringComparison.OrdinalIgnoreCase) ? Verdict.Passed : Verdict.NotComparable;
            }
        }

        /// <summary>The value for a finding: with the exact number where Revit's rounded text looks like what was asked for.</summary>
        public object? Shown(object? shown, double? number)
        {
            if (!(shown is string text) || !(number is { } n) || !_texts.Any(t => text.Trim().StartsWith(t.Trim(), StringComparison.OrdinalIgnoreCase)))
            {
                return shown;
            }

            var exact = Math.Round(n, 4).ToString("0.####", CultureInfo.InvariantCulture);
            return !text.Any(char.IsDigit) || text.Contains(exact) ? text : text + " (exactly " + exact + ")";
        }

        /// <summary>The names most like <paramref name="wanted"/>, for a parameter that no element has.</summary>
        public static List<string> Closest(string wanted, IEnumerable<string> names, int count = 5)
        {
            string[] Words(string text) => text.Split(new[] { ' ', '_', '-', '.' }, StringSplitOptions.RemoveEmptyEntries);
            bool Holds(string text, string part) => text.IndexOf(part, StringComparison.OrdinalIgnoreCase) >= 0;
            var words = Words(wanted);
            return names.Distinct(StringComparer.OrdinalIgnoreCase)
                .Select(n => (Name: n, Score: (words.Count(w => Holds(n, w) || Words(n).Any(part => part.Length > 3 && Holds(w, part))) * 10.0 / Math.Max(1, words.Length)) - (Math.Abs(n.Length - wanted.Length) / 10.0)))
                .Where(n => n.Score > 0)
                .OrderByDescending(n => n.Score).ThenBy(n => n.Name, StringComparer.OrdinalIgnoreCase)
                .Take(count).Select(n => n.Name).ToList();
        }

        private static Verdict Of(bool passed) => passed ? Verdict.Passed : Verdict.Failed;

        /// <summary>Rounding of feet to millimetres must not fail a value that is right.</summary>
        private static double Slack(double value) => 1e-5 * Math.Max(1, Math.Abs(value));

        private static Requirement? ReadOne(object? raw, string what, bool filter, List<string> problems)
        {
            if (!(raw is WireObject o))
            {
                problems.Add(what + " must be an object" + (filter ? " {name, op, value}" : " {category, parameter, op, value}"));
                return null;
            }

            var keys = filter ? FilterKeys : RuleKeys;
            var unknown = o.Keys.Where(k => !keys.Contains(k)).ToList();
            if (unknown.Count > 0)
            {
                problems.Add(what + " has unknown " + string.Join(", ", unknown) + "; allowed: " + string.Join(", ", keys));
            }

            var parameter = Text1(o["parameter"]) ?? (filter ? Text1(o["name"]) : null);
            var value = o["value"];
            var op = Text1(o["op"])?.ToLowerInvariant().Replace(' ', '_') ?? (value == null ? "exists" : "equals");
            if (parameter == null)
            {
                problems.Add(what + " needs " + (filter ? "name" : "parameter") + ", the parameter to look at");
                return null;
            }

            if (!Ops.Contains(op))
            {
                problems.Add(what + ".op must be one of " + string.Join(", ", Ops) + " (got '" + op + "')");
                return null;
            }

            var result = new Requirement(filter ? parameter : Text1(o["name"]) ?? string.Empty, parameter, op) { Category = Text1(o["category"]), Unit = Text1(o["unit"])?.ToLowerInvariant() };
            result.ReadValues(value, what, problems);
            if (result.Unit != null && !Units.ContainsKey(result.Unit))
            {
                problems.Add(what + ".unit must be one of " + string.Join(", ", Units.Keys) + " (got '" + result.Unit + "')");
            }

            var filters = o["filters"];
            foreach (var (f, i) in (filters is WireObject one ? new List<object?> { one } : filters as List<object?> ?? new List<object?>()).Select((f, i) => (f, i)))
            {
                if (ReadOne(f, what + ".filters[" + i + "]", true, problems) is { } read)
                {
                    result.Filters.Add(read);
                }
            }

            return result.Name.Length > 0 ? result : result.Named(result.Text);
        }

        private Requirement Named(string name)
        {
            var copy = new Requirement(name, Parameter, Op) { Category = Category, Unit = Unit };
            copy._texts.AddRange(_texts);
            copy._numbers.AddRange(_numbers);
            copy.Filters.AddRange(Filters);
            return copy;
        }

        private void ReadValues(object? value, string what, List<string> problems)
        {
            var values = (value as List<object?> ?? new List<object?> { value }).Where(v => v != null).ToList();
            foreach (var v in values)
            {
                var text = WireValues.AsString(v)!;
                var match = v is string ? NumberWithUnit.Match(text) : Match.Empty;
                if (match.Success && Units.ContainsKey(match.Groups[2].Value) && (Unit == null || string.Equals(Unit, match.Groups[2].Value, StringComparison.OrdinalIgnoreCase)))
                {
                    Unit = match.Groups[2].Value.ToLowerInvariant(); // "100 mm"
                    text = match.Groups[1].Value;
                }

                _texts.Add(text);
                _numbers.Add(!(v is bool) && double.TryParse(text, NumberStyles.Float, CultureInfo.InvariantCulture, out var n) ? n : v is bool b ? (b ? 1 : 0) : (double?)null);
            }

            var needed = Op == "exists" ? 0 : Op == "between" ? 2 : 1;
            if (Op == "exists")
            {
                _texts.Clear();
                _numbers.Clear();
            }
            else if (Op == "one_of" ? _texts.Count == 0 : _texts.Count != needed)
            {
                problems.Add(what + ".value must be " + (Op == "between" ? "[lowest, highest]" : Op == "one_of" ? "a list" : "one value") + " for " + Op);
            }
            else if ((Op == "gt" || Op == "gte" || Op == "lt" || Op == "lte" || Op == "between") && _numbers.Any(n => n == null))
            {
                problems.Add(what + ".value must be a number for " + Op + " (got '" + string.Join(", ", _texts) + "')");
            }
        }

        private static string? Text1(object? value) => value is WireObject || value is List<object?> || string.IsNullOrWhiteSpace(WireValues.AsString(value)) ? null : WireValues.AsString(value)!.Trim();
    }
}
