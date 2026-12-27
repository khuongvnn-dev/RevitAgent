namespace RevitAgent.Bridge.Tools.Checks
{
    using System;
    using System.Collections.Generic;
    using System.Linq;
    using Autodesk.Revit.DB;
    using RevitAgent.Contracts.Bridge.Checks;
    using RevitAgent.Contracts.Bridge.Wire;
    using RevitAgent.Contracts.Protocol;
    using RevitException = Autodesk.Revit.Exceptions.ApplicationException;

    /// <summary>model_check rules: a table of requirements against the values in the model.</summary>
    internal static class RuleCheck
    {
        private const int MaxShown = 20;

        public static CheckResult Run(CheckRun run)
        {
            var result = new CheckResult(CheckVocabulary.Rules) { Of = "values" };
            if (run.Rules.Count == 0)
            {
                throw ToolArgs.Invalid("The check rules needs 'rules': [{category, parameter, op, value, unit, name}].");
            }

            var perRule = new List<object?>();
            for (var i = 0; i < run.Rules.Count; i++)
            {
                var rule = run.Rules[i];
                var elements = Those(run, rule).ToList();
                result.InScope += elements.Count;
                int looked = 0, passed = 0, failed = 0, without = 0, strange = 0, unread = 0;
                foreach (var e in elements)
                {
                    if (result.StopIfOver(run.Clock))
                    {
                        break;
                    }

                    looked++;
                    Value? value = null;
                    if (!result.Try<RevitException>("reading '" + rule.Parameter + "'", Ids.Of(e.Id), () => value = Read(run, e, rule.Parameter, rule.Unit)))
                    {
                        unread++;
                        continue;
                    }

                    if (value is { Late: { } late })
                    {
                        unread++;
                        result.NotChecked("'" + rule.Parameter + "': " + late, Ids.Of(e.Id));
                        continue;
                    }

                    if (value == null && rule.Op != "exists")
                    {
                        without++;
                        result.NotChecked("has no parameter '" + rule.Parameter + "'", Ids.Of(e.Id));
                        continue;
                    }

                    switch (value is { } v ? rule.Judge(v.Text, v.Number) : Verdict.Failed)
                    {
                        case Verdict.Passed:
                            passed++;
                            break;
                        case Verdict.NotComparable:
                            strange++;
                            result.NotChecked("'" + rule.Parameter + "' has no number to compare" + (rule.Unit == null ? string.Empty : " in " + rule.Unit), Ids.Of(e.Id));
                            break;
                        default:
                            failed++;
                            result.Add(i, rule.Name + " " + Ids.Of(e.Id), () => MepCheck.With(run.Describe(e), ("rule", rule.Name), ("value", rule.Shown(value?.Shown, value?.Number)), ("on", value is { OnType: true } ? "type" : null)));
                            break;
                    }
                }

                result.Checked += looked - without - strange - unread;
                var o = new WireObject
                {
                    { "name", rule.Name }, { "requirement", rule.Text }, { "category", rule.Category }, { "elements", elements.Count },
                    { "result", failed > 0 ? "failed" : elements.Count == 0 ? CheckResult.NothingToCheck : looked < elements.Count || without + strange + unread > 0 ? CheckResult.Incomplete : "passed" },
                    { "passed", passed }, { "failed", failed },
                };
                if (without + strange + unread > 0)
                {
                    o["not_checked"] = without + strange + unread;
                }

                if (without > 0 && without == looked)
                {
                    o["parameters_like_it"] = Requirement.Closest(rule.Parameter, elements.Take(MaxShown).SelectMany(Names));
                }

                perRule.Add(o);
            }

            result.Summary["rules"] = perRule;
            return result;
        }

        /// <summary>The names of the requirements an element does not meet, and how many it meets; for the grade.</summary>
        public static int Judge(CheckRun run, Element e, List<string> failed)
        {
            var met = 0;
            foreach (var rule in run.Rules.Where(r => IsFor(run, r, e)))
            {
                if (Known(Read(run, e, rule.Parameter, rule.Unit), rule.Parameter) is { } v && rule.Judge(v.Text, v.Number) == Verdict.Passed)
                {
                    met++;
                }
                else
                {
                    failed.Add(rule.Name);
                }
            }

            return met;
        }

        private static IEnumerable<Element> Those(CheckRun run, Requirement rule) => run.Elements.Where(e => IsFor(run, rule, e));

        private static bool IsFor(CheckRun run, Requirement rule, Element e) =>
            (rule.Category == null ? CheckRun.IsBody(e) || e is SpatialElement : e.Category?.Id == run.CategoryOf(rule.Category))
            && rule.Filters.All(f => Known(Read(run, e, f.Parameter, f.Unit), f.Parameter) is { } v && f.Judge(v.Text, v.Number) == Verdict.Passed);

        /// <summary>For a value that decides what is looked at: while Revit calculates it, there is no answer that could be trusted.</summary>
        private static Value? Known(Value? value, string parameter) =>
            value is { Late: { } late } && late != ParameterReader.NotCalculated ? throw new BridgeToolException(GatewayErrorCodes.Busy, "'" + parameter + "': " + late + ".") : value;

        /// <summary>The value on the element, else on its type; null when neither has the parameter.</summary>
        private static Value? Read(CheckRun run, Element e, string name, string? unit)
        {
            var p = ParameterReader.Lookup(e, name);
            var onType = p == null;
            if (p == null && e.Document.GetElement(e.GetTypeId()) is { } type)
            {
                p = ParameterReader.Lookup(type, name);
            }

            if (p == null)
            {
                return ParameterReader.Late(e, name) is { } unknown ? new Value(null, null, null, false) { Late = unknown } : null;
            }

            if (ParameterReader.NoValue(p) is { } late)
            {
                return new Value(null, null, null, onType) { Late = late };
            }

            var text = p.HasValue ? ParameterReader.Display(p) : null;
            if (!p.HasValue)
            {
                return new Value(text, null, null, onType);
            }

            if (unit == null || p.StorageType != StorageType.Double)
            {
                var number = NumberOf(p, run.Doc);
                return new Value(text, number, string.IsNullOrEmpty(text) ? number : text, onType);
            }

            try
            {
                var wanted = (ForgeTypeId)typeof(UnitTypeId).GetProperty(Requirement.Units[unit])!.GetValue(null)!;
                if (!UnitUtils.IsValidUnit(p.Definition.GetDataType(), wanted))
                {
                    return new Value(text, null, text, onType); // a length cannot be read in litres per second
                }

                var value = UnitUtils.ConvertFromInternalUnits(p.AsDouble(), wanted);
                return new Value(text, value, Math.Round(value, 4) + " " + unit, onType);
            }
            catch (RevitException)
            {
                return new Value(text, null, text, onType);
            }
        }

        /// <summary>The number of a value without a unit asked for: in the display unit of the project, texts when they are a plain number.</summary>
        private static double? NumberOf(Parameter p, Document doc)
        {
            switch (p.StorageType)
            {
                case StorageType.Double:
                    var unit = ParameterReader.DisplayUnit(p, doc);
                    return unit != null ? UnitUtils.ConvertFromInternalUnits(p.AsDouble(), unit) : p.AsDouble();
                case StorageType.Integer:
                    return p.AsInteger();
                case StorageType.String:
                    return double.TryParse(p.AsString(), System.Globalization.NumberStyles.Float, System.Globalization.CultureInfo.InvariantCulture, out var d) ? d : (double?)null;
                default:
                    return null;
            }
        }

        private static IEnumerable<string> Names(Element e) =>
            new[] { e, e.Document.GetElement(e.GetTypeId()) }.Where(x => x != null).SelectMany(x => ParameterReader.All(x)).Select(p => p.Definition?.Name ?? string.Empty).Where(n => n.Length > 0);

        private sealed class Value
        {
            public Value(string? text, double? number, object? shown, bool onType) => (Text, Number, Shown, OnType) = (text, number, shown, onType);

            /// <summary>Why there is no value now; see <see cref="ParameterReader.NoValue"/>.</summary>
            public string? Late { get; set; }

            public string? Text { get; }

            public double? Number { get; }

            public object? Shown { get; }

            public bool OnType { get; }
        }
    }
}
