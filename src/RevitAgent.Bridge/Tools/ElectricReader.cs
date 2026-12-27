namespace RevitAgent.Bridge.Tools
{
    using System;
    using System.Collections.Generic;
    using System.Linq;
    using Autodesk.Revit.DB;
    using Autodesk.Revit.DB.Electrical;
    using RevitAgent.Contracts.Bridge.Mep;
    using RevitException = Autodesk.Revit.Exceptions.ApplicationException;

    /// <summary>Reads electrical connectors, circuits, panels and distribution systems. <see cref="CircuitRules"/> decides what they mean.</summary>
    internal static class ElectricReader
    {
        /// <summary>The electrical connectors of a family instance; none for anything else.</summary>
        public static List<Connector> Connectors(Element? e) => e is FamilyInstance f && f.MEPModel?.ConnectorManager?.Connectors is { } all
            ? all.Cast<Connector>().Where(c => c.Domain == Domain.DomainElectrical && c.ConnectorType != ConnectorType.Logical).OrderBy(c => c.Id).ToList()
            : new List<Connector>();

        /// <summary>The system of each electrical connector in the words of <see cref="CircuitRules.Systems"/>; an undefined one is left out.</summary>
        public static List<string> Systems(IEnumerable<Connector> connectors) => connectors.Select(SystemOf).OfType<string>().ToList();

        public static string? SystemOf(Connector c)
        {
            try
            {
                return CircuitRules.WordOf(c.ElectricalSystemType.ToString());
            }
            catch (RevitException)
            {
                return null;
            }
        }

        public static string? SystemOf(ElectricalSystem circuit) => CircuitRules.WordOf(circuit.SystemType.ToString());

        /// <summary>The circuits that feed an element, not those that hang on it when it is a board.</summary>
        public static List<ElectricalSystem> CircuitsOf(Element? e) => ((e as FamilyInstance)?.MEPModel?.GetElectricalSystems() ?? Enumerable.Empty<ElectricalSystem>())
            .Where(s => s != null && s.BaseEquipment?.Id != e!.Id).OrderBy(s => Ids.Of(s.Id)).ToList();

        /// <summary>The circuits that hang on a board.</summary>
        public static List<ElectricalSystem> FedBy(Element? board) => ((board as FamilyInstance)?.MEPModel?.GetAssignedElectricalSystems() ?? Enumerable.Empty<ElectricalSystem>())
            .Where(s => s != null).OrderBy(s => Ids.Of(s.Id)).ToList();

        /// <summary>The boards of a model that <see cref="CircuitRules.WithoutFeed"/> tells of. It reads every board: ask once for a check.</summary>
        public static HashSet<long> WithoutFeed(Document doc)
        {
            var boards = new List<(long Board, bool Feeds, bool IsFed)>();
            foreach (var board in new FilteredElementCollector(doc).OfCategory(BuiltInCategory.OST_ElectricalEquipment).WhereElementIsNotElementType().OfType<FamilyInstance>())
            {
                try
                {
                    if (Systems(Connectors(board)).Contains(CircuitRules.Power))
                    {
                        boards.Add((Ids.Of(board.Id), FeedsPower(board), CircuitsOf(board).Any(s => s.BaseEquipment != null && SystemOf(s) == CircuitRules.Power)));
                    }
                }
                catch (RevitException)
                {
                    // The check tells of this board itself: reading its own ends fails there too.
                }
            }

            return new HashSet<long>(CircuitRules.WithoutFeed(boards));
        }

        private static bool FeedsPower(Element board) => FedBy(board).Any(s => SystemOf(s) == CircuitRules.Power);

        /// <summary>The electrical ends of an element whose category lives from a supply; zero for every other one.</summary>
        /// <param name="withoutFeed">The result of <see cref="WithoutFeed"/>.</param>
        public static (int Ends, int Open) Ends(Element e, ICollection<long> withoutFeed)
        {
            if (!(e is FamilyInstance) || e.Category == null || !CircuitRules.IsElectric(Ids.BuiltInCategoryName(e.Category.Id)))
            {
                return (0, 0);
            }

            var all = Systems(Connectors(e));
            return all.Count == 0 ? (0, 0) : CircuitRules.Ends(all, CircuitsOf(e).Where(s => s.BaseEquipment != null).Select(SystemOf).OfType<string>().ToList(), FeedsPower(e) && !withoutFeed.Contains(Ids.Of(e.Id)));
        }

        /// <summary>What the first connector for this system asks for.</summary>
        public static CircuitLoad LoadOf(Element e, string system)
        {
            var connector = Connectors(e).FirstOrDefault(c => SystemOf(c) == system);
            return new CircuitLoad(
                Ids.Of(e.Id),
                InUnit((ValueOf(connector, BuiltInParameter.RBS_ELEC_VOLTAGE) as DoubleParameterValue)?.Value, UnitTypeId.Volts),
                (ValueOf(connector, BuiltInParameter.RBS_ELEC_NUMBER_OF_POLES) as IntegerParameterValue)?.Value);
        }

        /// <summary>The parameter that gives the voltage of an element, for the message that it does not fit; null when the family has it fixed.</summary>
        public static string? VoltageParameter(Element e, string system)
        {
            if (!(Info(Connectors(e).FirstOrDefault(c => SystemOf(c) == system)) is { } info))
            {
                return null;
            }

            try
            {
                var id = info.GetAssociateFamilyParameterId(new ElementId(BuiltInParameter.RBS_ELEC_VOLTAGE));
                string? Named(Element? holder) => holder == null || id == ElementId.InvalidElementId ? null : ParameterReader.All(holder).FirstOrDefault(p => p.Id == id)?.Definition?.Name;
                return Named(e) is { } own ? "'" + own + "' of each element" : Named((e as FamilyInstance)?.Symbol) is { } ofType ? "'" + ofType + "' of the type " + Ids.Of(e.GetTypeId()) : null;
            }
            catch (RevitException)
            {
                return null;
            }
        }

        public static string? PanelName(Element? panel) => panel?.get_Parameter(BuiltInParameter.RBS_ELEC_PANEL_NAME)?.AsString() is { } name && name.Trim().Length > 0 ? name.Trim() : null;

        /// <summary>"DB1: 3" for each circuit of an element, or of a circuit itself, with its panel; null when it is none and has no electrical connector.</summary>
        public static List<(long Id, string Label, string? Panel)>? Labels(Element e)
        {
            var circuits = e is ElectricalSystem own ? new List<ElectricalSystem> { own } : CircuitsOf(e);
            return circuits.Count == 0 && Connectors(e).Count == 0 ? null : circuits.Select(c => (Ids.Of(c.Id), Label(c), NameOrId(c.BaseEquipment))).ToList();
        }

        public static string Label(ElectricalSystem circuit) => CircuitRules.Label(NameOrId(circuit.BaseEquipment), circuit.CircuitNumber);

        private static string? NameOrId(Element? panel) => panel == null ? null : PanelName(panel) ?? Ids.Of(panel.Id).ToString(System.Globalization.CultureInfo.InvariantCulture);

        /// <summary>The wire types of a document. Revit 2026 has cable types in their place, and turns the wire types of older models into them.</summary>
#if REVIT2026_OR_GREATER
        public static List<Element> Wires(Document doc) => CableType.GetCableTypeIds(doc).Select(id => doc.GetElement(id)).ToList();

        public static Element? WireOf(ElectricalSystem circuit) => circuit.Document.GetElement(circuit.CableType);

        public static void SetWire(ElectricalSystem circuit, Element wire) => circuit.CableType = wire.Id;
#else
        public static List<Element> Wires(Document doc) => new FilteredElementCollector(doc).OfClass(typeof(WireType)).ToList();

        public static Element? WireOf(ElectricalSystem circuit) => circuit.WireType;

        public static void SetWire(ElectricalSystem circuit, Element wire) => circuit.WireType = (WireType)wire;
#endif

        public static List<DistributionSysType> DistributionSystems(Document doc) =>
            new FilteredElementCollector(doc).OfClass(typeof(DistributionSysType)).Cast<DistributionSysType>().OrderBy(t => t.Name, StringComparer.OrdinalIgnoreCase).ToList();

        public static CircuitSupply SupplyOf(DistributionSysType type) =>
            new CircuitSupply(type.Name, type.ElectricalPhase == ElectricalPhase.ThreePhase, RangeOf(type.VoltageLineToGround), RangeOf(type.VoltageLineToLine));

        /// <summary>The volts of a voltage type, with the lowest and the highest that count as it; null for none.</summary>
        public static (double Low, double High, double Actual)? RangeOf(VoltageType? voltage)
        {
            // By the parameters: the units of the properties are told differently in different places of the API documentation.
            double? In(BuiltInParameter name) => InUnit(voltage?.get_Parameter(name)?.AsDouble(), UnitTypeId.Volts);
            return In(BuiltInParameter.RBS_VOLTAGETYPE_VOLTAGE_PARAM) is { } actual && actual > 0
                ? (In(BuiltInParameter.RBS_VOLTAGETYPE_MINVOLTAGE_PARAM) ?? actual, In(BuiltInParameter.RBS_VOLTAGETYPE_MAXVOLTAGE_PARAM) ?? actual, actual)
                : default((double Low, double High, double Actual)?);
        }

        public static double? InUnit(double? raw, ForgeTypeId unit) => raw == null ? null : UnitUtils.ConvertFromInternalUnits(raw.Value, unit);

        private static ParameterValue? ValueOf(Connector? c, BuiltInParameter name)
        {
            try
            {
                return Info(c)?.GetConnectorParameterValue(new ElementId(name));
            }
            catch (RevitException)
            {
                return null;
            }
        }

        private static MEPFamilyConnectorInfo? Info(Connector? c)
        {
            try
            {
                return c?.GetMEPConnectorInfo() as MEPFamilyConnectorInfo;
            }
            catch (RevitException)
            {
                return null;
            }
        }
    }
}
