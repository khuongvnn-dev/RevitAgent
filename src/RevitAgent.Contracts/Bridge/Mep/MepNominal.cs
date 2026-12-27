namespace RevitAgent.Contracts.Bridge.Mep
{
    using System;
    using System.Globalization;
    using System.Linq;

    /// <summary>
    /// Pipe sizes that are one nominal size under two names: 1" and DN 25. A family from an inch library has a connector of 25.4 mm, a metric
    /// pipe one of 25 mm, and in reality they are screwed together. It is a table and no tolerance: 1/2" and DN 15 are 15 percent apart, while
    /// DN 65 and DN 80, which do not fit, differ by 19. Only for pipes: the size of a duct is its real one, and a conduit has other pairs.
    /// </summary>
    internal static class MepNominal
    {
        private const double Inch = 1 / 12.0;
        private const double Millimeter = 1 / 304.8;

        private static readonly (string Name, double Inches, double Dn)[] Pairs =
        {
            ("1/8", 0.125, 6), ("1/4", 0.25, 8), ("3/8", 0.375, 10), ("1/2", 0.5, 15), ("3/4", 0.75, 20), ("1", 1, 25), ("1 1/4", 1.25, 32), ("1 1/2", 1.5, 40),
            ("2", 2, 50), ("2 1/2", 2.5, 65), ("3", 3, 80), ("3 1/2", 3.5, 90), ("4", 4, 100), ("5", 5, 125), ("6", 6, 150), ("8", 8, 200), ("10", 10, 250),
            ("12", 12, 300), ("14", 14, 350), ("16", 16, 400), ("18", 18, 450), ("20", 20, 500), ("24", 24, 600), ("28", 28, 700), ("30", 30, 750), ("32", 32, 800),
            ("36", 36, 900), ("40", 40, 1000), ("42", 42, 1050), ("48", 48, 1200),
        };

        /// <summary>Whether two diameters in feet are the inch size and the metric size of one nominal size; two that are equal are no pair.</summary>
        public static bool IsPair(double a, double b) => Name(a, b) != null;

        /// <summary>The same for two profiles: only round ones.</summary>
        public static bool IsPair(MepProfile a, MepProfile b) => a.Shape == MepProfile.RoundShape && b.Shape == MepProfile.RoundShape && IsPair(a.Width, b.Width);

        /// <summary>The nominal size that two diameters have in common: 1" = DN 25; null when they are no pair.</summary>
        public static string? Name(double a, double b)
        {
            bool Is((string Name, double Inches, double Dn) p, double inch, double metric) => MepProfile.Equal(inch, p.Inches * Inch) && MepProfile.Equal(metric, p.Dn * Millimeter);
            var pair = Pairs.FirstOrDefault(p => Is(p, a, b) || Is(p, b, a));
            return pair.Name == null ? null : pair.Name + "\" = DN " + pair.Dn.ToString(CultureInfo.InvariantCulture);
        }
    }
}
