namespace RevitAgent.Contracts.Bridge.Mep
{
    using System;
    using System.Collections.Generic;
    using System.Linq;
    using System.Text.RegularExpressions;

    /// <summary>
    /// The values of pipe and duct networks that are results of Revit's own calculation: flow, pressure, velocity and the direction of the flow.
    /// Asked for one while it calculates, Revit 2024 can wait for itself for ever: no CPU, no answer, everything that is not saved is lost.
    /// Seen live on 2026-12-27, inside a transaction and also by a mere read just after a large change.
    /// </summary>
    internal static class MepCalculated
    {
        /// <summary>So long after the last change such a value is not asked for. A minute after 600 deleted fittings it came at once.</summary>
        public const int QuietSeconds = 60;

        private static readonly Regex Result = new Regex("^RBS_.*(FLOW|VELOCITY|PRESSURE|FRICTION|REYNOLDS|FIXTURE_UNIT)|^RBS_(.*_)?LOSS", RegexOptions.CultureInvariant);

        // How a family is meant to work, or a choice of the user.
        private static readonly Regex Setting = new Regex("(CONFIGURATION|DIRECTION|METHOD|CLASS)(_SERVER)?(_PARAM|_SETTINGS)$", RegexOptions.CultureInvariant);

        /// <summary>Members of the Revit API by the type that declares them.</summary>
        public static readonly IReadOnlyDictionary<string, string[]> Members = new Dictionary<string, string[]>(StringComparer.Ordinal)
        {
            ["Connector"] = new[] { "Direction", "Flow", "Demand", "PressureDrop", "VelocityPressure", "Coefficient" },
            ["MEPSystem"] = new[] { "PressureLossOfCriticalPath", "SectionsCount", "GetCriticalPathSectionNumbers" },
            ["MechanicalSystem"] = new[] { "GetFlow", "GetStaticPressure" },
            ["PipingSystem"] = new[] { "GetFlow", "GetStaticPressure", "GetFixtureUnits", "GetVolume" },
            ["Pipe"] = new[] { "FlowState" },
        };

        /// <summary>Members of an element that fetch all its parameters, and so the calculated ones too.</summary>
        public static readonly IReadOnlyCollection<string> Enumerations = new[] { "Parameters", "ParametersMap", "GetOrderedParameters" };

        /// <summary>BuiltInCategory names of what pipe and duct networks are made of. A family of another category counts when it has a connector for one.</summary>
        public static readonly IReadOnlyCollection<string> Categories = new[]
        {
            "OST_DuctCurves", "OST_FlexDuctCurves", "OST_PlaceHolderDucts", "OST_DuctFitting", "OST_DuctAccessory", "OST_DuctTerminal", "OST_DuctInsulations", "OST_DuctLinings", "OST_DuctSystem",
            "OST_PipeCurves", "OST_FlexPipeCurves", "OST_PlaceHolderPipes", "OST_PipeFitting", "OST_PipeAccessory", "OST_PipeInsulations", "OST_PipingSystem",
            "OST_MechanicalEquipment", "OST_PlumbingFixtures", "OST_PlumbingEquipment", "OST_Sprinklers", "OST_MechanicalControlDevices", "OST_FabricationDuctwork", "OST_FabricationPipework",
        };

        /// <param name="builtIn">The name of a BuiltInParameter.</param>
        public static bool IsParameter(string builtIn) => Result.IsMatch(builtIn) && !Setting.IsMatch(builtIn);

        public static bool IsMember(string? type, string member) => type != null && Members.TryGetValue(type, out var names) && names.Contains(member);

        /// <summary>Why such a value is not asked for, for the notes of a call; null when the last change is long enough ago or there was none.</summary>
        public static string? Reason(double? since) => since is { } s && s < QuietSeconds
            ? "Revit is calculating the network after the change of " + (int)s + " s ago; asking now can hang Revit for good. Ask again in " + Rest(s) + " s, or leave the field out."
            : null;

        /// <summary>The same for one value among many.</summary>
        public static string? Short(double? since) => since is { } s && s < QuietSeconds ? "not read, Revit is calculating the network: ask again in " + Rest(s) + " s" : null;

        /// <summary>
        /// Which of the parameters that a category is known to have a name means; decided without asking the element, because fetching the
        /// parameter already waits. Exact names first, then those that differ in case only.
        /// </summary>
        /// <returns>Their places in <paramref name="known"/>: none when the category does not have the name; null when one of them is a result of the calculation.</returns>
        public static IReadOnlyList<int>? Find(IReadOnlyList<(string Name, bool IsResult)> known, string asked)
        {
            List<int> Those(StringComparison how) => Enumerable.Range(0, known.Count).Where(i => string.Equals(known[i].Name, asked, how)).ToList();
            var found = Those(StringComparison.Ordinal);
            found = found.Count > 0 ? found : Those(StringComparison.OrdinalIgnoreCase);
            return found.Any(i => known[i].IsResult) ? null : found;
        }

        private static int Rest(double since) => Math.Max(1, (int)Math.Ceiling(QuietSeconds - since));
    }

    /// <summary>When each open document was changed last, seen from the start of the running call: what a call may ask for does not change while it runs.</summary>
    internal sealed class ChangeClock
    {
        private readonly Func<double> _now;
        private readonly Dictionary<int, double> _changed = new Dictionary<int, double>();
        private double _call;

        /// <param name="now">Seconds from any start on.</param>
        public ChangeClock(Func<double> now) => _now = now;

        public void BeginCall() => _call = _now();

        public void Touch(int document)
        {
            var now = _now();
            foreach (var old in _changed.Where(c => now - c.Value >= 60 * MepCalculated.QuietSeconds).Select(c => c.Key).ToList())
            {
                _changed.Remove(old); // the documents of a whole day of work
            }

            _changed[document] = now;
        }

        /// <summary>Seconds from the last change to the start of the call, 0 for a change of the call itself; null when none is known.</summary>
        public double? Since(int document) => _changed.TryGetValue(document, out var at) ? Math.Max(0, _call - at) : (double?)null;
    }
}
