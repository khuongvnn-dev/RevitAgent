namespace RevitAgent.Contracts.Bridge.Checks
{
    using System;
    using System.Collections.Generic;
    using System.Linq;
    using RevitAgent.Contracts.Bridge.Wire;

    /// <summary>What became of one part of a design item; most items have one, a route has one for each of its segments.</summary>
    internal sealed class DesignVerdict
    {
        public DesignVerdict(string problem, int segment = 0) => (Problem, Segment) = (problem, segment);

        /// <summary>One of the words of <see cref="DesignReport"/>.</summary>
        public string Problem { get; }

        public int Segment { get; }

        public List<long> Ids { get; } = new List<long>();

        /// <summary>{what, design, model, by, unit}</summary>
        public List<WireObject> Differences { get; } = new List<WireObject>();

        public object? MovedBy { get; set; }

        /// <summary>For another kind: what was asked and what is there.</summary>
        public string? Design { get; set; }

        public string? Model { get; set; }

        public string? Because { get; set; }

        /// <summary>The verdict on an element of the right kind: right when nothing differs.</summary>
        public static DesignVerdict Of(Comparison check, int segment, IEnumerable<long> ids)
        {
            var differences = check.AsDesign();
            var problem = differences.Count == 0 ? DesignReport.Right : differences.All(d => d[Comparison.SameHeight] is true) ? DesignReport.OnlyConstraint : DesignReport.Differs;
            var verdict = new DesignVerdict(problem, segment) { MovedBy = differences.Count == 0 ? null : check.MovedBy() };
            verdict.Ids.AddRange(ids);
            var told = new HashSet<string>(StringComparer.Ordinal);
            verdict.Differences.AddRange(differences.Where(d => told.Add(WireJson.Serialize(d)))); // several pieces can have the same one
            return verdict;
        }
    }

    /// <summary>
    /// Counts what became of the items of a design and writes it into the answer of the check: one finding for every item that is not right, and
    /// one for every element that no item asked for. An item that could not be judged is never counted as right, and one of which something was
    /// left out only as <see cref="RightSoFar"/>.
    /// </summary>
    internal sealed class DesignReport
    {
        public const string Right = "right";

        /// <summary>Nothing differs, but the item also asks for something that nothing was compared with (<see cref="DesignGaps"/>).</summary>
        public const string RightSoFar = "right_as_far_as_compared";
        public const string Differs = "differs";

        /// <summary>It stands and ends where it was asked, but hangs on another level or on none.</summary>
        public const string OnlyConstraint = "differs_only_in_constraint";
        public const string WrongKind = "wrong_kind";
        public const string Missing = "missing";
        public const string Extra = "extra";

        private static readonly string[] Worst = { Missing, WrongKind, Differs, OnlyConstraint, Right };

        private readonly Dictionary<string, int> _counts = Worst.ToDictionary(p => p, _ => 0);
        private readonly SortedDictionary<string, int> _extras = new SortedDictionary<string, int>(StringComparer.Ordinal);
        private readonly SortedDictionary<string, List<int>> _open = new SortedDictionary<string, List<int>>(StringComparer.Ordinal);
        private readonly Dictionary<string, int> _keys = new Dictionary<string, int>(StringComparer.Ordinal);
        private readonly CheckResult _result;
        private int _notChecked;
        private int _rightSoFar;

        public DesignReport(CheckResult result) => _result = result;

        /// <summary>The elements that were compared with an item, and those of them that are not as it asks.</summary>
        public HashSet<long> Compared { get; } = new HashSet<long>();

        public HashSet<long> Differing { get; } = new HashSet<long>();

        /// <summary>Those that are as asked in all that was compared, but not all was.</summary>
        public HashSet<long> ComparedInPart { get; } = new HashSet<long>();

        /// <param name="asked">The item in a few words: "wall 'Basic Wall: 200 mm' at [0, 0]".</param>
        /// <param name="key">The text of the item, the same in every call and at every place of the list.</param>
        /// <param name="gaps">What of it was not compared.</param>
        public void Item(int index, string asked, string key, IReadOnlyList<DesignVerdict> verdicts, DesignGaps? gaps = null)
        {
            var problem = Worst.First(w => verdicts.Any(v => v.Problem == w));
            var isPartly = Tell(index, problem, gaps);
            if (problem == Right && isPartly)
            {
                _rightSoFar++;
            }
            else
            {
                _counts[problem]++;
            }

            _result.Checked++;
            foreach (var verdict in verdicts)
            {
                Compared.UnionWith(verdict.Ids);
                if (verdict.Problem != Right && verdict.Problem != OnlyConstraint) // place, size and height are as asked then
                {
                    Differing.UnionWith(verdict.Ids);
                }
                else if (isPartly)
                {
                    ComparedInPart.UnionWith(verdict.Ids);
                }
            }

            if (problem != Right)
            {
                var wrong = verdicts.Where(v => v.Problem != Right).ToList();
                _result.Add((Array.IndexOf(Worst, problem) * 1e6) + index, Key(problem + "|" + key + "|" + string.Join(";", wrong.Select(Text))), () => ToWire(index, asked, problem, verdicts.Count, wrong));
            }
        }

        public void NotJudged(int index, string kind, string reason)
        {
            _notChecked++;
            _result.NotChecked(reason, Name(index, kind));
        }

        /// <summary>Names what of an item was not compared; true when the caller asked for some of it. Of a missing or wrong element nobody asks.</summary>
        private bool Tell(int index, string problem, DesignGaps? gaps)
        {
            if (gaps == null || problem is Missing or WrongKind)
            {
                return false;
            }

            gaps.Reasons.ForEach(r => _result.NotChecked(r, Name(index, gaps.Kind)));
            foreach (var name in gaps.Properties)
            {
                if (!_open.TryGetValue(name, out var items))
                {
                    _open[name] = items = new List<int>();
                }

                items.Add(index);
            }

            return gaps.Properties.Count > 0;
        }

        private static string Name(int index, string kind) => "items[" + index + "] (" + kind + ")";

        /// <param name="category">The category as Revit shows it.</param>
        public void ExtraElement(long id, string category, Func<WireObject> describe, string? because)
        {
            _extras[category] = _extras.TryGetValue(category, out var count) ? count + 1 : 1;
            _result.Add((Worst.Length * 1e6) + _extras.Values.Sum(), Extra + "|" + id, () =>
            {
                var o = new WireObject { { "problem", Extra } };
                foreach (var entry in describe())
                {
                    o[entry.Key] = entry.Value;
                }

                if (because != null)
                {
                    o["because"] = because;
                }

                return o;
            });
        }

        public void Finish()
        {
            var summary = new WireObject { { "items", _result.InScope } };
            foreach (var problem in new[] { Right, Differs, OnlyConstraint, WrongKind, Missing })
            {
                summary[problem] = _counts[problem];
                if (problem == Right)
                {
                    summary[RightSoFar] = _rightSoFar;
                }
            }

            summary[Extra] = _extras.Values.Sum();
            summary["not_checked"] = _notChecked;
            _result.Summary["summary"] = summary;
            if (_extras.Count > 0)
            {
                var categories = new WireObject();
                foreach (var entry in _extras)
                {
                    categories[entry.Key] = entry.Value;
                }

                _result.Summary["extra_by_category"] = categories;
            }

            const int Most = 10;
            if (_open.Count > 0)
            {
                _result.Notes.Add("Asked in the items but NOT compared: " + string.Join("; ", _open.Select(i => "'" + i.Key + "' (items " + string.Join(", ", i.Value.Take(Most)) + (i.Value.Count > Most ? " and " + (i.Value.Count - Most) + " more" : string.Empty) + ")"))
                    + ". not_checked says why. Such an item without a difference counts as " + RightSoFar + ", not as right: look at these values another way.");
            }
        }

        private string Key(string key)
        {
            _keys[key] = _keys.TryGetValue(key, out var count) ? count + 1 : 1;
            return count == 0 ? key : key + "#" + (count + 1); // the same item twice in the list
        }

        private static string Text(DesignVerdict v) => v.Segment + ":" + v.Problem + ":" + v.Model + ":" + string.Join(",", v.Differences.Select(d => WireValues.AsString(d["what"]) + "=" + (d["model"] is List<object?> || d["model"] is WireObject ? WireJson.Serialize(d["model"]) : WireValues.AsString(d["model"]))));

        private static WireObject ToWire(int index, string asked, string problem, int segments, List<DesignVerdict> wrong)
        {
            var o = new WireObject { { "problem", problem }, { "item", index }, { "asked", asked } };
            if (segments == 1)
            {
                Describe(o, wrong[0]);
                return o;
            }

            o["segments"] = segments;
            o["not_right"] = wrong.Select(v =>
            {
                var part = new WireObject { { "segment", v.Segment }, { "problem", v.Problem } };
                Describe(part, v);
                return (object?)part;
            }).ToList();
            return o;
        }

        private static void Describe(WireObject o, DesignVerdict v)
        {
            if (v.Ids.Count > 0)
            {
                o["ids"] = v.Ids.Select(i => (object?)i).ToList();
            }

            void Tell(string name, object? value)
            {
                if (value != null)
                {
                    o[name] = value;
                }
            }

            Tell("design", v.Design);
            Tell("model", v.Model);
            Tell("moved_by", v.MovedBy);
            Tell("differences", v.Differences.Count > 0 ? v.Differences : null);
            Tell("because", v.Because);
        }
    }
}
