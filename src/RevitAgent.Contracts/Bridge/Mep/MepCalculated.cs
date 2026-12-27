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

        private static readonly Regex Result = new Regex("^RBS_.*(FLOW|VELOCITY|PRESSURE|FRICTION|REYNOLDS|FIXTURE_UNITS)|^RBS_(.*_)?LOSS", RegexOptions.CultureInvariant);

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

        /// <param name="builtIn">The name of a BuiltInParameter.</param>
        public static bool IsParameter(string builtIn) => Result.IsMatch(builtIn) && !Setting.IsMatch(builtIn);

        public static bool IsMember(string? type, string member) => type != null && Members.TryGetValue(type, out var names) && names.Contains(member);

        /// <summary>Why such a value is not asked for, for the notes of a call; null when the last change is long enough ago or there was none.</summary>
        public static string? Reason(double? since) => since is { } s && s < QuietSeconds
            ? "Revit is calculating the network after the change of " + (int)s + " s ago; asking now can hang Revit for good. Ask again in " + Rest(s) + " s, or leave the field out."
            : null;

        /// <summary>The same for one value among many.</summary>
        public static string? Short(double? since) => since is { } s && s < QuietSeconds ? "not read, Revit is calculating the network: ask again in " + Rest(s) + " s" : null;

        private static int Rest(double since) => Math.Max(1, (int)Math.Ceiling(QuietSeconds - since));
    }

    /// <summary>When each open document was changed last.</summary>
    internal sealed class ChangeClock
    {
        private readonly Func<double> _now;
        private readonly Dictionary<int, double> _changed = new Dictionary<int, double>();

        /// <param name="now">Seconds from any start on.</param>
        public ChangeClock(Func<double> now) => _now = now;

        public void Touch(int document)
        {
            var now = _now();
            foreach (var old in _changed.Where(c => now - c.Value >= MepCalculated.QuietSeconds).Select(c => c.Key).ToList())
            {
                _changed.Remove(old); // the documents of a whole day of work
            }

            _changed[document] = now;
        }

        /// <summary>Seconds since the last change; null when none is known.</summary>
        public double? Since(int document) => _changed.TryGetValue(document, out var at) ? _now() - at : (double?)null;
    }
}
