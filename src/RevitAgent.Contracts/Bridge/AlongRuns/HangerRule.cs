namespace RevitAgent.Contracts.Bridge.AlongRuns
{
    using System.Collections.Generic;
    using System.Linq;
    using RevitAgent.Contracts.Bridge.Wire;

    /// <summary>
    /// The rule of the kind hanger: how far apart hangers stand and how they keep away from fittings and ends. The caller gives the numbers of
    /// its standard. Lengths in feet.
    /// </summary>
    public sealed class HangerRule
    {
        public const string Example = "{\"spacing\":[[40,2000],[100,3000]],\"from_end\":300,\"from_fitting\":100}";

        /// <summary>The value of <c>type</c> that draws a bar on two rods instead of a family.</summary>
        public const string StandIn = "stand-in";

        public static readonly string[] Meanings = { "rod", "diameter", "width" };

        private const double Millimeter = 1 / 304.8;

        private static readonly string[] Keys = { "spacing", "from_end", "from_fitting", "reach", "replace", "shared", "params" };

        private readonly UpToTable? _spacing;

        private HangerRule(RuleReader raw, List<string> problems)
        {
            _spacing = raw.Has("spacing") ? raw.Table("spacing") : null;
            if (_spacing == null)
            {
                problems.Add("rule.spacing must be the largest distance between two hangers, 2000, or rows [size of the run up to, distance], [[40,2000],[100,3000]]");
            }

            FromFitting = raw.Length("from_fitting") ?? 100 * Millimeter;
            FromEnd = raw.Length("from_end") ?? 300 * Millimeter;
            Reach = raw.Length("reach", positive: true) ?? 5000 * Millimeter;
            Replace = raw.Flag("replace");
            Shared = raw.IsNumber("shared") ? raw.Length("shared", positive: true) : !raw.Has("shared") ? null : raw.Flag("shared") ? SharedRuns.Near : 0;
            Names = raw.Names(Meanings);
            Chosen = new[] { ("from_end", FromEnd), ("from_fitting", FromFitting) }.Where(d => !raw.Has(d.Item1)).ToList();
            if (FromEnd < FromFitting)
            {
                problems.Add("rule.from_end (first and last hanger of a straight line, counted from its fittings and ends) must not be smaller than rule.from_fitting (the least distance to any fitting)");
            }
        }

        /// <summary>From the end of a straight line, or from the elbow there, to the first hanger.</summary>
        public double FromEnd { get; }

        /// <summary>A hanger stands at least this far from every fitting.</summary>
        public double FromFitting { get; }

        /// <summary>How far above the run the structure is looked for.</summary>
        public double Reach { get; }

        /// <summary>Hangers of another type on the runs are deleted and this type is put there.</summary>
        public bool Replace { get; }

        /// <summary>
        /// The largest free distance between runs side by side that hang from one hanger; 0 for never. Null when the caller says nothing: then only
        /// those share one that have no room for hangers of their own.
        /// </summary>
        public double? Shared { get; }

        public IReadOnlyDictionary<string, string> Names { get; }

        /// <summary>The distances the caller did not give, for the notes.</summary>
        public IReadOnlyList<(string Key, double Value)> Chosen { get; }

        /// <summary>The largest size <c>spacing</c> covers.</summary>
        public double LargestSize => _spacing!.Largest;

        /// <summary>For the gateway: what is wrong with the rule in <paramref name="json"/>.</summary>
        public static List<string> Problems(string json, string? unit)
        {
            var problems = new List<string>();
            Read(WireJson.Parse(json), EditVocabulary.FeetPer(unit) ?? 1, problems);
            return problems;
        }

        /// <summary>The rule, or null with at least one problem.</summary>
        public static HangerRule? Read(object? value, double feet, List<string> problems)
        {
            var before = problems.Count;
            var rule = RuleReader.Open(value, feet, Keys, Example, problems) is { } raw ? new HangerRule(raw, problems) : null;
            return problems.Count == before ? rule : null;
        }

        /// <summary>The largest distance between two hangers of a run of this size; null when the table ends before it.</summary>
        public double? SpacingFor(double size) => _spacing!.For(size);
    }
}
