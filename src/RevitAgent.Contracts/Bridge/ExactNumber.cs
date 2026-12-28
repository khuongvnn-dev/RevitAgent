namespace RevitAgent.Contracts.Bridge
{
    using System;
    using System.Globalization;

    /// <summary>
    /// The text Revit shows for a number with a unit is rounded as the project says: a door of 780 mm is "1" in a project in metres without
    /// decimals. When the text does not give the number back, the number follows it in a fixed metric unit: "1 (780 mm)".
    /// Compiled into the Bridge as linked source; plain C# for net48 and net8+.
    /// </summary>
    internal static class ExactNumber
    {
        /// <param name="shown">The text of Revit.</param>
        /// <param name="value">The stored number in the metric unit <paramref name="symbol"/>, one of <see cref="UnitNames.Metric"/>.</param>
        /// <param name="read">What the text says when it is read again, in the same unit; null when it cannot be read.</param>
        public static string Beside(string shown, double value, double? read, string symbol)
        {
            var tolerance = symbol switch
            {
                "mm" => Comparison.LengthTolerance * 304.8,
                "deg" => Comparison.AngleTolerance,
                _ => Math.Abs(value) * Comparison.PartTolerance,
            };
            return read is { } text && Math.Abs(text - value) <= tolerance + 1e-9 ? shown : shown + " (" + Text(value, symbol) + " " + symbol + ")";
        }

        private static string Text(double value, string symbol)
        {
            var digits = symbol == "mm" ? 2 : symbol == "deg" ? 3 : value == 0 ? 0 : Math.Min(15, Math.Max(0, 6 - (int)Math.Floor(Math.Log10(Math.Abs(value))))); // seven figures
            return Math.Round(value, digits).ToString("0.###############", CultureInfo.InvariantCulture);
        }
    }
}
