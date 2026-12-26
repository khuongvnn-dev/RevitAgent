namespace RevitAgent.Contracts.Bridge
{
    using System;
    using System.Collections.Generic;
    using System.Globalization;
    using System.Linq;
    using System.Text.RegularExpressions;

    /// <summary>
    /// Units without the Revit API: a unit is the plain name inside Revit's identifier ("autodesk.unit.unit:millimeters-1.0.1" is
    /// "millimeters"), the same in every language and year. The Bridge asks Revit which of them a parameter can have and lets Revit
    /// convert; what is decided here is which unit a word means and which metric one is reported.
    /// </summary>
    public static class UnitNames
    {
        /// <summary>The unit of a number that measures nothing.</summary>
        internal const string General = "general";

        /// <summary>
        /// The fixed metric unit of a quantity: the first of these that Revit accepts for it. Lengths are millimetres everywhere, as in
        /// the "mm" of the member paths.
        /// </summary>
        private static readonly (string Name, string Symbol)[] MetricUnits =
        {
            ("millimeters", "mm"), ("squareMeters", "m2"), ("cubicMeters", "m3"), ("degrees", "deg"), ("litersPerSecond", "L/s"),
            ("metersPerSecond", "m/s"), ("pascals", "Pa"), ("pascalsPerMeter", "Pa/m"), ("watts", "W"), ("voltAmperes", "VA"), ("celsius", "C"),
            ("celsiusInterval", "K difference"), ("percentage", "%"), ("kilograms", "kg"), ("kilogramsPerCubicMeter", "kg/m3"),
            ("kilogramsPerMeter", "kg/m"), ("kilogramsPerSquareMeter", "kg/m2"), ("kilogramsPerSecond", "kg/s"), ("volts", "V"), ("amperes", "A"),
            ("hertz", "Hz"), ("lux", "lx"), ("lumens", "lm"), ("candelas", "cd"), ("kilonewtons", "kN"), ("kilonewtonsPerMeter", "kN/m"),
            ("kilonewtonsPerSquareMeter", "kN/m2"), ("kilonewtonMeters", "kNm"), ("megapascals", "MPa"), ("newtonsPerSquareMillimeter", "N/mm2"),
            ("wattsPerSquareMeter", "W/m2"), ("wattsPerSquareMeterKelvin", "W/(m2 K)"), ("squareMeterKelvinsPerWatt", "m2 K/W"),
            ("wattsPerMeterKelvin", "W/(m K)"), ("litersPerSecondSquareMeter", "L/(s m2)"), ("squareMetersPerMeter", "m2/m"),
            ("kilojoules", "kJ"), ("seconds", "s"),
        };

        /// <summary>What a caller may write behind a number, and the units it can mean (a slope in degrees is another unit than an angle).</summary>
        private static readonly Dictionary<string, string[]> Words = new Dictionary<string, string[]>(StringComparer.Ordinal)
        {
            { "mm", new[] { "millimeters" } }, { "cm", new[] { "centimeters" } }, { "dm", new[] { "decimeters" } }, { "m", new[] { "meters" } },
            { "in", new[] { "inches" } }, { "\"", new[] { "inches" } }, { "ft", new[] { "feet" } }, { "'", new[] { "feet" } },
            { "mm2", new[] { "squareMillimeters" } }, { "cm2", new[] { "squareCentimeters" } }, { "m2", new[] { "squareMeters" } },
            { "sqm", new[] { "squareMeters" } }, { "in2", new[] { "squareInches" } }, { "ft2", new[] { "squareFeet" } }, { "sf", new[] { "squareFeet" } },
            { "sqft", new[] { "squareFeet" } }, { "ha", new[] { "hectares" } },
            { "mm3", new[] { "cubicMillimeters" } }, { "cm3", new[] { "cubicCentimeters" } }, { "m3", new[] { "cubicMeters" } }, { "l", new[] { "liters" } },
            { "in3", new[] { "cubicInches" } }, { "ft3", new[] { "cubicFeet" } }, { "cf", new[] { "cubicFeet" } },
            { "deg", new[] { "degrees", "slopeDegrees" } }, { "rad", new[] { "radians" } }, { "%", new[] { "percentage" } },
            { "m/s", new[] { "metersPerSecond" } }, { "fpm", new[] { "feetPerMinute" } }, { "ft/min", new[] { "feetPerMinute" } }, { "ft/s", new[] { "feetPerSecond" } },
            { "l/s", new[] { "litersPerSecond" } }, { "l/min", new[] { "litersPerMinute" } }, { "l/h", new[] { "litersPerHour" } },
            { "m3/h", new[] { "cubicMetersPerHour" } }, { "m3/s", new[] { "cubicMetersPerSecond" } }, { "cfm", new[] { "cubicFeetPerMinute" } },
            { "gpm", new[] { "usGallonsPerMinute" } },
            { "pa", new[] { "pascals" } }, { "kpa", new[] { "kilopascals" } }, { "mpa", new[] { "megapascals" } }, { "bar", new[] { "bars" } },
            { "psi", new[] { "poundsForcePerSquareInch" } }, { "pa/m", new[] { "pascalsPerMeter" } },
            { "w", new[] { "watts" } }, { "kw", new[] { "kilowatts" } }, { "va", new[] { "voltAmperes" } }, { "kva", new[] { "kilovoltAmperes" } },
            { "btu/h", new[] { "britishThermalUnitsPerHour" } }, { "v", new[] { "volts" } }, { "a", new[] { "amperes" } }, { "hz", new[] { "hertz" } },
            { "c", new[] { "celsius", "celsiusInterval" } }, { "f", new[] { "fahrenheit", "fahrenheitInterval" } }, { "k", new[] { "kelvin", "kelvinInterval" } },
            { "kg", new[] { "kilograms" } }, { "t", new[] { "tonnes" } }, { "lb", new[] { "poundsMass" } }, { "kg/m", new[] { "kilogramsPerMeter" } },
            { "kg/m3", new[] { "kilogramsPerCubicMeter" } }, { "n", new[] { "newtons" } }, { "kn", new[] { "kilonewtons" } }, { "lx", new[] { "lux" } }, { "lm", new[] { "lumens" } },
        };

        /// <summary>Every unit name written here, for the test that looks them up in the Revit API of each year.</summary>
        internal static IEnumerable<string> All => MetricUnits.Select(u => u.Name).Append(General).Concat(Words.Values.SelectMany(names => names)).Distinct();

        /// <summary>The plain name in a Revit unit identifier; null for none.</summary>
        public static string? Of(string? typeId)
        {
            if (string.IsNullOrEmpty(typeId))
            {
                return null;
            }

            var colon = typeId!.LastIndexOf(':');
            var name = colon >= 0 ? typeId.Substring(colon + 1) : typeId;
            var dash = name.IndexOf('-');
            return dash >= 0 ? name.Substring(0, dash) : name;
        }

        /// <summary>
        /// The metric unit to report for a quantity that can have the units <paramref name="valid"/>; null when none of the known ones fits.
        /// A plain Number has none either: Revit can show it as a percentage, but a factor of 2.5 is not meant as 250 %. "general" marks it,
        /// a real percentage (slope, demand factor) does not list that unit.
        /// </summary>
        public static (string Name, string Symbol)? Metric(IEnumerable<string> valid)
        {
            var names = new HashSet<string>(valid, StringComparer.Ordinal);
            if (names.Contains(General))
            {
                return null;
            }

            foreach (var unit in MetricUnits)
            {
                if (names.Contains(unit.Name))
                {
                    return unit;
                }
            }

            return null;
        }

        /// <summary>True when the word is a unit ("mm", "m²", "°", "millimeters"), whether or not it fits a parameter.</summary>
        public static bool IsWord(string word) =>
            Words.ContainsKey(Plain(word)) || Words.Values.Any(names => names.Contains(word.Trim(), StringComparer.OrdinalIgnoreCase));

        /// <summary>Which of the units <paramref name="valid"/> the word means; null when it means none of them.</summary>
        public static string? Meant(string word, IEnumerable<string> valid)
        {
            var names = valid.ToList();
            return names.Find(n => string.Equals(n, word.Trim(), StringComparison.OrdinalIgnoreCase))
                ?? (Words.TryGetValue(Plain(word), out var meant) ? meant.FirstOrDefault(names.Contains) : null);
        }

        /// <summary>The words that fit a quantity, for a message: "mm, cm, dm, m, in, ft".</summary>
        public static string WordsFor(IEnumerable<string> valid)
        {
            var names = new HashSet<string>(valid, StringComparer.Ordinal);
            return string.Join(", ", Words
                .Where(w => (char.IsLetter(w.Key[0]) || w.Key == "%") && w.Value.Any(names.Contains))
                .GroupBy(w => w.Value[0])
                .Select(g => g.First().Key));
        }

        /// <summary>False for a temperature or a slope: 20 °C and 22 °C are not 42 °C.</summary>
        public static bool CanAddUp(string? unit) =>
            unit == null || !(unit is "celsius" or "fahrenheit" or "kelvin" or "rankine" or "slopeDegrees" or "1ToRatio" ||
                unit.StartsWith("riseDividedBy", StringComparison.Ordinal) || unit.StartsWith("ratioTo", StringComparison.Ordinal));

        private static string Plain(string word) => word.Trim().ToLowerInvariant()
            .Replace("²", "2").Replace("³", "3").Replace("^", string.Empty).Replace("º", "°").Replace("°c", "c").Replace("°f", "f").Replace("°", "deg")
            .Replace("″", "\"").Replace("′", "'").Replace("degrees", "deg").Replace("sq m", "sqm").Replace("sq ft", "sqft");
    }

    /// <summary>A number a caller wrote as text, without guessing: "300", "300 mm", "2,5 m", "1 200.5", "-30°".</summary>
    public static class NumberText
    {
        // \s also matches the no-break spaces that Revit and Excel put between thousands.
        private static readonly Regex Pattern = new Regex(
            @"^(?<number>[+-]?(?:\d[\d.,\s]*|[.,]\d+)(?:[eE][+-]?\d+)?)\s*(?<unit>[^\d\s].*)?$", RegexOptions.CultureInvariant);

        private static readonly Regex SpacedThousands = new Regex(@"^[+-]?\d{1,3}(?:\s\d{3})+(?![\d\s])", RegexOptions.CultureInvariant);

        /// <summary>
        /// Reads a number and the word behind it. False when the text is no single number (9' 2"); <paramref name="error"/> is null then, or
        /// says why a text that looks like a number can mean two of them.
        /// </summary>
        public static bool TryRead(string? text, out double number, out string? unit, out string? error)
        {
            number = 0;
            unit = null;
            error = null;
            var match = Pattern.Match((text ?? string.Empty).Trim());
            if (!match.Success)
            {
                return false;
            }

            var digits = match.Groups["number"].Value.Trim();
            var word = match.Groups["unit"].Value.Trim();
            if (SpacedThousands.IsMatch(digits))
            {
                digits = Regex.Replace(digits, @"\s", string.Empty);
            }

            if (!TryDecimal(digits, out number, out error) || (word.Any(char.IsDigit) && !UnitNames.IsWord(word)))
            {
                return false;
            }

            unit = word.Length > 0 ? word : null;
            return true;
        }

        /// <summary>A dot or a comma is a decimal point unless the text shows that it separates thousands. "1,234" shows neither.</summary>
        private static bool TryDecimal(string digits, out double number, out string? error)
        {
            number = 0;
            error = null;
            int dots = digits.Count(c => c == '.'), commas = digits.Count(c => c == ',');
            if (commas == 1 && dots == 0 && Regex.IsMatch(digits, @"^[+-]?[1-9]\d{0,2},\d{3}$"))
            {
                error = "'" + digits + "' can be a decimal number or thousands: pass a JSON number";
                return false;
            }

            char? point = dots > 0 && commas > 0 ? (digits.LastIndexOf('.') > digits.LastIndexOf(',') ? '.' : ',')
                : dots == 1 ? '.'
                : commas == 1 ? ','
                : (char?)null;
            var at = point == null ? digits.Length : digits.LastIndexOf(point.Value);
            var whole = digits.Substring(0, at);
            if (whole.IndexOfAny(new[] { '.', ',' }) >= 0 && !Regex.IsMatch(whole, @"^[+-]?\d{1,3}(?:(?:\.\d{3})+|(?:,\d{3})+)$"))
            {
                return false;
            }

            var plain = whole.Replace(".", string.Empty).Replace(",", string.Empty) + (point == null ? string.Empty : "." + digits.Substring(at + 1));
            return double.TryParse(plain, NumberStyles.Float, CultureInfo.InvariantCulture, out number) && !double.IsInfinity(number);
        }
    }
}
