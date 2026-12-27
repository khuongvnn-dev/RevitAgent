namespace RevitAgent.Bridge.Tools
{
    using System;
    using System.Collections.Generic;
    using System.Linq;
    using Autodesk.Revit.DB;
    using RevitAgent.Contracts.Bridge.Views;
    using RevitAgent.Contracts.Bridge.Wire;
    using RevitAgent.Contracts.Protocol;
    using RevitException = Autodesk.Revit.Exceptions.ApplicationException;

    /// <summary>
    /// The kind schedule of model_create_elements: columns, filters, groups and totals of one category, on a sheet if asked. The rows of the
    /// finished table are counted and the first ones given back, so a filter that lets nothing through is seen at once.
    /// </summary>
    internal static class CreateScheduleKind
    {
        public const string Kind = "schedule";

        private const int ShownRows = 3;

        public static readonly Dictionary<string, Func<CreateItem, IEnumerable<Element>>> Handlers = new Dictionary<string, Func<CreateItem, IEnumerable<Element>>>
        {
            { Kind, Make },
        };

        private static IEnumerable<Element> Make(CreateItem item)
        {
            var (doc, spec) = (item.Doc, Spec(item));
            var (categoryId, category) = ModelTools.ResolveCategory(doc, item.ReqStr("category"));
            if (!ViewSchedule.IsValidCategoryForSchedule(categoryId))
            {
                throw ToolArgs.Invalid("Revit cannot schedule the category '" + item.Str("category") + "'; read its elements with model_query_elements instead.");
            }

            var schedule = ViewSchedule.CreateSchedule(doc, categoryId);
            var definition = schedule.Definition;
            var fields = AddFields(doc, definition, spec, category);
            foreach (var filter in spec.Filters)
            {
                AddFilter(doc, definition, fields[filter.Name], filter, categoryId);
            }

            Sort(definition, spec, fields);
            foreach (var total in spec.Totals)
            {
                var field = fields[total];
                if (!field.CanTotal())
                {
                    throw ToolArgs.Invalid("Revit cannot add up '" + field.GetName() + "': totals takes numbers.");
                }

                field.DisplayType = ScheduleFieldDisplayType.Totals;
            }

            if (spec.Totals.Count > 0)
            {
                definition.ShowGrandTotal = true;
                definition.ShowGrandTotalTitle = true;
                definition.ShowGrandTotalCount = true;
            }

            definition.IsItemized = spec.Itemized;
            if (item.Str("name") is { } name)
            {
                Rename(schedule, name);
            }

            item.ApplySet(new[] { schedule }); // not on its place on the sheet
            return item.Has("sheet") ? new[] { schedule, CreateViewKinds.Put(item, schedule) } : new Element[] { schedule };
        }

        /// <summary>Compares the definition after the commit, and adds the row that tells how much the table holds.</summary>
        public static void Compare(ReadBack.Case c)
        {
            if (!(c.Elements.FirstOrDefault() is ViewSchedule schedule))
            {
                return;
            }

            var (spec, definition, check) = (Spec(c.Item), schedule.Definition, c.Check(schedule));
            var fields = Enumerable.Range(0, definition.GetFieldCount()).Select(definition.GetField).ToList();
            check.Quantity("columns", spec.Fields.Count, fields.Count(f => !f.IsHidden), 0, null);
            check.Quantity("filters", spec.Filters.Count, definition.GetFilterCount(), 0, null);
            check.Quantity("group_by and sort_by", spec.GroupBy.Count + spec.SortBy.Count, definition.GetSortGroupFieldCount(), 0, null);
            check.Quantity("totals", spec.Totals.Count, fields.Count(f => f.DisplayType == ScheduleFieldDisplayType.Totals), 0, null);
            check.Value("itemized", definition.IsItemized == spec.Itemized, spec.Itemized, definition.IsItemized);
            ReadBack.Named(c);

            var elements = new FilteredElementCollector(c.Doc, schedule.Id).GetElementCount();
            var row = new WireObject { { "schedule", Ids.Of(schedule.Id) }, { "elements", elements } };
            try
            {
                if (ScheduleTools.Table(schedule, ShownRows) is { } table)
                {
                    row["data_rows"] = table["data_rows"]; // with the rows of groups and totals
                    row["columns"] = fields.Where(f => !f.IsHidden).Select(f => (object?)f.ColumnHeading).ToList();
                    row["first_rows"] = table["rows"];
                }
            }
            catch (BridgeToolException ex)
            {
                c.Item.Notes.Add("its rows were not read: " + ex.Message);
            }

            if (elements == 0)
            {
                c.Item.Notes.Add("the schedule is empty: " + (spec.Filters.Count > 0 ? "no element passes its filters" : "the model has no element of this category"));
            }

            if (c.Elements.Count > 1 && c.Elements[1] is ScheduleSheetInstance placed && c.Doc.GetElement(placed.OwnerViewId) is ViewSheet sheet && placed.get_BoundingBox(sheet) is { } box)
            {
                var (low, high) = CreateViewKinds.Paper(sheet);
                var unit = c.Item.Unit ?? LengthUnit.Millimeters;
                row["on_sheet"] = new WireObject { { "sheet", sheet.SheetNumber }, { "min", ViewBoxes.Wire(new[] { box.Min.X, box.Min.Y }, unit) }, { "max", ViewBoxes.Wire(new[] { box.Max.X, box.Max.Y }, unit) }, { "units", unit.Name } };
                if (c.Item.Has("points"))
                {
                    var at = c.Item.Points(1, 1)[0];
                    c.Check(placed).Point("point", new[] { at.X, at.Y }, new[] { placed.Point.X, placed.Point.Y });
                }

                if (box.Min.X < low.X || box.Min.Y < low.Y || box.Max.X > high.X || box.Max.Y > high.Y)
                {
                    c.Item.Notes.Add("the table reaches over the edge of sheet '" + sheet.SheetNumber + "': see 'on_sheet' in rows; move it with view_change place {at}, its top left corner");
                }
            }

            c.Item.Rows.Add(row);
        }

        private static ScheduleSpec Spec(CreateItem item)
        {
            var problems = new List<string>();
            var spec = ScheduleSpec.Read(item.Key, problems);
            return problems.Count == 0 ? spec : throw ToolArgs.Invalid(string.Join("; ", problems) + ".");
        }

        /// <summary>The columns, then what only filters or sorts as hidden fields; by the name the caller used.</summary>
        private static Dictionary<string, ScheduleField> AddFields(Document doc, ScheduleDefinition definition, ScheduleSpec spec, WireObject category)
        {
            var possible = definition.GetSchedulableFields();
            var available = possible.Select(f => new KeyValuePair<string, SchedulableField>(ScheduleTools.FieldName(f, doc) ?? string.Empty, f)).Where(f => f.Key.Length > 0).ToList();
            var added = new Dictionary<string, ScheduleField>(StringComparer.OrdinalIgnoreCase);
            foreach (var name in spec.Fields.Concat(spec.Hidden))
            {
                var match = ScheduleTools.Match(available, name)
                    ?? (string.Equals(name, "Count", StringComparison.OrdinalIgnoreCase) ? possible.FirstOrDefault(f => f.FieldType == ScheduleFieldType.Count) : null) // it has another name in other languages
                    ?? throw ScheduleTools.UnknownField(name, available, category);
                added[name] = definition.AddField(match);
            }

            foreach (var name in spec.Hidden)
            {
                added[name].IsHidden = true;
            }

            return added;
        }

        private static void Sort(ScheduleDefinition definition, ScheduleSpec spec, Dictionary<string, ScheduleField> fields)
        {
            foreach (var (name, descending, isGroup) in spec.GroupBy.Select(g => (g, false, true)).Concat(spec.SortBy.Select(s => (s.Name, s.Descending, false))))
            {
                var field = fields[name];
                if (!definition.CanSortByField(field.FieldId))
                {
                    throw ToolArgs.Invalid("Revit cannot sort or group a schedule by '" + field.GetName() + "'.");
                }

                var sorted = new ScheduleSortGroupField(field.FieldId, descending ? ScheduleSortOrder.Descending : ScheduleSortOrder.Ascending);
                if (isGroup && spec.Itemized)
                {
                    sorted.ShowHeader = true;
                    if (spec.Totals.Count > 0)
                    {
                        sorted.ShowFooter = true;
                        sorted.ShowFooterTitle = true;
                        sorted.ShowFooterCount = true;
                    }
                }

                definition.AddSortGroupField(sorted);
            }
        }

        /// <summary>
        /// Adds one filter. Which sort of value a field takes (text, number, element) Revit tells only by refusing the others, so the possible
        /// readings of the value are tried in turn, the likely one first.
        /// </summary>
        private static void AddFilter(Document doc, ScheduleDefinition definition, ScheduleField field, ScheduleCondition condition, ElementId category)
        {
            var refusal = string.Empty;
            foreach (var filter in Readings(doc, field, condition, category))
            {
                try
                {
                    definition.AddFilter(filter);
                    return;
                }
                catch (RevitException ex) when (ex is Autodesk.Revit.Exceptions.ArgumentException or Autodesk.Revit.Exceptions.InvalidOperationException)
                {
                    refusal = ModelEdit.Reason(ex);
                }
            }

            throw ToolArgs.Invalid("the filter " + condition.Op + (condition.Value == null ? string.Empty : " '" + WireValues.AsString(condition.Value) + "'") + " does not fit the field '" + field.GetName() + "'" +
                (refusal.Length == 0 ? "." : ": " + refusal) + (condition.Op is "equals" or "not_equals" ? string.Empty : " Fields that name an element (Level, Type, Family) take only equals and not_equals."));
        }

        private static IEnumerable<ScheduleFilter> Readings(Document doc, ScheduleField field, ScheduleCondition condition, ElementId category)
        {
            var id = field.FieldId;
            if (condition.Op == "exists")
            {
                var wanted = !string.Equals(WireValues.AsString(condition.Value), "false", StringComparison.OrdinalIgnoreCase);
                yield return new ScheduleFilter(id, wanted ? ScheduleFilterType.HasValue : ScheduleFilterType.HasNoValue);
                yield break;
            }

            var type = condition.Op switch
            {
                "not_equals" => ScheduleFilterType.NotEqual,
                "contains" => ScheduleFilterType.Contains,
                "gt" => ScheduleFilterType.GreaterThan,
                "gte" => ScheduleFilterType.GreaterThanOrEqual,
                "lt" => ScheduleFilterType.LessThan,
                "lte" => ScheduleFilterType.LessThanOrEqual,
                _ => ScheduleFilterType.Equal,
            };
            var text = WireValues.AsString(condition.Value)!.Trim();
            var spec = field.GetSpecTypeId();
            if (type != ScheduleFilterType.Contains && spec != null && !spec.Empty() && UnitUtils.IsMeasurableSpec(spec))
            {
                yield return new ScheduleFilter(id, type, Internal(doc, spec, condition, field.GetName()));
                yield break;
            }

            if (type != ScheduleFilterType.Contains)
            {
                foreach (var element in Named(doc, text, category))
                {
                    yield return new ScheduleFilter(id, type, element);
                }

                if (condition.Value is bool yes)
                {
                    yield return new ScheduleFilter(id, type, yes ? 1 : 0);
                }
                else if (int.TryParse(text, System.Globalization.NumberStyles.AllowLeadingSign, System.Globalization.CultureInfo.InvariantCulture, out var whole))
                {
                    yield return new ScheduleFilter(id, type, whole);
                }

                if (!(condition.Value is bool) && double.TryParse(text, System.Globalization.NumberStyles.Float, System.Globalization.CultureInfo.InvariantCulture, out var number))
                {
                    yield return new ScheduleFilter(id, type, number);
                }
            }

            yield return new ScheduleFilter(id, type, text);
        }

        /// <summary>A number in the unit of the project or the one that is named, or a text with its unit, in Revit's internal unit.</summary>
        private static double Internal(Document doc, ForgeTypeId spec, ScheduleCondition condition, string field)
        {
            var quantity = Quantity.Of(doc, spec);
            var text = WireValues.AsString(condition.Value)!.Trim();
            var isNumber = double.TryParse(text, System.Globalization.NumberStyles.Float, System.Globalization.CultureInfo.InvariantCulture, out var number);
            if (quantity == null || (!isNumber && quantity.Parse(text) == null))
            {
                throw ToolArgs.Invalid("the filter value '" + text + "' of '" + field + "' is no number; pass one in the unit of the project, or with units, or as text with its unit (\"300 mm\").");
            }

            if (!isNumber)
            {
                return quantity.Parse(text)!.Value;
            }

            var unit = condition.Unit ?? quantity.ProjectUnit;
            if (unit != quantity.ProjectUnit && !quantity.Units.Contains(unit))
            {
                throw ToolArgs.Invalid("'" + unit + "' is no unit of '" + field + "'. Use one of: " + string.Join(", ", quantity.Units) + ".");
            }

            var (zero, one) = (quantity.FromInternal(0, unit), quantity.FromInternal(1, unit)); // a temperature has an offset
            return (number - zero) / (one - zero);
        }

        /// <summary>The levels, phases, types, families and materials of this name; an id is that element.</summary>
        private static IEnumerable<ElementId> Named(Document doc, string text, ElementId category)
        {
            bool Is(string? name) => string.Equals(name, text, StringComparison.OrdinalIgnoreCase);
            IEnumerable<Element> All(Type t) => new FilteredElementCollector(doc).OfClass(t);
            return All(typeof(Level)).Concat(All(typeof(Phase)))
                .Concat(new FilteredElementCollector(doc).OfCategoryId(category).WhereElementIsElementType())
                .Concat(All(typeof(Family))).Concat(All(typeof(Material)))
                .Where(e => Is(Describe.SafeName(e)) || (e is ElementType type && Is(Find.TypeName(type)))).Select(e => e.Id).ToList();
        }

        private static void Rename(ViewSchedule schedule, string name)
        {
            var others = new FilteredElementCollector(schedule.Document).OfClass(typeof(ViewSchedule)).Cast<ViewSchedule>();
            if (others.FirstOrDefault(s => s.Id != schedule.Id && !s.IsTemplate && string.Equals(s.Name, name, StringComparison.OrdinalIgnoreCase)) is { } taken)
            {
                throw new BridgeToolException(GatewayErrorCodes.Conflict, "A schedule named '" + taken.Name + "' exists (id " + Ids.Of(taken.Id) + "). Pass another name, or delete that one with model_transform_elements.");
            }

            try
            {
                schedule.Name = name;
            }
            catch (Autodesk.Revit.Exceptions.ArgumentException ex)
            {
                throw ToolArgs.Invalid("Revit refused the name '" + name + "': " + ModelEdit.Reason(ex));
            }
        }
    }
}
