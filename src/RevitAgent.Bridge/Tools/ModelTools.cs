namespace RevitAgent.Bridge.Tools
{
    using System;
    using System.Collections.Generic;
    using System.Globalization;
    using System.Linq;
    using Autodesk.Revit.DB;
    using RevitAgent.Contracts.Bridge;
    using RevitAgent.Contracts.Bridge.Wire;
    using RevitAgent.Contracts.Protocol;

    /// <summary>model_list_categories, model_query_elements, model_get_element, model_list_views, model_get_warnings.</summary>
    internal static class ModelTools
    {
        private static readonly string[] ClassNamespaces =
        {
            "Autodesk.Revit.DB.", "Autodesk.Revit.DB.Architecture.", "Autodesk.Revit.DB.Mechanical.", "Autodesk.Revit.DB.Plumbing.",
            "Autodesk.Revit.DB.Electrical.", "Autodesk.Revit.DB.Structure.", "Autodesk.Revit.DB.Analysis.",
        };

        private static readonly Dictionary<string, ViewType[]> ViewKinds = new Dictionary<string, ViewType[]>(StringComparer.OrdinalIgnoreCase)
        {
            { "floor_plan", new[] { ViewType.FloorPlan } },
            { "ceiling_plan", new[] { ViewType.CeilingPlan } },
            { "structural_plan", new[] { ViewType.EngineeringPlan } },
            { "area_plan", new[] { ViewType.AreaPlan } },
            { "section", new[] { ViewType.Section } },
            { "detail", new[] { ViewType.Detail } },
            { "elevation", new[] { ViewType.Elevation } },
            { "3d", new[] { ViewType.ThreeD } },
            { "schedule", new[] { ViewType.Schedule, ViewType.ColumnSchedule, ViewType.PanelSchedule } },
            { "sheet", new[] { ViewType.DrawingSheet } },
            { "legend", new[] { ViewType.Legend } },
            { "drafting", new[] { ViewType.DraftingView } },
            { "walkthrough", new[] { ViewType.Walkthrough } },
            { "rendering", new[] { ViewType.Rendering } },
            { "report", new[] { ViewType.Report, ViewType.CostReport, ViewType.LoadsReport, ViewType.PresureLossReport } },
        };

        private static readonly HashSet<ViewType> HiddenViewTypes = new HashSet<ViewType>
        {
            ViewType.ProjectBrowser, ViewType.SystemBrowser, ViewType.Internal, ViewType.Undefined,
        };

        public static object? ListCategories(ToolContext ctx)
        {
            var doc = ctx.Document();
            var args = ctx.Args;
            var nameContains = args.Str("name_contains");
            var typeArg = args.Str("type");
            var typeFilter = typeArg == null ? null : ToolInput.CategoryType(typeArg) ?? throw ToolArgs.Invalid(
                "Unknown category type '" + typeArg + "'. Use one of: " + string.Join(", ", ToolInput.CategoryTypes) + ".");
            var limit = args.Limit();
            var schedulable = new HashSet<long>(ViewSchedule.GetValidCategoriesForSchedule().Select(Ids.Of));
            var all = new List<WireObject>();
            foreach (Category c in doc.Settings.Categories)
            {
                if (nameContains != null && c.Name.IndexOf(nameContains, StringComparison.OrdinalIgnoreCase) < 0)
                {
                    continue;
                }

                var type = c.CategoryType.ToString().ToLowerInvariant();
                if (typeFilter != null && type != typeFilter)
                {
                    continue;
                }

                var id = Ids.Of(c.Id);
                all.Add(new WireObject
                {
                    { "id", id },
                    { "name", c.Name },
                    { "builtin", Ids.BuiltInCategoryName(c.Id) },
                    { "type", type },
                    { "schedulable", schedulable.Contains(id) },
                    { "allows_bound_parameters", c.AllowsBoundParameters },
                    { "subcategory_count", c.SubCategories?.Size ?? 0 },
                });
            }

            all.Sort((a, b) => string.Compare((string?)a["name"], (string?)b["name"], StringComparison.OrdinalIgnoreCase));
            return new WireObject
            {
                { "total", all.Count },
                { "returned", Math.Min(limit, all.Count) },
                { "categories", all.Take(limit).ToList() },
            };
        }

        public static object? QueryElements(ToolContext ctx)
        {
            var doc = ctx.Document();
            var args = ctx.Args;
            var categoryKey = args.Str("category");
            var className = args.Str("class");
            var request = QueryRequest.Read(args.Raw);
            var anyKind = categoryKey == null && className == null;
            if (anyKind && !request.Filters.Any(f => f.Name == ElementSource.Key))
            {
                throw ToolArgs.Invalid("Pass 'category' (e.g. OST_Levels or a display name like 'Walls') and/or 'class' (e.g. Wall, FamilyInstance). Category names are OST_* values such as OST_Walls.");
            }

            var offset = args.Offset();
            var includeTypes = args.Bool("include_types", false);
            var fields = args.List("fields").Select(WireValues.AsString).Where(s => !string.IsNullOrWhiteSpace(s)).Select(s => s!).ToList();
            var table = QueryTable.For(args.Raw["format"], fields);
            var limit = request.Summarize && fields.Count == 0 && !args.Has("limit") ? 0 : args.Limit(); // totals alone need no list of elements
            var memberPaths = request.UsesMemberPaths || fields.Any(MemberPath.IsMemberPath) ? MemberReader.ForCall(ctx, doc) : null;
            var reader = new QueryReader(doc, memberPaths);
            var totals = new QueryTotals(request.GroupBy, request.Totals);

            var viewIdArg = args.Long("view_id");
            var collector = viewIdArg.HasValue ? new FilteredElementCollector(doc, Ids.Make(viewIdArg.Value)) : new FilteredElementCollector(doc);
            WireObject? categoryInfo = null;
            if (categoryKey != null)
            {
                var (categoryId, info) = ResolveCategory(doc, categoryKey);
                categoryInfo = info;
                collector = collector.OfCategoryId(categoryId);
            }

            Type? postFilterType = null;
            if (className != null)
            {
                var type = ResolveElementClass(className) ?? throw new BridgeToolException(
                    GatewayErrorCodes.NotFound,
                    "Unknown element class '" + className + "'. Use a Revit API class name such as Wall, Floor, FamilyInstance, Level, Grid, View, ViewSchedule, Room.");
                try
                {
                    collector = collector.OfClass(type);
                }
                catch (Autodesk.Revit.Exceptions.ArgumentException)
                {
                    postFilterType = type; // e.g. Room: not a native OfClass type, filter in memory

                    // Revit refuses to iterate a collector with no filter (include_types, no category or view): pass everything.
                    collector = collector.WherePasses(new LogicalOrFilter(new ElementIsElementTypeFilter(false), new ElementIsElementTypeFilter(true)));
                }
            }

            if (!includeTypes)
            {
                collector = collector.WhereElementIsNotElementType();
            }

            var total = 0;
            var items = new List<object?>();
            foreach (var e in collector)
            {
                if ((postFilterType != null && !postFilterType.IsInstanceOfType(e)) || (anyKind && !SourceStore.NeedsOne(e)))
                {
                    continue;
                }

                if (!request.Filters.All(f => f.Matches(reader.Needed(e, f.Name))))
                {
                    continue;
                }

                total++;
                if (request.Summarize)
                {
                    totals.Add(Ids.Of(e.Id), request.GroupBy.Select(g => reader.Key(e, g)).ToList(), request.Totals.Select(t => reader.Needed(e, t)).ToList());
                    reader.Watch(e);
                }

                if (total <= offset || (table?.Count ?? items.Count) >= limit || table?.Stopped == true)
                {
                    continue;
                }

                if (table != null)
                {
                    table.Add(Ids.Of(e.Id), Describe.SafeName(e), f => reader.Value(e, f), f => (WireObject)reader.Field(e, f)!);
                    continue;
                }

                var o = Describe.Brief(e);
                var typeId = e.GetTypeId();
                if (typeId != null && typeId != ElementId.InvalidElementId)
                {
                    o["type_id"] = Ids.Of(typeId);
                }

                if (fields.Count > 0)
                {
                    var values = new WireObject();
                    foreach (var f in fields)
                    {
                        values[f] = reader.Field(e, f);
                    }

                    o["fields"] = values;
                }

                items.Add(o);
            }

            var result = new WireObject
            {
                { "total", total },
                { "offset", offset },
                { "returned", table?.Count ?? items.Count },
                { "truncated", limit > 0 && offset + (table?.Count ?? items.Count) < total }, // no list was asked for: nothing to page through
            };
            if (request.Summarize)
            {
                result["summary"] = totals.ToWire(); // before the elements: a long answer is cut at its end
            }

            if (table != null)
            {
                table.WriteTo(result);
            }
            else
            {
                result["elements"] = items;
            }

            if (categoryInfo != null)
            {
                result["category"] = categoryInfo;
            }

            if (fields.Count > 0 && table == null)
            {
                result["units_note"] = "Numbers to use: display_number in unit_id, metric in metric_unit. value is Revit's internal unit (feet, square feet, radians); display is rounded text.";
            }

            if (memberPaths != null && table == null)
            {
                result["member_paths_note"] = MemberReader.UnitsNote;
            }

            var notes = request.Filters.Select(f => f.Note()).OfType<string>().Concat(reader.Notes()).Concat(table?.Notes(offset) ?? new string[0])
                .Concat(fields.Where(f => items.Count > 0 && items.All(i => ((WireObject)((WireObject)i!)["fields"]!)[f] == null))
                    .Select(f => "Field '" + f + "': none of the listed elements has it, nor has their type."))
                .ToList();
            if (notes.Count > 0)
            {
                result["notes"] = notes;
            }

            return result;
        }

        public static object? GetElement(ToolContext ctx)
        {
            var doc = ctx.Document();
            var args = ctx.Args;
            var id = args.Long("id");
            var uniqueId = args.Str("unique_id");
            Element? e;
            if (id.HasValue)
            {
                e = doc.GetElement(Ids.Make(id.Value));
            }
            else if (uniqueId != null)
            {
                e = doc.GetElement(uniqueId);
            }
            else
            {
                throw ToolArgs.Invalid("Pass 'id' (integer element id) or 'unique_id'.");
            }

            if (e == null)
            {
                throw new BridgeToolException(GatewayErrorCodes.NotFound, "No element " + (id.HasValue ? "with id " + id.Value : "with unique_id '" + uniqueId + "'") + " in '" + doc.Title + "'.");
            }

            var o = Describe.Brief(e);
            o["category"] = Describe.Category(e.Category);
            var typeId = e.GetTypeId();
            Element? typeElement = null;
            if (typeId != null && typeId != ElementId.InvalidElementId)
            {
                typeElement = doc.GetElement(typeId);
                o["type"] = new WireObject { { "id", Ids.Of(typeId) }, { "name", typeElement == null ? null : Describe.SafeName(typeElement) } };
            }

            if (e.LevelId != null && e.LevelId != ElementId.InvalidElementId)
            {
                o["level"] = new WireObject { { "id", Ids.Of(e.LevelId) }, { "name", doc.GetElement(e.LevelId) is Element lvl ? Describe.SafeName(lvl) : null } };
            }

            if (e.OwnerViewId != null && e.OwnerViewId != ElementId.InvalidElementId)
            {
                o["owner_view_id"] = Ids.Of(e.OwnerViewId);
            }

            if (doc.IsWorkshared)
            {
                try
                {
                    o["workset"] = doc.GetWorksetTable().GetWorkset(e.WorksetId)?.Name;
                }
                catch (Exception)
                {
                }
            }

            o["location"] = Location(e);
            try
            {
                var bb = e.get_BoundingBox(null);
                if (bb != null)
                {
                    o["bounding_box"] = new WireObject { { "min", FeetAndMm(bb.Min) }, { "max", FeetAndMm(bb.Max) } };
                }
            }
            catch (Exception)
            {
            }

            o["source"] = SourceStore.Read(e);
            o["parameters"] = Parameters(e, doc);
            if (NetworkCalculation.Avoids(e))
            {
                o["parameters_note"] = NetworkCalculation.WhyNot(doc) + " Until then parameters that only the family of the element has are missing here.";
            }

            if (args.Bool("include_type_parameters", false) && typeElement != null)
            {
                o["type_parameters"] = Parameters(typeElement, doc);
            }

            o["units_note"] = "Coordinates and raw double values are Revit internal units (feet, radians), 'mm' and 'rotation_deg' beside them are not. Of a parameter use display_number in unit_id; 'display' is rounded text.";
            return o;
        }

        public static object? ListViews(ToolContext ctx)
        {
            var doc = ctx.Document();
            var args = ctx.Args;
            var typeKey = args.Str("type");
            ViewType[]? wanted = null;
            if (typeKey != null && !ViewKinds.TryGetValue(typeKey, out wanted))
            {
                throw ToolArgs.Invalid("Unknown view type '" + typeKey + "'. Use one of: " + string.Join(", ", ViewKinds.Keys) + ".");
            }

            var nameContains = args.Str("name_contains");
            var includeTemplates = args.Bool("include_templates", false);
            var limit = args.Limit();
            var activeId = ctx.IsActive(doc) ? ctx.App.ActiveUIDocument?.ActiveView?.Id : null;
            var all = new List<WireObject>();
            foreach (View v in new FilteredElementCollector(doc).OfClass(typeof(View)))
            {
                if (v.IsTemplate && !includeTemplates)
                {
                    continue;
                }

                if (wanted != null ? Array.IndexOf(wanted, v.ViewType) < 0 : HiddenViewTypes.Contains(v.ViewType))
                {
                    continue;
                }

                if (v is ViewSchedule vs && (vs.IsTitleblockRevisionSchedule || vs.IsInternalKeynoteSchedule))
                {
                    continue;
                }

                if (nameContains != null && v.Name.IndexOf(nameContains, StringComparison.OrdinalIgnoreCase) < 0)
                {
                    continue;
                }

                var o = new WireObject
                {
                    { "id", Ids.Of(v.Id) },
                    { "name", v.Name },
                    { "kind", KindOf(v.ViewType) },
                    { "view_type", v.ViewType.ToString() },
                    { "is_template", v.IsTemplate },
                    { "is_active", activeId != null && v.Id == activeId },
                };
                if (v.GenLevel != null)
                {
                    o["level"] = v.GenLevel.Name;
                }

                if (v is ViewSheet sheet)
                {
                    o["sheet_number"] = sheet.SheetNumber;
                }

                all.Add(o);
            }

            all.Sort((a, b) =>
            {
                var k = string.Compare((string?)a["kind"], (string?)b["kind"], StringComparison.Ordinal);
                return k != 0 ? k : string.Compare((string?)a["name"], (string?)b["name"], StringComparison.OrdinalIgnoreCase);
            });
            return new WireObject
            {
                { "total", all.Count },
                { "returned", Math.Min(limit, all.Count) },
                { "views", all.Take(limit).ToList() },
            };
        }

        public static object? GetWarnings(ToolContext ctx)
        {
            var doc = ctx.Document();
            var limit = ctx.Args.Limit();
            var warnings = doc.GetWarnings();
            var items = new List<object?>();
            foreach (var w in warnings)
            {
                if (items.Count >= limit)
                {
                    break;
                }

                items.Add(new WireObject
                {
                    { "description", w.GetDescriptionText() },
                    { "severity", w.GetSeverity().ToString() },
                    { "failing_ids", w.GetFailingElements().Select(Ids.Of).ToList() },
                    { "additional_ids", w.GetAdditionalElements().Select(Ids.Of).ToList() },
                    { "definition_guid", w.GetFailureDefinitionId()?.Guid.ToString() },
                });
            }

            return new WireObject { { "total", warnings.Count }, { "returned", items.Count }, { "warnings", items } };
        }

        /// <summary>Resolves OST_* names (BuiltInCategory) or category display names.</summary>
        public static (ElementId Id, WireObject Info) ResolveCategory(Document doc, string key)
        {
            if (key.StartsWith("OST_", StringComparison.OrdinalIgnoreCase))
            {
                if (Enum.TryParse(key, true, out BuiltInCategory bic) && Enum.IsDefined(typeof(BuiltInCategory), bic))
                {
                    Category? cat = null;
                    try
                    {
                        cat = Category.GetCategory(doc, bic);
                    }
                    catch (Exception)
                    {
                    }

                    var id = cat?.Id ?? Ids.Make(Convert.ToInt64(bic, CultureInfo.InvariantCulture));
                    return (id, new WireObject { { "id", Ids.Of(id) }, { "name", cat?.Name }, { "builtin", bic.ToString() } });
                }

                throw new BridgeToolException(GatewayErrorCodes.NotFound, "Unknown BuiltInCategory '" + key + "'. Pass an OST_* name such as OST_Walls or a category display name.");
            }

            foreach (Category c in doc.Settings.Categories)
            {
                if (string.Equals(c.Name, key, StringComparison.OrdinalIgnoreCase))
                {
                    return (c.Id, Describe.Category(c)!);
                }
            }

            throw new BridgeToolException(GatewayErrorCodes.NotFound, "No category named '" + key + "' in this model. Display names are localized: pass a BuiltInCategory such as OST_Walls instead.");
        }

        public static Type? ResolveElementClass(string name)
        {
            var asm = typeof(Element).Assembly;
            if (name.IndexOf('.') >= 0)
            {
                var direct = asm.GetType(name, false, true);
                return direct != null && typeof(Element).IsAssignableFrom(direct) ? direct : null;
            }

            foreach (var ns in ClassNamespaces)
            {
                var t = asm.GetType(ns + name, false, true);
                if (t != null && typeof(Element).IsAssignableFrom(t))
                {
                    return t;
                }
            }

            return null;
        }

        public static string KindOf(ViewType t)
        {
            foreach (var kv in ViewKinds)
            {
                if (Array.IndexOf(kv.Value, t) >= 0)
                {
                    return kv.Key;
                }
            }

            return "other";
        }

        private static List<object?> Parameters(Element e, Document doc)
        {
            var list = new List<WireObject>();
            foreach (var p in ParameterReader.All(e))
            {
                try
                {
                    list.Add(ParameterReader.Full(p, doc));
                }
                catch (Exception)
                {
                    // skip unreadable parameters
                }
            }

            if (NetworkCalculation.Avoids(e))
            {
                list.AddRange(QuietParameters.Of(e).Results.Select(r => new WireObject
                {
                    { "name", r.Name }, { "value", null }, { "display", null }, { "has_value", false }, { "note", NetworkCalculation.Short(doc) }, { "builtin", r.BuiltIn.ToString() },
                }));
            }

            list.Sort((a, b) => string.Compare((string?)a["name"], (string?)b["name"], StringComparison.OrdinalIgnoreCase));
            return list.Cast<object?>().ToList();
        }

        /// <summary>A point in feet with millimetres alongside, as the member paths give it.</summary>
        private static WireObject FeetAndMm(XYZ p)
        {
            var o = Describe.Xyz(p);
            o["mm"] = new WireObject { { "x", MemberUnits.Mm(p.X) }, { "y", MemberUnits.Mm(p.Y) }, { "z", MemberUnits.Mm(p.Z) } };
            return o;
        }

        private static WireObject? Location(Element e)
        {
            try
            {
                switch (e.Location)
                {
                    case LocationPoint lp:
                        var point = new WireObject { { "kind", "point" }, { "point", FeetAndMm(lp.Point) } };
                        try
                        {
                            point["rotation"] = Describe.Round(lp.Rotation);
                            point["rotation_deg"] = Describe.Round(lp.Rotation * 180 / Math.PI);
                        }
                        catch (Exception)
                        {
                        }

                        return point;
                    case LocationCurve lc when lc.Curve != null && lc.Curve.IsBound:
                        return new WireObject
                        {
                            { "kind", "curve" },
                            { "start", FeetAndMm(lc.Curve.GetEndPoint(0)) },
                            { "end", FeetAndMm(lc.Curve.GetEndPoint(1)) },
                            { "length", Describe.Round(lc.Curve.Length) },
                            { "length_mm", MemberUnits.Mm(lc.Curve.Length) },
                        };
                    default:
                        return null;
                }
            }
            catch (Exception)
            {
                return null;
            }
        }
    }
}
