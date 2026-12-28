namespace RevitAgent.Bridge.Tools
{
    using System;
    using System.Collections.Generic;
    using System.Linq;
    using Autodesk.Revit.DB;
    using RevitAgent.Contracts.Bridge;
    using RevitAgent.Contracts.Bridge.AlongRuns;
    using RevitAgent.Contracts.Bridge.Checks;
    using RevitAgent.Contracts.Bridge.Mep;
    using RevitAgent.Contracts.Bridge.ShopDrawing;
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

        /// <summary>What the item gave and nothing used: the read-back counts it as a difference.</summary>
        public List<LeftOut> LeftOut { get; } = new List<LeftOut>();

        /// <summary>The properties that no handler read; the read-back asks whether they are true of the new elements (<see cref="ExtraReader"/>).</summary>
        public List<string> Extras { get; set; } = new List<string>();

        /// <summary>To call when a property that was read turns out to be of no use for this element.</summary>
        public void Leave(string name, string why)
        {
            Notes.Add(name + " not used: " + why);
            LeftOut.Add(new LeftOut(name, Key(name), why));
        }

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

        /// <summary>What the handler understood, for the comparison at the end of the call.</summary>
        public AskedPlace Place { get; } = new AskedPlace();

        /// <summary>The values of <c>set</c> as they were written, with the element each went to.</summary>
        public List<(ElementId Id, AskedValue Value)> Values { get; } = new List<(ElementId Id, AskedValue Value)>();

        /// <summary>The faces read for this item; a check and a call that creates give one for all their items.</summary>
        public HostFaces Faces { get; set; } = new HostFaces();

        /// <summary>The numbers of the whole call that came without a unit.</summary>
        public BareNumbers? Bare { get; set; }

        /// <summary>Set for a new door or window in a wall: its opening side.</summary>
        public DoorLeaf? Door { get; set; }

        /// <summary>Where the caller says the sizes come from; stored on the new elements.</summary>
        public string? Source => SourceStore.Asked(Key("source"));

        /// <summary>What a handler that finds its places itself did at each of them; returned as <c>rows</c>.</summary>
        public List<object?> Rows { get; } = new List<object?>();

        /// <summary>Set by a handler that takes no plain length in <c>set</c> from a call without <c>units</c>.</summary>
        public bool SetNeedsUnits { get; set; }

        /// <summary>The elements that an earlier item of the call made, by its index; set by the dispatcher.</summary>
        public Func<long, IEnumerable<long>>? MadeBy { get; set; }

        /// <summary>Asked for a wall without "flip": where the outside is, seen along its points.</summary>
        public Func<OuterSide>? Outside { get; set; }

        /// <summary>What was cut off the runs that this call broke; shared by its items.</summary>
        public MepPieces Pieces { get; set; } = new MepPieces();

        /// <summary>Elements that the item did not make but joined: their open ends are in the report too.</summary>
        public List<ElementId> Around { get; } = new List<ElementId>();

        /// <summary>Pairs of elements that the item connected without a fitting.</summary>
        public List<(ElementId A, ElementId B)> Direct { get; } = new List<(ElementId A, ElementId B)>();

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
            Func<double, double>? toFeet = Unit != null || SetNeedsUnits ? SetToFeet : null;
            foreach (var e in elements)
            {
                foreach (var v in set)
                {
                    var stored = ParameterWriter.Set(Doc, e, v.Key, v.Value, toFeet, Unit == null ? Bare : null);
                    if (AskedValue.Of(stored, e, v.Key, v.Value) is { } asked)
                    {
                        Values.Add((e.Id, asked));
                    }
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
    /// one transaction. Each kind is one handler in one of the Create...Kinds classes. Stairs and round holes in walls are checked in their
    /// turn but made after all other items, in a transaction group around the whole call, which is still all or nothing and one undo step. In
    /// such a group new walls and separation lines are committed before the rooms that follow them (<see cref="RoomSteps"/>).
    /// </summary>
    internal static class CreateTools
    {
        private const string Tool = "model_create_elements";
        private const int MaxItems = 500;
        private const int MaxErrors = 10;
        private const string NativeError = " This is a native error inside Revit; the items after it were not tried. Leave this item out or change its lengths, and restart Revit before you go on: it can be unstable now.";

        private static readonly Dictionary<string, Func<CreateItem, IEnumerable<Element>>> Kinds = Merge(
            CreateModelKinds.Handlers, CreateViewKinds.Handlers, CreateSlabKinds.Handlers, CreateRoofStairKinds.Handlers, CreateResourceKinds.Handlers, CreateSolidKinds.Handlers, CreateMepKinds.Handlers,
            CreateSleeveKind.Handlers, CreateHangerKind.Handlers, CreateOpeningKind.Handlers, CreateDimensionKind.Handlers, CreateRoomKind.Handlers, CreateRoomLineKind.Handlers, CreateRailingKind.Handlers, CreateScheduleKind.Handlers, CreateCircuitKind.Handlers,
            CreateDistributionKind.Handlers);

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
            var neighbours = Neighbours.OfItems(doc, items, unit);
            var bare = new BareNumbers(takesUnits: true);
            var faces = new HostFaces();
            var (starts, pieces, sides) = (RoomSteps.Starts(items.Select(KindOf).ToList()), new MepPieces(MepFlowReader.Before(ctx, doc, items)), WallSides.OfCall(ctx, doc, unit, items));
            void Step(int n)
            {
                faces.Forget(); // each step is a transaction of its own
                CreateAll(ctx, doc, unit, items, starts[n], n + 1 < starts.Count ? starts[n + 1] : items.Count, created, bare, pieces, sides, faces);
            }

            void Then(ModelEdit.FailureCollector failures)
            {
                for (var n = 1; n < starts.Count; n++)
                {
                    var step = n;
                    ModelEdit.InTransaction(doc, Tool, () => Step(step), failures);
                }

                CreateLater(created, failures);
                WallJoins.Try(doc, created, failures);
                JoinOrders.Apply(doc, created, failures);
            }

            WireObject ReadBack() => AfterCommit.Read(
                () => Result(doc, created, neighbours, unit),
                () => NewElements.Created(
                    created.SelectMany(m => m.Ids.Select(id => (m.Item, Id: Ids.Of(id)))).ToList(), x => new WireObject { { "item", x.Item }, { "id", x.Id } }, (_, __) => { }, new string[0]),
                ex => ctx.Runtime.Log?.Error(Tool + ", reading back", ex));
            var result = ModelEdit.WithNote(ctx, Tool, () => bare.Note, () => starts.Count > 1 || items.Any(i => NeedsGroup(i, unit))
                ? ModelEdit.RunGroup(doc, Tool, () => Step(0), Then, ReadBack)
                : ModelEdit.Run(doc, Tool, () => Step(0), ReadBack));
            ReadBackReport.NameItems(result, id => created.FirstOrDefault(m => m.Ids.Contains(Ids.Make(id)))?.Item);
            return result;
        }

        /// <summary>
        /// A stair, an opening (a round one in a wall has a step in an edit mode of its own, and a shaft is measured after the commit), a wall with an
        /// outline, whose joins are tried after the commit, or a wall or beam whose joins are turned round then.
        /// </summary>
        private static bool NeedsGroup(object? item, LengthUnit? unit) =>
            KindOf(item) is CreateRoofStairKinds.Stair or CreateOpeningKind.Opening || (KindOf(item) == "wall" && WallJoins.IsOutline((WireObject)item!, unit)) || (item as WireObject)?[JoinOrders.Option] != null;

        private static string? KindOf(object? item) => item is WireObject raw ? WireValues.AsString(raw["kind"])?.Trim().ToLowerInvariant() : null;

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

        /// <summary>The items from <paramref name="from"/> up to but not including <paramref name="to"/>: all of them, or one of the <see cref="RoomSteps"/>.</summary>
        private static void CreateAll(ToolContext ctx, Document doc, LengthUnit? unit, List<object?> items, int from, int to, List<Made> created, BareNumbers bare, MepPieces pieces, WallSides sides, HostFaces faces)
        {
            var errors = new List<string>();
            var hint = string.Empty;
            IEnumerable<long> MadeBy(long index) => created.FirstOrDefault(m => m.Item == index)?.Ids.Select(Ids.Of)
                ?? throw ToolArgs.Invalid("'element_items' has " + index + ": it takes the index of an earlier item of this call that was made (0 is the first).");
            for (var i = from; i < to; i++)
            {
                var (kind, index) = ("?", i);
                try
                {
                    var raw = items[i] as WireObject ?? throw ToolArgs.Invalid("must be an object with 'kind'.");
                    var item = new CreateItem(ctx, doc, raw, unit) { MadeBy = MadeBy, Pieces = pieces, Bare = bare, Faces = faces, Outside = () => sides.Of(index) };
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

                    var source = item.Source;
                    var elements = handler(item).ToList();
                    item.ApplySet(elements);
                    SourceStore.Write(pieces.Own(elements), source);
                    item.Place.Connected = MepReadBack.Connected(elements);
                    JoinOrders.Read(kind, item, elements);
                    item.Extras = item.Unread.ToList();
                    DefaultNotes.Add(item, kind, elements);
                    item.Notes.AddRange(OwnDialogs.TakeNotes());
                    created.Add(new Made(i, kind, elements.Select(e => e.Id).ToList(), item));
                }
                catch (Exception ex)
                {
                    var reason = string.Join(" ", new[] { ModelEdit.Reason(ex) }.Concat(OwnDialogs.TakeNotes()));
                    errors.Add("items[" + i + "] (" + kind + "): " + reason); // keep going: one answer names every bad item
                    if (!(ex is BridgeToolException))
                    {
                        ctx.Runtime.Log?.Error(Tool + ", items[" + i + "] (" + kind + ")", ex); // the answer has no stack trace
                    }

                    if (ex is System.Runtime.InteropServices.SEHException)
                    {
                        hint = NativeError;
                        break; // Revit's own code broke off: nothing more is made in this state
                    }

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

            if (errors.Count == 0)
            {
                pieces.Finish();
                MepLeftoverSystems.Clear(doc, created);
                errors.AddRange(DoorLeaf.Settle(doc, created.Where(m => m.Item >= from).ToList()).Take(MaxErrors));
            }

            if (errors.Count == 0 && created.Any(m => m.Check != null))
            {
                doc.Regenerate();
                errors.AddRange(created.Select(m => (Made: m, Problem: m.Check?.Invoke())).Where(x => x.Problem != null).Take(MaxErrors)
                    .Select(x => "items[" + x.Made.Item + "] (" + x.Made.Kind + "): " + x.Problem));
            }

            if (errors.Count > 0)
            {
                hint += to < items.Count ? " The items from items[" + to + "] on were not tried: rooms come after the walls and lines before them." : string.Empty;
                throw new BridgeToolException(
                    GatewayErrorCodes.ValidationFailed,
                    "Nothing was created: " + errors.Count + (errors.Count == MaxErrors ? "+" : string.Empty) + " of " + items.Count + " items failed. " + string.Join(" | ", ItemErrors.Join(errors)) + hint);
            }
        }

        private static WireObject Result(Document doc, List<Made> created, Neighbours neighbours, LengthUnit? unit)
        {
            var checks = ReadBack.Created(doc, created);
            var list = new List<(Made Made, Element Element)>();
            var notes = new List<(int Item, string Note)>();
            foreach (var made in created)
            {
                var kept = made.Ids.Select(id => doc.GetElement(id)).Where(e => e != null).ToList();
                list.AddRange(kept.Select(e => (made, e)));
                if (kept.Count < made.Ids.Count)
                {
                    made.Notes.Add("Revit removed " + (made.Ids.Count - kept.Count) + " of its " + made.Ids.Count + " new elements when it finished the call.");
                }

                notes.AddRange(made.Notes.Select(n => (made.Item, n)));
            }

            var told = WallSides.Notes(doc, created.Select(m => (m.Item, m.Asked, (IReadOnlyList<ElementId>)m.Ids))).Concat(ReadBackReport.Grouped(notes)).ToList();
            told.AddRange(MepLeftoverSystems.Notes(doc, created));
            var connections = Connections(doc, created, unit, told);
            var result = NewElements.WithRows(created.Select(m => (m.Item, m.Asked.Rows)), NewElements.Created(
                list,
                x => new WireObject { { "item", x.Made.Item }, { "id", Ids.Of(x.Element.Id) } },
                (x, row) =>
                {
                    var type = doc.GetElement(x.Element.GetTypeId()) as ElementType;
                    row["category"] = x.Element.Category?.Name ?? x.Made.Kind;
                    row["name"] = Describe.SafeName(x.Element);
                    row["type"] = type == null ? null : Find.TypeName(type);
                    x.Made.Asked.Door?.Describe(row);
                    WallSides.Describe(x.Element, row);
                },
                told));
            if (connections.Count > 0)
            {
                result[MepReport.Name] = connections;
            }

            RevitAgent.Bridge.Tools.ReadBack.Try(result, () =>
            {
                ReadBackReport.Attach(result, checks);
                if (LeftOut.Line(result[ReadBackReport.Line] as string, created.Where(m => m.Ids.All(id => doc.GetElement(id) == null)).Select(m => (m.Item, (IReadOnlyCollection<LeftOut>)m.Asked.LeftOut))) is { } line)
                {
                    result[ReadBackReport.Line] = line;
                }

                if (HangerGaps.Line(result[ReadBackReport.Line] as string, created.Where(m => m.Asked.Place.NotHung != null).Select(m => (m.Item, m.Asked.Place.NotHung!.Value.Open, m.Asked.Place.NotHung.Value.Lines))) is { } hung)
                {
                    result[ReadBackReport.Line] = hung;
                }
            });
            var (taken, unmeasured) = (new List<WireObject>(), new List<string>());
            RevitAgent.Bridge.Tools.ReadBack.Try(result, () => taken = JoinOrders.Taken(doc, created, unit?.Name, unmeasured));
            RevitAgent.Bridge.Tools.ReadBack.Try(result, () => JoinOrders.InTwo(doc, created, unit?.Name, unmeasured));
            RevitAgent.Bridge.Tools.ReadBack.Try(result, () =>
            {
                ModelEdit.AddNotes(result, unmeasured);
                ReadBackReport.AddOthers(result, ReadBackReport.Together(taken, neighbours.Changes(unit?.Name)));
                if (JoinOrder.Line(result[ReadBackReport.Line] as string, taken.Count) is { } line)
                {
                    result[ReadBackReport.Line] = line;
                }
            });
            return result;
        }

        /// <summary>What is connected and what is open now. The call is committed by then, so what cannot be read becomes a note and never an error.</summary>
        private static List<object?> Connections(Document doc, List<Made> created, LengthUnit? unit, List<string> notes)
        {
            try
            {
                var rows = MepReport.Wire(created.Select(m => (m.Item, MepElements.Report(doc, m.Ids, m.Asked.Around, m.Asked.Direct))), new MepUnits(unit?.Name));
                if (rows.Count > 0 && unit == null)
                {
                    notes.Add("'connections' is in ft: the call has no units.");
                }

                return rows;
            }
            catch (Autodesk.Revit.Exceptions.ApplicationException ex)
            {
                notes.Add("The elements are made, but what is connected could not be read: " + ModelEdit.Reason(ex));
                return new List<object?>();
            }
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

        /// <summary>One item with the ids of its elements.</summary>
        internal sealed class Made
        {
            public Made(int item, string kind, List<ElementId> ids, CreateItem asked)
            {
                Item = item;
                Kind = kind;
                Ids = ids;
                Asked = asked;
            }

            public int Item { get; }

            public string Kind { get; }

            public List<ElementId> Ids { get; }

            public CreateItem Asked { get; }

            public List<string> Notes => Asked.Notes;

            public Func<ModelEdit.FailureCollector, List<ElementId>>? Later => Asked.Later;

            public Func<string?>? Check => Asked.Check;
        }
    }
}
