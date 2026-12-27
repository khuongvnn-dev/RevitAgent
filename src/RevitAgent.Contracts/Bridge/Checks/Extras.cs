namespace RevitAgent.Contracts.Bridge.Checks
{
    using System;
    using System.Collections.Generic;
    using System.Linq;
    using RevitAgent.Contracts.Bridge.Wire;

    /// <summary>What one new element is or has, for a property that nothing used: all names it answers to, or a length in feet.</summary>
    internal sealed class ExtraFact
    {
        /// <param name="names">The first one is told when none of them is the asked one.</param>
        /// <param name="shown">Told instead of the first one.</param>
        public ExtraFact(IEnumerable<string?> names, string? shown = null)
        {
            Names = names.Where(n => !string.IsNullOrWhiteSpace(n)).Select(n => n!).ToList();
            Shown = shown ?? Names.FirstOrDefault();
        }

        public ExtraFact(double feet) => (Names, Feet) = (new string[0], feet);

        public IReadOnlyList<string> Names { get; }

        public string? Shown { get; }

        public double? Feet { get; }

        public bool IsKnown => Names.Count > 0 || Feet != null;
    }

    /// <summary>
    /// Properties that an item gave although its kind does not need them: the name of a family beside its file, the category beside the type, the
    /// level of a lamp on a ceiling. When what they say is true of the new element, it is as asked; only the rest is a difference.
    /// </summary>
    internal static class Extras
    {
        private const string FamilyFile = ".rfa";

        /// <summary>Null when the value is true of every element that can tell; else the difference, with what the element has when that is known.</summary>
        /// <param name="facts">One per new element; null for one that has nothing of the kind.</param>
        /// <param name="feetPerUnit">Of the unit of the call; null when it has none.</param>
        public static LeftOut? Judge(LeftOut left, IEnumerable<ExtraFact?> facts, double? feetPerUnit)
        {
            var known = facts.Where(f => f?.IsKnown == true).Select(f => f!).ToList();
            var answers = known.Select(f => IsTrue(left, f, feetPerUnit)).ToList();
            var wrong = answers.IndexOf(false);
            if (known.Count == 0 || (wrong < 0 && answers.Contains(null)))
            {
                return left; // nothing tells whether it is true
            }

            return wrong < 0 ? null : new LeftOut(left.Name, left.Asked, left.Why + ", and it is not true of the new element", known[wrong].Feet is { } feet ? Math.Round(feet / feetPerUnit!.Value, 3) : known[wrong].Shown);
        }

        private static bool? IsTrue(LeftOut left, ExtraFact fact, double? feetPerUnit)
        {
            if (fact.Feet is { } feet)
            {
                try
                {
                    return feetPerUnit is { } unit && WireValues.AsDouble(left.Asked) is { } asked ? Math.Abs((asked * unit) - feet) <= Comparison.LengthTolerance : (bool?)null;
                }
                catch (FormatException)
                {
                    return null;
                }
            }

            var all = left.Asked is IEnumerable<object?> list ? list.ToList() : new List<object?> { left.Asked };
            return all.Count > 0 && all.All(a => WireValues.AsString(a) is { } text && fact.Names.Any(n => Same(left.Name, Bare(text), n)));
        }

        private static bool Same(string property, string asked, string name) =>
            DesignNames.Same(asked, name) || (property == "category" && DesignKinds.Word(asked.Trim()) == DesignKinds.Word(name));

        /// <summary>The name of the family in a file: "C:\\Families\\Chair.rfa" is Chair.</summary>
        private static string Bare(string text)
        {
            var name = text.Trim();
            return !name.EndsWith(FamilyFile, StringComparison.OrdinalIgnoreCase) ? name
                : name.Substring(name.LastIndexOfAny(new[] { '\\', '/' }) + 1).Replace(name.Substring(name.Length - FamilyFile.Length), string.Empty);
        }
    }
}
