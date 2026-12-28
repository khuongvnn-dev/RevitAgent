namespace RevitAgent.Contracts.Bridge.Mep
{
    using System;
    using System.Collections.Generic;
    using System.Globalization;
    using System.Linq;
    using System.Text.RegularExpressions;
    using RevitAgent.Contracts.Bridge.Wire;

    /// <summary>
    /// What an item of the kind circuit asks for: a new circuit on a panel, or elements and values for one that is there. Compiled into the
    /// Bridge as linked source; plain C# for net48 and net8+.
    /// </summary>
    internal sealed class CircuitSpec
    {
        private static readonly Regex Amperes = new Regex(@"^\s*(\d+(?:[.,]\d+)?)\s*(?:A|amps?|amperes?)?\s*$", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);

        private CircuitSpec()
        {
        }

        /// <summary>One of <see cref="CircuitRules.Systems"/>; null when the connectors of the elements decide.</summary>
        public string? SystemWord { get; private set; }

        /// <summary>The id of a circuit that is there already; null for a new one.</summary>
        public long? Circuit { get; private set; }

        /// <summary>The breaker, in amperes.</summary>
        public double? Rating { get; private set; }

        private bool NamesSupply { get; set; }

        /// <summary>
        /// Whether the panel has to be looked at. A new name or rating for a circuit that is there does not depend on it, also when its elements
        /// got another voltage since.
        /// </summary>
        /// <param name="added">The number of elements that go on the circuit now.</param>
        public bool NeedsSupply(int added) => Circuit == null || added > 0 || NamesSupply;

        /// <param name="value">Gives the value of a property of the item.</param>
        /// <param name="problems">Gets what is wrong; the result must not be used then.</param>
        public static CircuitSpec Read(Func<string, object?> value, List<string> problems)
        {
            bool Has(string name) => !(value(name) is null or "" or List<object?> { Count: 0 });
            var spec = new CircuitSpec { NamesSupply = Has("panel") || Has("distribution_system") };
            var loads = Has("element") || Has("element_items");
            if (Has("circuit"))
            {
                spec.Circuit = Id(value("circuit"));
                if (spec.Circuit == null)
                {
                    problems.Add("circuit must be the id of a circuit that is there: model_query_elements(class: \"ElectricalSystem\") lists them");
                }
                else if (!loads && !new[] { "panel", "name", "rating", "wire_type" }.Any(Has))
                {
                    problems.Add("with circuit it needs what to add or change: element, panel, name, rating or wire_type"
                        + (Has("distribution_system") ? "; distribution_system changes no circuit but its panel: pass panel too, or use the kind distribution_system" : string.Empty));
                }
            }
            else if (!loads || !Has("panel"))
            {
                problems.Add("needs " + string.Join(" and ", new[] { loads ? null : "element (ids of sockets, lights, equipment)", Has("panel") ? null : "panel (id or Panel Name of the board that feeds it)" }.Where(n => n != null))
                    + ", or circuit: the id of one to add to");
            }

            if (Has("system") && (spec.SystemWord = CircuitRules.WordOf(WireValues.AsString(value("system")))) == null)
            {
                problems.Add("system must be one of " + string.Join(", ", CircuitRules.Systems));
            }

            if (Has("rating") && (spec.Rating = Current(value("rating"))) == null)
            {
                problems.Add("rating must be the amperes of the breaker, a number above 0");
            }

            if (Has("points"))
            {
                problems.Add("takes no points: a circuit has no place, its elements have");
            }

            return spec;
        }

        private static long? Id(object? value)
        {
            try
            {
                return WireValues.AsLong(value is List<object?> { Count: 1 } one ? one[0] : value);
            }
            catch (FormatException)
            {
                return null;
            }
        }

        private static double? Current(object? value)
        {
            var match = Amperes.Match(WireValues.AsString(value) ?? string.Empty);
            return match.Success && double.TryParse(match.Groups[1].Value.Replace(',', '.'), NumberStyles.Float, CultureInfo.InvariantCulture, out var amperes) && amperes > 0 ? amperes : (double?)null;
        }
    }

    /// <summary>The checks of the kind circuit that need no Revit, for the gateway. The Bridge reads the same input with the same code.</summary>
    public static class CircuitInput
    {
        public const string Example = "[{\"kind\":\"distribution_system\",\"volts\":[230,400],\"panel\":\"DB1\"},{\"kind\":\"circuit\",\"element\":[101,102],\"panel\":\"DB1\",\"name\":\"Sockets kitchen\",\"rating\":16}]";

        /// <summary>What is wrong with one item of the kind circuit; empty when Revit can be asked.</summary>
        public static List<string> Problems(string json)
        {
            var problems = new List<string>();
            var item = WireJson.ParseObject(json);
            CircuitSpec.Read(name => item[name], problems);
            return problems;
        }

        /// <summary>What is wrong with one item of the kind distribution_system that has <c>volts</c>.</summary>
        public static List<string> SystemProblems(string json)
        {
            var problems = new List<string>();
            DistributionSpec.Read(WireJson.ParseObject(json)["volts"], problems);
            return problems;
        }
    }
}
