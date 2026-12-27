namespace RevitAgent.Bridge.Tools
{
    using System;
    using System.Collections.Generic;
    using System.Linq;
    using Autodesk.Revit.DB;
    using Autodesk.Revit.DB.Mechanical;
    using Autodesk.Revit.DB.Plumbing;
    using RevitAgent.Contracts.Bridge;
    using RevitAgent.Contracts.Bridge.Mep;
    using RevitAgent.Contracts.Bridge.Wire;
    using RevitException = Autodesk.Revit.Exceptions.ApplicationException;

    /// <summary>
    /// Turns off the calculation of pipe and duct networks for one call that changes them; <see cref="ModelEdit"/> begins and ends it. What
    /// is turned off, back on and told is decided in <see cref="CalculationPause"/>.
    /// </summary>
    internal sealed class NetworkPause : ISystemLevels
    {
        /// <summary>
        /// False: the levels go to None and back in the transaction of the change. True: in transactions of their own before and after it, all
        /// three in a group that becomes one step to undo. The live test decides which one stays.
        /// </summary>
        public static readonly bool InOwnTransactions = false;

        private static NetworkPause? _running;

        private readonly Document _doc;
        private readonly CalculationPause _pause;

        private NetworkPause(Document doc, IEnumerable<long> leave)
        {
            _doc = doc;
            _pause = new CalculationPause(this, leave);
        }

        /// <summary>For a call that changes, moves or deletes these elements; null when no network is among them or hangs on them.</summary>
        public static NetworkPause? For(Document doc, IEnumerable<Element> elements)
        {
            var changed = elements.ToList();
            return changed.Any(Touches) ? new NetworkPause(doc, changed.OfType<MEPSystemType>().Select(t => Ids.Of(t.Id))) : null;
        }

        /// <summary>For the items of model_create_elements; null when none of them makes, joins or covers a pipe or duct.</summary>
        public static NetworkPause? For(Document doc, IEnumerable<object?> items) => items.OfType<WireObject>().Any(i => Touches(doc, i)) ? new NetworkPause(doc, new long[0]) : null;

        /// <summary>To be called for each new copy of a type: one of a paused system type would keep the pause.</summary>
        public static void Copied(ElementType source, ElementType copy)
        {
            if (source is MEPSystemType)
            {
                _running?._pause.Copied(Ids.Of(source.Id), Ids.Of(copy.Id));
            }
        }

        /// <summary>The first action of the change.</summary>
        public void Begin()
        {
            _running = this;
            _pause.Begin();
        }

        /// <summary>The last action of the change. The model is computed before it, while nothing is calculated yet.</summary>
        public void End()
        {
            try
            {
                _doc.Regenerate();
            }
            catch (RevitException)
            {
                // the commit meets the same error and tells it better
            }

            _pause.End();
            _running = null;
        }

        /// <summary>After an error; the rollback puts the levels back.</summary>
        public void Drop() => _running = null;

        /// <summary>After Revit rolled the beginning of the pause back.</summary>
        public void Refused(string why) => _pause.Refused(why);

        public IReadOnlyCollection<string> Notes() => _pause.Notes().ToList();

        IReadOnlyList<SystemLevel> ISystemLevels.All() => Find.Types(_doc, typeClass: typeof(MechanicalSystemType)).Concat(Find.Types(_doc, typeClass: typeof(PipingSystemType))).Cast<MEPSystemType>()
            .Select(t => new SystemLevel(Ids.Of(t.Id), t.Name, t.CalculationLevel.ToString())).ToList();

        string? ISystemLevels.WhyNot(long id)
        {
            var type = (MEPSystemType)_doc.GetElement(Ids.Make(id));
            var parameter = type.get_Parameter(type is PipingSystemType ? BuiltInParameter.RBS_PIPE_SYSTEM_CALCULATION_PARAM : BuiltInParameter.RBS_DUCT_SYSTEM_CALCULATION_PARAM);
            return parameter is { IsReadOnly: true } ? "it is read-only"
                : !Enum.IsDefined(typeof(SystemCalculationLevel), type.CalculationLevel) ? "its level is one that could not be put back"
                : _doc.IsWorkshared ? CalculationPause.Owned(
                    _doc.IsDetached || IsCentral(), WorksharingUtils.GetCheckoutStatus(_doc, type.Id).ToString(), WorksharingUtils.GetModelUpdatesStatus(_doc, type.Id).ToString())
                : null;
        }

        string? ISystemLevels.Level(long id) => (_doc.GetElement(Ids.Make(id)) as MEPSystemType)?.CalculationLevel.ToString();

        string? ISystemLevels.Set(long id, string level)
        {
            try
            {
                ((MEPSystemType)_doc.GetElement(Ids.Make(id))).CalculationLevel = (SystemCalculationLevel)Enum.Parse(typeof(SystemCalculationLevel), level);
                return null;
            }
            catch (RevitException ex)
            {
                return ModelEdit.Reason(ex);
            }
        }

        /// <summary>Whether the file is itself the central one, as a detached copy is after it was saved.</summary>
        private bool IsCentral()
        {
            try
            {
                return string.Equals(ModelPathUtils.ConvertModelPathToUserVisiblePath(_doc.GetWorksharingCentralModelPath()), _doc.PathName, StringComparison.OrdinalIgnoreCase);
            }
            catch (RevitException)
            {
                return false;
            }
        }

        // ---- what touches a network ----

        /// <summary>The element, what hangs on it (the terminals in a ceiling, everything on a level) or what is in it. A system type alone changes no network.</summary>
        private static bool Touches(Element e)
        {
            if (e is ElementType)
            {
                return !(e is MEPSystemType) && NetworkCalculation.IsNetwork(e.Category);
            }

            if (NetworkCalculation.IsNetwork(e))
            {
                return true;
            }

            try
            {
                var members = e is Group group ? group.GetMemberIds() : e is AssemblyInstance assembly ? assembly.GetMemberIds() : null;
                return members != null
                    ? members.Select(id => e.Document.GetElement(id)).Any(m => m != null && Touches(m))
                    : !e.ViewSpecific && !(e is View) && e.GetDependentElements(new ElementMulticategoryFilter(NetworkCalculation.NetworkCategories.ToList())).Count > 0;
            }
            catch (RevitException)
            {
                return false; // what Revit cannot tell must not fail the edit
            }
        }

        private static bool Touches(Document doc, WireObject item)
        {
            switch (WireValues.AsString(item["kind"])?.Trim().ToLowerInvariant())
            {
                case "pipe":
                case "duct":
                    return true;
                case "fitting":
                case "inline_part":
                case "insulation":
                case "cap":
                    // They also join conduits and cable trays. What an earlier item made is not there yet; that item says it.
                    return Named(item).Select(id => doc.GetElement(Ids.Make(id))).Any(e => e != null && Touches(e));
                case "family_instance":
                case "sleeve":
                case "hanger":
                    return TypeOf(doc, item) is { } type ? NetworkCalculation.IsNetwork(type.Category) : HasNetwork(doc);
                default:
                    return false;
            }
        }

        private static IEnumerable<long> Named(WireObject item)
        {
            try
            {
                return new ToolArgs(item).IdList("element");
            }
            catch (BridgeToolException)
            {
                return new long[0]; // the handler of the item says what is wrong with it
            }
        }

        /// <summary>Null for a type that the item does not name, that an earlier item loads, or that is not there.</summary>
        private static ElementType? TypeOf(Document doc, WireObject item)
        {
            try
            {
                return item["type"] is { } key ? Find.Type(doc, key, "family type", typeClass: typeof(FamilySymbol)) : null;
            }
            catch (BridgeToolException)
            {
                return null;
            }
        }

        private static bool HasNetwork(Document doc) => new FilteredElementCollector(doc).WhereElementIsNotElementType()
            .WherePasses(new ElementMulticategoryFilter(new[] { BuiltInCategory.OST_DuctSystem, BuiltInCategory.OST_PipingSystem })).Any();
    }
}
