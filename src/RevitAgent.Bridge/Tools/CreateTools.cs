namespace RevitAgent.Bridge.Tools
{
    using System;
    using System.Collections.Generic;
    using System.Linq;
    using Autodesk.Revit.DB;
    using RevitAgent.Contracts.Bridge;
    using RevitAgent.Contracts.Bridge.Mep;
    using RevitAgent.Contracts.Bridge.Wire;
    using RevitAgent.Contracts.Protocol;

    /// <summary>One entry of <c>items</c> in model_create_elements, with validated access to its properties.</summary>
    internal sealed class CreateItem
    {
        private readonly ToolArgs _args;
        private readonly HashSet<string> _read = new HashSet<string>(StringComparer.Ordinal) { "set" };
        private bool _valuesSet;

        public CreateItem(ToolContext context, Document doc, WireObject raw, LengthUnit? unit)
        {
            Context = context;
            Doc = doc;
            _args = new ToolArgs(raw);
            Unit = unit;
        }

        public ToolContext Context { get; }

        public Document Doc { get; }

        /// <summary>The call's <c>units</c>; null when the caller gave none (use <see cref="Points"/> / <see cref="Length"/>, which ask for it).</summary>
        public LengthUnit? Unit { get; }

        /// <summary>What the handler chose or could not do (default type used, segments not joined); returned as <c>notes</c>.</summary>
        public List<string> Notes { get; } = new List<string>();

        /// <summary>
        /// Set by a handler whose element cannot be made inside the transaction of the call (a stair): the dispatcher runs it after that
        /// transaction and lists the ids it returns. The handler itself checks the properties and returns no element.
        /// </summary>
        public Func<ModelEdit.FailureCollector, List<ElementId>>? Later { get; set; }

        /// <summary>
        /// Set by a handler whose element Revit can lose without an error: what is wrong with it, or null. The dispatcher asks before the
        /// commit, when all items are made, because a later item can undo an earlier one.
        /// </summary>
        public Func<string?>? Check { get; set; }

        /// <summary>Set by a handler that takes no plain length in <c>set</c> from a call without <c>units</c>.</summary>
        public bool SetNeedsUnits { get; set; }

        /// <summary>The elements that an earlier item of the call made, by its index; set by the dispatcher.</summary>
        public Func<long, IEnumerable<long>>? MadeBy { get; set; }

        /// <summary>What was cut off the runs that this call broke; shared by its items.</summary>
        public MepPieces Pieces { get; set; } = new MepPieces();

        /// <summary>Elements that the item did not make but joined: their open ends are in the report too.</summary>
        public List<ElementId> Around { get; } = new List<ElementId>();

        /// <summary>The properties with a value that nothing has read: misspelled, or without a meaning for this kind.</summary>
        public IEnumerable<string> Unread => _args.Raw.Keys.Where(k => _args.Raw[k] != null && !_read.Contains(k));

        public bool Has(string name) => Args(name).Has(name);

        public string? Str(string name) => Args(name).Str(name);

        public string ReqStr(string name) => Args(name).ReqStr(name);

        /// <summary>The raw value (id or name) for the <see cref="Find"/> helpers.</summary>
        public object? Key(string name) => Args(name).Raw[name];

        public object ReqKey(string name) => Key(name) ?? throw ToolArgs.Invalid("Missing '" + name + "'.");

        /// <summary>The ids in a property; for <c>element</c> also what the items in <c>element_items</c> made.</summary>
        public List<long> IdList(string name)
        {
            var ids = Args(name).IdList(name);
            return name != "element" || !Has("element_items") ? ids : ids.Concat(IdList("element_items").SelectMany(i => MadeBy!(i))).Distinct().ToList();
        }

        public bool Flag(string name) => Args(name).Bool(name, false);

        public double? Number(string name)
        {
            try
            {
                return WireValues.AsDouble(Key(name));
            }
            catch (FormatException)
            {
                throw ToolArgs.Invalid("'" + name + "' must be a number.");
            }
        }

        /// <summary>A length in feet, or null when absent.</summary>
        public double? Length(string name)
        {
            if (!Has(name))
            {
                return null;
            }

            try
            {
                return (Unit ?? throw LengthUnit.Missing("'" + name + "'")).ToFeet(WireValues.AsDouble(_args.Raw[name])!.Value);
            }
            catch (FormatException)
            {
                throw ToolArgs.Invalid("'" + name + "' must be a number.");
            }
        }

        /// <summary>The item's <c>points</c> in feet; <paramref name="defaultZ"/> (feet) for points without z.</summary>
        public List<XYZ> Points(int min, int max = int.MaxValue, double defaultZ = 0)
        {
            var value = Key("points");
            var points = value == null
                ? new List<XYZ>()
                : Tools.Points.List(value, Unit ?? throw LengthUnit.Missing("'points'"), "points", defaultZ);
            if (points.Count < min || points.Count > max)
            {
                throw ToolArgs.Invalid("'points' needs " + (min == max ? min.ToString() : max == int.MaxValue ? "at least " + min : min + " to " + max) + " point(s) [x, y, z]; got " + points.Count + ".");
            }

            return points;
        }

        /// <summary>
        /// Writes the item's <c>set</c> values to <paramref name="elements"/>; only the first call has an effect. The dispatcher calls it
        /// with everything a handler returned. A handler calls it itself when its next step needs the values (a pipe gets its size
        /// before the elbows are made) or when some of its elements must not get them (the elbows).
        /// A plain number for a length is in the <c>units</c> of the call, like its points; without units in the project's display unit, as in model_set_values.
        /// </summary>
        public void ApplySet(IReadOnlyCollection<Element> elements)
        {
            if (_valuesSet || elements.Count == 0 || !(_args.Raw["set"] is WireObject set))
            {
                return;
            }

            _valuesSet = true;
            Doc.Regenerate();
            foreach (var e in elements)
            {
                foreach (var v in set)
                {
                    ParameterWriter.Set(Doc, e, v.Key, v.Value, Unit != null || SetNeedsUnits ? SetToFeet : null);
                }
            }
        }

        /// <summary>Feet from a plain number for a length in <c>set</c>.</summary>
        public double SetToFeet(double value) => (Unit ?? throw LengthUnit.Missing("the lengths in 'set'")).ToFeet(value);

        private ToolArgs Args(string name)
        {
            _read.Add(name);
            return _args;
        }
    }

    /// <summary>
    /// model_create_elements: creates building elements, MEP curves, levels, grids, family instances, drawings, materials and types in
    /// one transaction. Each kind is one handler in one of the Create...Kinds classes. Stairs are checked in their turn but made after all
    /// other items, in a transaction group around the whole call, which is still all or nothing and one undo step.
    /// </summary>
    internal static class CreateTools
    {
        private const string Tool = "model_create_elements";
        private const int MaxItems = 500;
        private const int MaxErrors = 10;

        private static readonly Dictionary<string, Func<CreateItem, IEnumerable<Element>>> Kinds = Merge(
            CreateModelKinds.Handlers, CreateViewKinds.Handlers, CreateSlabKinds.Handlers, CreateRoofStairKinds.Handlers, CreateResourceKinds.Handlers, CreateSolidKinds.Handlers, CreateMepKinds.Handlers);

        public static object? Create(ToolContext ctx)
        {
            var doc = ModelEdit.TargetDocument(ctx, Tool);
            var unit = LengthUnit.Parse(ctx.Args);
            var items = ctx.Args.List("items");
            if (items.Count == 0 || items.Count > MaxItems)
            {
                throw ToolArgs.Invalid("'items' must list 1 to " + MaxItems + " elements to create.");
            }

            var created = new List<Made>();
            void Change() => CreateAll(ctx, doc, unit, items, created);
            WireObject ReadBack() => Result(doc, created, unit);
            return items.Any(IsStair)
                ? ModelEdit.RunGroup(doc, Tool, Change, failures => CreateLater(created, failures), ReadBack)
                : ModelEdit.Run(doc, Tool, Change, ReadBack);
        }

        private static bool IsStair(object? item) =>
            item is WireObject raw && string.Equals(WireValues.AsString(raw["kind"])?.Trim(), CreateRoofStairKinds.Stair, StringComparison.OrdinalIgnoreCase);

        private static void CreateLater(List<Made> created, ModelEdit.FailureCollector failures)
        {
            foreach (var made in created.Where(m => m.Later != null))
            {
                try
                {
                    made.Ids.AddRange(made.Later!(failures));
                }
                catch (Exception ex)
                {
                    var known = ex as BridgeToolException;
                    throw new BridgeToolException(
                        known?.Code ?? GatewayErrorCodes.Conflict,
                        "Nothing was created, the other items were rolled back too: items[" + made.Item + "] (" + made.Kind + "): " + ModelEdit.Reason(ex),
                        known?.Details);
                }
            }
        }

        private static void CreateAll(ToolContext ctx, Document doc, LengthUnit? unit, List<object?> items, List<Made> created)
        {
            var errors = new List<string>();
            var hint = string.Empty;
            var pieces = new MepPieces();
            IEnumerable<long> MadeBy(long index) => created.FirstOrDefault(m => m.Item == index)?.Ids.Select(Ids.Of)
                ?? throw ToolArgs.Invalid("'element_items' has " + index + ": it takes the index of an earlier item of this call that was made (0 is the first).");
            for (var i = 0; i < items.Count; i++)
            {
                var kind = "?";
                try
                {
                    var raw = items[i] as WireObject ?? throw ToolArgs.Invalid("must be an object with 'kind'.");
                    var item = new CreateItem(ctx, doc, raw, unit) { MadeBy = MadeBy, Pieces = pieces };
                    kind = item.ReqStr("kind").ToLowerInvariant();
                    if (!Kinds.TryGetValue(kind, out var handler))
                    {
                        throw ToolArgs.Invalid("Unknown kind '" + kind + "'. Use one of: " + string.Join(", ", Kinds.Keys) + ".");
                    }

                    var values = raw["set"];
                    if (values != null && !(values is WireObject))
                    {
                        throw ToolArgs.Invalid("'set' must be an object {parameter: value}.");
                    }

                    var elements = handler(item).ToList();
                    item.ApplySet(elements);
                    var unread = item.Unread.ToList();
                    if (unread.Count > 0)
                    {
                        item.Notes.Add("ignored, not used for this item: '" + string.Join("', '", unread) + "'.");
                    }

                    item.Notes.AddRange(OwnDialogs.TakeNotes());
                    created.Add(new Made(i, kind, elements.Select(e => e.Id).ToList(), item.Notes, item.Later, item.Check, item.Around));
                }
                catch (Exception ex)
                {
                    var reason = string.Join(" ", new[] { ModelEdit.Reason(ex) }.Concat(OwnDialogs.TakeNotes()));
                    errors.Add("items[" + i + "] (" + kind + "): " + reason); // keep going: one answer names every bad item
                    if ((kind == "family_instance" || kind == "family_type") && ex is BridgeToolException { Code: GatewayErrorCodes.NotFound })
                    {
                        hint = " " + FamilyFacts.SearchHint; // no such type or parameter
                    }

                    if (errors.Count == MaxErrors)
                    {
                        break;
                    }
                }
            }

            if (errors.Count == 0 && created.Any(m => m.Check != null))
            {
                doc.Regenerate();
                errors.AddRange(created.Select(m => (Made: m, Problem: m.Check?.Invoke())).Where(x => x.Problem != null).Take(MaxErrors)
                    .Select(x => "items[" + x.Made.Item + "] (" + x.Made.Kind + "): " + x.Problem));
            }

            if (errors.Count > 0)
            {
                throw new BridgeToolException(
                    GatewayErrorCodes.ValidationFailed,
                    "Nothing was created: " + errors.Count + (errors.Count == MaxErrors ? "+" : string.Empty) + " of " + items.Count + " items failed. " + string.Join(" | ", errors) + hint);
            }
        }

        private static WireObject Result(Document doc, List<Made> created, LengthUnit? unit)
        {
            var list = new List<(Made Made, Element Element)>();
            var notes = new List<string>();
            foreach (var made in created)
            {
                var kept = made.Ids.Select(id => doc.GetElement(id)).Where(e => e != null).ToList();
                list.AddRange(kept.Select(e => (made, e)));
                if (kept.Count < made.Ids.Count)
                {
                    made.Notes.Add("Revit removed " + (made.Ids.Count - kept.Count) + " of its " + made.Ids.Count + " new elements when it finished the call.");
                }

                notes.AddRange(made.Notes.Select(n => "items[" + made.Item + "]: " + n));
            }

            var connections = MepReport.Wire(created.Select(m => (m.Item, MepElements.Report(doc, m.Ids, m.Around))), new MepUnits(unit?.Name));
            if (connections.Count > 0 && unit == null)
            {
                notes.Add("'connections' is in ft: the call has no units.");
            }

            var result = NewElements.Created(
                list,
                x => new WireObject { { "item", x.Made.Item }, { "id", Ids.Of(x.Element.Id) } },
                (x, row) =>
                {
                    var type = doc.GetElement(x.Element.GetTypeId()) as ElementType;
                    row["category"] = x.Element.Category?.Name ?? x.Made.Kind;
                    row["name"] = Describe.SafeName(x.Element);
                    row["type"] = type == null ? null : Find.TypeName(type);
                },
                notes);
            if (connections.Count > 0)
            {
                result[MepReport.Name] = connections;
            }

            return result;
        }

        private static Dictionary<string, Func<CreateItem, IEnumerable<Element>>> Merge(params IReadOnlyDictionary<string, Func<CreateItem, IEnumerable<Element>>>[] sets)
        {
            var all = new Dictionary<string, Func<CreateItem, IEnumerable<Element>>>(StringComparer.OrdinalIgnoreCase);
            foreach (var pair in sets.SelectMany(s => s))
            {
                all.Add(pair.Key, pair.Value);
            }

            return all;
        }

        private sealed class Made
        {
            public Made(int item, string kind, List<ElementId> ids, List<string> notes, Func<ModelEdit.FailureCollector, List<ElementId>>? later, Func<string?>? check, List<ElementId> around)
            {
                Item = item;
                Kind = kind;
                Ids = ids;
                Notes = notes;
                Later = later;
                Check = check;
                Around = around;
            }

            public int Item { get; }

            public string Kind { get; }

            public List<ElementId> Ids { get; }

            public List<string> Notes { get; }

            public Func<ModelEdit.FailureCollector, List<ElementId>>? Later { get; }

            public Func<string?>? Check { get; }

            public List<ElementId> Around { get; }
        }
    }
}
