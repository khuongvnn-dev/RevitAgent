namespace RevitAgent.Contracts.Bridge
{
    using System.Collections.Generic;
    using System.Linq;

    /// <summary>
    /// The numbers of one call that came without a unit and were read in the unit of the project. They keep that meaning, but the answer and every
    /// error say so in one line: 1300 for a door in a project in metres is 1300 m, and Revit then only says that it cannot make the type.
    /// Compiled into the Bridge as linked source; plain C# for net48 and net8+.
    /// </summary>
    internal sealed class BareNumbers
    {
        private const int Length = 0;

        /// <summary>The quantities that are told, each with the units of the example; the first one also tells the quantity from others.</summary>
        private static readonly string[][] Quantities =
        {
            new[] { "millimeters", "meters" }, new[] { "squareMeters", "squareMillimeters" }, new[] { "cubicMeters", "liters" }, new[] { "degrees", "radians" },
        };

        private static readonly Dictionary<string, string> Symbols = new Dictionary<string, string>
        {
            { "millimeters", "mm" }, { "centimeters", "cm" }, { "decimeters", "dm" }, { "meters", "m" }, { "metersCentimeters", "m" },
            { "feet", "ft" }, { "feetFractionalInches", "ft" }, { "inches", "in" }, { "fractionalInches", "in" },
            { "squareMillimeters", "mm²" }, { "squareCentimeters", "cm²" }, { "squareMeters", "m²" }, { "squareFeet", "ft²" }, { "squareInches", "in²" },
            { "cubicMillimeters", "mm³" }, { "cubicCentimeters", "cm³" }, { "cubicMeters", "m³" }, { "cubicFeet", "ft³" }, { "cubicInches", "in³" }, { "liters", "L" },
            { "degrees", "°" }, { "degreesMinutes", "°" }, { "radians", "rad" },
        };

        private readonly bool _takesUnits;
        private readonly SortedDictionary<int, (string Number, string Unit)> _first = new SortedDictionary<int, (string Number, string Unit)>();

        /// <param name="takesUnits">The tool has an argument <c>units</c>, which counts for lengths.</param>
        public BareNumbers(bool takesUnits) => _takesUnits = takesUnits;

        /// <summary>Every unit name written here, for the test that looks them up in the Revit API of each year.</summary>
        internal static IEnumerable<string> Units => Symbols.Keys.Concat(Quantities.SelectMany(q => q)).Distinct();

        /// <summary>One line for the whole call, with the first number of each quantity; null when there is nothing to say.</summary>
        public string? Note
        {
            get
            {
                if (_first.Count == 0)
                {
                    return null;
                }

                var all = _first.ToList();
                var (number, unit) = all[0].Value;
                var other = Quantities[all[0].Key].First(u => Symbol(u) != Symbol(unit));
                return string.Join(", ", all.Select((q, i) => q.Value.Number + (i == 0 ? " read as " : " as ") + With(q.Value.Number, q.Value.Unit)))
                    + (all.Count == 1 ? ", the project unit" : ": the project units") + "; if you meant another, "
                    + (_takesUnits && all[0].Key == Length ? "pass units: \"" + Symbol(other) : "write it: \"" + With(number, other)) + "\".";
            }
        }

        /// <param name="written">The number as the caller wrote it.</param>
        /// <param name="unit">The project's unit for the parameter, as in <see cref="UnitNames"/>.</param>
        /// <param name="valid">All units the parameter can have.</param>
        public void Add(string written, double number, string unit, IEnumerable<string> valid)
        {
            var units = new HashSet<string>(valid);
            var quantity = System.Array.FindIndex(Quantities, q => units.Contains(q[0]));
            if (quantity >= 0 && number != 0 && !_first.ContainsKey(quantity)) // nothing is nothing in every unit
            {
                _first[quantity] = (written, unit);
            }
        }

        private static string Symbol(string unit) => Symbols.TryGetValue(unit, out var symbol) ? symbol : unit;

        private static string With(string number, string unit) => number + (Symbol(unit) == "°" ? string.Empty : " ") + Symbol(unit);
    }
}
