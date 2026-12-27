namespace RevitAgent.Bridge.Tools
{
    using System;
    using System.Collections.Concurrent;
    using System.Collections.Generic;
    using System.Globalization;
    using System.Linq;
    using Autodesk.Revit.DB;
    using RevitAgent.Contracts.Bridge;
    using RevitAgent.Contracts.Bridge.Wire;
    using RevitAgent.Contracts.Protocol;

    /// <summary>
    /// Reads the values that one call of model_query_elements asks for: fields, filters, groups and totals. A name is looked up on the
    /// element, then on its type (the Width of a door belongs to its type). What is compared and added up is decided in Contracts
    /// (QueryFilter, QueryTotals); this class only fetches values and units.
    /// </summary>
    internal sealed class QueryReader
    {
        private static readonly BuiltInParameter[] LevelParameters =
        {
            BuiltInParameter.FAMILY_LEVEL_PARAM, BuiltInParameter.INSTANCE_REFERENCE_LEVEL_PARAM, BuiltInParameter.SCHEDULE_LEVEL_PARAM,
            BuiltInParameter.INSTANCE_SCHEDULE_ONLY_LEVEL_PARAM, BuiltInParameter.RBS_START_LEVEL_PARAM, BuiltInParameter.STAIRS_BASE_LEVEL_PARAM,
            BuiltInParameter.STAIRS_RAILING_BASE_LEVEL_PARAM, BuiltInParameter.ROOF_CONSTRAINT_LEVEL_PARAM, BuiltInParameter.WALL_BASE_CONSTRAINT,
            BuiltInParameter.GROUP_LEVEL,
        };

        private readonly Document _doc;
        private readonly MemberPathReader? _paths;
        private readonly Dictionary<ElementId, ElementType?> _types = new Dictionary<ElementId, ElementType?>();
        private readonly Dictionary<string, string?> _spelling = new Dictionary<string, string?>(StringComparer.Ordinal);
        private readonly Dictionary<string, Quantity?> _quantities = new Dictionary<string, Quantity?>(StringComparer.Ordinal);
        private readonly Dictionary<string, int> _namesakes = new Dictionary<string, int>(StringComparer.Ordinal);
        private readonly Dictionary<string, (int Count, string Message)> _unread = new Dictionary<string, (int Count, string Message)>(StringComparer.Ordinal);
        private readonly Dictionary<string, string> _late = new Dictionary<string, string>(StringComparer.Ordinal); // Revit is calculating them
        private readonly Dictionary<string, HashSet<long>> _notCalculated = new Dictionary<string, HashSet<long>>(StringComparer.Ordinal);
        private string? _familyName; // in the language of Revit
        private int _alternatives;
        private int _demolished;
        private int _stacked;

        /// <param name="paths">For names that start with '@'; null when the call has none.</param>
        public QueryReader(Document doc, MemberPathReader? paths) => (_doc, _paths) = (doc, paths);

        /// <summary>One entry of <c>fields</c>; null when neither the element nor its type has it.</summary>
        public object? Field(Element e, string name)
        {
            if (_paths != null && MemberPath.IsMemberPath(name))
            {
                return _paths.Read(e, name);
            }

            if (name.Trim() == ElementSource.Key)
            {
                var source = SourceStore.Read(e);
                return new WireObject { { "value", source }, { "display", source }, { "storage", "string" } };
            }

            var p = Locate(e, name, out var ofType);
            if (FamilyOf(e, name, p) is { } family)
            {
                return new WireObject { { "value", family }, { "display", family }, { "storage", "string" }, { "from", "type" } };
            }

            if (p != null)
            {
                _ = HasNoValue(e, p, name);
                var o = ParameterReader.Field(p, _doc);
                if (ofType)
                {
                    o["from"] = "type";
                }

                return o;
            }

            if (IsName(name))
            {
                var n = Describe.SafeName(e);
                return new WireObject { { "value", n }, { "display", n }, { "storage", "string" } };
            }

            if (CircuitOf(e, name) is { } on)
            {
                return new WireObject { { "value", on.Text }, { "display", on.Text }, { "storage", "string" }, { "circuit_ids", on.Ids } };
            }

            return IsLate(e, name) ? new WireObject { { "value", null }, { "display", null }, { "note", NetworkCalculation.Short(_doc) } } : null;
        }

        /// <summary>The value of a parameter or a member path; null when neither the element nor its type has it.</summary>
        public QueryValue? Value(Element e, string name)
        {
            if (_paths != null && MemberPath.IsMemberPath(name))
            {
                return Member(e, name, _paths);
            }

            if (name == ElementSource.Key)
            {
                var source = SourceStore.Read(e);
                return QueryValue.OfText(source, source != null);
            }

            var p = Locate(e, name, out _);
            return FamilyOf(e, name, p) is { } family ? QueryValue.OfText(family)
                : p != null ? (HasNoValue(e, p, name) ? QueryValue.Nothing : Value(p)) : IsName(name) ? QueryValue.OfText(Describe.SafeName(e))
                : CircuitOf(e, name) is { } on ? QueryValue.OfText(on.Text, on.Text != null)
                : IsLate(e, name) ? QueryValue.Nothing : null;
        }

        /// <summary>
        /// The circuits ("DB1: 3") or the panels of an element with electrical connectors, for the names circuit and panel where it has no
        /// parameter of that name: Panel is one only in an English Revit. The text is null when it is on no circuit; null for every other name or element.
        /// </summary>
        private static (string? Text, List<long> Ids)? CircuitOf(Element e, string name)
        {
            var isPanel = string.Equals(name.Trim(), "panel", StringComparison.OrdinalIgnoreCase);
            if ((!isPanel && !string.Equals(name.Trim(), "circuit", StringComparison.OrdinalIgnoreCase)) || !(ElectricReader.Labels(e) is { } labels))
            {
                return null;
            }

            var texts = labels.Select(l => isPanel ? l.Panel : l.Label).Where(t => t != null).Distinct().ToList();
            return (texts.Count == 0 ? null : string.Join(", ", texts), labels.Select(l => l.Id).ToList());
        }

        /// <summary>The value for a filter, a group or a total. Without it the answer would be another one, not an incomplete one, so a value that Revit is calculating ends the call.</summary>
        public QueryValue? Needed(Element e, string name)
        {
            var value = Value(e, name);
            return _late.TryGetValue(name, out var why)
                ? throw new BridgeToolException(GatewayErrorCodes.Busy, "'" + name + "' is needed for a filter, a group or a total, so there is no answer without it. " + why)
                : value;
        }

        /// <summary>Whether a name that was not found may be there all the same; it is told by name, without fetching the parameter.</summary>
        private bool IsLate(Element e, string name)
        {
            if (!(ParameterReader.Late(e, name) is { } why))
            {
                return false;
            }

            _late[name] = NetworkCalculation.WhyNot(_doc) ?? why;
            return true;
        }

        /// <summary>Whether the parameter gives no value now; the reason is remembered for the notes.</summary>
        private bool HasNoValue(Element e, Parameter p, string name)
        {
            if (!(ParameterReader.NoValue(p) is { } why))
            {
                return false;
            }

            if (why != ParameterReader.NotCalculated)
            {
                _late[name] = _late.TryGetValue(name, out var known) ? known : NetworkCalculation.WhyNot(_doc) ?? why;
            }
            else
            {
                if (!_notCalculated.TryGetValue(name, out var ids))
                {
                    _notCalculated[name] = ids = new HashSet<long>();
                }

                ids.Add(Ids.Of(e.Id));
            }

            return true;
        }

        /// <summary>The value under one name of <c>group_by</c>.</summary>
        public QueryValue Key(Element e, string name)
        {
            switch (name.ToLowerInvariant())
            {
                case "type":
                    return (e as ElementType ?? TypeOf(e)) is { } type ? QueryValue.OfReference(Ids.Of(type.Id), Find.TypeName(type)) : QueryValue.Nothing;
                case "category":
                    return e.Category is { } category ? QueryValue.OfReference(Ids.Of(category.Id), category.Name) : QueryValue.Nothing;
                case "level":
                    return LevelOf(e) is { } level ? QueryValue.OfReference(Ids.Of(level.Id), Describe.SafeName(level)) : QueryValue.Nothing;
                case "system":
                    return QueryValue.OfText(e.get_Parameter(BuiltInParameter.RBS_SYSTEM_NAME_PARAM)?.AsString());
            }

            // The parameter Family shows the name of the family but refers to the type.
            return Locate(e, name, out _) is { Definition: InternalDefinition { BuiltInParameter: BuiltInParameter.ELEM_FAMILY_PARAM } } family
                ? QueryValue.OfText(ParameterReader.Display(family))
                : Needed(e, name) ?? QueryValue.Nothing;
        }

        /// <summary>Remembers what makes a total other than what a schedule of the same category shows.</summary>
        public void Watch(Element e)
        {
            _alternatives += e.DesignOption is { IsPrimary: false } ? 1 : 0;
            _demolished += e.DemolishedPhaseId is { } phase && phase != ElementId.InvalidElementId ? 1 : 0;
            _stacked += e is Wall { IsStackedWall: true } ? 1 : 0;
        }

        /// <summary>What the caller has to know about the numbers it got.</summary>
        public IEnumerable<string> Notes()
        {
            if (_alternatives > 0)
            {
                yield return "Totals include " + _alternatives + " elements of design options that are not the primary one.";
            }

            if (_demolished > 0)
            {
                yield return "Totals include " + _demolished + " elements that a later phase demolishes (filter on 'PHASE_DEMOLISHED').";
            }

            if (_stacked > 0)
            {
                yield return "Totals include " + _stacked + " stacked walls and also the walls they are made of.";
            }

            foreach (var n in _namesakes)
            {
                yield return "'" + n.Key + "': " + n.Value + " times an element had several parameters with this name and different values; one that has a value was read, a built-in one first. Use the BuiltInParameter name to be sure.";
            }

            foreach (var l in _late)
            {
                yield return "'" + l.Key + "' was not read and is null: " + l.Value;
            }

            foreach (var n in _notCalculated)
            {
                yield return "'" + n.Key + "' is null on " + n.Value.Count + " elements (not calculated: Revit has no finite number for it), for example " + string.Join(", ", n.Value.Take(5)) + "; no total has them.";
            }

            foreach (var u in _unread)
            {
                yield return "'" + u.Key + "' could not be read on " + u.Value.Count + " elements, for example: " + u.Value.Message;
            }
        }

        private static bool IsName(string name) => string.Equals(name, "Name", StringComparison.OrdinalIgnoreCase);

        private QueryValue Value(Parameter p)
        {
            switch (p.StorageType)
            {
                case StorageType.String:
                    return QueryValue.OfText(p.AsString(), p.HasValue);
                case StorageType.ElementId:
                    var id = p.AsElementId();
                    return QueryValue.OfReference(id == null || id == ElementId.InvalidElementId ? (long?)null : Ids.Of(id), ParameterReader.Display(p), p.HasValue);
                case StorageType.Integer when p.HasValue:
                    return ParameterReader.IsYesNo(p) ? QueryValue.OfYesNo(p.AsInteger() != 0, ParameterReader.Display(p)) : QueryValue.OfInteger(p.AsInteger(), ParameterReader.Display(p));
                case StorageType.Double when p.HasValue:
                    var raw = p.AsDouble();
                    string? Shown() => ParameterReader.Display(p);
                    var q = QuantityOf(p);
                    return q == null
                        ? QueryValue.OfNumber(raw, raw, shown: Shown)
                        : QueryValue.OfNumber(raw, q.InProject(raw), q.ProjectUnit, q.InMetric(raw), q.MetricSymbol, q, Shown);
                default:
                    return QueryValue.Nothing;
            }
        }

        private QueryValue? Member(Element e, string name, MemberPathReader paths)
        {
            var read = paths.Read(e, name);
            if (!(read["error"] is WireObject error))
            {
                return QueryValue.OfRead(read);
            }

            var (code, message) = (error["code"] as string, error["message"] as string ?? string.Empty);
            switch (code)
            {
                case MemberPathErrors.InvalidPath:
                case MemberPathErrors.NotAllowed:
                    throw ToolArgs.Invalid(message);
                case MemberPathErrors.BudgetExceeded:
                    // Totals of a part of the elements would look like totals of all of them.
                    throw new BridgeToolException(GatewayErrorCodes.Timeout, "'" + name + "' takes too long on this many elements, so there is no total. Narrow the query with filters or view_id, or use a parameter.");
            }

            if (code == MemberPathErrors.Calculating)
            {
                _late[name] = message;
                return QueryValue.Nothing;
            }

            if (code != MemberPathErrors.Null)
            {
                _unread.TryGetValue(name, out var known);
                _unread[name] = (known.Count + 1, known.Message ?? message);
            }

            return code == MemberPathErrors.NotFound ? null : QueryValue.Nothing;
        }

        private Quantity? QuantityOf(Parameter p)
        {
            var spec = ParameterReader.Spec(p);
            if (spec == null)
            {
                return null;
            }

            if (!_quantities.TryGetValue(spec.TypeId, out var q))
            {
                _quantities[spec.TypeId] = q = Quantity.Of(_doc, spec);
            }

            return q;
        }

        /// <summary>
        /// The family of the type, when <paramref name="name"/> means the family name and the parameter is not there or empty: a door that is a
        /// panel of a curtain wall can have an empty one of its own. Null for every other name.
        /// </summary>
        private string? FamilyOf(Element e, string name, Parameter? found) =>
            ParameterNames.IsFamilyName(name, _familyName ??= LabelUtils.GetLabelFor(BuiltInParameter.ALL_MODEL_FAMILY_NAME)) && string.IsNullOrEmpty(found?.AsString())
                && (e as ElementType ?? TypeOf(e))?.FamilyName is { Length: > 0 } family ? family : null;

        private Parameter? Locate(Element e, string name, out bool ofType)
        {
            ofType = false;
            var p = Own(e, name);
            if (p != null || e is ElementType || IsName(name) || !(TypeOf(e) is { } type))
            {
                return p;
            }

            p = Own(type, name);
            ofType = p != null;
            return p;
        }

        /// <summary>
        /// By BuiltInParameter or display name, else by a name that differs in case only. Several parameters can share a name and Revit's
        /// LookupParameter returns any of them: here it is one that is filled, a built-in one first, then the lowest id (<see cref="Namesakes"/>).
        /// </summary>
        private Parameter? Own(Element e, string name)
        {
            if (ParameterReader.BuiltIn(e, name) is { } builtIn)
            {
                return builtIn;
            }

            var found = ParameterReader.Named(e, name);
            if (found.Count == 0 && !IsName(name) && Spelled(e, name) is { } spelled)
            {
                found = ParameterReader.Named(e, spelled);
            }

            if (found.Count < 2)
            {
                return found.FirstOrDefault();
            }

            if (Namesakes.Differ(found.Select(ParameterReader.Known)))
            {
                _namesakes.TryGetValue(name, out var count);
                _namesakes[name] = count + 1;
            }

            return ParameterReader.Best(found);
        }

        /// <summary>The name as Revit writes it; elements of one type have the same parameters, so each type is searched once.</summary>
        private string? Spelled(Element e, string name)
        {
            var kind = Ids.Of(e.GetTypeId() ?? ElementId.InvalidElementId);
            var key = e.GetType().Name + "|" + (kind >= 0 ? kind : Ids.Of(e is ElementType ? e.Id : e.Category?.Id ?? ElementId.InvalidElementId)).ToString(CultureInfo.InvariantCulture) + "|" + name;
            if (!_spelling.TryGetValue(key, out var spelled))
            {
                _spelling[key] = spelled = ParameterReader.All(e).Select(p => p.Definition?.Name).FirstOrDefault(n => string.Equals(n, name, StringComparison.OrdinalIgnoreCase));
            }

            return spelled;
        }

        private ElementType? TypeOf(Element e)
        {
            var id = e.GetTypeId();
            if (id == null || id == ElementId.InvalidElementId)
            {
                return null;
            }

            if (!_types.TryGetValue(id, out var type))
            {
                _types[id] = type = _doc.GetElement(id) as ElementType;
            }

            return type;
        }

        private Element? LevelOf(Element e)
        {
            if (e is Level)
            {
                return e;
            }

            if (e.LevelId is { } id && _doc.GetElement(id) is Level level)
            {
                return level;
            }

            if (e is MEPCurve { ReferenceLevel: { } reference })
            {
                return reference;
            }

            return LevelParameters.Select(b => e.get_Parameter(b)).Where(p => p != null && p.StorageType == StorageType.ElementId)
                .Select(p => _doc.GetElement(p.AsElementId())).OfType<Level>().FirstOrDefault();
        }
    }

    /// <summary>One kind of measured number (length, area, air flow) in one document: its project unit, its metric unit, conversions by Revit.</summary>
    internal sealed class Quantity : IQuantity
    {
        /// <summary>Per spec: the valid units and the fixed metric one. The same in every document.</summary>
        private static readonly ConcurrentDictionary<string, (Dictionary<string, string> Valid, string? Metric, string? Symbol)> Specs =
            new ConcurrentDictionary<string, (Dictionary<string, string>, string?, string?)>(StringComparer.Ordinal);

        private readonly Document _doc;
        private readonly ForgeTypeId _spec;
        private readonly ForgeTypeId _project;
        private readonly ForgeTypeId? _metric;
        private readonly Dictionary<string, string> _valid;

        private Quantity(Document doc, ForgeTypeId spec, ForgeTypeId project, (Dictionary<string, string> Valid, string? Metric, string? Symbol) known)
        {
            _doc = doc;
            _spec = spec;
            _project = project;
            _valid = known.Valid;
            _metric = known.Metric == null ? null : new ForgeTypeId(known.Metric);
            MetricSymbol = known.Symbol;
            ProjectUnit = UnitNames.Of(project.TypeId) ?? project.TypeId;
            Units = _valid.Keys.ToList();
        }

        public IReadOnlyList<string> Units { get; }

        public string ProjectUnit { get; }

        public string? MetricSymbol { get; }

        /// <summary>The project's unit is the metric one already.</summary>
        public bool IsMetric => _metric != null && ProjectUnit == UnitNames.Of(_metric.TypeId);

        public bool DecimalComma => _doc.GetUnits().DecimalSymbol == DecimalSymbol.Comma;

        /// <summary>Null when Revit has no units for the spec.</summary>
        public static Quantity? Of(Document doc, ForgeTypeId spec)
        {
            try
            {
                return new Quantity(doc, spec, doc.GetUnits().GetFormatOptions(spec).GetUnitTypeId(), Specs.GetOrAdd(spec.TypeId, _ => Known(spec)));
            }
            catch (Autodesk.Revit.Exceptions.ApplicationException)
            {
                return null;
            }
        }

        public double InProject(double raw) => UnitUtils.ConvertFromInternalUnits(raw, _project);

        public double? InMetric(double raw) => _metric == null ? (double?)null : UnitUtils.ConvertFromInternalUnits(raw, _metric);

        public double FromInternal(double raw, string unit) => UnitUtils.ConvertFromInternalUnits(raw, unit == ProjectUnit ? _project : new ForgeTypeId(_valid[unit]));

        public double? Parse(string text)
        {
            var units = _doc.GetUnits();
            return UnitFormatUtils.TryParse(units, _spec, text, out var raw) ? raw : (double?)null;
        }

        private static (Dictionary<string, string> Valid, string? Metric, string? Symbol) Known(ForgeTypeId spec)
        {
            var valid = new Dictionary<string, string>(StringComparer.Ordinal);
            foreach (var unit in UnitUtils.GetValidUnits(spec))
            {
                if (UnitNames.Of(unit.TypeId) is { } name)
                {
                    valid[name] = unit.TypeId;
                }
            }

            var metric = UnitNames.Metric(valid.Keys);
            return (valid, metric == null ? null : valid[metric.Value.Name], metric?.Symbol);
        }
    }
}
