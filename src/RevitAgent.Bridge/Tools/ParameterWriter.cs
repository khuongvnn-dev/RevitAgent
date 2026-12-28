namespace RevitAgent.Bridge.Tools
{
    using System;
    using System.Collections.Generic;
    using System.Globalization;
    using System.Linq;
    using System.Text.RegularExpressions;
    using Autodesk.Revit.DB;
    using RevitAgent.Contracts.Bridge;
    using RevitAgent.Contracts.Bridge.Wire;
    using RevitAgent.Contracts.Protocol;
    using RevitException = Autodesk.Revit.Exceptions.ApplicationException;

    /// <summary>
    /// Writes one value of an element inside the caller's transaction. The key is "Type", "Name", "Pinned", a parameter's display
    /// name or a BuiltInParameter name. The value is what a JSON caller sends: a number in the project's display unit, a text with a
    /// unit, true/false, or the name of a choice, level, material and so on. An instance remembers what it looked up in the model,
    /// so use one for all elements of a call.
    /// </summary>
    internal sealed class ParameterWriter
    {
        private const int MaxNames = 30;
        private const double SameValue = 1e-6; // in internal units; two numbers closer than this are one value

        private static readonly HashSet<BuiltInParameter> TypeParameters = new HashSet<BuiltInParameter>
        {
            BuiltInParameter.ELEM_TYPE_PARAM, BuiltInParameter.SYMBOL_ID_PARAM, BuiltInParameter.ELEM_FAMILY_PARAM, BuiltInParameter.ELEM_FAMILY_AND_TYPE_PARAM,
        };

        /// <summary>All of them show the one scale of a view.</summary>
        private static readonly HashSet<BuiltInParameter> ScaleParameters = new HashSet<BuiltInParameter>
        {
            BuiltInParameter.VIEW_SCALE, BuiltInParameter.VIEW_SCALE_PULLDOWN_METRIC, BuiltInParameter.VIEW_SCALE_PULLDOWN_IMPERIAL, BuiltInParameter.VIEWPORT_SCALE,
        };

        private static readonly HashSet<BuiltInParameter> VisualStyleParameters = new HashSet<BuiltInParameter>
        {
            BuiltInParameter.MODEL_GRAPHICS_STYLE, BuiltInParameter.MODEL_GRAPHICS_STYLE_ANON_DRAFT,
        };

        /// <summary>The numbers Revit uses for the entries of a choice list: small ones, single bits, 4095 and a few negatives.</summary>
        private static readonly int[] ChoiceValues =
            Enumerable.Range(0, 65).Concat(Enumerable.Range(7, 10).Select(bit => 1 << bit)).Concat(new[] { 4095, -1, -2, -3, -4, -5 }).ToArray();

        private readonly Document _doc;
        private readonly Func<double, double>? _toFeet;
        private readonly BareNumbers? _bare;
        private readonly Dictionary<string, List<(int Value, string Text)>> _choices = new Dictionary<string, List<(int Value, string Text)>>();
        private readonly Dictionary<string, List<Element>> _named = new Dictionary<string, List<Element>>(StringComparer.OrdinalIgnoreCase);
        private Dictionary<ElementId, int>? _typeUsers;

        /// <param name="toFeet">For a call with its own unit: makes feet of a plain number for a length, which else is in the project's display unit.</param>
        /// <param name="bare">Gets the numbers without a unit that were read in the project's display unit.</param>
        public ParameterWriter(Document doc, Func<double, double>? toFeet = null, BareNumbers? bare = null) => (_doc, _toFeet, _bare) = (doc, toFeet, bare);

        private enum Kind
        {
            Unknown,
            Pinned,
            Type,
            Name,
            VisualStyle,
            Parameter,
        }

        /// <summary>What the last <see cref="Write"/> stored. Revit does not show it at once: a placed family instance reads its old value until the model is regenerated.</summary>
        public StoredValue? Stored { get; private set; }

        /// <summary>Sets one value and returns what was stored; the error names the key.</summary>
        public static StoredValue? Set(Document doc, Element e, string key, object? value, Func<double, double>? toFeet = null, BareNumbers? bare = null)
        {
            var writer = new ParameterWriter(doc, toFeet, bare);
            try
            {
                try
                {
                    writer.Write(e, key, value);
                }
                catch (BridgeToolException)
                {
                    doc.Regenerate(); // a value set just before can unlock this one: Top Constraint = none, then Unconnected Height
                    writer.Write(e, key, value);
                }

                return writer.Stored;
            }
            catch (BridgeToolException ex)
            {
                throw new BridgeToolException(ex.Code, "'" + key + "': " + ex.Message);
            }
        }

        /// <summary>What <paramref name="values"/> would change on <paramref name="e"/>, one text for each such key; the model stays as it is.</summary>
        public static List<string> Differences(Document doc, Element e, WireObject values, Func<double, double> toFeet)
        {
            object? Value(string key) => Resolve(e, key) is (Kind.Parameter, { } p) ? ParameterReader.RawValue(p) : Read(doc, e, key);
            var different = new List<string>();
            new ParameterWriter(doc).Undone(() =>
            {
                foreach (var v in values)
                {
                    var (before, shown) = (Value(v.Key), Read(doc, e, v.Key));
                    Set(doc, e, v.Key, v.Value, toFeet);
                    if (!(before is double was && Value(v.Key) is double now ? Math.Abs(was - now) < SameValue : Equals(before, Value(v.Key))))
                    {
                        different.Add("'" + v.Key + "' is " + shown + ", not " + Read(doc, e, v.Key));
                    }
                }
            });
            return different;
        }

        /// <summary>The text Revit shows for the key, with the exact number beside a rounded one; null when the element has no such value.</summary>
        /// <param name="written">The parameter that the key was written to: <see cref="StoredValue.Parameter"/>.</param>
        public static string? Read(Document doc, Element e, string key, long? written = null)
        {
            var (kind, p) = Resolve(e, key, written);
            switch (kind)
            {
                case Kind.Pinned:
                    return e.Pinned ? "true" : "false";
                case Kind.Type:
                    return doc.GetElement(e.GetTypeId()) is ElementType type ? Find.TypeName(type) : null;
                case Kind.Name:
                    return Describe.SafeName(e);
                case Kind.VisualStyle:
                    var style = ((View)e).DisplayStyle.ToString();
                    return EditVocabulary.VisualStyles.FirstOrDefault(s => s.Style == style).Word ?? style;
                case Kind.Parameter when ScaleParameters.Contains(BuiltIn(p)) && ScaledView(doc, e) is { } scaled:
                    return "1:" + scaled.Scale; // the parameter shows "Custom" for a scale that is not in Revit's list
                case Kind.Parameter when ParameterReader.NoValue(p!) != null:
                    return null;
                case Kind.Parameter:
                    var shown = ParameterReader.Display(p!);
                    return p!.StorageType == StorageType.Double && p.HasValue ? Exactly(doc, p, shown ?? string.Empty)
                        : string.IsNullOrEmpty(shown) ? WireValues.AsString(ParameterReader.RawValue(p)) : shown;
                default:
                    return null;
            }
        }

        private static string Exactly(Document doc, Parameter p, string shown)
        {
            try
            {
                if (ParameterReader.Spec(p) is { } spec && Quantity.Of(doc, spec) is { MetricSymbol: { } symbol } quantity && quantity.InMetric(p.AsDouble()) is { } value)
                {
                    return ExactNumber.Beside(shown, value, shown.Length > 0 && quantity.Parse(shown) is { } read ? quantity.InMetric(read) : null, symbol).Trim();
                }
            }
            catch (RevitException)
            {
                // the text alone: a change that is made must not end in an error
            }

            return shown.Length > 0 ? shown : WireValues.AsString(p.AsDouble())!;
        }

        /// <summary>The value the element has for the key now, as Revit stores it; null when it has no such value.</summary>
        /// <param name="written">As for <see cref="Read"/>.</param>
        public static StoredValue? Now(Document doc, Element e, string key, long? written = null)
        {
            var (kind, p) = Resolve(e, key, written);
            var shown = Read(doc, e, key, written);
            switch (kind)
            {
                case Kind.Unknown:
                    return null;
                case Kind.Pinned:
                    return StoredValue.YesNo(e.Pinned);
                case Kind.Type:
                    return StoredValue.Element(Ids.OrNull(e.GetTypeId()) as long?, shown);
                case Kind.Parameter when ScaleParameters.Contains(BuiltIn(p)) && ScaledView(doc, e) is { } scaled:
                    return StoredValue.Whole(scaled.Scale, shown);
                case Kind.Parameter when ParameterReader.NoValue(p!) != null:
                    return null;
                case Kind.Parameter when ParameterReader.IsYesNo(p!):
                    return StoredValue.YesNo(p!.AsInteger() != 0);
                case Kind.Parameter when p!.StorageType == StorageType.Integer:
                    return StoredValue.Whole(p.AsInteger(), shown);
                case Kind.Parameter when p!.StorageType == StorageType.Double:
                    return StoredValue.Number(p.AsDouble(), shown);
                case Kind.Parameter when p!.StorageType == StorageType.ElementId:
                    return StoredValue.Element(Ids.OrNull(p.AsElementId()) as long?, shown);
                default:
                    return StoredValue.Text(shown);
            }
        }

        /// <summary>The element in a message: 1234 'Basic Wall: Generic - 200mm'.</summary>
        public static string Tag(Element e) => Ids.Of(e.Id) + " '" + Label(e) + "'";

        /// <summary>
        /// Writes one value and returns the element that has it now: Revit can replace an element that gets another type. The error
        /// gives only the reason, so a caller can group the elements that share it.
        /// </summary>
        public Element Write(Element e, string key, object? value)
        {
            if (value is WireObject || value is List<object?>)
            {
                throw ToolArgs.Invalid("pass one text, number, true/false or null, not an object or array.");
            }

            Stored = null;
            try
            {
                var (kind, p) = Resolve(e, key);
                switch (kind)
                {
                    case Kind.Pinned:
                        var pinned = YesNo(value) ?? throw ToolArgs.Invalid("pass true or false.");
                        e.Pinned = pinned;
                        Stored = StoredValue.YesNo(pinned);
                        return e;
                    case Kind.Type:
                        return ChangeType(e, value);
                    case Kind.Name:
                        Rename(e, value);
                        return e;
                    case Kind.VisualStyle:
                        SetVisualStyle((View)e, value);
                        return e;
                    case Kind.Parameter:
                        QuietParameters.Remember(e, key, p!);
                        var id = Ids.Of(p!.Id);
                        SetParameter(e, p, value);
                        if (Stored != null && id != Ids.Of(ElementId.InvalidElementId))
                        {
                            Stored.Parameter = id;
                        }

                        return e;
                    default:
                        throw Unknown(e, key);
                }
            }
            catch (RevitException ex) when (!(ex is Autodesk.Revit.Exceptions.RegenerationFailedException))
            {
                throw Conflict("Revit refused it: " + ModelEdit.Reason(ex));
            }
        }

        /// <summary>Whether the key gives this element another type.</summary>
        public static bool IsType(Element e, string key) => Resolve(e, key).Kind == Kind.Type;

        /// <summary>What the key means on this element.</summary>
        private static (Kind Kind, Parameter? Parameter) Resolve(Element e, string key, long? written = null)
        {
            if (Same(key, "Pinned"))
            {
                return (Kind.Pinned, null);
            }

            var p = Target(e, key, written);
            var builtIn = BuiltIn(p);
            var isType = e is ElementType;
            if (e is View view && (VisualStyleParameters.Contains(builtIn) || Same(key, "Visual Style")) && view.HasDisplayStyle())
            {
                return (Kind.VisualStyle, p);
            }

            if (!isType && (TypeParameters.Contains(builtIn) || (Same(key, "Type") && (p == null || e.CanHaveTypeAssigned()))))
            {
                return (Kind.Type, null);
            }

            if (isType && builtIn == BuiltInParameter.ALL_MODEL_TYPE_NAME)
            {
                return (Kind.Name, null); // shown read-only, but a type can be renamed
            }

            if (Same(key, "Name"))
            {
                // Element.Name of a room has the number in it, and that of a sheet refuses a name another sheet has.
                p = e.get_Parameter(BuiltInParameter.ROOM_NAME) ?? e.get_Parameter(BuiltInParameter.SHEET_NAME) ?? p;
                if (p == null || p.IsReadOnly)
                {
                    return (Kind.Name, null);
                }
            }

            return (p == null ? Kind.Unknown : Kind.Parameter, p);
        }

        /// <summary>
        /// The parameter that a value for the key is written to: by BuiltInParameter or display name, else by a name that differs in case only.
        /// Several can share a name; which one is meant does not depend on what they hold (<see cref="Namesakes.ToWrite"/>).
        /// </summary>
        internal static Parameter? Lookup(Element e, string key)
        {
            var found = (ParameterReader.BuiltIn(e, key) ?? ParameterReader.BuiltIn(e, key.ToUpperInvariant())) is { } builtIn ? builtIn : ToWrite(ParameterReader.Named(e, key));
            if (found != null && !found.IsReadOnly)
            {
                return found;
            }

            var other = ToWrite(ParameterReader.All(e).Where(p => Same(p.Definition?.Name, key)).ToList());
            return found == null || other is { IsReadOnly: false } ? other : found;
        }

        /// <summary>The parameter with the id <paramref name="written"/>, null when the element does not have it any more; without an id the one of <see cref="Lookup"/>.</summary>
        internal static Parameter? Target(Element e, string key, long? written)
        {
            var name = key.Trim();
            return !(written is { } id) ? Lookup(e, name)
                : id < 0 ? e.get_Parameter((BuiltInParameter)(int)id)
                : ParameterReader.Named(e, name).Concat(ParameterReader.All(e)).FirstOrDefault(p => Ids.Of(p.Id) == id);
        }

        private static Parameter? ToWrite(IReadOnlyList<Parameter> found) =>
            found.Count < 2 ? found.FirstOrDefault() : found[Namesakes.ToWrite(found.Select(p => (Ids.Of(p.Id), !p.IsReadOnly)).ToList())];

        /// <summary>Why the key could not be read now, for a key without a value; see <see cref="ParameterReader.Late"/>.</summary>
        internal static string? Late(Element e, string key, long? written = null) => Resolve(e, key, written) is (Kind.Unknown, _) ? ParameterReader.Late(e, key.Trim()) : null;

        private void SetParameter(Element e, Parameter p, object? value)
        {
            if (e is View owner && (BuiltIn(p) == BuiltInParameter.VIEW_TEMPLATE || BuiltIn(p) == BuiltInParameter.VIEW_TEMPLATE_FOR_SCHEDULE))
            {
                var template = Reference(e, p, value);
                owner.ViewTemplateId = template;
                Stored = Refers(template);
                return;
            }

            var isScale = ScaleParameters.Contains(BuiltIn(p));
            if (isScale && ScaledView(_doc, e) is { } scaled)
            {
                // A viewport only shows the scale of its view, and "Scale Value" is read-only while a listed scale is chosen.
                e = scaled;
                p = ScaleParameters.Select(s => scaled.get_Parameter(s)).Where(s => s != null).OrderBy(s => s.IsReadOnly).FirstOrDefault() ?? p;
            }

            if (LockReason(e, p) is { } reason)
            {
                throw Conflict("read-only: " + reason);
            }

            if (isScale && e is View view)
            {
                var scale = Scale(value);
                view.Scale = scale;
                Stored = StoredValue.Whole(scale, "1:" + scale);
                return;
            }

            bool done;
            switch (p.StorageType)
            {
                case StorageType.String:
                    var text = WireValues.AsString(value) ?? string.Empty;
                    done = p.Set(text);
                    Stored = StoredValue.Text(text);
                    break;
                case StorageType.Integer:
                    var whole = Integer(e, p, value);
                    done = TrySet(p, whole);
                    Stored = ParameterReader.IsYesNo(p) ? StoredValue.YesNo(whole != 0) : StoredValue.Whole(whole);
                    break;
                case StorageType.Double:
                    var number = Number(p, value);
                    done = p.Set(number);
                    Stored = StoredValue.Number(number, WireValues.AsString(value));
                    break;
                default:
                    var id = Reference(e, p, value);
                    done = p.Set(id);
                    Stored = Refers(id);
                    break;
            }

            if (!done)
            {
                throw Conflict("Revit does not accept '" + WireValues.AsString(value) + "' for it. " +
                    (p.StorageType == StorageType.Integer ? ValidIntegers(e, p) : p.StorageType == StorageType.String ? "Another element may use it already." : string.Empty));
            }
        }

        private StoredValue Refers(ElementId id) => StoredValue.Element(Ids.OrNull(id) as long?, _doc.GetElement(id) is { } target ? Label(target) : null);

        /// <summary>Through the view: its parameter is a number without a list of the styles this kind of view and version of Revit has.</summary>
        private void SetVisualStyle(View view, object? value)
        {
            var asked = WireValues.AsString(value)?.Trim();
            var valid = EditVocabulary.VisualStyles.Where(s => Enum.IsDefined(typeof(DisplayStyle), s.Style) && (view.ViewType != ViewType.DraftingView || s.Style is "Wireframe" or "HLR")).ToList();
            var style = EditVocabulary.VisualStyle(asked);
            if (valid.All(s => s.Style != style))
            {
                throw ToolArgs.Invalid("'" + asked + "' is not a value for it. Valid: " + string.Join("; ", valid.Select(s => s.Word)) + ".");
            }

            if (!view.CanModifyDisplayStyle())
            {
                throw Conflict("read-only: " + (_doc.GetElement(view.ViewTemplateId) is View template ? ControlledBy(template) : "Revit does not let this view change it."));
            }

            view.DisplayStyle = (DisplayStyle)Enum.Parse(typeof(DisplayStyle), style!);
            Stored = StoredValue.Text(valid.First(s => s.Style == style).Word);
        }

        /// <summary>Why the parameter cannot change; null when it can.</summary>
        private string? LockReason(Element e, Parameter p)
        {
            var view = e as View;
            if (view != null && _doc.GetElement(view.ViewTemplateId) is View template)
            {
                var ids = ScaleParameters.Contains(BuiltIn(p)) ? ScaleParameters.Select(s => new ElementId(s)).ToList() : new List<ElementId> { p.Id };
                if (template.GetTemplateParameterIds().Any(ids.Contains) && !template.GetNonControlledTemplateParameterIds().Any(ids.Contains))
                {
                    return ControlledBy(template);
                }
            }

            if (_doc.GetElement(p.GetAssociatedGlobalParameter()) is { } global)
            {
                return "the global parameter " + Tag(global) + " drives it.";
            }

            if (!p.IsReadOnly)
            {
                return null;
            }

            if (view != null && _doc.GetElement(view.GetPrimaryViewId()) is { } primary)
            {
                return "the view depends on " + Tag(primary) + ". Change it on that id.";
            }

            if (e is BasePoint)
            {
                return "use project_set_position.";
            }

            switch (BuiltIn(p))
            {
                case BuiltInParameter.WALL_USER_HEIGHT_PARAM:
                    return "a level limits the top of the wall. Set 'WALL_HEIGHT_TYPE' (Top Constraint) to none first.";
                case BuiltInParameter.ALL_MODEL_TYPE_NAME:
                    return "it is the name of the type. Set 'Type' to use another type, or 'Name' on the type " + Ids.Of(e.GetTypeId()) + " to rename it.";
                default:
                    return "Revit calculates it or another setting controls it.";
            }
        }

        private static string ControlledBy(View template) => "the view template " + Tag(template) + " controls it. Change it on that id, or set 'VIEW_TEMPLATE' to none first.";

        private Element ChangeType(Element e, object? value)
        {
            var types = e.GetValidTypes().Select(id => _doc.GetElement(id)).OfType<ElementType>().ToList();
            if (types.Count == 0)
            {
                throw Conflict("a " + e.GetType().Name + " has no type to choose.");
            }

            var type = Find.OneType(types, value, "type");
            Stored = StoredValue.Element(Ids.Of(type.Id), Find.TypeName(type));
            if (type.Id == e.GetTypeId())
            {
                return e;
            }

            if (type is FamilySymbol symbol && !symbol.IsActive)
            {
                symbol.Activate();
            }

            return _doc.GetElement(e.ChangeTypeId(type.Id)) ?? e; // an id only when Revit made a new element, such as a wall from a curtain panel
        }

        private void Rename(Element e, object? value)
        {
            var name = WireValues.AsString(value)?.Trim();
            if (string.IsNullOrEmpty(name))
            {
                throw ToolArgs.Invalid("a name cannot be empty.");
            }

            Stored = StoredValue.Text(name);
            if (name == Describe.SafeName(e))
            {
                return; // Revit would call it a name in use
            }

            try
            {
                e.Name = name;
            }
            catch (Autodesk.Revit.Exceptions.ArgumentException ex)
            {
                throw Conflict("the name '" + name + "' is already in use or has a character Revit forbids: " + ModelEdit.Reason(ex));
            }
            catch (Autodesk.Revit.Exceptions.InvalidOperationException) when (_doc.GetElement(e.GetTypeId()) is ElementType)
            {
                throw Conflict("it has no name of its own, Revit shows the name of its type. Set 'Name' on the type " + Ids.Of(e.GetTypeId()) +
                    " to rename that, or a text parameter such as Mark or Comments on this element.");
            }
        }

        private int Integer(Element e, Parameter p, object? value)
        {
            var text = WireValues.AsString(value)?.Trim() ?? string.Empty;
            var isYesNo = p.Definition.GetDataType() == SpecTypeId.Boolean.YesNo;
            if (isYesNo && YesNo(value) is { } yes)
            {
                return yes ? 1 : 0;
            }

            if (BuiltIn(p) == BuiltInParameter.ELEM_PARTITION_PARAM)
            {
                var worksets = new FilteredWorksetCollector(_doc).OfKind(WorksetKind.UserWorkset).ToWorksets();
                var workset = worksets.FirstOrDefault(w => Same(w.Name, text)) ?? worksets.FirstOrDefault(w => w.Id.ToString() == text);
                return workset?.Id.IntegerValue ?? throw Find.NoMatch("workset", text, worksets.Select(w => w.Name));
            }

            if (!isYesNo && int.TryParse(text, NumberStyles.AllowLeadingSign, CultureInfo.InvariantCulture, out var number))
            {
                return number;
            }

            foreach (var choice in Choices(e, p))
            {
                if (Same(choice.Text, text))
                {
                    return choice.Value;
                }
            }

            throw ToolArgs.Invalid("'" + text + "' is not a value for it. " + ValidIntegers(e, p));
        }

        private string ValidIntegers(Element e, Parameter p)
        {
            var choices = Choices(e, p);
            return choices.Count > 0 ? "Valid: " + string.Join("; ", choices.Take(MaxNames).Select(c => c.Text)) + "." : "Pass a whole number (it is " + p.AsInteger() + " now).";
        }

        /// <summary>
        /// The entries of a choice parameter (Detail Level, Orientation). Revit has no list of them, so every likely number is set, its
        /// text read, and all of it undone. Empty for a plain number.
        /// </summary>
        private List<(int Value, string Text)> Choices(Element e, Parameter p)
        {
            var key = p.Id + " " + e.GetType().Name;
            if (_choices.TryGetValue(key, out var known))
            {
                return known;
            }

            // Disciplines are bits: a sum such as 3 could show the text of a real entry.
            var isYesNo = ParameterReader.IsYesNo(p);
            var values = isYesNo ? new[] { 0, 1 } : BuiltIn(p) == BuiltInParameter.VIEW_DISCIPLINE ? Enum.GetValues(typeof(ViewDiscipline)).Cast<int>() : ChoiceValues;
            var found = new List<(int Value, string Text)>();
            Undone(() =>
            {
                foreach (var value in values)
                {
                    try
                    {
                        var taken = TrySet(p, value);
                        if (taken && isYesNo && p.AsInteger() != value)
                        {
                            _doc.Regenerate(); // a placed family instance shows it only then
                        }

                        if (taken && p.AsInteger() == value && p.AsValueString() is { Length: > 0 } text &&
                            text != value.ToString(CultureInfo.InvariantCulture) && found.All(c => c.Text != text))
                        {
                            found.Add((value, text));
                        }
                    }
                    catch (RevitException)
                    {
                        // not a value of this parameter
                    }
                }
            });
            return _choices[key] = found;
        }

        /// <summary>
        /// False when Revit does not take the number. Some parameters answer a wrong one with a native error instead of a Revit exception:
        /// the Location Line of a wall, above 5 (found by an AI agent on 2026-12-25).
        /// </summary>
        private static bool TrySet(Parameter p, int value)
        {
            try
            {
                return p.Set(value);
            }
            catch (System.Runtime.InteropServices.SEHException)
            {
                return false;
            }
        }

        /// <summary>A view scale from 100, "100", "1:100" or "1 : 100".</summary>
        private static int Scale(object? value)
        {
            var text = WireValues.AsString(value)?.Trim() ?? string.Empty;
            var match = Regex.Match(text, @"^(?:1\s*:\s*)?(\d+)$");
            return match.Success && int.TryParse(match.Groups[1].Value, out var scale) && View.IsValidViewScale(scale)
                ? scale
                : throw ToolArgs.Invalid("'" + text + "' is not a view scale. Pass the number after \"1:\", for example 100 for 1:100 or 96 for 1/8\" = 1'-0\".");
        }

        /// <summary>Internal units from a number in the project's display unit or a text with a unit ("2.8 m", 9' 2").</summary>
        internal double Number(Parameter p, object? value)
        {
            if (_toFeet != null && IsLength(p) && double.TryParse(WireValues.AsString(value), NumberStyles.Float, CultureInfo.InvariantCulture, out var length))
            {
                return _toFeet(length);
            }

            var unit = ParameterReader.DisplayUnit(p, _doc);
            double Internal(double shown) => unit == null ? shown : UnitUtils.ConvertToInternalUnits(shown, unit);
            if (value is long || value is double)
            {
                var bare = Convert.ToDouble(value, CultureInfo.InvariantCulture);
                TellUnit(p, WireValues.AsString(value)!, bare);
                return Internal(bare);
            }

            var units = _doc.GetUnits();
            var usesComma = units.DecimalSymbol == DecimalSymbol.Comma;
            var given = WireValues.AsString(value)?.Trim() ?? string.Empty;
            var text = DecimalDot(given, usesComma);
            var isBare = double.TryParse(text, NumberStyles.Float, CultureInfo.InvariantCulture, out var number);
            if (isBare)
            {
                TellUnit(p, given, number);
            }

            if (unit != null && UnitFormatUtils.TryParse(units, p.Definition.GetDataType(), usesComma ? text.Replace('.', ',') : text, out var parsed))
            {
                return parsed;
            }

            if (isBare)
            {
                return Internal(number);
            }

            if (unit == null)
            {
                throw ToolArgs.Invalid("'" + given + "' is not a number.");
            }

            var now = ParameterReader.NoValue(p) != null ? null : WireValues.AsString(Describe.Round(UnitUtils.ConvertFromInternalUnits(p.AsDouble(), unit)));
            var symbol = FormatOptions.GetValidSymbols(unit).FirstOrDefault(s => !s.Empty());
            throw ToolArgs.Invalid("'" + given + "' is not a value for it. Pass a number in " + LabelUtils.GetLabelForUnit(unit) + (now == null ? string.Empty : " (it is " + now + " now)") +
                " or a text with a unit such as \"" + (symbol == null ? ParameterReader.Display(p) : (now ?? "100") + " " + LabelUtils.GetLabelForSymbol(symbol)) + "\".");
        }

        private void TellUnit(Parameter p, string written, double number)
        {
            if (_bare != null && ParameterReader.Spec(p) is { } spec && Quantity.Of(_doc, spec) is { } quantity)
            {
                _bare.Add(written, number, quantity.ProjectUnit, quantity.Units);
            }
        }

        /// <summary>True for every kind of length: of a building, a pipe size, a bar diameter.</summary>
        internal static bool IsLength(Parameter p)
        {
            var spec = p.Definition.GetDataType();
            return UnitUtils.IsMeasurableSpec(spec) && UnitUtils.IsValidUnit(spec, UnitTypeId.Millimeters);
        }

        /// <summary>
        /// The text with a decimal dot and without digit grouping, so "2,8 m" and "1.234,5" mean what they say in every project. One
        /// separator before three digits is read as the project writes it: "2,800" is 2.8 with a decimal comma, else 2800.
        /// </summary>
        private static string DecimalDot(string text, bool projectUsesComma)
        {
            int dot = text.LastIndexOf('.'), comma = text.LastIndexOf(',');
            var threeDigits = Regex.IsMatch(text, @"^\D*[1-9]\d{0,2}([.,]\d{3})+(\D|$)");
            if (projectUsesComma && comma < 0 && threeDigits)
            {
                throw ToolArgs.Invalid("'" + text + "' can be a decimal number or thousands in this project. Pass a JSON number in the project's unit.");
            }

            var decimalComma = comma > dot && (dot >= 0 || projectUsesComma || !threeDigits);
            return decimalComma ? text.Replace(".", string.Empty).Replace(',', '.') : text.Replace(",", string.Empty);
        }

        /// <summary>The element a parameter gets to refer to: by id, by name, or none.</summary>
        private ElementId Reference(Element e, Parameter p, object? value)
        {
            var text = WireValues.AsString(value)?.Trim() ?? string.Empty;
            if (text.Length == 0 || text == "-1" || Same(text, "none"))
            {
                return ElementId.InvalidElementId;
            }

            var (what, candidates) = Targets(e, p);
            if (what == null && long.TryParse(text, NumberStyles.AllowLeadingSign, CultureInfo.InvariantCulture, out var id))
            {
                return Find.ById(_doc, id, "the new value").Id;
            }

            try
            {
                return (candidates == null ? Named(text) : Find.One(candidates, value, what ?? "value", NameOf, Label, Label)).Id;
            }
            catch (BridgeToolException ex) when (ex.Code == GatewayErrorCodes.NotFound)
            {
                if (Same(TextOfNone(p), text))
                {
                    return ElementId.InvalidElementId; // "Unconnected", "<By Category>"
                }

                var colon = text.IndexOf(": ", StringComparison.Ordinal);
                if (what == "level" && colon > 0)
                {
                    return Reference(e, p, text.Substring(colon + 2)); // Revit shows "Up to level: Level 2"
                }

                throw;
            }
        }

        /// <summary>
        /// The elements a parameter can refer to. Revit does not tell, so it is the kind its data type or BuiltInParameter name says
        /// (as text: the enum differs per year), else elements like the current value. Both null: it can be anything.
        /// </summary>
        private (string? What, IEnumerable<Element>? Candidates) Targets(Element e, Parameter p)
        {
            var name = BuiltIn(p).ToString();
            var type = p.Definition.GetDataType();
            bool Has(string part) => name.IndexOf(part, StringComparison.Ordinal) >= 0;
            IEnumerable<Element> All(Type c) => new FilteredElementCollector(_doc).OfClass(c);
            if (Has("VIEW_TEMPLATE"))
            {
                return ("view template", All(typeof(View)).Where(v => ((View)v).IsTemplate && (!(e is View view) || view.IsValidViewTemplate(v.Id))));
            }

            if (Has("PHASE"))
            {
                return Has("FILTER") ? ("phase filter", All(typeof(PhaseFilter))) : ("phase", All(typeof(Phase)));
            }

            if ((Has("LEVEL") && !Has("LEVEL_HEAD")) || Has("UNDERLAY") || name == "WALL_BASE_CONSTRAINT" || name == "WALL_HEIGHT_TYPE")
            {
                return ("level", All(typeof(Level)));
            }

            if (Has("VOLUME_OF_INTEREST"))
            {
                return ("scope box", new FilteredElementCollector(_doc).OfCategory(BuiltInCategory.OST_VolumeOfInterest).WhereElementIsNotElementType());
            }

            if (e is CurveElement curve && name == "BUILDING_CURVE_GSTYLE")
            {
                return ("line style", curve.GetLineStyleIds().Select(id => _doc.GetElement(id)));
            }

            var family = (e as FamilyInstance)?.Symbol?.Family ?? (e as FamilySymbol)?.Family;
            if (family != null && Category.IsBuiltInCategory(type))
            {
                return ("family type", family.GetFamilyTypeParameterValues(p.Id).Select(id => _doc.GetElement(id)));
            }

            if (_doc.GetElement(p.AsElementId()) is { } now)
            {
                return (null, Like(now));
            }

            return Has("MATERIAL") || type == SpecTypeId.Reference.Material ? ("material", All(typeof(Material))) : (null, null);
        }

        /// <summary>The elements of the same class; for types and unspecific classes also of the same category and system family.</summary>
        private IEnumerable<Element> Like(Element sample)
        {
            var type = sample.GetType();
            var category = sample is ElementType || type == typeof(Element) ? sample.Category?.Id : null;
            var family = type == typeof(ElementType) ? ((ElementType)sample).FamilyName : null;
            var elements = new FilteredElementCollector(_doc);
            try
            {
                elements = elements.OfClass(type);
            }
            catch (Autodesk.Revit.Exceptions.ArgumentException)
            {
                elements = sample is ElementType ? elements.WhereElementIsElementType() : elements.WhereElementIsNotElementType(); // a class Revit cannot filter by
            }

            return elements.Where(x => x.GetType() == type && (category == null || x.Category?.Id == category) && (family == null || ((ElementType)x).FamilyName == family));
        }

        /// <summary>The only element of the whole model with this name.</summary>
        private Element Named(string name)
        {
            if (!_named.TryGetValue(name, out var found))
            {
                var any = new LogicalOrFilter(new ElementIsElementTypeFilter(), new ElementIsElementTypeFilter(true));
                _named[name] = found = new FilteredElementCollector(_doc).WherePasses(any).Where(x => Same(NameOf(x), name) || Same(Label(x), name)).ToList();
            }

            return found.Count == 1 ? found[0] : throw (found.Count == 0
                ? new BridgeToolException(GatewayErrorCodes.NotFound, "nothing in the model is named '" + name + "'. Pass the id of the element it should refer to.")
                : Conflict(found.Count + " elements are named '" + name + "'; pass the id: " + string.Join(", ", found.Take(MaxNames).Select(x => Ids.Of(x.Id) + " (" + x.GetType().Name + ")")) + "."));
        }

        /// <summary>What Revit shows when the parameter refers to nothing; null when it cannot be empty.</summary>
        private string? TextOfNone(Parameter p)
        {
            string? text = null;
            Undone(() =>
            {
                try
                {
                    var taken = p.Set(ElementId.InvalidElementId);
                    if (taken && Ids.OrNull(p.AsElementId()) != null)
                    {
                        _doc.Regenerate(); // a placed family instance shows it only then
                    }

                    text = taken ? p.AsValueString() : null;
                }
                catch (RevitException)
                {
                    // it cannot be empty
                }
            });
            return text;
        }

        /// <summary>The key is not on the element: say when its type has it, else list what can be set.</summary>
        private BridgeToolException Unknown(Element e, string key)
        {
            if (!(e is ElementType) && _doc.GetElement(e.GetTypeId()) is ElementType type && Lookup(type, key.Trim()) is { } p)
            {
                _typeUsers ??= new FilteredElementCollector(_doc).WhereElementIsNotElementType().GroupBy(x => x.GetTypeId()).ToDictionary(g => g.Key, g => g.Count());
                _typeUsers.TryGetValue(type.Id, out var users);
                return new BridgeToolException(GatewayErrorCodes.NotFound, "it belongs to the type " + Tag(type) + (p.IsReadOnly
                    ? " and is read-only there. Set 'Type' to use another type."
                    : " (" + users + " elements use it). Call model_set_values with ids:[" + Ids.Of(type.Id) + "] to change it for all of them, or set 'Type' to use another type."));
            }

            return Find.NoMatch("parameter", key, ParameterReader.All(e).Where(x => !x.IsReadOnly).Select(x => x.Definition?.Name).OrderBy(n => n, StringComparer.OrdinalIgnoreCase));
        }

        /// <summary>Runs an experiment on the model and undoes it.</summary>
        private void Undone(Action experiment)
        {
            using (var trial = ModelEdit.Attempt(_doc))
            {
                experiment();
                trial.RollBack();
            }
        }

        private static bool? YesNo(object? value)
        {
            switch (WireValues.AsString(value)?.Trim().ToLowerInvariant())
            {
                case "true":
                case "yes":
                case "on":
                case "1":
                    return true;
                case "false":
                case "no":
                case "off":
                case "0":
                    return false;
                default:
                    return null;
            }
        }

        /// <summary>The view whose scale the element shows: a viewport shows the one of its view.</summary>
        private static View? ScaledView(Document doc, Element e) => (e is Viewport port ? doc.GetElement(port.ViewId) : e) as View;

        private static BuiltInParameter BuiltIn(Parameter? p) => (p?.Definition as InternalDefinition)?.BuiltInParameter ?? BuiltInParameter.INVALID;

        private static string? NameOf(Element e) => e is NestedFamilyTypeReference nested ? nested.TypeName : Describe.SafeName(e);

        /// <summary>"Family: Type" for types, else the name.</summary>
        private static string? Label(Element e) =>
            e is ElementType type ? Find.TypeName(type) : e is NestedFamilyTypeReference nested ? nested.FamilyName + ": " + nested.TypeName : Describe.SafeName(e);

        private static bool Same(string? a, string? b) => string.Equals(a?.Trim(), b?.Trim(), StringComparison.OrdinalIgnoreCase);

        private static BridgeToolException Conflict(string message) => new BridgeToolException(GatewayErrorCodes.Conflict, message);
    }
}
