namespace RevitAgent.Bridge.Tools
{
    using System;
    using System.Collections.Generic;
    using System.Globalization;
    using System.Linq;
    using Autodesk.Revit.DB;
    using Autodesk.Revit.DB.Mechanical;
    using RevitAgent.Contracts.Bridge;
    using RevitAgent.Contracts.Bridge.Wire;
    using RevitAgent.Contracts.Protocol;

    /// <summary>The kinds of model_create_elements that make drawings: view, sheet, viewport, tag and text.</summary>
    internal static class CreateViewKinds
    {
        public static readonly Dictionary<string, Func<CreateItem, IEnumerable<Element>>> Handlers = new Dictionary<string, Func<CreateItem, IEnumerable<Element>>>
        {
            { "view", item => new[] { NewView(item) } },
            { "sheet", item => new[] { NewSheet(item) } },
            { "viewport", item => new[] { PlaceView(item) } },
            { "tag", NewTags },
            { "text", item => new[] { NewText(item) } },
        };

        private const double Meter = 1 / 0.3048;
        private const int MaxListed = 10;

        /// <summary>Tag categories that are not bound to one category of elements.</summary>
        private static readonly BuiltInCategory[] AnyCategoryTags = { BuiltInCategory.OST_MultiCategoryTags, BuiltInCategory.OST_MaterialTags, BuiltInCategory.OST_KeynoteTags };

        private static readonly Dictionary<string, ViewDuplicateOption> Duplicates = new Dictionary<string, ViewDuplicateOption>
        {
            { "duplicate", ViewDuplicateOption.Duplicate },
            { "duplicate_with_detailing", ViewDuplicateOption.WithDetailing },
            { "duplicate_as_dependent", ViewDuplicateOption.AsDependent },
        };

        private static View NewView(CreateItem item)
        {
            var kind = item.Str("view_type")?.ToLowerInvariant();
            var view = kind switch
            {
                "floor_plan" => NewPlan(item, ViewFamily.FloorPlan, ElementTypeGroup.ViewTypeFloorPlan),
                "ceiling_plan" => NewPlan(item, ViewFamily.CeilingPlan, ElementTypeGroup.ViewTypeCeilingPlan),
                "structural_plan" => NewPlan(item, ViewFamily.StructuralPlan, ElementTypeGroup.ViewTypeStructuralPlan),
                "3d" => View3D.CreateIsometric(item.Doc, ViewTypeId(item, ViewFamily.ThreeDimensional, ElementTypeGroup.ViewType3D)),
                "section" => NewSection(item),
                "drafting" => ViewDrafting.Create(item.Doc, ViewTypeId(item, ViewFamily.Drafting, ElementTypeGroup.ViewTypeDrafting)),
                _ when kind != null && Duplicates.ContainsKey(kind) => Duplicate(item, kind),
                _ => throw ToolArgs.Invalid((kind == null ? "Missing 'view_type'" : "Unknown view_type '" + kind + "'") + ". Use one of: " + string.Join(", ", EditVocabulary.CreateViewTypes) + "."),
            };
            if (item.Str("name") is { } name)
            {
                try
                {
                    view.Name = name;
                }
                catch (Autodesk.Revit.Exceptions.ArgumentException ex)
                {
                    throw Refused(view, "name", name, v => v.Name, ex);
                }
            }

            return view;
        }

        private static View NewPlan(CreateItem item, ViewFamily family, ElementTypeGroup group)
        {
            var level = Find.Level(item.Doc, item.Key("level"));
            return ViewPlan.Create(item.Doc, ViewTypeId(item, family, group), level.Id);
        }

        /// <summary>
        /// A section along the line from point 1 to point 2, looking to the left of it as in Revit's own command: a line drawn from
        /// left to right in plan looks up, and point 1 is at the left of the view. Points with different z give its bottom and top.
        /// </summary>
        private static View NewSection(CreateItem item)
        {
            var doc = item.Doc;
            var points = item.Points(2, 2);
            var tolerance = doc.Application.ShortCurveTolerance;
            var line = new XYZ(points[1].X - points[0].X, points[1].Y - points[0].Y, 0);
            var length = line.GetLength();
            if (length < tolerance)
            {
                throw ToolArgs.Invalid("The two 'points' of a section are the ends of its line in plan; they must differ in x or y.");
            }

            var bottom = Math.Min(points[0].Z, points[1].Z);
            var top = Math.Max(points[0].Z, points[1].Z);
            var heights = string.Empty;
            if (top - bottom < tolerance)
            {
                var levels = new FilteredElementCollector(doc).OfClass(typeof(Level)).Cast<Level>().Select(l => l.ProjectElevation).DefaultIfEmpty(0).ToList();
                bottom = levels.Min() - Meter;
                top = levels.Max() + (4 * Meter);
                heights = " (1 m below the lowest to 4 m above the highest level; for other heights give the two points different z)";
            }

            // CreateSection looks along the box's +Z, from Min.Z (cut plane) to Max.Z (far clip); with Y up its X runs from right to left.
            var transform = Transform.Identity;
            transform.Origin = Center(points[0], points[1]);
            transform.BasisX = -line.Normalize();
            transform.BasisY = XYZ.BasisZ;
            transform.BasisZ = transform.BasisX.CrossProduct(transform.BasisY);
            var depth = 3 * Meter;
            var box = new BoundingBoxXYZ { Transform = transform, Min = new XYZ(-length / 2, bottom, 0), Max = new XYZ(length / 2, top, depth) };
            var view = ViewSection.CreateSection(doc, ViewTypeId(item, ViewFamily.Section, ElementTypeGroup.ViewTypeSection), box);
            item.Notes.Add(
                "the section looks to the left of the line from point 1 to point 2 (a line drawn left to right looks up); bottom " + Number(item, bottom) + ", top " + Number(item, top) +
                " " + UnitName(item) + heights + "; depth " + Number(item, depth) + " " + UnitName(item) + " (change it with set {\"VIEWER_BOUND_OFFSET_FAR\": \"5 m\"})");
            return view;
        }

        private static View Duplicate(CreateItem item, string how)
        {
            var source = Find.View(item.Doc, item.Key("view"));
            if (!source.CanViewBeDuplicated(Duplicates[how]))
            {
                var possible = Duplicates.Where(d => source.CanViewBeDuplicated(d.Value)).Select(d => d.Key).ToList();
                throw ToolArgs.Invalid("Revit cannot make a " + how + " of " + Label(source) + ". Possible for this view: " + (possible.Count == 0 ? "none" : string.Join(", ", possible)) + ".");
            }

            return (View)item.Doc.GetElement(source.Duplicate(Duplicates[how]));
        }

        private static ElementId ViewTypeId(CreateItem item, ViewFamily family, ElementTypeGroup group) =>
            Choose(item, family + " view type", Find.Types(item.Doc, null, typeof(ViewFamilyType)).Where(t => ((ViewFamilyType)t).ViewFamily == family), item.Doc.GetDefaultElementTypeId(group)).Id;

        private static View NewSheet(CreateItem item)
        {
            var doc = item.Doc;
            var blocks = Find.Types(doc, BuiltInCategory.OST_TitleBlocks, typeof(FamilySymbol)).ToList();
            var blockId = ElementId.InvalidElementId;
            if (blocks.Count > 0 || item.Has("type"))
            {
                var mostUsed = new FilteredElementCollector(doc).OfCategory(BuiltInCategory.OST_TitleBlocks).WhereElementIsNotElementType()
                    .GroupBy(b => b.GetTypeId()).OrderByDescending(g => g.Count()).FirstOrDefault()?.Key;
                var block = (FamilySymbol)Choose(item, "title block", blocks, mostUsed);
                Activate(block);
                blockId = block.Id;
            }
            else
            {
                item.Notes.Add("no title block is loaded: the sheet has none");
            }

            var sheet = ViewSheet.Create(doc, blockId);
            if (item.Str("number") is { } number)
            {
                try
                {
                    sheet.SheetNumber = number;
                }
                catch (Autodesk.Revit.Exceptions.ArgumentException ex)
                {
                    throw Refused(sheet, "number", number, v => (v as ViewSheet)?.SheetNumber, ex);
                }
            }
            else
            {
                item.Notes.Add("number not given: Revit chose '" + sheet.SheetNumber + "'");
            }

            // ViewSheet.Name refuses a name that another sheet has; the parameter accepts it, as the user interface does.
            if (item.Str("name") is { } name && !sheet.get_Parameter(BuiltInParameter.SHEET_NAME).Set(name))
            {
                throw ToolArgs.Invalid("Revit refused the sheet name '" + name + "'.");
            }

            return sheet;
        }

        /// <summary>Puts a view on a sheet, centered on the point; a schedule by its top-left corner, because its size is only final after the commit.</summary>
        private static Element PlaceView(CreateItem item) => Put(item, Find.View(item.Doc, item.Key("view")));

        /// <summary>The same for a view that the item itself made.</summary>
        internal static Element Put(CreateItem item, View view)
        {
            var doc = item.Doc;
            var sheet = Find.Sheet(doc, item.Key("sheet"));
            doc.Regenerate(); // a sheet or view made in this call has no extents yet
            var (min, max) = Paper(sheet);
            var given = item.Has("points");
            var at = given ? item.Points(1, 1)[0] : Center(min, max);
            var paper = "; the sheet is " + Range(item, min, max) + (given ? string.Empty : "; points not given: put in the middle of the sheet");
            if (view is ViewSchedule)
            {
                var table = ScheduleSheetInstance.Create(doc, sheet.Id, view.Id, at);
                if (!given)
                {
                    doc.Regenerate();
                    if (table.get_BoundingBox(sheet) is { } b)
                    {
                        table.Point += at - Center(b.Min, b.Max);
                    }
                }

                item.Notes.Add("the top-left corner of the schedule is at " + Corner(item, table.Point) + " " + UnitName(item) + paper);
                return table;
            }

            if (!Viewport.CanAddViewToSheet(doc, sheet.Id, view.Id))
            {
                throw CannotPlace(sheet, view);
            }

            var viewport = Viewport.Create(doc, sheet.Id, view.Id, at)
                ?? throw ToolArgs.Invalid("Revit made no viewport for " + Label(view) + ", as it does when a view is empty. Create something in the view first (items run in order).");
            doc.Regenerate();
            var box = viewport.GetBoxOutline();
            item.Notes.Add("the view covers " + Range(item, box.MinimumPoint, box.MaximumPoint) + paper);
            return viewport;
        }

        private static BridgeToolException CannotPlace(ViewSheet sheet, View view)
        {
            var doc = sheet.Document;
            var other = new FilteredElementCollector(doc).OfClass(typeof(Viewport)).Cast<Viewport>()
                .Where(p => p.ViewId == view.Id).OrderByDescending(p => p.SheetId == sheet.Id).Select(p => doc.GetElement(p.SheetId)).OfType<ViewSheet>().FirstOrDefault();
            return other != null
                ? new BridgeToolException(
                    GatewayErrorCodes.Conflict,
                    Label(view) + " is already on sheet '" + other.SheetNumber + " - " + other.Name + "' and cannot be placed again. Duplicate it first (kind view, view_type duplicate_with_detailing, view " +
                    Ids.Of(view.Id) + ") and place the copy.")
                : ToolArgs.Invalid("Revit cannot put " + Label(view) + " on " + (sheet.IsPlaceholder ? "the placeholder sheet '" : "sheet '") + sheet.SheetNumber + "'.");
        }

        /// <summary>The extents of the sheet's title block, else of whatever is on the sheet (zeros when it is empty), in sheet coordinates.</summary>
        internal static (XYZ Min, XYZ Max) Paper(ViewSheet sheet)
        {
            var block = new FilteredElementCollector(sheet.Document).OwnedByView(sheet.Id).OfCategory(BuiltInCategory.OST_TitleBlocks).FirstElement();
            if (block?.get_BoundingBox(sheet) is { } box)
            {
                return (box.Min, box.Max);
            }

            var outline = sheet.Outline;
            return (new XYZ(outline.Min.U, outline.Min.V, 0), new XYZ(outline.Max.U, outline.Max.V, 0));
        }

        /// <summary>One tag per element, head on the given point (one per element) or the element's middle, without leader.</summary>
        private static IEnumerable<Element> NewTags(CreateItem item)
        {
            var doc = item.Doc;
            var view = Find.View(doc, item.Key("view"));
            if (view is View3D { IsLocked: false } or View3D { IsPerspective: true })
            {
                throw new BridgeToolException(
                    GatewayErrorCodes.Conflict,
                    "Revit tags elements in a 3D view only when it is locked and not a perspective, and '" + view.Name + "' is not such a view. Lock it (view control bar: Save Orientation and Lock View) or use a plan or section view.");
            }

            var ids = item.IdList("element").Distinct().ToList();
            if (ids.Count == 0)
            {
                throw ToolArgs.Invalid("Missing 'element': the id, or a list of ids, of the element(s) to tag.");
            }

            var heads = item.Has("points") ? item.Points(ids.Count, ids.Count) : null;
            var type = item.Has("type") ? TagType(item) : null;
            var misfits = new Dictionary<string, string?>(); // per category: why the given type does not fit
            doc.Regenerate(); // a view made or changed in this call has no graphics yet
            var problems = new List<(long Id, string Reason)>();
            var elements = ids.Select(id => doc.GetElement(Ids.Make(id))).ToList();
            var visible = Visible(view, elements.Where(e => e != null).Select(e => e.Id).ToList());
            var targets = new List<(Element Element, XYZ Head)>();
            for (var i = 0; i < ids.Count; i++)
            {
                var e = elements[i];
                if (e == null)
                {
                    problems.Add((ids[i], "no element has this id"));
                }
                else if (!visible.Contains(e.Id))
                {
                    problems.Add((ids[i], "not visible in " + Label(view) + ", so its tag would not show either (model_query_elements with view_id " + Ids.Of(view.Id) + " lists what the view shows)"));
                }
                else if ((heads?[i] ?? Middle(e, view)) is { } head)
                {
                    targets.Add((e, head));
                }
                else
                {
                    problems.Add((ids[i], "has no geometry to put a tag on; pass 'points'"));
                }
            }

            var tags = new List<Element>();
            foreach (var (e, head) in targets)
            {
                if (type != null)
                {
                    var category = e.Category?.Name ?? string.Empty;
                    if (!misfits.TryGetValue(category, out var misfit))
                    {
                        misfits[category] = misfit = Misfit(view, e, type, head);
                    }

                    if (misfit != null)
                    {
                        problems.Add((Ids.Of(e.Id), misfit));
                        continue;
                    }
                }

                try
                {
                    if (NewTag(view, e, type, head) is { } tag)
                    {
                        tags.Add(tag);
                    }
                    else
                    {
                        problems.Add((Ids.Of(e.Id), NoTagFamily(e)));
                    }
                }
                catch (Autodesk.Revit.Exceptions.ApplicationException ex)
                {
                    var with = type == null ? string.Empty : " with '" + Find.TypeName(type) + "' (leave 'type' out for the default tag)";
                    problems.Add((Ids.Of(e.Id), "Revit cannot tag category '" + e.Category?.Name + "'" + with + ": " + ModelEdit.Reason(ex)));
                }
            }

            if (problems.Count > 0)
            {
                throw ToolArgs.Invalid(string.Join("; ", problems.GroupBy(p => p.Reason, p => p.Id).Take(MaxListed).Select(g =>
                    "element " + string.Join(", ", g.Take(MaxListed)) + (g.Count() > MaxListed ? " (+" + (g.Count() - MaxListed) + " more)" : string.Empty) + ": " + g.Key)));
            }

            if (type == null)
            {
                item.Notes.Add("type not given: used '" + string.Join("', '", tags.Select(t => doc.GetElement(t.GetTypeId())).OfType<ElementType>().Select(Find.TypeName).Distinct()) + "'");
            }

            if (heads == null)
            {
                item.Notes.Add("points not given: each tag is in the middle of its element");
            }

            return tags;
        }

        /// <summary>The ones of <paramref name="ids"/> the view shows. Revit accepts a tag on a hidden element, but the tag stays invisible.</summary>
        internal static HashSet<ElementId> Visible(View view, ICollection<ElementId> ids) =>
            ids.Count == 0 ? new HashSet<ElementId>() : new HashSet<ElementId>(new FilteredElementCollector(view.Document, view.Id).WherePasses(new ElementIdSetFilter(ids)).ToElementIds());

        /// <summary>The tag type named by <c>type</c>. Every annotation symbol is accepted (Revit checks if it fits), but an error lists the tags first.</summary>
        private static FamilySymbol TagType(CreateItem item)
        {
            var symbols = Find.Types(item.Doc, null, typeof(FamilySymbol)).Where(t => t.Category?.CategoryType == CategoryType.Annotation).OrderByDescending(t => t.Category.IsTagCategory);
            var type = (FamilySymbol)Choose(item, "tag type", symbols, null);
            Activate(type);
            return type;
        }

        /// <summary>
        /// Why the tag type is not for the element's category, else null. Revit itself accepts any tag type and then shows "?" in the
        /// tag, so the category of the tag it would choose is compared.
        /// </summary>
        private static string? Misfit(View view, Element e, FamilySymbol type, XYZ head)
        {
            var doc = view.Document;
            if (e is SpatialElement || type.Category == null || AnyCategoryTags.Any(c => type.Category.Id == new ElementId(c)))
            {
                return null; // for rooms, spaces and areas Revit does check the type
            }

            ElementId? usual = null;
            using (var trial = ModelEdit.Attempt(doc))
            {
                try
                {
                    usual = NewTag(view, e, null, head)?.Category?.Id;
                }
                catch (Autodesk.Revit.Exceptions.ApplicationException)
                {
                    // no tag for this category
                }

                trial.RollBack();
            }

            if (usual == type.Category.Id)
            {
                return null;
            }

            var fitting = usual == null ? new List<string>() : Find.Types(doc, null, typeof(FamilySymbol)).Where(t => t.Category?.Id == usual).Select(Find.TypeName).Take(MaxListed).ToList();
            return "'" + Find.TypeName(type) + "' (" + type.Category.Name + ") is not a tag for category '" + e.Category?.Name + "'. " +
                (fitting.Count == 0 ? NoTagFamily(e) : "Tags that fit: " + string.Join("; ", fitting)) + ".";
        }

        /// <summary>Null when Revit has no tag for the element's category.</summary>
        private static Element? NewTag(View view, Element e, FamilySymbol? type, XYZ head)
        {
            var doc = view.Document;
            if (e is SpatialElement)
            {
                var at = new UV(head.X, head.Y);
                SpatialElementTag? tag = e switch
                {
                    Space space => doc.Create.NewSpaceTag(space, at, view),
                    Area area => doc.Create.NewAreaTag((ViewPlan)view, area, at),
                    _ => doc.Create.NewRoomTag(new LinkElementId(e.Id), at, view.Id),
                };
                if (tag == null)
                {
                    return null;
                }

                if (!(view is ViewPlan))
                {
                    tag.TagHeadPosition = head; // the 2D point above has no height
                }

                if (type != null)
                {
                    tag.ChangeTypeId(type.Id);
                }

                return tag;
            }

            if (type != null)
            {
                return IndependentTag.Create(doc, type.Id, view.Id, new Reference(e), false, TagOrientation.Horizontal, head);
            }

            try
            {
                return IndependentTag.Create(doc, view.Id, new Reference(e), false, TagMode.TM_ADDBY_CATEGORY, TagOrientation.Horizontal, head);
            }
            catch (Autodesk.Revit.Exceptions.InvalidOperationException)
            {
                return null;
            }
        }

        private static string NoTagFamily(Element e)
        {
            var others = e is SpatialElement ? new List<string>() : Find.Types(e.Document, BuiltInCategory.OST_MultiCategoryTags).Select(Find.TypeName).Take(MaxListed).ToList();
            return "Revit found no tag to use for category '" + e.Category?.Name + "'; load a tag family for it (Insert > Load Family, folder Annotations)" +
                (others.Count == 0 ? string.Empty : ", or pass a multi-category tag as 'type': " + string.Join("; ", others));
        }

        /// <summary>The middle of the element, for a curved element or a room a point that is really on or in it; null without geometry.</summary>
        private static XYZ? Middle(Element e, View view)
        {
            var box = e.get_BoundingBox(view) ?? e.get_BoundingBox(null);
            if (box == null)
            {
                return null;
            }

            var middle = (box.Min + box.Max) / 2;
            var on = e.Location switch
            {
                LocationCurve { Curve: { IsBound: true } curve } => curve.Evaluate(0.5, true),
                LocationPoint point when e is SpatialElement => point.Point,
                _ => middle,
            };
            return new XYZ(on.X, on.Y, middle.Z);
        }

        private static Element NewText(CreateItem item)
        {
            var doc = item.Doc;
            var view = Find.View(doc, item.Key("view"));
            var type = Choose(item, "text type", Find.Types(doc, null, typeof(TextNoteType)), doc.GetDefaultElementTypeId(ElementTypeGroup.TextNoteType));

            var text = item.ReqStr("text").Replace("\r\n", "\n").Replace('\n', '\r'); // Revit starts a new line at CR, not at LF
            return TextNote.Create(doc, view.Id, item.Points(1, 1)[0], text, type.Id);
        }

        /// <summary>The type named by the item's <c>type</c>, else <paramref name="preferred"/>, else the first one (noted).</summary>
        internal static ElementType Choose(CreateItem item, string what, IEnumerable<ElementType> types, ElementId? preferred)
        {
            var all = types.ToList();
            if (item.Has("type"))
            {
                return Find.OneType(all, item.Key("type"), what);
            }

            var type = all.FirstOrDefault(t => t.Id == preferred) ?? all.FirstOrDefault()
                ?? throw new BridgeToolException(GatewayErrorCodes.NotFound, "'" + item.Doc.Title + "' has no " + what + ".");
            item.Notes.Add("type not given: used '" + Find.TypeName(type) + "'");
            return type;
        }

        /// <summary>A symbol no element uses yet has no geometry until it is activated.</summary>
        private static void Activate(FamilySymbol symbol)
        {
            if (!symbol.IsActive)
            {
                symbol.Activate();
            }
        }

        /// <summary>The error for a name or number Revit refused: CONFLICT when another view has it, else Revit's reason.</summary>
        private static BridgeToolException Refused(View view, string what, string value, Func<View, string?> read, Exception ex)
        {
            var owner = new FilteredElementCollector(view.Document).OfClass(typeof(View)).Cast<View>()
                .FirstOrDefault(v => v.Id != view.Id && v.ViewType == view.ViewType && string.Equals(read(v), value, StringComparison.OrdinalIgnoreCase));
            return owner == null
                ? ToolArgs.Invalid("Revit refused the " + what + " '" + value + "': " + ModelEdit.Reason(ex))
                : new BridgeToolException(GatewayErrorCodes.Conflict, "The " + what + " '" + value + "' is in use by " + Label(owner) + " (id " + Ids.Of(owner.Id) + "); pass another " + what + ".");
        }

        /// <summary>The middle in plan or on a sheet, at z 0.</summary>
        private static XYZ Center(XYZ a, XYZ b) => new XYZ((a.X + b.X) / 2, (a.Y + b.Y) / 2, 0);

        internal static string Label(View view) => ModelTools.KindOf(view.ViewType) + " '" + view.Name + "'";

        private static string Range(CreateItem item, XYZ min, XYZ max) => Corner(item, min) + " to " + Corner(item, max) + " " + UnitName(item);

        private static string Corner(CreateItem item, XYZ p) => "[" + Number(item, p.X) + ", " + Number(item, p.Y) + "]";

        /// <summary>A length for a note in the call's unit; in mm when the call has none.</summary>
        private static string Number(CreateItem item, double feet) => Math.Round(item.Unit?.FromFeet(feet) ?? feet * 304.8, 3).ToString(CultureInfo.InvariantCulture);

        private static string UnitName(CreateItem item) => item.Unit?.Name ?? "mm";
    }
}
