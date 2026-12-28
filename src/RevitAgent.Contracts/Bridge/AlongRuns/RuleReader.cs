namespace RevitAgent.Contracts.Bridge.AlongRuns
{
    using System;
    using System.Collections.Generic;
    using System.Linq;
    using RevitAgent.Contracts.Bridge.Wire;

    /// <summary>
    /// Reads <c>rule</c> of the kinds sleeve and hanger (model_create_elements). Everything wrong with it goes to one list, so that the agent
    /// can correct it in one step. Shared (linked source) by the gateway and the Bridge. Plain C# for net48 and net8+.
    /// </summary>
    internal sealed class RuleReader
    {
        private readonly WireObject _raw;
        private readonly double _feet;
        private readonly List<string> _problems;

        private RuleReader(WireObject raw, double feet, List<string> problems)
        {
            (_raw, _feet, _problems) = (raw, feet, problems);
        }

        /// <summary>Null, with a problem, when <paramref name="value"/> is no object or has a key that is not in <paramref name="keys"/>.</summary>
        public static RuleReader? Open(object? value, double feet, string[] keys, string example, List<string> problems)
        {
            if (!(value is WireObject raw))
            {
                problems.Add("'rule' must be an object, e.g. " + example);
                return null;
            }

            var unknown = raw.Keys.Where(k => Array.IndexOf(keys, k) < 0).ToList();
            if (unknown.Count > 0)
            {
                problems.Add("rule has unknown " + string.Join(", ", unknown) + "; allowed: " + string.Join(", ", keys));
                return null;
            }

            return new RuleReader(raw, feet, problems);
        }

        public bool Has(string key) => _raw[key] != null;

        /// <summary>A length in feet, at least 0 (above 0 with <paramref name="positive"/>); null when absent or wrong.</summary>
        public double? Length(string key, bool positive = false)
        {
            if (!Has(key))
            {
                return null;
            }

            if (Number(_raw[key]) is { } n && (positive ? n > 0 : n >= 0))
            {
                return n * _feet;
            }

            _problems.Add("rule." + key + " must be a number " + (positive ? "above 0" : "from 0 up"));
            return null;
        }

        /// <summary>False when absent.</summary>
        public bool Flag(string key)
        {
            if (Has(key) && !(_raw[key] is bool))
            {
                _problems.Add("rule." + key + " must be true or false");
            }

            return _raw[key] is true;
        }

        public bool IsNumber(string key) => Number(_raw[key]) != null;

        /// <summary>Standard sizes in feet, ascending; null when the key holds something else.</summary>
        public List<double>? Sizes(string key)
        {
            var list = _raw[key] is List<object?> l ? l : new List<object?> { _raw[key] };
            var sizes = list.Select(Number).ToList();
            return sizes.Count == 0 || sizes.Any(s => !(s > 0)) ? null : sizes.Select(s => s!.Value * _feet).OrderBy(s => s).ToList();
        }

        /// <summary>One number, or rows [up to, value]; null when the key holds something else.</summary>
        public UpToTable? Table(string key)
        {
            if (Number(_raw[key]) is { } one)
            {
                return one > 0 ? new UpToTable(new[] { (double.PositiveInfinity, one * _feet) }) : null;
            }

            var rows = (_raw[key] as List<object?>)?.Select(r => r is List<object?> { Count: 2 } pair && Number(pair[0]) is { } upTo && Number(pair[1]) is { } value && upTo > 0 && value > 0
                ? (UpTo: upTo * _feet, Value: value * _feet)
                : (UpTo: 0, Value: 0)).ToList();
            return rows == null || rows.Count == 0 || rows.Any(r => r.Value <= 0) ? null : new UpToTable(rows);
        }

        /// <summary>The parameter names in <c>params</c>, by what they mean.</summary>
        public Dictionary<string, string> Names(string[] meanings)
        {
            var names = new Dictionary<string, string>(StringComparer.Ordinal);
            if (!Has("params"))
            {
                return names;
            }

            if (!(_raw["params"] is WireObject given) || given.Any(p => Array.IndexOf(meanings, p.Key) < 0 || !(p.Value is string s) || s.Trim().Length == 0))
            {
                _problems.Add("rule.params must name parameters of the family, e.g. {\"" + meanings[0] + "\": \"<name in Revit>\"}; keys: " + string.Join(", ", meanings) + ". Sizes themselves belong into the other keys of the rule");
                return names;
            }

            foreach (var p in given)
            {
                names[p.Key] = ((string)p.Value!).Trim();
            }

            return names;
        }

        public string? Text(string key)
        {
            if (Has(key) && !(_raw[key] is string))
            {
                _problems.Add("rule." + key + " must be a text");
            }

            return (_raw[key] as string)?.Trim() is { Length: > 0 } text ? text : null;
        }

        private static double? Number(object? value)
        {
            try
            {
                return value is List<object?> || value is WireObject || value is bool ? null : WireValues.AsDouble(value) is { } n && !double.IsNaN(n) && !double.IsInfinity(n) ? n : (double?)null;
            }
            catch (FormatException)
            {
                return null;
            }
        }
    }

    /// <summary>Rows "up to this size: this value", as tables of makers and standards give them. Feet.</summary>
    public sealed class UpToTable
    {
        internal const double Same = 0.05 / 304.8; // sizes of a table differ by more, rounding by less

        private readonly List<(double UpTo, double Value)> _rows;

        public UpToTable(IEnumerable<(double UpTo, double Value)> rows) => _rows = rows.OrderBy(r => r.UpTo).ToList();

        /// <summary>The largest size the table covers.</summary>
        public double Largest => _rows[_rows.Count - 1].UpTo;

        /// <summary>The value for <paramref name="size"/>; null beyond the last row.</summary>
        public double? For(double size)
        {
            foreach (var (upTo, value) in _rows)
            {
                if (size <= upTo + Same)
                {
                    return value;
                }
            }

            return null;
        }
    }
}
