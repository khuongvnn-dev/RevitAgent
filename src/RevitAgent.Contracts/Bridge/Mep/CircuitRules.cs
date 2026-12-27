namespace RevitAgent.Contracts.Bridge.Mep
{
    using System;
    using System.Collections.Generic;
    using System.Globalization;
    using System.Linq;

    /// <summary>What one element would put on a circuit: read from its connector.</summary>
    internal sealed class CircuitLoad
    {
        public CircuitLoad(long element, double? volts, int? poles) => (Element, Volts, Poles) = (element, volts > 0 ? volts : null, poles > 0 ? poles : null);

        public long Element { get; }

        /// <summary>Null when the connector does not tell it.</summary>
        public double? Volts { get; }

        public int? Poles { get; }
    }

    /// <summary>What a distribution system gives: a voltage between one pole and ground, and one between two poles.</summary>
    internal sealed class CircuitSupply
    {
        public CircuitSupply(string name, bool threePhase, (double Low, double High, double Actual)? toGround, (double Low, double High, double Actual)? toLine) =>
            (Name, ThreePhase, ToGround, ToLine) = (name, threePhase, toGround, toLine);

        public string Name { get; }

        public bool ThreePhase { get; }

        public (double Low, double High, double Actual)? ToGround { get; }

        public (double Low, double High, double Actual)? ToLine { get; }

        /// <summary>Whether an element of this voltage and number of poles can be fed. What the element does not tell is no reason against it.</summary>
        public bool Serves(CircuitLoad load)
        {
            bool Has((double Low, double High, double Actual)? line) => line is { } l && (load.Volts == null || (load.Volts >= l.Low - 0.5 && load.Volts <= l.High + 0.5));
            return load.Poles switch
            {
                null => Has(ToGround) || Has(ToLine),
                1 => Has(ToGround),
                2 => Has(ToLine),
                _ => ThreePhase && Has(ToLine),
            };
        }

        /// <summary>The voltage that it gives something with as many poles; null when it has none for them.</summary>
        public double? For(CircuitLoad load) => load.Poles > 1 ? (load.Poles == 2 || ThreePhase ? ToLine?.Actual : null) : (ToGround ?? (load.Poles == null ? ToLine : null))?.Actual;

        /// <summary>"120 V on 1 pole, 208 V on 2 or 3 poles".</summary>
        public string Gives()
        {
            var parts = new[] { ToGround is { } g ? CircuitRules.Volts(g.Actual) + " on 1 pole" : null, ToLine is { } l ? CircuitRules.Volts(l.Actual) + (ThreePhase ? " on 2 or 3 poles" : " on 2 poles") : null }.Where(p => p != null).ToList();
            return parts.Count == 0 ? "no voltage" : string.Join(", ", parts);
        }

        public override string ToString() => "'" + Name + "' (" + Gives() + ")";
    }

    /// <summary>A board, as the messages need it.</summary>
    internal sealed class CircuitBoard
    {
        public CircuitBoard(string words, CircuitLoad? own = null, string? parameter = null) => (Words, Own, Parameter) = (words, own, parameter);

        /// <summary>"panel 'DB1' (id 7)".</summary>
        public string Words { get; }

        /// <summary>What its own connector is made for. Revit gives a board only the distribution systems that fit it.</summary>
        public CircuitLoad? Own { get; }

        /// <summary>The parameter with that voltage: "'Voltage' of the type 55"; null when the family has it fixed.</summary>
        public string? Parameter { get; }
    }

    /// <summary>
    /// The decisions about electrical circuits: which system, who can go on one circuit, what a panel can feed, and which ends count as
    /// connected. The Bridge only reads Revit. Compiled into the Bridge as linked source; plain C# for net48 and net8+.
    /// </summary>
    internal static class CircuitRules
    {
        public const string Power = "power";

        private const int MaxIds = 10;

        /// <summary>The words of <c>system</c>, each with its name in the API (ElectricalSystemType).</summary>
        private static readonly (string Word, string Api)[] Names =
        {
            (Power, "PowerCircuit"), ("data", "Data"), ("communication", "Communication"), ("telephone", "Telephone"), ("security", "Security"),
            ("fire_alarm", "FireAlarm"), ("nurse_call", "NurseCall"), ("controls", "Controls"),
        };

        private static readonly HashSet<string> Electric = new HashSet<string>(StringComparer.Ordinal)
        {
            "OST_ElectricalEquipment", "OST_ElectricalFixtures", "OST_LightingFixtures", "OST_LightingDevices", "OST_DataDevices", "OST_CommunicationDevices",
            "OST_FireAlarmDevices", "OST_NurseCallDevices", "OST_SecurityDevices", "OST_TelephoneDevices",
        };

        public static readonly string[] Systems = Names.Select(n => n.Word).ToArray();

        /// <summary>
        /// Whether the electrical connectors of a category count as its ends. Those of a pump or a boiler do not: a model of pipes and ducts
        /// has no circuits, and its equipment is not less finished for it.
        /// </summary>
        public static bool IsElectric(string? category) => category != null && Electric.Contains(category);

        /// <summary>The word for a system type of the API or of a caller, in any spelling; null for an undefined or unknown one.</summary>
        public static string? WordOf(string? name)
        {
            string Plain(string s) => s.Replace("_", string.Empty).Replace(" ", string.Empty).Replace("-", string.Empty).ToLowerInvariant();
            var plain = Plain(name ?? string.Empty);
            return plain is "powerbalanced" or "powerunbalanced" ? Power : Names.Where(n => Plain(n.Word) == plain || Plain(n.Api) == plain).Select(n => n.Word).FirstOrDefault();
        }

        public static string ApiName(string word) => Names.First(n => n.Word == word).Api;

        /// <summary>The system of a circuit for these elements, each with the systems of its free connectors; null with <paramref name="problem"/>, or when none has a free one.</summary>
        public static string? Choose(IReadOnlyCollection<(long Element, IReadOnlyCollection<string> Free)> elements, string? asked, out string? problem)
        {
            problem = null;
            if (asked != null)
            {
                return asked;
            }

            var able = elements.Where(e => e.Free.Count > 0).ToList();
            var all = able.SelectMany(e => e.Free).Distinct().ToList();
            if (all.Count < 2)
            {
                return all.FirstOrDefault();
            }

            var shared = all.Where(s => able.All(e => e.Free.Contains(s))).ToList();
            if (shared.Count == 1 || shared.Contains(Power))
            {
                return shared.Contains(Power) ? Power : shared[0];
            }

            problem = "these elements have connectors of several systems (" + string.Join("; ", Systems.Where(all.Contains).Select(s => s + ": " + Ids(able.Where(e => e.Free.Contains(s)).Select(e => e.Element))))
                + "): pass system, and one item for each";
            return null;
        }

        /// <summary>Why the elements cannot share one circuit, or null: it has one voltage and one number of poles.</summary>
        public static string? Mixed(IEnumerable<CircuitLoad> loads)
        {
            var groups = Groups(loads);
            return !groups.Any(a => groups.Any(b => Differ(a.First, b.First))) ? null
                : "a circuit has one voltage and one number of poles, but these elements want " + string.Join("; ", groups.Select(g => Wants(g.First) + " (" + Ids(g.Ids) + ")")) + ". Make one item for each";
        }

        /// <summary>Why this supply cannot feed the elements, or null.</summary>
        /// <param name="parameter">The parameter with the voltage of the elements: "'Voltage' of the type 9"; null when their family has it fixed.</param>
        /// <param name="others">The distribution systems of the document that this panel takes.</param>
        /// <param name="rest">The other ones of the document.</param>
        public static string? NotServed(CircuitBoard panel, CircuitSupply supply, IEnumerable<CircuitLoad> loads, IReadOnlyCollection<CircuitSupply> others, IReadOnlyCollection<CircuitSupply> rest, string? parameter = null)
        {
            var wrong = Groups(loads.Where(l => !supply.Serves(l)));
            if (wrong.Count == 0)
            {
                return null;
            }

            var able = others.Where(o => o.Name != supply.Name && wrong.All(g => o.Serves(g.First))).ToList();
            var elsewhere = rest.Where(o => wrong.All(g => o.Serves(g.First))).ToList();
            return string.Join("; ", wrong.Select(g => Wants(g.First) + " is what " + g.Ids.Count + " element(s) want (" + Ids(g.Ids) + ")"))
                + ", but " + panel.Words + " with distribution system " + supply + " does not give it. "
                + (able.Count > 0 ? "This panel also takes " + string.Join(", ", able) + ": pass distribution_system. "
                    : elsewhere.Count > 0 ? "The document has " + string.Join(", ", elsewhere) + ", which this panel does not take" + Remake(panel, elsewhere[0]) + ". "
                    : "No distribution system of the document gives it" + Make(wrong.Select(g => g.First), panel) + ". ")
                + "Otherwise take another panel, or elements of a voltage that this one feeds" + (parameter == null ? " (their family has it fixed)"
                    : supply.For(wrong[0].First) is { } volts ? ": set parameter " + parameter + " to " + Volts(volts) + " with model_set_values, if the real ones are made for that" : " (parameter " + parameter + ")");
        }

        /// <summary>What to do about a panel without a distribution system: it feeds nothing until it has one.</summary>
        public static string NoSupply(CircuitBoard panel, IEnumerable<CircuitLoad> loads, IReadOnlyCollection<CircuitSupply> fitting, IReadOnlyCollection<CircuitSupply> rest)
        {
            var groups = Groups(loads);
            var good = fitting.Where(s => groups.All(g => s.Serves(g.First))).ToList();
            var wants = string.Join("; ", groups.Where(g => g.First.Volts != null || g.First.Poles != null).Select(g => Wants(g.First)));
            var elsewhere = rest.Where(s => groups.All(g => s.Serves(g.First))).ToList();
            return panel.Words + " has no distribution system, so it can feed nothing. "
                + (good.Count > 0 ? "Pass distribution_system, one that fits this panel and these elements: " + string.Join(", ", good)
                    : fitting.Count > 0 ? "This panel takes " + string.Join(", ", fitting) + ", but none of them gives what the elements want: " + wants
                    : "The document has none that this panel takes" + (rest.Count > 0 ? ", only " + string.Join(", ", rest) : string.Empty) + (wants.Length > 0 ? "; the elements want " + wants : string.Empty))
                + (good.Count > 0 ? string.Empty : elsewhere.Count > 0 ? ". '" + elsewhere[0].Name + "' would feed them" + Remake(panel, elsewhere[0]) : Make(groups.Select(g => g.First), panel));
        }

        /// <summary>Why a panel does not take a distribution system that is there, and the way out.</summary>
        public static string NotTaken(CircuitBoard panel, CircuitSupply wanted, IReadOnlyCollection<CircuitSupply> fitting) =>
            panel.Words + " does not take distribution system " + wanted + Remake(panel, wanted) + ". It takes " + (fitting.Count == 0 ? "none of this document" : string.Join(", ", fitting));

        /// <summary>How to make the distribution system that is missing; empty when no usual net feeds all of these.</summary>
        private static string Make(IEnumerable<CircuitLoad> loads, CircuitBoard panel)
        {
            var nets = loads.Select(DistributionSpec.Proposal).GroupBy(n => n?.Name).Select(g => g.First()).ToList();
            return nets.Count == 1 && nets[0] is { } net
                ? ": make it with an item before this one, {\"kind\": \"distribution_system\", \"volts\": " + net.Volts + "}, and pass distribution_system: \"" + net.Name + "\"" + Remake(panel, net.Supply)
                : string.Empty;
        }

        /// <summary>What to do about a panel that is made for another voltage than this supply; empty when it fits, or when the panel does not tell.</summary>
        private static string Remake(CircuitBoard panel, CircuitSupply supply) => panel.Own is not { } own || supply.Serves(own) ? string.Empty
            : "; the panel is made for " + Wants(own) + ", so " + (panel.Parameter != null && supply.For(own) is { } volts
                ? "first set parameter " + panel.Parameter + " to " + Volts(volts) + " with model_set_values, or take a board of that voltage"
                : "it needs a board of another family: this one has its voltage fixed (family_search finds others)");

        /// <summary>
        /// Why an element cannot go on the circuit, or null.
        /// </summary>
        /// <param name="all">The systems of all its electrical connectors, one entry for each.</param>
        /// <param name="taken">Its circuits: system, id and name.</param>
        public static string? WhyNot(string wanted, IReadOnlyCollection<string> all, IReadOnlyCollection<(string? System, long Id, string Name)> taken, bool isSwitch)
        {
            const string Switches = "Revit ties a switch to its lights with a switch system, which its API cannot make; the parameter Switch ID (model_set_values) can name the group";
            if (all.Count == 0)
            {
                return "it has no electrical connector" + (isSwitch ? ": " + Switches : string.Empty);
            }

            var own = all.Count(s => s == wanted);
            if (own == 0)
            {
                return "it has no connector for " + wanted + ", only for " + string.Join(", ", all.Distinct()) + (isSwitch ? ": " + Switches : string.Empty);
            }

            var on = taken.Where(t => t.System == wanted).ToList();
            return on.Count < own ? null : "it is on " + string.Join(", ", on.Select(t => t.Name + " (id " + Number(t.Id) + ")")) + " already: delete that circuit first, or pass its id as circuit to add the others to it";
        }

        /// <summary>How many of the electrical connectors of an element count as ends, and how many of them are open.</summary>
        /// <param name="all">The systems of all its electrical connectors, one entry for each.</param>
        /// <param name="fed">The systems of its circuits that have a panel.</param>
        /// <param name="isFirst">It is the first board of the building: that has its supply from outside the model, so its own feed is no open end.</param>
        public static (int Ends, int Open) Ends(IReadOnlyCollection<string> all, IReadOnlyCollection<string> fed, bool isFirst)
        {
            var open = all.GroupBy(s => s).Sum(g => isFirst && g.Key == Power ? 0 : Math.Max(0, g.Count() - fed.Count(f => f == g.Key)));
            return (all.Count, open);
        }

        /// <summary>
        /// The boards that feed circuits while nothing feeds them, when there are several: one of them can be the first board of the building,
        /// but nobody can say which, so none of them counts as fed. Empty when there is only one.
        /// </summary>
        public static List<long> WithoutFeed(IEnumerable<(long Board, bool Feeds, bool IsFed)> boards)
        {
            var open = boards.Where(b => b.Feeds && !b.IsFed).Select(b => b.Board).Distinct().ToList();
            return open.Count > 1 ? open : new List<long>();
        }

        /// <summary>Reads each board by itself, so that one that Revit cannot read does not take the answer of all others with it. Returns those that were not read.</summary>
        public static List<T> NotRead<T, TError>(IEnumerable<T> boards, Action<T> read)
            where TError : Exception
        {
            var unread = new List<T>();
            foreach (var board in boards)
            {
                try
                {
                    read(board);
                }
                catch (TError)
                {
                    unread.Add(board);
                }
            }

            return unread;
        }

        /// <summary>What it means for the other boards that some could not be read.</summary>
        public static string UnreadNote(IReadOnlyCollection<long> boards) => "Revit gave an error for board " + Ids(boards) + ", so it is not known whether a circuit feeds it, nor which board is the first of the building";

        /// <summary>What to do about them.</summary>
        public static string FeedNote(IReadOnlyCollection<long> boards) => "boards " + Ids(boards) + " feed circuits, but no circuit feeds them. Only one can be the first board of the building: "
            + "put each other one on a circuit of the board before it (model_create_elements kind circuit, element = the sub-board, panel = that board). A building with several supplies has several first boards";

        /// <summary>
        /// Why a board does not get another distribution system, or null: its circuits were made for the voltages of the one it has. Revit itself
        /// allows it and says nothing: circuits of 230 V stay on a board that has no 230 V any more (tried in Revit 2024).
        /// </summary>
        public static string? KeepsSupply(string panel, string? has, string wanted, IReadOnlyCollection<long> circuits) => has == null || has == wanted || circuits.Count == 0 ? null
            : panel + " feeds " + circuits.Count + " circuit(s) with distribution system '" + has + "' (" + Ids(circuits) + "), and they were made for its voltages, so it does not get '" + wanted + "'. "
                + "Take another panel for it, or delete these circuits first (model_transform_elements), give the panel the new one and make them again";

        /// <summary>The circuit an element is on, as model_query_elements shows and groups it.</summary>
        public static string Label(string? panel, string? number) =>
            (string.IsNullOrWhiteSpace(panel) ? "no panel" : panel!.Trim()) + (string.IsNullOrWhiteSpace(number) ? string.Empty : ": " + number!.Trim());

        /// <summary>A note when the load is more than the breaker lets through; null when it is not, or when one of them is unknown.</summary>
        public static string? Overload(double? current, double? rating) => current > rating && rating > 0
            ? "the elements draw " + Number(current!.Value) + " A, more than the " + Number(rating!.Value) + " A of the breaker: make more circuits, or pass a larger rating"
            : null;

        internal static string Volts(double value) => Number(value) + " V";

        internal static string Ids(IEnumerable<long> ids)
        {
            var all = ids.ToList();
            return string.Join(", ", all.Take(MaxIds).Select(i => Number(i))) + (all.Count > MaxIds ? " and " + (all.Count - MaxIds) + " more" : string.Empty);
        }

        private static string Wants(CircuitLoad load) =>
            (load.Volts is { } v ? Volts(v) : "an unknown voltage") + (load.Poles is { } p ? " on " + p + (p == 1 ? " pole" : " poles") : string.Empty);

        /// <summary>Elements of the same poles and nearly the same voltage: 220, 230 and 240 V are one net.</summary>
        private static List<(CircuitLoad First, List<long> Ids)> Groups(IEnumerable<CircuitLoad> loads)
        {
            var groups = new List<(CircuitLoad First, List<long> Ids)>();
            foreach (var load in loads)
            {
                var same = groups.FindIndex(g => g.First.Poles == load.Poles && (g.First.Volts == null) == (load.Volts == null) && !Differ(g.First, load));
                if (same < 0)
                {
                    groups.Add((load, new List<long> { load.Element }));
                }
                else
                {
                    groups[same].Ids.Add(load.Element);
                }
            }

            return groups;
        }

        /// <summary>What one of them does not tell is no difference.</summary>
        private static bool Differ(CircuitLoad a, CircuitLoad b) => (a.Poles != b.Poles && a.Poles != null && b.Poles != null) || Math.Abs(a.Volts - b.Volts ?? 0) > 0.09 * (a.Volts ?? 0);

        private static string Number(double value) => Math.Round(value, 1).ToString(CultureInfo.InvariantCulture);
    }
}
