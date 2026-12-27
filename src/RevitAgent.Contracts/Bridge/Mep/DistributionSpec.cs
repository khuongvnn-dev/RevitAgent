namespace RevitAgent.Contracts.Bridge.Mep
{
    using System;
    using System.Collections.Generic;
    using System.Globalization;
    using System.Linq;
    using System.Text.RegularExpressions;
    using RevitAgent.Contracts.Bridge.Wire;

    /// <summary>
    /// A distribution system as an item of model_create_elements asks for it: its two voltages, from which phases and wires follow. Compiled
    /// into the Bridge as linked source; plain C# for net48 and net8+.
    /// </summary>
    internal sealed class DistributionSpec
    {
        /// <summary>How far a voltage may lie from the one of the net: 220, 230 and 240 V lamps hang on one net.</summary>
        public const double Tolerance = 0.05;

        private const double Most = 1000; // above it a net is no installation of a building

        private static readonly Regex Number = new Regex(@"\d+(?:\.\d+)?", RegexOptions.CultureInvariant);

        /// <summary>The nets of the world, line to ground and line to line, for a proposal when only one of the voltages is known.</summary>
        private static readonly (double Ground, double Line)[] Nets = { (230, 400), (120, 208), (277, 480), (127, 220), (347, 600), (220, 380), (240, 415), (120, 240) };

        private DistributionSpec(double? ground, double? line, bool threePhase, int wires) => (Ground, Line, ThreePhase, Wires) = (ground, line, threePhase, wires);

        /// <summary>Volts between one line and ground; null for a net without a neutral.</summary>
        public double? Ground { get; }

        /// <summary>Volts between two lines; null for a net with one line.</summary>
        public double? Line { get; }

        public bool ThreePhase { get; }

        public int Wires { get; }

        /// <summary>Three phases without a neutral.</summary>
        public bool IsDelta => ThreePhase && Ground == null;

        /// <summary>The name when the caller gives none, as Revit writes its own: "230/400 Wye".</summary>
        public string Name => Ground is { } g && Line is { } l ? Text(g) + "/" + Text(l) + (ThreePhase ? " Wye" : " Single") : Text(Ground ?? Line!.Value) + (ThreePhase ? " Delta" : " Single");

        /// <summary>As <c>volts</c> takes it: "[230, 400]".</summary>
        public string Volts => "[" + Text(Ground ?? 0) + (Line is { } l ? ", " + Text(l) : string.Empty) + "]";

        /// <summary>What it gives, with the voltages that count as its own.</summary>
        public CircuitSupply Supply
        {
            get
            {
                (double Low, double High, double Actual)? Of(double? volts) => volts is { } v ? (Range(v).Low, Range(v).High, v) : default((double Low, double High, double Actual)?);
                return new CircuitSupply(Name, ThreePhase, Of(Ground), Of(Line));
            }
        }

        /// <summary>Whether a distribution system of the document is this one, whatever its name.</summary>
        public bool Is(CircuitSupply there)
        {
            bool Same(double? a, double? b) => a == null ? b == null : b != null && Math.Abs(a.Value - b.Value) < 1;
            return ThreePhase == there.ThreePhase && Same(Ground, there.ToGround?.Actual) && Same(Line, there.ToLine?.Actual);
        }

        /// <summary>Reads <c>volts</c>: [230, 400], [230], [0, 400] or "230/400"; null with a problem.</summary>
        public static DistributionSpec? Read(object? value, List<string> problems)
        {
            const string Example = "volts must be [line to ground, line to line], such as [230, 400]; [230] is one phase, [0, 400] three phases without a neutral";
            List<double> volts;
            try
            {
                volts = value is List<object?> list ? list.Select(v => WireValues.AsDouble(v) ?? throw new FormatException()).ToList()
                    : Number.Matches(WireValues.AsString(value) ?? string.Empty).Cast<Match>().Select(m => double.Parse(m.Value, CultureInfo.InvariantCulture)).ToList();
            }
            catch (FormatException)
            {
                volts = new List<double>();
            }

            if (volts.Count == 0 || volts.Count > 2 || volts.Any(v => v < 0 || v > Most) || volts[volts.Count - 1] < 1)
            {
                problems.Add(Example);
                return null;
            }

            var (ground, line) = (volts[0], volts.Count == 2 ? volts[1] : 0);
            if (line == 0 || ground == 0)
            {
                return line == 0 ? new DistributionSpec(ground, null, false, 2) : new DistributionSpec(null, line, true, 3);
            }

            var ratio = line / ground;
            if (Math.Abs(ratio - Math.Sqrt(3)) < 0.1)
            {
                return new DistributionSpec(ground, line, true, 4);
            }

            if (Math.Abs(ratio - 2) < 0.1)
            {
                return new DistributionSpec(ground, line, false, 3);
            }

            problems.Add("no net has " + Text(ground) + " V to ground and " + Text(line) + " V between two lines: that is 1.73 times as much with three phases, or 2 times with one. " + Example);
            return null;
        }

        /// <summary>The lowest and the highest voltage that count as this one.</summary>
        public static (double Low, double High) Range(double volts) => (volts * (1 - Tolerance), volts * (1 + Tolerance));

        /// <summary>
        /// Why what Revit made is not this, or null. The API does not say in which unit it takes a voltage, and a wrong one must not stay in the
        /// document until somebody reads the difference.
        /// </summary>
        public string? NotMade(CircuitSupply made) => Is(made) ? null : "Revit was asked for a distribution system of " + Volts + " V (" + Name + ") and made " + made + ". Nothing was kept";

        /// <summary>A net that feeds this, for the message that the document has none; null when no usual net does.</summary>
        public static DistributionSpec? Proposal(CircuitLoad load)
        {
            bool Is(double volts) => load.Volts is { } v && v >= volts * (1 - Tolerance) && v <= volts * (1 + Tolerance);
            foreach (var (ground, line) in Nets.OrderBy(n => Math.Abs((load.Poles > 1 ? n.Line : n.Ground) - (load.Volts ?? 0))))
            {
                if (load.Poles > 1 ? Is(line) && (load.Poles == 2 || line / ground < 1.9) : Is(ground))
                {
                    return line / ground < 1.9 ? new DistributionSpec(ground, line, true, 4) : new DistributionSpec(ground, line, false, 3);
                }
            }

            return null;
        }

        private static string Text(double volts) => Math.Round(volts, 1).ToString(CultureInfo.InvariantCulture);
    }
}
