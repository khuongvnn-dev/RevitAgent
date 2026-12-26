namespace RevitAgent.Bridge.Tools
{
    using System;
    using System.Collections.Generic;
    using System.Linq;
    using Autodesk.Revit.DB;
    using RevitAgent.Bridge.Tools.Checks;
    using RevitAgent.Contracts.Bridge;
    using RevitAgent.Contracts.Bridge.Wire;
    using RevitAgent.Contracts.Protocol;
    using Box = RevitAgent.Contracts.Bridge.Checks.Box;
    using HostHole = RevitAgent.Contracts.Bridge.Checks.HostHole;
    using P3 = RevitAgent.Contracts.Bridge.Checks.P3;
    using RevitException = Autodesk.Revit.Exceptions.ApplicationException;

    /// <summary>
    /// 'sizes' of a family_instance: finds the type with this width and height or makes it from another one, and measures whether the family
    /// really follows. What cannot be had is an error that names the sizes there are, never the nearest one. Everything happens in the
    /// transaction of the call, so an error leaves no type behind.
    /// </summary>
    internal sealed class OpeningSizer
    {
        // For Revit the width of a door, a window, furniture and any other family is one and the same parameter.
        private const BuiltInParameter Width = BuiltInParameter.FAMILY_WIDTH_PARAM;
        private const BuiltInParameter Height = BuiltInParameter.FAMILY_HEIGHT_PARAM;

        private static readonly bool[] Both = { true, false }; // the width, the height

        private readonly CreateItem _item;
        private readonly Document _doc;
        private readonly LengthUnit _unit;
        private readonly double _width;
        private readonly double _height;
        private FamilySymbol? _source;

        private OpeningSizer(CreateItem item)
        {
            (_item, _doc) = (item, item.Doc);
            var (width, height) = OpeningSizes.Read(item.Key("sizes")) ?? throw ToolArgs.Invalid(OpeningSizes.Shape + ".");
            _unit = item.Unit ?? throw LengthUnit.Missing("'sizes'");
            (_width, _height) = (_unit.ToFeet(width), _unit.ToFeet(height));
            if (item.Key("set") is WireObject set && set.Keys.FirstOrDefault(IsSize) is { } twice)
            {
                throw ToolArgs.Invalid("'" + twice + "' in 'set' is a size too: pass it in 'sizes' or in 'set', not in both.");
            }

            Type = item.Has("type") ? OfFamily() : OfCategory();
        }

        /// <summary>The type to place, with the asked size as far as a type decides it.</summary>
        public FamilySymbol Type { get; }

        /// <summary>Null for an item without 'sizes'.</summary>
        public static OpeningSizer? For(CreateItem item) => item.Has("sizes") ? new OpeningSizer(item) : null;

        /// <summary>
        /// Gives the new instance what its type does not decide, and measures it when a type was made or a value was set: before and after, because
        /// a frame or a trim makes a body larger than its size.
        /// </summary>
        public void Settle(FamilyInstance instance)
        {
            var slots = Both.Select(w => (IsWidth: w, Slot: Holder(w, instance, Type))).ToList();
            if (slots.Any(s => s.Slot == null))
            {
                _doc.Regenerate(); // a calculated value comes with it
                slots = Both.Select(w => (IsWidth: w, Slot: Holder(w, instance, Type))).ToList();
            }

            var onInstance = slots.Where(s => s.Slot?.OnInstance == true).ToList();
            var steps = _source == null ? new List<(bool IsWidth, double Before)>()
                : Open(_source).Where(w => onInstance.All(s => s.IsWidth != w)).Select(w => (w, Holder(w, _source)!.Value)).ToList();
            var sill = instance.get_Parameter(BuiltInParameter.INSTANCE_SILL_HEIGHT_PARAM) is { IsReadOnly: false, HasValue: true } p ? p.AsDouble() : (double?)null;
            var own = onInstance.Where(s => !OpeningSizes.Same(s.Slot!.Value, Asked(s.IsWidth))).Select(s => (s.IsWidth, Slot: s.Slot!)).ToList();
            own.ForEach(o => Set(o.Slot.Parameter, o.IsWidth));

            if (own.Count > 0)
            {
                _doc.Regenerate();
                if (sill is { } kept && Math.Abs(instance.get_Parameter(BuiltInParameter.INSTANCE_SILL_HEIGHT_PARAM).AsDouble() - kept) > OpeningSizes.Tolerance)
                {
                    CreateModelKinds.TrySet(instance, BuiltInParameter.INSTANCE_SILL_HEIGHT_PARAM, kept);
                    _doc.Regenerate();
                }

                own.ForEach(o => Check(Again(instance, o.IsWidth, o.Slot), o.IsWidth));
                steps.AddRange(own.Select(o => (o.IsWidth, o.Slot.Value)));
            }

            var unsaid = slots.Where(s => s.Slot == null).Select(s => s.IsWidth).ToList();
            if (steps.Count > 0 || unsaid.Count > 0)
            {
                Measure(instance, steps, own, unsaid);
            }
        }

        /// <summary>For the read-back and for the check of a design: the size that the instance has now.</summary>
        public static void Compare(ReadBack.Case c, FamilyInstance f)
        {
            if (c.Item.Has("sizes") && c.Item.Unit is { } unit && OpeningSizes.Read(c.Item.Key("sizes")) is { } asked)
            {
                foreach (var isWidth in Both)
                {
                    if (SizeOf(f, isWidth) is { } size)
                    {
                        c.Check(f).Length(Word(isWidth), unit.ToFeet(isWidth ? asked.Width : asked.Height), size);
                    }
                }
            }
        }

        /// <summary>What <see cref="Compare"/> had to leave out; null when nothing.</summary>
        public static string? NotSeen(CreateItem item, FamilyInstance f) =>
            item.Has("sizes") && Both.Where(w => SizeOf(f, w) == null).Select(Word).ToList() is { Count: > 0 } unsaid
                ? "its " + string.Join(" and ", unsaid) + ": no parameter of '" + Find.TypeName(f.Symbol) + "' says it, neither of the instance nor of the type"
                : null;

        /// <summary>Of a panel of a curtain wall what the grid gives it, else what the instance says, else its type. Null when nothing says it.</summary>
        public static double? SizeOf(FamilyInstance f, bool isWidth) =>
            f.get_Parameter(isWidth ? BuiltInParameter.CURTAIN_WALL_PANELS_WIDTH : BuiltInParameter.CURTAIN_WALL_PANELS_HEIGHT) is { HasValue: true } panel && panel.AsDouble() > OpeningSizes.Tolerance
                ? panel.AsDouble() : Holder(isWidth, f, f.Symbol)?.Value;

        /// <summary>Of a type of a family; null when it does not decide it.</summary>
        public static double? SizeOf(ElementType type, bool isWidth) => type is FamilySymbol ? Holder(isWidth, type)?.Value : null;

        /// <summary>What to tell when a door or window was made without a size: the one it got. Null for other families, and when 'set' has a size.</summary>
        public static string? Untold(CreateItem item, FamilyInstance f)
        {
            if (item.Has("sizes") || !(f.Category is { } c && Ids.Of(c.Id) is (long)BuiltInCategory.OST_Doors or (long)BuiltInCategory.OST_Windows) || (item.Key("set") as WireObject)?.Keys.Any(IsSize) == true)
            {
                return null;
            }

            return SizeOf(f, isWidth: true) is { } width && SizeOf(f, isWidth: false) is { } height
                ? "sizes not given: '" + Find.TypeName(f.Symbol) + "' is " + CreateModelKinds.Num(item, width) + " wide and " + CreateModelKinds.Num(item, height) + " high."
                : null;
        }

        /// <summary>The types of the family that <paramref name="text"/> names, also as "Family: a type it does not have"; empty when no such family is loaded.</summary>
        public static List<FamilySymbol> TypesOf(Document doc, string? text)
        {
            var name = text?.Trim() ?? string.Empty;
            var all = Find.Types(doc, typeClass: typeof(FamilySymbol)).Cast<FamilySymbol>().ToList();
            var own = all.Where(t => string.Equals(t.FamilyName, name, StringComparison.OrdinalIgnoreCase)).ToList();
            return own.Count > 0 ? own : all.Where(t => name.StartsWith(t.FamilyName + ":", StringComparison.OrdinalIgnoreCase)).ToList();
        }

        // ---- the type ----

        private FamilySymbol OfFamily()
        {
            FamilySymbol? named = null;
            List<FamilySymbol> types;
            try
            {
                named = (FamilySymbol)Find.Type(_doc, _item.ReqKey("type"), "family type", typeClass: typeof(FamilySymbol));
                types = Of(named.Family);
            }
            catch (BridgeToolException) when (TypesOf(_doc, WireValues.AsString(_item.Key("type"))) is { Count: > 0 } known)
            {
                types = known; // the family alone, or a type of it that is still to be made
            }

            var choice = OpeningSizes.OfFamily(types.Select(Sized).ToList(), named == null ? (long?)null : Ids.Of(named.Id), _width, _height);
            if (choice.Exact is { } exact)
            {
                if (named == null || exact.Id != Ids.Of(named.Id))
                {
                    _item.Notes.Add("'" + exact.Family + ": " + exact.Name + "' has the asked size and was used.");
                }

                return ById(exact);
            }

            var source = ById(choice.CopyOf ?? throw ToolArgs.Invalid(choice.Refusal + "."));
            return Copy(new[] { source }.Concat(types).FirstOrDefault(t => !Open(t).Any(w => Holder(w, t)!.IsReadOnly)) ?? source, types); // a fixed width can be right in another type
        }

        /// <summary>What the type decides and has otherwise than asked: true the width, false the height.</summary>
        private List<bool> Open(FamilySymbol type) => Both.Where(w => Holder(w, type) is { } slot && !OpeningSizes.Same(slot.Value, Asked(w))).ToList();

        private FamilySymbol OfCategory()
        {
            var text = WireValues.AsString(_item.Key("category") ?? throw ToolArgs.Invalid("Missing 'type', or 'category' with 'sizes'."))!;
            var category = ModelTools.ResolveCategory(_doc, text).Id;
            var types = Find.Types(_doc, typeClass: typeof(FamilySymbol)).Cast<FamilySymbol>().Where(t => t.Category?.Id == category).Select(Sized).ToList();
            var choice = OpeningSizes.OfCategory(types, text, _width, _height, Number);
            var exact = choice.Exact ?? throw new BridgeToolException(GatewayErrorCodes.NotFound, choice.Refusal + ".");
            var others = types.Where(t => t.Id != exact.Id && OpeningSizes.Same(t.Width, _width) && OpeningSizes.Same(t.Height, _height)).Select(t => t.Family).Where(f => f != exact.Family).Distinct().OrderBy(f => f, StringComparer.Ordinal).ToList();
            _item.Notes.Add("type not given: '" + exact.Family + ": " + exact.Name + "' has the asked size and was used" + (others.Count == 0 ? "." : "; so have types of " + string.Join(", ", others.Take(5)) + (others.Count > 5 ? " and " + (others.Count - 5) + " more families." : ".")));
            return ById(exact);
        }

        private FamilySymbol Copy(FamilySymbol source, List<FamilySymbol> types)
        {
            var open = Open(source).Select(w => (IsWidth: w, Slot: Holder(w, source)!)).ToList();
            foreach (var (isWidth, slot) in open.Where(o => o.Slot.IsReadOnly))
            {
                throw Refused("its " + Word(isWidth) + " ('" + slot.Name + "') is fixed or calculated in the family", types);
            }

            var type = (FamilySymbol)source.Duplicate(OpeningSizes.NameFor(Sized(source), _width, _height, _unit.Name, types.Select(t => t.Name)));
            open.ForEach(o => Set(Again(type, o.IsWidth, o.Slot)!, o.IsWidth, types));
            try
            {
                _doc.Regenerate();
            }
            catch (RevitException ex)
            {
                throw Refused(ModelEdit.Reason(ex), types);
            }

            open.ForEach(o => Check(Again(type, o.IsWidth, o.Slot), o.IsWidth, types));
            _source = source;
            _item.Notes.Add("type '" + Find.TypeName(type) + "' made from '" + source.Name + "'.");
            return type;
        }

        private void Set(Parameter slot, bool isWidth, List<FamilySymbol>? types = null)
        {
            var name = slot.Definition.Name;
            try
            {
                if (!slot.IsReadOnly && slot.Set(Asked(isWidth)))
                {
                    return;
                }
            }
            catch (RevitException ex)
            {
                throw Refused("'" + name + "': " + ModelEdit.Reason(ex), types);
            }

            throw Refused("its " + Word(isWidth) + " ('" + name + "') is fixed or calculated in the family", types);
        }

        private void Check(Parameter? slot, bool isWidth, List<FamilySymbol>? types = null)
        {
            if (slot == null || !OpeningSizes.Same(slot.AsDouble(), Asked(isWidth)))
            {
                throw Refused("the family does not keep this " + Word(isWidth) + (slot == null ? string.Empty : " and makes it " + Num(slot.AsDouble())), types);
            }
        }

        private BridgeToolException Refused(string why, List<FamilySymbol>? types = null)
        {
            var family = (types?[0] ?? Type).Family;
            var there = types ?? Of(family).Where(t => _source == null || t.Id != Type.Id).ToList(); // without the one that is given up
            return new BridgeToolException(GatewayErrorCodes.Conflict, "'" + family.Name + "' cannot be " + Number(_width) + " x " + Number(_height) + " " + _unit.Name + ": " + why + ". Its types: "
                + OpeningSizes.SizesOf(there.Select(Sized), Number) + ". Pass one of them without 'sizes', or another family (family_search).");
        }

        // ---- the body ----

        /// <summary>Compares the body with the one it has with the old values, which are put back for a moment.</summary>
        /// <param name="unsaid">What no parameter says: there the body itself must have the asked size.</param>
        private void Measure(FamilyInstance instance, List<(bool IsWidth, double Before)> steps, List<(bool IsWidth, Slot Slot)> own, List<bool> unsaid)
        {
            _doc.Regenerate(); // a new instance has no body before
            var after = Bodies(instance);
            foreach (var isWidth in unsaid)
            {
                var lengths = after.Concat(Hole(instance, _width)).Select(b => Along(b, isWidth, OnFace)).ToList();
                if (!OpeningSizes.Shows(Asked(isWidth), lengths))
                {
                    throw Refused("no parameter of the family says its " + Word(isWidth) + ", and " + (lengths.Count == 0 ? "it has no body to measure" : "its body has " + Num(lengths[0])));
                }

                _item.Notes.Add("no parameter of '" + Find.TypeName(Type) + "' says its " + Word(isWidth) + "; its body or its opening has the asked one.");
            }

            if (steps.Count == 0)
            {
                return;
            }

            var byHole = after.Count == 0;
            if (byHole)
            {
                after = Hole(instance, _width);
            }

            List<Box>? before = null;
            using (var attempt = ModelEdit.Attempt(_doc))
            {
                try
                {
                    if (_source != null)
                    {
                        if (!_source.IsActive)
                        {
                            _source.Activate();
                        }

                        instance.Symbol = _source;
                    }

                    own.ForEach(o => Again(instance, o.IsWidth, o.Slot)?.Set(o.Slot.Value));
                    _doc.Regenerate();
                    before = byHole ? Hole(instance, steps.Where(s => s.IsWidth).Select(s => s.Before).DefaultIfEmpty(_width).First()) : Bodies(instance);
                }
                catch (RevitException)
                {
                    // the old size does not fit here: then only the new values are known
                }

                attempt.RollBack();
            }

            if (before == null || before.Count == 0 || after.Count == 0)
            {
                _item.Notes.Add("the new size was read back from the parameters, but not measured: " + (after.Count == 0 ? "the family has no solid body, and no opening of this size was found in its host." : "Revit does not show the old size at this place."));
                return;
            }

            foreach (var (isWidth, value) in steps)
            {
                var (asked, effects) = (Asked(isWidth) - value, new List<(SizeEffect Effect, double Got)>());
                foreach (var axis in isWidth ? new Func<P3, double>[] { p => p.X, p => p.Y } : new Func<P3, double>[] { p => p.Z, p => p.Y }) // a family on a face has its height in y
                {
                    double Long(Box b) => axis(b.Max) - axis(b.Min);
                    var pairs = before.Count == after.Count ? before.Zip(after, (b, a) => (Long(b), Long(a))).ToList() : new List<(double, double)> { (Long(before[0]), Long(after[0])) };
                    effects.Add((OpeningSizes.Effect(asked, pairs, out var got), got));
                }

                var best = effects.OrderBy(e => e.Effect == SizeEffect.Follows ? 0 : e.Effect == SizeEffect.Ignores ? 2 : 1).First();
                if (best.Effect is SizeEffect.Ignores or SizeEffect.Less)
                {
                    throw Refused((byHole ? "the opening in its wall" : "its body") + " does not follow the " + Word(isWidth) + ": changed by " + Num(asked) + " it " + (best.Effect == SizeEffect.Ignores ? "stays as it is" : "changes by " + Num(best.Got)));
                }

                if (best.Effect == SizeEffect.More)
                {
                    _item.Notes.Add("the " + Word(isWidth) + " of '" + Find.TypeName(Type) + "' was changed by " + Num(asked) + (byHole ? ", the opening in its wall by " : ", its body by ") + Num(best.Got) + ": look whether this is the size you mean.");
                }
            }

            var row = new WireObject { { "type", Find.TypeName(Type) }, { "made_from", _source == null ? null : Find.TypeName(_source) } };
            row[byHole ? "opening_in_wall" : "body"] = Both.Select(w => (object?)Math.Round(_unit.FromFeet(Along(after[0], w, OnFace)), 3)).ToList(); // a body with its frame and trim
            _item.Rows.Add(row);
        }

        private bool OnFace => Type.Family.FamilyPlacementType is FamilyPlacementType.WorkPlaneBased or FamilyPlacementType.CurveBased;

        private static double Along(Box b, bool isWidth, bool onFace) => isWidth ? b.Max.X - b.Min.X : onFace ? b.Max.Y - b.Min.Y : b.Max.Z - b.Min.Z;

        /// <summary>The opening that the instance cuts into its wall, in the coordinates of the family; empty when none of about this width is there.</summary>
        private List<Box> Hole(FamilyInstance instance, double width)
        {
            if (!(instance.Host is Wall wall))
            {
                return new List<Box>();
            }

            var place = instance.GetTransform();
            var toFamily = place.Inverse;
            var sill = _doc.GetElement(instance.LevelId) is Level level && instance.get_Parameter(BuiltInParameter.INSTANCE_SILL_HEIGHT_PARAM) is { HasValue: true } p ? level.ProjectElevation + p.AsDouble() - place.Origin.Z : 0;
            var edges = HostSolids.Solids(wall).SelectMany(s => s.Edges.Cast<Edge>()).Select(e => e.AsCurve()).OfType<Line>()
                .Select(l => (ModelSource.Of(toFamily.OfPoint(l.GetEndPoint(0))), ModelSource.Of(toFamily.OfPoint(l.GetEndPoint(1)))));
            return HostHole.Around(edges, sill, width) is { } hole ? new List<Box> { hole } : new List<Box>();
        }

        /// <summary>The instance and its shared nested families, which are elements of their own.</summary>
        private static IEnumerable<FamilyInstance> Whole(FamilyInstance f) =>
            new[] { f }.Concat(f.GetSubComponentIds().Select(id => f.Document.GetElement(id)).OfType<FamilyInstance>().SelectMany(Whole));

        /// <summary>The box of the whole body and then those of its solids, in the coordinates of the family: x is along the wall.</summary>
        private static List<Box> Bodies(FamilyInstance instance)
        {
            var toFamily = instance.GetTransform().Inverse;
            var solids = Whole(instance).SelectMany(HostSolids.Solids).Select(s => Box.Around(s.Edges.Cast<Edge>().SelectMany(e => e.Tessellate()).Select(p => ModelSource.Of(toFamily.OfPoint(p))))).Where(b => b != null).Select(b => b!.Value).ToList();
            return solids.Count == 0 ? solids : new[] { Box.Around(solids.SelectMany(b => new[] { b.Min, b.Max }))!.Value }.Concat(solids).ToList();
        }

        // ---- values ----

        /// <summary>A parameter for the width or height with the value it had when it was looked up.</summary>
        private sealed class Slot : SizeSlot
        {
            public Slot(Parameter p, bool onInstance, bool isBuiltIn)
                : base(p.Definition.Name, p.HasValue ? p.AsDouble() : 0, onInstance, isBuiltIn, p.IsReadOnly) => Parameter = p;

            public Parameter Parameter { get; }
        }

        /// <summary>Where the size really is, on the instance or on its type; null when none of them has a value.</summary>
        private static Slot? Holder(bool isWidth, params Element[] owners) => OpeningSizes.Holder(owners.SelectMany(o => Slots(o, isWidth)));

        /// <summary>The parameter that Revit has for it in every language, and those with a name that means it.</summary>
        private static IEnumerable<Slot> Slots(Element owner, bool isWidth)
        {
            bool Fits(Parameter p) => p.StorageType == StorageType.Double && ParameterWriter.IsLength(p);
            var known = owner.get_Parameter(isWidth ? Width : Height);
            var named = owner.Parameters.Cast<Parameter>().Where(p => p.Id != known?.Id && (isWidth ? SizeWords.IsWidth(p.Definition.Name) : SizeWords.IsHeight(p.Definition.Name)));
            return (known == null ? named : new[] { known }.Concat(named)).Where(Fits).Select(p => new Slot(p, owner is FamilyInstance, p.Id == known?.Id));
        }

        /// <summary>The same parameter with its value of now, also of a copy of the type.</summary>
        private static Parameter? Again(Element owner, bool isWidth, Slot slot) => Slots(owner, isWidth).FirstOrDefault(s => s.Parameter.Id == slot.Parameter.Id)?.Parameter;

        private static bool IsSize(string key) => SizeWords.IsWidth(key) || SizeWords.IsHeight(key) || (Enum.TryParse(key.Trim(), ignoreCase: true, out BuiltInParameter known) && known is Width or Height);

        private static SizedType Sized(FamilySymbol t) => new SizedType(Ids.Of(t.Id), t.FamilyName, t.Name, SizeOf(t, isWidth: true), SizeOf(t, isWidth: false));

        private List<FamilySymbol> Of(Family family) => family.GetFamilySymbolIds().Select(id => (FamilySymbol)_doc.GetElement(id)).ToList();

        private FamilySymbol ById(SizedType type) => (FamilySymbol)_doc.GetElement(Ids.Make(type.Id));

        private double Asked(bool isWidth) => isWidth ? _width : _height;

        private static string Word(bool isWidth) => isWidth ? "width" : "height";

        private string Number(double feet) => _unit.FromFeet(feet).ToString("0.##", System.Globalization.CultureInfo.InvariantCulture);

        private string Num(double feet) => CreateModelKinds.Num(_item, feet);
    }
}
