namespace RevitAgent.Contracts.Bridge.AlongRuns
{
    using System;
    using System.Collections.Generic;
    using System.Linq;
    using RevitAgent.Contracts.Bridge.Checks;
    using RevitAgent.Contracts.Bridge.Wire;

    /// <summary>
    /// The rule of the kind sleeve: how large and how long the sleeve around a run is. The numbers come from the caller, because they differ
    /// per company and per system; nothing here is guessed. Lengths in feet.
    /// </summary>
    public sealed class SleeveRule
    {
        public const string Example = "{\"clearance\":25,\"sizes\":[100,150,200,250,300]}";

        /// <summary>Up to this angle to the straight way through, in degrees, a sleeve is as long as the host is thick: drains have a fall of up to 1:50.</summary>
        public const double SquareWithin = 2;

        /// <summary>A run that slants more than this gets no sleeve.</summary>
        public const double MaxAngle = 60;

        public static readonly string[] Meanings = { "diameter", "width", "height", "length" };

        public const string OpeningExample = "{\"clearance\":50,\"step\":50}";

        /// <summary>Values of <c>shape</c> in the rule of an opening.</summary>
        public static readonly string[] Shapes = { "rect", "round" };

        private static readonly string[] Keys = { "clearance", "sizes", "step", "extend", "gap", "join", "link", "params" };
        private static readonly string[] OpeningKeys = { "clearance", "step", "sizes", "gap", "shape" };

        private readonly List<double>? _sizes;
        private readonly UpToTable? _table;
        private readonly double? _step;

        private SleeveRule(RuleReader raw, List<string> problems, bool opening)
        {
            Clearance = raw.Length("clearance") ?? 0;
            Extend = raw.Length("extend") ?? 0;
            Gap = raw.Length("gap") ?? 0;
            Join = raw.Length("join");
            Link = raw.Text("link");
            Names = raw.Names(Meanings);
            _step = raw.Length("step", positive: true);
            if (raw.Has("sizes"))
            {
                _sizes = raw.Sizes("sizes");
                _table = _sizes == null ? raw.Table("sizes") : null;
                if (_sizes == null && _table == null)
                {
                    problems.Add("rule.sizes must list the standard sizes of the sleeve, [100,150,200], or rows [outside of the run up to, sleeve], [[90,100],[130,150]]");
                }
            }
            else if (!raw.Has("step") && !opening)
            {
                problems.Add("rule needs sizes (standard sizes of the sleeve, the next larger one is taken) or step (round up to a multiple), e.g. " + Example);
            }

            if (_table == null && !raw.Has("clearance"))
            {
                problems.Add("rule needs clearance: the free space around the run on each side");
            }

            Shape = raw.Text("shape")?.ToLowerInvariant();
            if (Shape != null && Array.IndexOf(Shapes, Shape) < 0)
            {
                problems.Add("rule.shape must be one of " + string.Join(", ", Shapes));
            }
        }

        /// <summary>Between the outside of the run, with its insulation, and the sleeve, on each side.</summary>
        public double Clearance { get; }

        /// <summary>How far the sleeve stands out of the host on each side.</summary>
        public double Extend { get; }

        /// <summary>Two sleeves with less than this between them are reported.</summary>
        public double Gap { get; }

        /// <summary>One sleeve goes through hosts that are at most this far apart; null: only through hosts that overlap.</summary>
        public double? Join { get; }

        /// <summary>Only hosts in links whose name contains this.</summary>
        public string? Link { get; }

        /// <summary>Of an opening: one of <see cref="Shapes"/>; null when the caller leaves it to the host.</summary>
        public string? Shape { get; }

        /// <summary>The parameters the caller named, by what they mean.</summary>
        public IReadOnlyDictionary<string, string> Names { get; }

        /// <summary>For the gateway: what is wrong with the rule in <paramref name="json"/>.</summary>
        public static List<string> Problems(string json, string? unit, bool opening = false)
        {
            var problems = new List<string>();
            Read(WireJson.Parse(json), EditVocabulary.FeetPer(unit) ?? 1, problems, opening);
            return problems;
        }

        /// <summary>The rule, or null with at least one problem.</summary>
        /// <param name="opening">The rule of an opening: without sizes and step the hole is exactly as large as the run and the clearance need.</param>
        public static SleeveRule? Read(object? value, double feet, List<string> problems, bool opening = false)
        {
            var before = problems.Count;
            var rule = RuleReader.Open(value, feet, opening ? OpeningKeys : Keys, opening ? OpeningExample : Example, problems) is { } raw ? new SleeveRule(raw, problems, opening) : null;
            return problems.Count == before ? rule : null;
        }

        /// <summary>The rule names sizes; otherwise an opening is exactly as large as it has to be.</summary>
        internal bool HasSizes => _step != null || _sizes != null || _table != null;

        /// <summary>The next size of the rule from <paramref name="size"/> up, for something that holds several runs; null when the rule has none.</summary>
        internal double? Larger(double size) =>
            _step is { } step ? Math.Ceiling((size - UpToTable.Same) / step) * step : _sizes?.Where(s => s >= size - UpToTable.Same).Select(s => (double?)s).FirstOrDefault();

        /// <summary>
        /// The size of the sleeve around <paramref name="run"/>; <paramref name="why"/> when the rule has none. A round sleeve around a rectangular
        /// duct goes around its corners.
        /// </summary>
        internal (double Width, double Height)? SizeFor(RunBody run, bool round, CheckUnit unit, out string? why)
        {
            why = null;
            var (w, h) = !round || run.Round ? (run.Width, run.Height) : (Corners(run), Corners(run));
            var size = (Width: Next(w), Height: Next(h));
            if (size.Width == null || size.Height == null)
            {
                var largest = _table?.Largest ?? _sizes![_sizes.Count - 1];
                why = _table != null
                    ? "the run is " + unit.Text(Math.Max(w, h)) + " wide outside and rule.sizes ends at " + unit.Text(largest)
                    : "needs " + unit.Text(Math.Max(w, h) + (2 * Clearance)) + " and the largest of rule.sizes is " + unit.Text(largest);
                return null;
            }

            var free = Math.Min(size.Width.Value - w, size.Height.Value - h) / 2;
            if (free < Clearance - UpToTable.Same)
            {
                why = "rule.sizes gives " + unit.Size(round, size.Width.Value, size.Height.Value) + ", which leaves " + unit.Text(free) + " around the run; clearance asks for " + unit.Text(Clearance);
                return null;
            }

            return (size.Width.Value, size.Height.Value);
        }

        /// <summary>
        /// The length that covers the way through a host. On a slant the sleeve also has to reach the faces with its edges: thickness / cos, and
        /// its size * tan.
        /// </summary>
        /// <param name="across">The size of the sleeve in the direction in which it slants.</param>
        public double LengthFor(double thickness, double angle, double across)
        {
            var slant = angle * Math.PI / 180;
            return (2 * Extend) + (angle <= SquareWithin ? thickness : (thickness / Math.Cos(slant)) + (across * Math.Tan(slant)));
        }

        private static double Corners(RunBody run) => Math.Sqrt((run.Width * run.Width) + (run.Height * run.Height));

        private double? Next(double outside)
        {
            if (_table != null)
            {
                return _table.For(outside);
            }

            var needed = outside + (2 * Clearance) - UpToTable.Same;
            if (_sizes == null)
            {
                return _step is { } step ? Math.Max(1, Math.Ceiling(needed / step)) * step : outside + (2 * Clearance);
            }

            var fits = _sizes.Where(s => s >= needed).ToList();
            return fits.Count > 0 ? fits[0] : (double?)null;
        }
    }
}
