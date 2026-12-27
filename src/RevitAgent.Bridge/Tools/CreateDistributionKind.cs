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

    /// <summary>
    /// The kind distribution_system of model_create_elements: the voltages, phases and wires that a board feeds its circuits with, a setting of
    /// the document. Many templates have only those of one country. <see cref="DistributionSpec"/> says what follows from the voltages.
    /// </summary>
    internal static class CreateDistributionKind
    {
        public const string Kind = "distribution_system";

        private const double SameVolts = 0.5;

        public static readonly Dictionary<string, Func<CreateItem, IEnumerable<Element>>> Handlers = new Dictionary<string, Func<CreateItem, IEnumerable<Element>>>
        {
            { Kind, Make },
        };

        private static IEnumerable<Element> Make(CreateItem item)
        {
            var (doc, spec, asked) = (item.Doc, Spec(item), item.Str("name"));
            var panel = item.Has("panel") ? CreateCircuitKind.PanelOf(item) : null;
            var all = ElectricReader.DistributionSystems(doc);
            var name = asked ?? spec.Name;
            var named = all.FirstOrDefault(t => string.Equals(t.Name, name, StringComparison.OrdinalIgnoreCase));
            if (named != null && !spec.Is(ElectricReader.SupplyOf(named)))
            {
                throw ToolArgs.Invalid("the document has a distribution system " + ElectricReader.SupplyOf(named) + " already, which is another one: pass name.");
            }

            var there = named ?? (asked == null ? all.FirstOrDefault(t => spec.Is(ElectricReader.SupplyOf(t))) : null);
            var type = there ?? New(doc, spec, name);
            item.Place.Supply = type.Id;
            if (there == null)
            {
                doc.Regenerate();
                if (spec.NotMade(ElectricReader.SupplyOf(type)) is { } wrong)
                {
                    throw new BridgeToolException(GatewayErrorCodes.Conflict, wrong + ".");
                }
            }
            else
            {
                item.Notes.Add("the document has the distribution system '" + there.Name + "' (id " + Ids.Of(there.Id) + ") with these voltages already: it is used, no new one is made.");
            }

            if (panel != null)
            {
                Give(item, panel, type);
            }

            return there == null ? new Element[] { type } : Enumerable.Empty<Element>();
        }

        /// <summary>Gives a panel a distribution system, after a look whether it takes it: Revit itself does not say why not.</summary>
        internal static void Give(CreateItem item, FamilyInstance panel, DistributionSysType wanted)
        {
            var (equipment, words) = ((ElectricalEquipment)panel.MEPModel, CreateCircuitKind.Words(panel));
            var before = equipment.DistributionSystem;
            if (before?.Id == wanted.Id)
            {
                return;
            }

            if (CircuitRules.KeepsSupply(words, before?.Name, wanted.Name, ElectricReader.FedBy(panel).Select(s => Ids.Of(s.Id)).ToList()) is { } keeps)
            {
                throw ToolArgs.Invalid(keeps + ".");
            }

            if (!equipment.IsValidDistributionSystem(wanted))
            {
                var fitting = ElectricReader.DistributionSystems(item.Doc).Where(equipment.IsValidDistributionSystem).Select(ElectricReader.SupplyOf).ToList();
                throw ToolArgs.Invalid(CircuitRules.NotTaken(Board(panel), ElectricReader.SupplyOf(wanted), fitting) + ".");
            }

            try
            {
                equipment.DistributionSystem = wanted;
            }
            catch (RevitException ex)
            {
                throw new BridgeToolException(GatewayErrorCodes.Conflict, "Revit does not give " + words + " the distribution system '" + wanted.Name + "'" + (before == null ? string.Empty : " in place of '" + before.Name + "'") + ": " + ModelEdit.Reason(ex));
            }

            item.Doc.Regenerate();
            item.Notes.Add(words + " has the distribution system '" + wanted.Name + "' now" + (before == null ? "; it had none." : " in place of '" + before.Name + "'."));
        }

        internal static CircuitBoard Board(FamilyInstance panel)
        {
            var own = ElectricReader.LoadOf(panel, CircuitRules.Power);
            return new CircuitBoard(CreateCircuitKind.Words(panel), own.Volts == null && own.Poles == null ? null : own, ElectricReader.VoltageParameter(panel, CircuitRules.Power));
        }

        /// <summary>Compares the distribution system after the commit with what was asked, and adds its row.</summary>
        public static void Compare(ReadBack.Case c)
        {
            if (!(c.Place.Supply is { } id && c.Doc.GetElement(id) is DistributionSysType type))
            {
                return;
            }

            var (check, spec, supply) = (c.Check(type), Spec(c.Item), ElectricReader.SupplyOf(type));
            if (spec.Ground is { } ground)
            {
                check.Quantity("volts to ground", ground, supply.ToGround?.Actual, 1, "V");
            }

            if (spec.Line is { } line)
            {
                check.Quantity("volts line to line", line, supply.ToLine?.Actual, 1, "V");
            }

            check.Value("phases", supply.ThreePhase == spec.ThreePhase, spec.ThreePhase ? 3 : 1, supply.ThreePhase ? 3 : 1);
            var panel = c.Item.Has("panel") ? CreateCircuitKind.PanelOf(c.Item) : null;
            if (panel != null)
            {
                check.Text("distribution system of the panel", type.Name, (panel.MEPModel as ElectricalEquipment)?.DistributionSystem?.Name);
            }

            WireObject? Range((double Low, double High, double Actual)? volts) => volts is { } v
                ? new WireObject { { "volts", Math.Round(v.Actual, 1) }, { "from", Math.Round(v.Low, 1) }, { "to", Math.Round(v.High, 1) } } : null;
            var row = new WireObject
            {
                { "distribution_system", Ids.Of(type.Id) }, { "name", type.Name }, { "phases", supply.ThreePhase ? 3 : 1 }, { "configuration", type.ElectricalPhaseConfiguration.ToString().ToLowerInvariant() },
                { "wires", type.NumWires }, { "to_ground", Range(supply.ToGround) }, { "line_to_line", Range(supply.ToLine) },
            };
            if (panel != null)
            {
                row["panel"] = Ids.Of(panel.Id);
                row["panel_name"] = ElectricReader.PanelName(panel);
            }

            c.Item.Rows.Add(row);
        }

        private static DistributionSpec Spec(CreateItem item)
        {
            var problems = new List<string>();
            return DistributionSpec.Read(item.Key("volts"), problems) ?? throw ToolArgs.Invalid(string.Join("; ", problems) + ".");
        }

        private static DistributionSysType New(Document doc, DistributionSpec spec, string name)
        {
            try
            {
                var settings = ElectricalSetting.GetElectricalSettings(doc);
                return settings.AddDistributionSysType(
                    name,
                    spec.ThreePhase ? ElectricalPhase.ThreePhase : ElectricalPhase.SinglePhase,
                    !spec.ThreePhase ? ElectricalPhaseConfiguration.Undefined : spec.IsDelta ? ElectricalPhaseConfiguration.Delta : ElectricalPhaseConfiguration.Wye,
                    spec.Wires,
                    Voltage(doc, settings, spec.Line),
                    Voltage(doc, settings, spec.Ground));
            }
            catch (RevitException ex)
            {
                throw new BridgeToolException(GatewayErrorCodes.Conflict, "Revit makes no distribution system '" + name + "' of " + spec.Volts + " V: " + ModelEdit.Reason(ex));
            }
        }

        /// <summary>The voltage type of the document with this voltage, or a new one.</summary>
        private static VoltageType? Voltage(Document doc, ElectricalSetting settings, double? volts)
        {
            if (!(volts is { } v))
            {
                return null;
            }

            var all = new FilteredElementCollector(doc).OfClass(typeof(VoltageType)).Cast<VoltageType>().ToList();
            var same = all.FirstOrDefault(t => ElectricReader.RangeOf(t) is { } range && Math.Abs(range.Actual - v) < SameVolts);
            if (same != null)
            {
                return same;
            }

            var (low, high) = DistributionSpec.Range(v);
            var plain = WireValues.AsString(v)!;
            var name = new[] { plain, plain + " V", plain + " V (" + Kind + ")" }.First(n => all.All(t => !string.Equals(t.Name, n, StringComparison.OrdinalIgnoreCase)));
            return settings.AddVoltageType(name, v, low, high);
        }
    }
}
