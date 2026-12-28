namespace RevitAgent.Bridge.Tools
{
    using System;
    using System.Collections.Generic;
    using System.Linq;
    using Autodesk.Revit.DB;
    using Autodesk.Revit.DB.Electrical;
    using RevitAgent.Contracts.Bridge.Mep;
    using RevitAgent.Contracts.Bridge.Wire;
    using RevitAgent.Contracts.Protocol;
    using RevitException = Autodesk.Revit.Exceptions.ApplicationException;

    /// <summary>What an item of the kind circuit asked for, kept for the read-back.</summary>
    internal sealed class AskedCircuit
    {
        public AskedCircuit(ElementId circuit, bool isNew) => (Circuit, IsNew) = (circuit, isNew);

        public ElementId Circuit { get; }

        /// <summary>False when the item only added to a circuit, or changed one.</summary>
        public bool IsNew { get; }

        public ElementId? Panel { get; set; }

        public string? DistributionSystem { get; set; }

        public string? WireType { get; set; }

        /// <summary>Every element the item named.</summary>
        public List<long> Elements { get; set; } = new List<long>();

        /// <summary>Those that were not offered to Revit, with the reason.</summary>
        public List<(long Element, string Why)> Skipped { get; set; } = new List<(long Element, string Why)>();
    }

    /// <summary>
    /// The kind circuit of model_create_elements: puts sockets, lights and equipment on an electrical circuit of a panel, or adds them to one
    /// that is there. <see cref="CircuitRules"/> says who can go on it and what the panel can feed, before Revit is asked.
    /// </summary>
    internal static class CreateCircuitKind
    {
        public const string Kind = "circuit";

        private const int MaxTypes = 6; // named in a message

        public static readonly Dictionary<string, Func<CreateItem, IEnumerable<Element>>> Handlers = new Dictionary<string, Func<CreateItem, IEnumerable<Element>>>
        {
            { Kind, Make },
        };

        private static IEnumerable<Element> Make(CreateItem item)
        {
            var (doc, spec) = (item.Doc, Spec(item));
            var there = spec.Circuit is { } id
                ? Find.ById(doc, id, "circuit") as ElectricalSystem ?? throw ToolArgs.Invalid("element " + id + " is no electrical circuit: model_query_elements(class: \"ElectricalSystem\") lists them.")
                : null;
            var panel = item.Has("panel") ? PanelOf(item) : there?.BaseEquipment;
            var elements = item.IdList("element").Distinct().Select(e => Find.ById(doc, e, "element")).ToList();
            if (panel != null && elements.Any(e => e.Id == panel.Id))
            {
                throw ToolArgs.Invalid("element has the panel itself (" + Ids.Of(panel.Id) + "): a board does not feed itself.");
            }

            var on = there == null ? new HashSet<ElementId>() : new HashSet<ElementId>(there.Elements.Cast<Element>().Select(e => e.Id));
            var fresh = elements.Where(e => !on.Contains(e.Id)).ToList();
            var system = there == null ? SystemFor(fresh, spec) : ElectricReader.SystemOf(there) ?? CircuitRules.Power;
            if (there != null && spec.SystemWord is { } word && word != system)
            {
                throw ToolArgs.Invalid("circuit " + spec.Circuit + " is one for " + system + ", not for " + word + ".");
            }

            var skipped = new List<(long Element, string Why)>();
            var able = new List<Element>();
            foreach (var e in fresh)
            {
                if (WhyNot(e, system) is { } why)
                {
                    skipped.Add((Ids.Of(e.Id), why));
                }
                else
                {
                    able.Add(e);
                }
            }

            if (fresh.Count > 0 && able.Count == 0)
            {
                throw ToolArgs.Invalid("none of the elements can go on this circuit: " + Reasons(skipped) + ".");
            }

            if (system == CircuitRules.Power)
            {
                NeedOneVoltage(able, there, system);
            }

            var asked = new AskedCircuit(there?.Id ?? ElementId.InvalidElementId, there == null) { Panel = item.Has("panel") ? panel!.Id : null };
            if (panel != null && spec.NeedsSupply(able.Count))
            {
                asked.DistributionSystem = NeedSupply(item, panel, system, able, there);
            }
            else if (panel == null && item.Has("distribution_system"))
            {
                throw ToolArgs.Invalid("distribution_system belongs to a panel, and circuit " + spec.Circuit + " has none: pass panel too.");
            }

            var circuit = there ?? New(doc, able, system);
            asked = new AskedCircuit(circuit.Id, there == null) { Panel = asked.Panel, DistributionSystem = asked.DistributionSystem, Elements = elements.Select(e => Ids.Of(e.Id)).ToList(), Skipped = skipped };
            if (there != null && able.Count > 0)
            {
                Add(there, able);
            }

            doc.Regenerate();
            if (item.Has("panel") && circuit.BaseEquipment?.Id != panel!.Id)
            {
                Connect(circuit, panel);
                doc.Regenerate();
            }

            SetValues(item, spec, circuit, system, asked);
            item.Place.Circuit = asked;
            item.ApplySet(new[] { circuit });
            if (there != null)
            {
                item.Notes.Add("circuit " + Ids.Of(circuit.Id) + " was there already: " + (able.Count > 0 ? able.Count + " element(s) added to it" : "changed") + ", no new element.");
                return Enumerable.Empty<Element>();
            }

            return new[] { circuit };
        }

        /// <summary>Compares the circuit after the commit with what was asked, and adds the row that tells what it carries now.</summary>
        public static void Compare(ReadBack.Case c)
        {
            if (!(c.Place.Circuit is { } asked))
            {
                return;
            }

            if (!(c.Doc.GetElement(asked.Circuit) is ElectricalSystem circuit))
            {
                c.Item.Notes.Add("Revit removed the circuit when it finished the call.");
                return;
            }

            var (check, spec, isPower) = (c.Check(circuit), Spec(c.Item), ElectricReader.SystemOf(circuit) == CircuitRules.Power);
            var on = circuit.Elements.Cast<Element>().Select(e => Ids.Of(e.Id)).ToList();
            var known = asked.Skipped.ToDictionary(s => s.Element, s => s.Why);
            var missing = asked.Elements.Where(e => !on.Contains(e)).Select(e => (Element: e, Why: known.TryGetValue(e, out var why) ? why : "Revit left it out and gave no reason")).ToList();
            if (asked.Elements.Count > 0)
            {
                check.Quantity("elements on the circuit", asked.Elements.Count, asked.Elements.Count - missing.Count, 0, null);
                check.Because(missing.Count == 0 ? null : Reasons(missing));
            }

            var panel = circuit.BaseEquipment;
            if (asked.Panel != null)
            {
                check.Value("panel", panel?.Id == asked.Panel, Ids.Of(asked.Panel), Ids.OrNull(panel?.Id));
            }

            var supply = panel == null ? null : SupplyTypeOf(panel);
            if (c.Item.Has("distribution_system"))
            {
                check.Text("distribution_system", asked.DistributionSystem, supply?.Name);
            }

            if (c.Item.Str("name") is { } name)
            {
                check.Text("name", name, circuit.LoadName);
            }

            double? In(BuiltInParameter p, ForgeTypeId unit) => circuit.get_Parameter(p) is { HasValue: true } value ? Math.Round(ElectricReader.InUnit(value.AsDouble(), unit)!.Value, 2) : default(double?);
            var rating = isPower ? In(BuiltInParameter.RBS_ELEC_CIRCUIT_RATING_PARAM, UnitTypeId.Amperes) : null;
            var current = isPower ? In(BuiltInParameter.RBS_ELEC_APPARENT_CURRENT_PARAM, UnitTypeId.Amperes) : null;
            var wire = isPower ? ElectricReader.WireOf(circuit) : null;
            if (isPower && spec.Rating is { } amperes)
            {
                check.Quantity("rating", amperes, rating, 0.01, "A");
            }

            if (asked.WireType != null)
            {
                check.Text("wire_type", asked.WireType, wire?.Name);
            }

            var row = new WireObject
            {
                { "circuit", Ids.Of(circuit.Id) }, { "number", circuit.CircuitNumber }, { "system", ElectricReader.SystemOf(circuit) }, { "load_name", circuit.LoadName },
                { "panel", Ids.OrNull(panel?.Id) }, { "panel_name", ElectricReader.PanelName(panel) }, { "distribution_system", supply?.Name }, { "elements", on.Count },
            };
            if (isPower)
            {
                row["voltage"] = In(BuiltInParameter.RBS_ELEC_VOLTAGE, UnitTypeId.Volts);
                row["poles"] = circuit.PolesNumber;
                row["connected_load_va"] = In(BuiltInParameter.RBS_ELEC_APPARENT_LOAD, UnitTypeId.VoltAmperes);
                row["current_a"] = current;
                row["rating_a"] = rating;
                row["wire_type"] = wire?.Name;
                row["wire_size"] = circuit.get_Parameter(BuiltInParameter.RBS_ELEC_CIRCUIT_WIRE_SIZE_PARAM)?.AsString();
                if (CircuitRules.Overload(current, rating) is { } over)
                {
                    c.Item.Notes.Add(over + ".");
                }

                if (asked.IsNew && spec.Rating == null && rating != null)
                {
                    c.Item.Notes.Add("rating not given: the breaker has the " + WireValues.AsString(rating) + " A of the electrical settings.");
                }
            }

            if (missing.Count > 0)
            {
                row["left_out"] = missing.GroupBy(m => m.Why).Select(g => (object?)new WireObject { { "ids", g.Select(m => m.Element).ToList() }, { "why", g.Key } }).ToList();
            }

            if (panel != null && ElectricReader.PanelName(panel) == null)
            {
                c.Item.Notes.Add("panel " + Ids.Of(panel.Id) + " has no name, so schedules and tags cannot name it: set \"Panel Name\" with model_set_values.");
            }

            c.Item.Rows.Add(row);
        }

        private static CircuitSpec Spec(CreateItem item)
        {
            var problems = new List<string>();
            var spec = CircuitSpec.Read(item.Key, problems);
            return problems.Count == 0 ? spec : throw ToolArgs.Invalid(string.Join("; ", problems) + ".");
        }

        internal static FamilyInstance PanelOf(CreateItem item)
        {
            string Family(FamilyInstance f) => f.Symbol is { } type ? Find.TypeName(type) : f.Name;
            var boards = new FilteredElementCollector(item.Doc).OfCategory(BuiltInCategory.OST_ElectricalEquipment).WhereElementIsNotElementType().OfType<FamilyInstance>().ToList();
            var panel = Find.One(boards, item.ReqKey("panel"), "panel", ElectricReader.PanelName, null, f => "id " + Ids.Of(f.Id) + (ElectricReader.PanelName(f) is { } name ? " '" + name + "'" : " without a Panel Name") + ", " + Family(f));
            return panel.MEPModel is ElectricalEquipment ? panel
                : throw ToolArgs.Invalid("element " + Ids.Of(panel.Id) + " (" + Family(panel) + ") is no board that can feed a circuit.");
        }

        internal static string Words(FamilyInstance panel) => "panel " + (ElectricReader.PanelName(panel) is { } name ? "'" + name + "' (id " + Ids.Of(panel.Id) + ")" : Ids.Of(panel.Id).ToString(System.Globalization.CultureInfo.InvariantCulture));

        private static string SystemFor(List<Element> elements, CircuitSpec spec)
        {
            var free = elements.Select(e =>
            {
                var taken = ElectricReader.CircuitsOf(e).Select(ElectricReader.SystemOf).ToList();
                var left = ElectricReader.Systems(ElectricReader.Connectors(e)).GroupBy(s => s).Where(g => g.Count() > taken.Count(t => t == g.Key)).Select(g => g.Key).ToList();
                return (Ids.Of(e.Id), (IReadOnlyCollection<string>)left);
            }).ToList();
            var system = CircuitRules.Choose(free, spec.SystemWord, out var problem);
            return problem == null ? system ?? CircuitRules.Power : throw ToolArgs.Invalid(problem + ".");
        }

        private static string? WhyNot(Element e, string system)
        {
            var taken = ElectricReader.CircuitsOf(e).Select(s => (ElectricReader.SystemOf(s), Ids.Of(s.Id), "circuit " + ElectricReader.Label(s))).ToList();
            return CircuitRules.WhyNot(system, ElectricReader.Systems(ElectricReader.Connectors(e)), taken, Checks.CheckRun.Is(e, BuiltInCategory.OST_LightingDevices));
        }

        private static void NeedOneVoltage(List<Element> elements, ElectricalSystem? there, string system)
        {
            var loads = elements.Select(e => ElectricReader.LoadOf(e, system));
            if (there != null)
            {
                loads = loads.Concat(there.Elements.Cast<Element>().Take(1).Select(e => ElectricReader.LoadOf(e, system)));
            }

            if (CircuitRules.Mixed(loads) is { } mixed)
            {
                throw ToolArgs.Invalid(mixed + ".");
            }
        }

        /// <summary>
        /// Gives the panel the distribution system that the item names, and sees that it can feed the elements: Revit itself only says that the
        /// panel cannot be selected. Returns the name of the system the panel has then.
        /// </summary>
        private static string? NeedSupply(CreateItem item, FamilyInstance panel, string system, List<Element> elements, ElectricalSystem? there)
        {
            var equipment = (ElectricalEquipment)panel.MEPModel;
            var all = ElectricReader.DistributionSystems(item.Doc);
            var fitting = all.Where(equipment.IsValidDistributionSystem).ToList();
            List<CircuitSupply> Supplies(IEnumerable<DistributionSysType> types) => types.Select(ElectricReader.SupplyOf).ToList();
            var board = CreateDistributionKind.Board(panel);
            var rest = Supplies(all.Where(t => fitting.All(f => f.Id != t.Id)));
            if (item.Has("distribution_system"))
            {
                var wanted = Find.One(all, item.Key("distribution_system"), "distribution system", t => t.Name, null, t => ElectricReader.SupplyOf(t).ToString());
                CreateDistributionKind.Give(item, panel, wanted);
            }

            if (system != CircuitRules.Power)
            {
                return SupplyTypeOf(panel)?.Name;
            }

            var loads = elements.Concat(there?.Elements.Cast<Element>().Take(1) ?? Enumerable.Empty<Element>()).Select(e => ElectricReader.LoadOf(e, system)).ToList();
            if (!(SupplyTypeOf(panel) is { } type))
            {
                throw ToolArgs.Invalid(CircuitRules.NoSupply(board, loads, Supplies(fitting), rest) + ".");
            }

            var supply = ElectricReader.SupplyOf(type);
            var unfit = elements.Where(e => !supply.Serves(ElectricReader.LoadOf(e, system))).GroupBy(e => e.GetTypeId()).Take(MaxTypes).Select(g => ElectricReader.VoltageParameter(g.First(), system)).OfType<string>().Distinct().ToList();
            if (CircuitRules.NotServed(board, supply, loads, Supplies(fitting), rest, unfit.Count == 0 ? null : string.Join(", ", unfit)) is { } wrong)
            {
                throw ToolArgs.Invalid(wrong + ".");
            }

            return type.Name;
        }

        /// <summary>What a panel feeds its circuits with: for a transformer that is its other side.</summary>
        internal static DistributionSysType? SupplyTypeOf(FamilyInstance panel) =>
            panel.get_Parameter(BuiltInParameter.RBS_FAMILY_CONTENT_SECONDARY_DISTRIBSYS)?.AsElementId() is { } second && panel.Document.GetElement(second) is DistributionSysType secondary
                ? secondary : (panel.MEPModel as ElectricalEquipment)?.DistributionSystem;

        private static ElectricalSystem New(Document doc, List<Element> elements, string system)
        {
            try
            {
                return ElectricalSystem.Create(doc, elements.Select(e => e.Id).ToList(), (ElectricalSystemType)Enum.Parse(typeof(ElectricalSystemType), CircuitRules.ApiName(system)))
                    ?? throw new BridgeToolException(GatewayErrorCodes.Conflict, "Revit made no " + system + " circuit of these elements and gave no reason.");
            }
            catch (RevitException ex)
            {
                throw new BridgeToolException(GatewayErrorCodes.Conflict, "Revit makes no " + system + " circuit of these elements: " + ModelEdit.Reason(ex));
            }
        }

        private static void Add(ElectricalSystem circuit, List<Element> elements)
        {
            var set = new ElementSet();
            foreach (var e in elements)
            {
                set.Insert(e);
            }

            var why = "it gave no reason";
            try
            {
                if (circuit.AddToCircuit(set))
                {
                    return;
                }
            }
            catch (RevitException ex)
            {
                why = ModelEdit.Reason(ex);
            }

            throw new BridgeToolException(GatewayErrorCodes.Conflict, "Revit does not add these elements to circuit " + ElectricReader.Label(circuit) + " (id " + Ids.Of(circuit.Id) + "): " + why);
        }

        private static void Connect(ElectricalSystem circuit, FamilyInstance panel)
        {
            try
            {
                circuit.SelectPanel(panel);
            }
            catch (RevitException ex)
            {
                var most = panel.get_Parameter(BuiltInParameter.RBS_ELEC_MAX_POLE_BREAKERS) is { HasValue: true, StorageType: StorageType.Integer } p ? " It has room for " + p.AsInteger() + " single pole breakers and" : " It";
                throw new BridgeToolException(GatewayErrorCodes.Conflict, "Revit does not put the circuit on " + Words(panel) + ": " + ModelEdit.Reason(ex).TrimEnd('.') + "." + most + " feeds " + ElectricReader.FedBy(panel).Count + " circuit(s).");
            }
        }

        private static void SetValues(CreateItem item, CircuitSpec spec, ElectricalSystem circuit, string system, AskedCircuit asked)
        {
            try
            {
                if (item.Str("name") is { } name)
                {
                    circuit.LoadName = name;
                }

                const string OnlyPower = "only a power circuit has it";
                if (item.Has("wire_type"))
                {
                    if (system == CircuitRules.Power)
                    {
                        var type = Find.One(ElectricReader.Wires(item.Doc), item.Key("wire_type"), "wire type", w => w.Name);
                        ElectricReader.SetWire(circuit, type);
                        asked.WireType = type.Name;
                    }
                    else
                    {
                        item.Leave("wire_type", OnlyPower);
                    }
                }

                if (spec.Rating is { } amperes)
                {
                    if (system == CircuitRules.Power)
                    {
                        circuit.Rating = UnitUtils.ConvertToInternalUnits(amperes, UnitTypeId.Amperes);
                    }
                    else
                    {
                        item.Leave("rating", OnlyPower);
                    }
                }
            }
            catch (RevitException ex)
            {
                throw new BridgeToolException(GatewayErrorCodes.Conflict, "Revit does not take name, wire_type or rating of this circuit: " + ModelEdit.Reason(ex));
            }
        }

        /// <summary>"101, 102: it has no electrical connector".</summary>
        private static string Reasons(IEnumerable<(long Element, string Why)> skipped) =>
            string.Join("; ", skipped.GroupBy(s => s.Why).Select(g => CircuitRules.Ids(g.Select(s => s.Element)) + ": " + g.Key));
    }
}
