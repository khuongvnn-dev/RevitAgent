namespace RevitAgent.Contracts.Bridge
{
    using System;
    using System.Collections.Generic;
    using System.Globalization;
    using System.Linq;
    using RevitAgent.Contracts.Bridge.Wire;

    /// <summary>
    /// Groups and totals of model_query_elements, over all matching elements. The result does not depend on the order in which Revit
    /// gives the elements: sums carry their rounding error along (Neumaier) and are rounded once, at the end; groups are sorted by
    /// their keys; of equal smallest or largest values the lowest id is named. An element without a value is counted apart, never as 0,
    /// and numbers of different units are never added together.
    /// </summary>
    internal sealed class QueryTotals
    {
        /// <summary>Groups in one answer. The totals of the whole query do not depend on it.</summary>
        public const int MaxGroups = 500;

        private readonly IReadOnlyList<string> _groupBy;
        private readonly IReadOnlyList<string> _names;
        private readonly Group _all;
        private readonly Dictionary<string, Group> _groups = new Dictionary<string, Group>(StringComparer.Ordinal);

        public QueryTotals(IReadOnlyList<string> groupBy, IReadOnlyList<string> names)
        {
            _groupBy = groupBy;
            _names = names;
            _all = new Group(new QueryValue[0], names.Count);
        }

        /// <summary>Six decimals, like every other number of the Bridge.</summary>
        public static double Round(double value) => Math.Round(value, 6, MidpointRounding.AwayFromZero) + 0.0; // + 0.0 makes 0 of -0

        /// <param name="id">The element, to name the one with the smallest and the largest value.</param>
        /// <param name="keys">Its value for each name of group_by.</param>
        /// <param name="values">Its value for each name of totals; null when it has no such parameter.</param>
        public void Add(long id, IReadOnlyList<QueryValue> keys, IReadOnlyList<QueryValue?> values)
        {
            _all.Add(id, values);
            if (_groupBy.Count == 0)
            {
                return;
            }

            var identity = WireJson.Serialize(keys.Select(k => (object?)k.Identity()).ToList());
            if (!_groups.TryGetValue(identity, out var group))
            {
                _groups[identity] = group = new Group(keys, _names.Count);
            }

            group.Add(id, values);
        }

        /// <summary><c>{elements, totals, groups: [{key, elements, totals}], groups_total, groups_truncated}</c></summary>
        public WireObject ToWire()
        {
            var o = new WireObject { { "elements", _all.Elements } };
            if (_names.Count > 0)
            {
                o["totals"] = _all.Totals(_names);
            }

            if (_groupBy.Count > 0)
            {
                var sorted = _groups.OrderBy(g => g.Value.Keys, KeyOrder.Instance).ThenBy(g => g.Key, StringComparer.Ordinal).Select(g => g.Value).ToList();
                o["groups_total"] = sorted.Count;
                o["groups_truncated"] = sorted.Count > MaxGroups;
                o["groups"] = sorted.Take(MaxGroups).Select(g => (object?)g.ToWire(_groupBy, _names)).ToList();
            }

            return o;
        }

        /// <summary>Text as people sort it: "Level 2" before "Level 10".</summary>
        internal static int CompareText(string a, string b)
        {
            int i = 0, j = 0;
            while (i < a.Length && j < b.Length)
            {
                if (char.IsDigit(a[i]) && char.IsDigit(b[j]))
                {
                    var (x, y) = (Digits(a, ref i), Digits(b, ref j));
                    var byLength = x.Length.CompareTo(y.Length);
                    var c = byLength != 0 ? byLength : string.CompareOrdinal(x, y);
                    if (c != 0)
                    {
                        return c;
                    }
                }
                else
                {
                    var c = char.ToUpperInvariant(a[i++]).CompareTo(char.ToUpperInvariant(b[j++]));
                    if (c != 0)
                    {
                        return c;
                    }
                }
            }

            return (a.Length - i).CompareTo(b.Length - j);
        }

        /// <summary>The digits from <paramref name="at"/> on, without leading zeros.</summary>
        private static string Digits(string s, ref int at)
        {
            var start = at;
            while (at < s.Length && char.IsDigit(s[at]))
            {
                at++;
            }

            return s.Substring(start, at - start).TrimStart('0');
        }

        /// <summary>A sum that keeps what each addition rounds away (Neumaier's version of Kahan's summation).</summary>
        internal struct ExactSum
        {
            private double _sum;
            private double _lost;

            public double Value => _sum + _lost;

            public void Add(double x)
            {
                var t = _sum + x;
                _lost += Math.Abs(_sum) >= Math.Abs(x) ? (_sum - t) + x : (x - t) + _sum;
                _sum = t;
            }
        }

        private sealed class KeyOrder : IComparer<IReadOnlyList<QueryValue>>
        {
            public static readonly KeyOrder Instance = new KeyOrder();

            public int Compare(IReadOnlyList<QueryValue>? a, IReadOnlyList<QueryValue>? b)
            {
                for (var i = 0; i < a!.Count; i++)
                {
                    var c = Rank(a[i]).CompareTo(Rank(b![i]));
                    if (c == 0)
                    {
                        c = Rank(a[i]) == 0 ? a[i].Raw.CompareTo(b[i].Raw) : CompareText(a[i].Text ?? string.Empty, b[i].Text ?? string.Empty);
                    }

                    if (c != 0)
                    {
                        return c;
                    }
                }

                return 0;
            }

            /// <summary>Numbers, then texts, then the elements without a value.</summary>
            private static int Rank(QueryValue v) => v.Kind == QueryKind.None ? 2 : v.Kind is QueryKind.Number or QueryKind.Whole && !v.IsWord ? 0 : 1;
        }

        private sealed class Group
        {
            private readonly Total[] _totals;

            public Group(IReadOnlyList<QueryValue> keys, int totals)
            {
                Keys = keys;
                _totals = Enumerable.Range(0, totals).Select(_ => new Total()).ToArray();
            }

            public IReadOnlyList<QueryValue> Keys { get; }

            public int Elements { get; private set; }

            public void Add(long id, IReadOnlyList<QueryValue?> values)
            {
                Elements++;
                for (var i = 0; i < _totals.Length; i++)
                {
                    _totals[i].Add(id, values[i]);
                }
            }

            public WireObject Totals(IReadOnlyList<string> names)
            {
                var o = new WireObject();
                for (var i = 0; i < _totals.Length; i++)
                {
                    o[names[i]] = _totals[i].ToWire();
                }

                return o;
            }

            public WireObject ToWire(IReadOnlyList<string> groupBy, IReadOnlyList<string> names)
            {
                var key = new WireObject();
                for (var i = 0; i < Keys.Count; i++)
                {
                    key[groupBy[i]] = Keys[i].ToKey();
                }

                var o = new WireObject { { "key", key }, { "elements", Elements } };
                if (names.Count > 0)
                {
                    o["totals"] = Totals(names);
                }

                return o;
            }
        }

        /// <summary>One name of totals in one group.</summary>
        private sealed class Total
        {
            private readonly SortedDictionary<string, OneUnit> _units = new SortedDictionary<string, OneUnit>(StringComparer.Ordinal);
            private int _without;
            private int _others;
            private string? _example;

            public void Add(long id, QueryValue? v)
            {
                if (v == null || v.Kind == QueryKind.None)
                {
                    _without++;
                }
                else if ((v.Kind is QueryKind.Number or QueryKind.Whole or QueryKind.YesNo) && !v.IsWord)
                {
                    var unit = v.Unit ?? "none";
                    var key = unit + "|" + v.MetricUnit;
                    if (!_units.TryGetValue(key, out var one))
                    {
                        _units[key] = one = new OneUnit(unit, v.MetricUnit);
                    }

                    one.Add(id, v);
                }
                else
                {
                    _others++;
                    if (v.Text is { } text && (_example == null || string.CompareOrdinal(text, _example) < 0))
                    {
                        _example = text; // the first in the alphabet, whatever the order of the elements
                    }
                }
            }

            public WireObject ToWire()
            {
                WireObject o;
                if (_units.Count > 1)
                {
                    o = new WireObject
                    {
                        { "error", "mixed units: these numbers cannot be added together, see by_unit" },
                        { "by_unit", _units.Values.Select(u => { var one = u.ToWire(); one["with_value"] = u.Count; return (object?)one; }).ToList() },
                    };
                }
                else
                {
                    o = _units.Count == 1 ? _units.Values.First().ToWire() : new WireObject { { "sum", null } };
                }

                o["with_value"] = _units.Values.Sum(u => u.Count);
                o["without_value"] = _without;
                if (_others > 0)
                {
                    o["not_a_number"] = _others;
                    o["not_a_number_example"] = _example;
                }

                return o;
            }
        }

        /// <summary>Numbers that share a unit.</summary>
        private sealed class OneUnit
        {
            private readonly string _unit;
            private readonly string? _metricUnit;
            private ExactSum _sum;
            private ExactSum _metric;
            private (long Id, QueryValue Value)? _min;
            private (long Id, QueryValue Value)? _max;

            public OneUnit(string unit, string? metricUnit) => (_unit, _metricUnit) = (unit, metricUnit);

            public int Count { get; private set; }

            public void Add(long id, QueryValue v)
            {
                Count++;
                _sum.Add(v.Number);
                _metric.Add(v.Metric ?? 0);
                if (_min == null || v.Raw < _min.Value.Value.Raw || (v.Raw == _min.Value.Value.Raw && id < _min.Value.Id))
                {
                    _min = (id, v);
                }

                if (_max == null || v.Raw > _max.Value.Value.Raw || (v.Raw == _max.Value.Value.Raw && id < _max.Value.Id))
                {
                    _max = (id, v);
                }
            }

            public WireObject ToWire()
            {
                var (min, max) = (_min!.Value, _max!.Value);
                var o = Numbers(_sum.Value, min.Value.Number, max.Value.Number, _unit);
                if (_metricUnit != null)
                {
                    o["metric"] = Numbers(_metric.Value, min.Value.Metric ?? 0, max.Value.Metric ?? 0, _metricUnit);
                }

                o["min_id"] = min.Id;
                o["max_id"] = max.Id;
                return o;
            }

            private WireObject Numbers(double sum, double min, double max, string unit)
            {
                var o = new WireObject();
                if (UnitNames.CanAddUp(_unit))
                {
                    o["sum"] = Round(sum);
                }

                o["min"] = Round(min);
                o["max"] = Round(max);
                o["unit"] = unit;
                return o;
            }
        }
    }
}
