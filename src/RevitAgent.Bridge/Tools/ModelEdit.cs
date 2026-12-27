namespace RevitAgent.Bridge.Tools
{
    using System;
    using System.Collections.Generic;
    using System.Globalization;
    using System.Linq;
    using Autodesk.Revit.DB;
    using RevitAgent.Bridge.Runtime;
    using RevitAgent.Contracts.Bridge;
    using RevitAgent.Contracts.Bridge.Wire;
    using RevitAgent.Contracts.Protocol;

    /// <summary>
    /// What every model-changing tool shares: the target document, one transaction per call that is rolled back on any error,
    /// and failure handling without dialogs (warnings are dismissed and reported, an error rolls the call back).
    /// </summary>
    internal static class ModelEdit
    {
        private const int MaxFailures = 20;
        private const int MaxErrorIds = 100; // enough for the caller to leave these elements out of the next call
        private const int MaxWarningIds = 20;

        /// <summary>The document to change: the gateway pins <c>document</c> to the verified sandbox file, so a path never falls back to a title.</summary>
        public static Document TargetDocument(ToolContext ctx, string tool)
        {
            var doc = ctx.Document();
            if (doc.IsReadOnly)
            {
                throw new BridgeToolException(GatewayErrorCodes.TargetNotReady, "'" + doc.Title + "' is read-only now (opened read-only, or an edit mode such as a sketch is active); " + tool + " cannot change it.");
            }

            if (doc.IsModifiable)
            {
                throw new BridgeToolException(GatewayErrorCodes.TargetNotReady, "Another command is changing '" + doc.Title + "'; finish or cancel it (Esc), then call " + tool + " again.");
            }

            return doc;
        }

        /// <summary>
        /// Refuses a document that is known to be no sandbox copy. The gateway has checked it before the call; in a Revit that it launched the
        /// sandbox is known here too, so a tool that comes here without that check changes no original. Before every transaction.
        /// </summary>
        public static void NeedsCopy(Document doc, string tool)
        {
            if (TemporaryView.Refusal(doc) is { } refusal)
            {
                throw new BridgeToolException(GatewayErrorCodes.SandboxViolation, SandboxSaveGuard.ChangeError(tool, doc.Title, refusal));
            }
        }

        /// <summary>
        /// Runs <paramref name="change"/> in one transaction, then <paramref name="readBack"/> after the commit (so results show what
        /// Revit really stored). Any exception, or an error Revit raises while committing, rolls everything back; one of
        /// <paramref name="readBack"/> comes too late for that and becomes a note (<see cref="AfterCommit"/>).
        /// Warnings of the commit are added to the result as <c>warnings</c>.
        /// </summary>
        public static WireObject Run(Document doc, string tool, Action change, Func<WireObject> readBack)
        {
            var failures = new FailureCollector();
            InTransaction(doc, tool, change, failures);
            return WithWarnings(AfterCommit.Read(readBack), failures);
        }

        /// <summary>
        /// Like <see cref="Run"/>, for a call that also has steps which cannot run inside its transaction (stairs need an edit mode of
        /// their own): <paramref name="then"/> runs after the commit of <paramref name="change"/>. Any exception rolls back both; on
        /// success they are one step in Revit's undo list.
        /// </summary>
        public static WireObject RunGroup(Document doc, string tool, Action change, Action<FailureCollector> then, Func<WireObject> readBack)
        {
            var failures = new FailureCollector();
            NeedsCopy(doc, tool);
            using (var group = new TransactionGroup(doc, "RevitAgent: " + tool))
            {
                group.Start();
                try
                {
                    InTransaction(doc, tool, change, failures);
                    then(failures);
                }
                catch (Exception)
                {
                    End(doc, group.RollBack);
                    throw;
                }

                if (End(doc, group.Assimilate) != TransactionStatus.Committed)
                {
                    throw new BridgeToolException(GatewayErrorCodes.Conflict, "Revit did not finish the change and rolled it back; nothing was changed.");
                }
            }

            return WithWarnings(AfterCommit.Read(readBack), failures);
        }

        /// <summary>
        /// One transaction with the failure handling of <see cref="Run"/>; what Revit reports is added to <paramref name="failures"/>.
        /// The harmless dialogs that Revit raises in it are answered (<see cref="OwnDialogs"/>).
        /// </summary>
        public static void InTransaction(Document doc, string tool, Action change, FailureCollector failures)
        {
            NeedsCopy(doc, tool);
            using (new OwnDialogs())
            using (NetworkCalculation.Writing())
            {
                Transact(doc, tool, change, failures);
                failures.Notes.AddRange(OwnDialogs.TakeNotes());
            }
        }

        /// <summary>
        /// The one place where a transaction or a group of the Bridge ends, committed or rolled back. Whatever has to happen before or after that goes
        /// here: Revit calculates changed networks afterwards, also those that a rollback puts back.
        /// </summary>
        /// <param name="end">Commit, RollBack or Assimilate.</param>
        /// <param name="onlyViews">Nothing but views and schedules was touched.</param>
        public static TransactionStatus End(Document doc, Func<TransactionStatus> end, bool onlyViews = false)
        {
            try
            {
                return end();
            }
            finally
            {
                NetworkCalculation.Edited(doc, onlyViews);
            }
        }

        private static void Transact(Document doc, string tool, Action change, FailureCollector failures)
        {
            using (var t = new Transaction(doc, "RevitAgent: " + tool))
            {
                t.Start(); // resets the failure handling options, so they are set after it
                var options = t.GetFailureHandlingOptions();
                options.SetFailuresPreprocessor(failures);
                options.SetClearAfterRollback(true);
                t.SetFailureHandlingOptions(options);
                try
                {
                    change();
                }
                catch (Exception)
                {
                    if (t.GetStatus() == TransactionStatus.Started)
                    {
                        End(doc, t.RollBack);
                    }

                    throw;
                }

                if (End(doc, t.Commit) != TransactionStatus.Committed)
                {
                    throw new BridgeToolException(
                        GatewayErrorCodes.Conflict,
                        "Revit refused the change and rolled it back; nothing was changed. " + failures.ErrorText(),
                        new WireObject { { "errors", failures.Errors }, { "warnings", failures.Warnings } });
                }
            }
        }

        /// <summary>
        /// A started sub-transaction for a step that may be rolled back. It regenerates first: an element of the same call that Revit has not
        /// computed yet would get its place and shape inside the sub-transaction, lose both with the rollback and never get them again.
        /// </summary>
        public static SubTransaction Attempt(Document doc)
        {
            doc.Regenerate();
            var attempt = new SubTransaction(doc);
            attempt.Start();
            return attempt;
        }

        /// <summary>
        /// Runs a whole call and adds <paramref name="note"/>, when there is one by then, to its <c>notes</c> or to the message of its error:
        /// what the caller has to know to understand either.
        /// </summary>
        public static WireObject WithNote(ToolContext ctx, string tool, Func<string?> note, Func<WireObject> run)
        {
            try
            {
                var result = run();
                AddNotes(result, note() is { } text ? new[] { text } : new string[0]);
                return result;
            }
            catch (Exception ex) when (note() != null)
            {
                if (!(ex is BridgeToolException))
                {
                    ctx.Runtime.Log?.Error(tool, ex); // the answer has no stack trace
                }

                var known = RevitErrors.Map(tool, ex, ctx.Runtime.LogFile);
                throw new BridgeToolException(known.Code, known.Message + " " + note(), known.Details);
            }
        }

        internal static void AddNotes(WireObject result, IReadOnlyCollection<string> notes)
        {
            if (notes.Count > 0)
            {
                var before = result["notes"] as System.Collections.IEnumerable ?? new List<object?>();
                result["notes"] = before.Cast<object?>().Concat(notes).ToList();
            }
        }

        private static WireObject WithWarnings(WireObject result, FailureCollector failures)
        {
            if (failures.Warnings.Count > 0)
            {
                result["warnings"] = failures.Warnings;
            }

            AddNotes(result, failures.Notes.Distinct().ToList());
            return result;
        }

        /// <summary>The reason of <paramref name="ex"/> as one line for an item-level error message.</summary>
        public static string Reason(Exception ex) => (ex.Message ?? ex.GetType().Name).Replace("\r", string.Empty).Replace("\n", " ").Trim();

        /// <summary>Collects what Revit reports while a transaction or an edit scope commits, so no failure dialog is shown.</summary>
        internal sealed class FailureCollector : IFailuresPreprocessor
        {
            // Text -> elements: Revit raises one text for many elements, and calls the preprocessor more than once per transaction.
            private readonly Dictionary<string, List<long>> _warnings = new Dictionary<string, List<long>>(StringComparer.Ordinal);
            private readonly Dictionary<string, List<long>> _errors = new Dictionary<string, List<long>>(StringComparer.Ordinal);

            public List<object?> Warnings => Wire(_warnings, MaxWarningIds);

            public List<object?> Errors => Wire(_errors, MaxErrorIds);

            /// <summary>The dialogs of Revit that were answered; returned as <c>notes</c>.</summary>
            public List<string> Notes { get; } = new List<string>();

            /// <summary>Takes over the warnings and notes of a step that had a collector of its own, because it could have been undone.</summary>
            public void Add(FailureCollector step)
            {
                foreach (var warning in step._warnings)
                {
                    _warnings[warning.Key] = _warnings.TryGetValue(warning.Key, out var ids) ? ids.Union(warning.Value).ToList() : warning.Value;
                }

                Notes.AddRange(step.Notes);
            }

            public string ErrorText() => _errors.Count == 0
                ? "Revit gave no reason."
                : string.Join(" | ", _errors.Take(5).Select(e => e.Key + (e.Value.Count == 0
                    ? string.Empty
                    : " (elements " + string.Join(", ", e.Value.Take(MaxErrorIds)) + (e.Value.Count > MaxErrorIds ? ", ... " + e.Value.Count + " in all" : string.Empty) + ")")));

            public FailureProcessingResult PreprocessFailures(FailuresAccessor accessor)
            {
                var error = false;
                foreach (var f in accessor.GetFailureMessages())
                {
                    if (f.GetSeverity() == FailureSeverity.Warning)
                    {
                        Add(_warnings, f);
                        accessor.DeleteWarning(f);
                    }
                    else if (f.GetSeverity() != FailureSeverity.None)
                    {
                        error = true;
                        Add(_errors, f);
                    }
                }

                if (error)
                {
                    ClearSilently(accessor);
                }

                return error ? FailureProcessingResult.ProceedWithRollBack : FailureProcessingResult.Continue;
            }

            /// <summary>Keeps the errors of an edit scope out of Revit's dialog: unlike a transaction, a scope takes no failure handling options.</summary>
            private static void ClearSilently(FailuresAccessor accessor)
            {
                var options = accessor.GetFailureHandlingOptions();
                if (!options.GetClearAfterRollback())
                {
                    options.SetClearAfterRollback(true);
                    accessor.SetFailureHandlingOptions(options);
                }
            }

            private static void Add(Dictionary<string, List<long>> failures, FailureMessageAccessor f)
            {
                var description = (f.GetDescriptionText() ?? string.Empty).Trim();
                if (!failures.TryGetValue(description, out var ids))
                {
                    failures[description] = ids = new List<long>();
                }

                ids.AddRange(f.GetFailingElementIds().Concat(f.GetAdditionalElementIds()).Select(Ids.Of).Distinct().Except(ids).ToList());
            }

            private static List<object?> Wire(Dictionary<string, List<long>> failures, int maxIds) => failures.Take(MaxFailures).Select(f =>
            {
                var o = new WireObject { { "description", f.Key }, { "element_ids", f.Value.Take(maxIds).Select(i => (object?)i).ToList() } };
                if (f.Value.Count > maxIds)
                {
                    o["element_count"] = f.Value.Count;
                }

                return (object?)o;
            }).ToList();
        }
    }

    /// <summary>
    /// The unit of every coordinate and length in one call (argument <c>units</c>). There is no default: a silent guess would put
    /// geometry at 1/304.8 of its place. Angles are always degrees; parameter values follow the project's display units instead.
    /// </summary>
    internal sealed class LengthUnit
    {
        public const string Argument = "units";

        /// <summary>Revit's internal unit: for results when the call named no unit.</summary>
        public static readonly LengthUnit Feet = new LengthUnit("ft", 1);

        public static readonly LengthUnit Millimeters = new LengthUnit("mm", 1 / 304.8);

        private readonly double _feet;

        private LengthUnit(string name, double feet)
        {
            Name = name;
            _feet = feet;
        }

        public string Name { get; }

        /// <summary>The <c>units</c> argument, or null when it is absent.</summary>
        public static LengthUnit? Parse(ToolArgs args)
        {
            var name = args.Str(Argument);
            if (name == null)
            {
                return null;
            }

            return EditVocabulary.FeetPer(name) is { } feet
                ? new LengthUnit(name.ToLowerInvariant(), feet)
                : throw ToolArgs.Invalid("Unknown units '" + name + "'. Use one of: " + string.Join(", ", EditVocabulary.LengthUnits) + ".");
        }

        public static BridgeToolException Missing(string what) => ToolArgs.Invalid(
            "Pass 'units' (mm, cm, m, in or ft) with " + what + ". Coordinates read with model_get_element are in ft.");

        public double ToFeet(double value) => value * _feet;

        public double FromFeet(double feet) => Describe.Round(feet / _feet);
    }

    /// <summary>Points in tool arguments and results: [x, y], [x, y, z] or {x, y, z}, model coordinates from the internal origin.</summary>
    internal static class Points
    {
        /// <summary>One point in feet; <paramref name="defaultZ"/> (feet) is used when the point has no z.</summary>
        public static XYZ Parse(object? value, LengthUnit unit, string what, double defaultZ = 0)
        {
            object? x, y, z;
            if (value is WireObject o)
            {
                x = o["x"];
                y = o["y"];
                z = o["z"];
            }
            else if (value is List<object?> list && (list.Count == 2 || list.Count == 3))
            {
                x = list[0];
                y = list[1];
                z = list.Count == 3 ? list[2] : null;
            }
            else
            {
                throw Bad(what);
            }

            try
            {
                return new XYZ(
                    unit.ToFeet(WireValues.AsDouble(x) ?? throw Bad(what)),
                    unit.ToFeet(WireValues.AsDouble(y) ?? throw Bad(what)),
                    z == null ? defaultZ : unit.ToFeet(WireValues.AsDouble(z)!.Value));
            }
            catch (FormatException)
            {
                throw Bad(what);
            }
        }

        /// <summary>A list of points; a single point written without the outer brackets is accepted.</summary>
        public static List<XYZ> List(object? value, LengthUnit unit, string what, double defaultZ = 0)
        {
            if (value == null)
            {
                return new List<XYZ>();
            }

            if (value is List<object?> list && (list.Count == 0 || list[0] is List<object?> || list[0] is WireObject))
            {
                return list.Select((p, i) => Parse(p, unit, what + "[" + i + "]", defaultZ)).ToList();
            }

            return new List<XYZ> { Parse(value, unit, what, defaultZ) };
        }

        /// <summary>[x, y, z] in <paramref name="unit"/> for results.</summary>
        public static List<object?> Wire(XYZ p, LengthUnit unit) => new List<object?> { unit.FromFeet(p.X), unit.FromFeet(p.Y), unit.FromFeet(p.Z) };

        private static BridgeToolException Bad(string what) => ToolArgs.Invalid("'" + what + "' must be a point [x, y, z] of numbers (z may be left out).");
    }

    /// <summary>
    /// Finds levels, views, sheets and types by id or by the name Revit shows. A wrong name is answered with the valid names, so an
    /// agent can correct itself in one step. A JSON number is tried as an id first, a string as a name first.
    /// </summary>
    internal static class Find
    {
        private const int MaxNames = 30;

        public static Element ById(Document doc, long id, string what) =>
            doc.GetElement(Ids.Make(id)) ?? throw new BridgeToolException(GatewayErrorCodes.NotFound, "No element with id " + id + " (" + what + ") in '" + doc.Title + "'.");

        public static Level Level(Document doc, object? key) =>
            One(new FilteredElementCollector(doc).OfClass(typeof(Level)).Cast<Level>().OrderBy(l => l.ProjectElevation), key, "level", l => l.Name);

        /// <summary>A view by id, exact name or sheet number (view templates only with <paramref name="templates"/>).</summary>
        public static View View(Document doc, object? key, bool templates = false) =>
            One(
                new FilteredElementCollector(doc).OfClass(typeof(View)).Cast<View>().Where(v => v.IsTemplate == templates),
                key,
                templates ? "view template" : "view",
                v => v.Name,
                v => (v as ViewSheet)?.SheetNumber,
                v => ModelTools.KindOf(v.ViewType) + " '" + v.Name + "'");

        /// <summary>
        /// The views somebody means by a text: those with this name, else the sheet with this number or with "number - name", as the Project
        /// Browser shows it.
        /// </summary>
        public static List<View> ViewsNamed(Document doc, string name)
        {
            bool Is(string text) => string.Equals(text, name, StringComparison.OrdinalIgnoreCase);
            var views = new FilteredElementCollector(doc).OfClass(typeof(View)).Cast<View>().Where(v => !v.IsTemplate).ToList();
            var named = views.Where(v => Is(v.Name)).ToList();
            return named.Count > 0 ? named : views.Where(v => v is ViewSheet s && (Is(s.SheetNumber) || Is(s.SheetNumber + " - " + s.Name))).ToList();
        }

        /// <summary>How to find a view, for the messages about a wrong name or id.</summary>
        public const string ViewHint = "Find views with model_query_elements(class: \"View3D\", \"ViewPlan\", \"ViewSection\", \"ViewSheet\" or \"ViewSchedule\", fields: [\"Name\"]).";

        /// <summary>A sheet by id, sheet number or exact sheet name.</summary>
        public static ViewSheet Sheet(Document doc, object? key) =>
            One(
                new FilteredElementCollector(doc).OfClass(typeof(ViewSheet)).Cast<ViewSheet>().Where(s => !s.IsTemplate),
                key,
                "sheet",
                s => s.SheetNumber,
                s => s.Name,
                s => s.SheetNumber + " - " + s.Name);

        /// <summary>
        /// An element type by id, "Family: Type" or type name, among the types of <paramref name="category"/> and/or
        /// <paramref name="typeClass"/> (e.g. typeof(WallType)).
        /// </summary>
        public static ElementType Type(Document doc, object? key, string what, BuiltInCategory? category = null, Type? typeClass = null) =>
            OneType(Types(doc, category, typeClass), key, what);

        /// <summary>One of <paramref name="types"/> by id, "Family: Type" or type name; a family with a single type also by the family name alone.</summary>
        public static ElementType OneType(IEnumerable<ElementType> types, object? key, string what)
        {
            var all = types.ToList();
            var text = WireValues.AsString(key);
            var family = all.Where(t => Same(t.FamilyName, text)).ToList();
            return family.Count == 1 && !all.Any(t => Same(t.Name, text)) ? family[0] : One(all, key, what, TypeName, t => t.Name, TypeName);
        }

        public static IEnumerable<ElementType> Types(Document doc, BuiltInCategory? category = null, Type? typeClass = null)
        {
            var c = new FilteredElementCollector(doc).WhereElementIsElementType();
            if (category.HasValue)
            {
                c = c.OfCategory(category.Value);
            }

            if (typeClass != null)
            {
                c = c.OfClass(typeClass);
            }

            return c.OfType<ElementType>();
        }

        /// <summary>"Family: Type" as Revit's type selector groups it.</summary>
        public static string TypeName(ElementType t) => string.IsNullOrEmpty(t.FamilyName) ? t.Name : t.FamilyName + ": " + t.Name;

        /// <summary>
        /// The one element of <paramref name="candidates"/> whose id, <paramref name="name"/> or <paramref name="otherName"/> equals
        /// <paramref name="key"/> (case-insensitive). NOT_FOUND lists valid names, CONFLICT lists the ids that share the name.
        /// </summary>
        public static T One<T>(IEnumerable<T> candidates, object? key, string what, Func<T, string?> name, Func<T, string?>? otherName = null, Func<T, string?>? label = null)
            where T : Element
        {
            var all = candidates.ToList();
            var text = WireValues.AsString(key)?.Trim();
            if (string.IsNullOrEmpty(text))
            {
                throw ToolArgs.Invalid("Missing " + what + " (id or name).");
            }

            var isId = long.TryParse(text, NumberStyles.AllowLeadingSign, CultureInfo.InvariantCulture, out var id);
            T? ById() => isId ? all.FirstOrDefault(e => Ids.Of(e.Id) == id) : null;
            if (!(key is string) && ById() is { } byNumber)
            {
                return byNumber;
            }

            var matches = all.Where(e => Same(name(e), text)).ToList();
            if (matches.Count == 0 && otherName != null)
            {
                matches = all.Where(e => Same(otherName(e), text)).ToList();
            }

            if (matches.Count == 1)
            {
                return matches[0];
            }

            if (matches.Count == 0 && ById() is { } byText)
            {
                return byText;
            }

            var show = label ?? name;
            if (matches.Count > 1)
            {
                throw new BridgeToolException(
                    GatewayErrorCodes.Conflict,
                    matches.Count + " " + what + "s match '" + text + "'; pass the id: " + string.Join(", ", matches.Take(MaxNames).Select(e => Ids.Of(e.Id) + " (" + show(e) + ")")) + ".");
            }

            throw NoMatch(what, text!, all.Select(show), typeof(ElementType).IsAssignableFrom(typeof(T)));
        }

        /// <summary>NOT_FOUND with the valid names; names that contain a word of <paramref name="key"/> come first.</summary>
        /// <param name="ofTypes">Also says which type may be meant: who does not see it makes a new one, with values he has to invent.</param>
        public static BridgeToolException NoMatch(string what, string key, IEnumerable<string?> names, bool ofTypes = false)
        {
            var words = key.Split(new[] { ' ', ':', '-', '_', ',', '\'' }, StringSplitOptions.RemoveEmptyEntries).Where(w => w.Length > 1).ToArray();
            var all = names.Where(n => !string.IsNullOrEmpty(n)).Select(n => n!).Distinct(StringComparer.OrdinalIgnoreCase)
                .OrderByDescending(n => words.Count(w => n.IndexOf(w, StringComparison.OrdinalIgnoreCase) >= 0)).ToList();
            var shown = all.Take(MaxNames).ToList();
            var near = ofTypes ? NearestNames.Of(key, all) : new List<string>();
            return new BridgeToolException(
                GatewayErrorCodes.NotFound,
                "No " + what + " '" + key + "'. " + (near.Count == 0 ? string.Empty
                    : "Nearest by its words: '" + string.Join("', '", near) + "'. If " + (near.Count == 1 ? "it" : "one of them") + " is meant, use it and make no new type. ") + (all.Count == 0
                    ? "The model has none."
                    : "Valid: " + string.Join("; ", shown) + (all.Count > shown.Count ? " (+" + (all.Count - shown.Count) + " more)" : string.Empty) + "."));
        }

        private static bool Same(string? a, string? b) => string.Equals(a?.Trim(), b?.Trim(), StringComparison.OrdinalIgnoreCase);
    }
}