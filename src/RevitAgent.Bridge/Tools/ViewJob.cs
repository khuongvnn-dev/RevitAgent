namespace RevitAgent.Bridge.Tools
{
    using System;
    using System.Collections.Generic;
    using System.Linq;
    using Autodesk.Revit.DB;
    using RevitAgent.Contracts.Bridge;
    using RevitAgent.Contracts.Bridge.Views;
    using RevitAgent.Contracts.Bridge.Wire;
    using RevitAgent.Contracts.Protocol;
    using RevitException = Autodesk.Revit.Exceptions.ApplicationException;

    /// <summary>
    /// One entry of view_change for one view: the steps inside the transaction, then what the view has after the commit beside what was asked.
    /// A step that fails is a problem of the call, so one answer names them all.
    /// </summary>
    internal sealed class ViewJob
    {
        /// <summary>What a view template can lock, in the words of the tool.</summary>
        private static readonly (BuiltInParameter Parameter, string Word)[] Lockable =
        {
            (BuiltInParameter.VIEW_SCALE, "scale"), (BuiltInParameter.VIEW_SCALE_PULLDOWN_METRIC, "scale"), (BuiltInParameter.VIEW_DETAIL_LEVEL, "detail_level"), (BuiltInParameter.MODEL_GRAPHICS_STYLE, "visual_style"),
            (BuiltInParameter.VIS_GRAPHICS_MODEL, "model categories"), (BuiltInParameter.VIS_GRAPHICS_ANNOTATION, "annotation categories"),
            (BuiltInParameter.VIS_GRAPHICS_IMPORT, "imports"), (BuiltInParameter.VIS_GRAPHICS_ANALYTICAL_MODEL, "analytical categories"),
            (BuiltInParameter.VIS_GRAPHICS_FILTERS, "filters"), (BuiltInParameter.VIEWER_BOUND_OFFSET_FAR, "far_clip"),
        };

        private const double PaperTolerance = 0.05; // feet: the outline of a viewport is a little larger than the view

        private readonly Document _doc;
        private readonly ViewChange _change;
        private readonly LengthUnit? _unit;
        private readonly WireObject _before = new WireObject();
        private readonly WireObject? _cropBefore;
        private readonly WireObject? _boxBefore;
        private readonly List<(string Key, AskedValue Value)> _values = new List<(string Key, AskedValue Value)>();
        private readonly HashSet<string> _overruled = new HashSet<string>(StringComparer.Ordinal);
        private readonly List<(ElementId Id, string Name, bool Hide)> _categories = new List<(ElementId Id, string Name, bool Hide)>();
        private readonly List<(string Word, bool Hide)> _classes = new List<(string Word, bool Hide)>();
        private readonly List<(ElementId Id, bool Hide)> _elements = new List<(ElementId Id, bool Hide)>();
        private readonly List<(ElementId Id, double[][] Ends)> _lines = new List<(ElementId Id, double[][] Ends)>();
        private (ViewPlane Plane, ViewFrame Frame)? _crop;
        private (double[] Min, double[] Max)? _sectionBox;
        private int _missed;

        public ViewJob(View view, ViewChange change, LengthUnit? unit)
        {
            (View, _doc, _change, _unit) = (view, view.Document, change, unit);
            foreach (var key in change.Set.Keys.Where(k => !ViewWords.IsApplyTemplate(k)))
            {
                _before[key] = ParameterWriter.Read(_doc, view, ParameterOf(key));
            }

            _cropBefore = change.Crop == null ? null : ViewBoxes.DescribeCrop(view, unit ?? LengthUnit.Millimeters);
            _boxBefore = change.SectionBox == null ? null : ViewBoxes.DescribeSectionBox(view, unit ?? LengthUnit.Millimeters);
        }

        public View View { get; }

        /// <summary>The caller named a view that does not exist, and a view template has that name.</summary>
        public bool TakenForView { get; set; }

        /// <summary>The entries for the same view that come after this one.</summary>
        public List<ViewJob> Later { get; } = new List<ViewJob>();

        public List<string> Problems { get; } = new List<string>();

        public List<string> Notes { get; } = new List<string>();

        // ---- the steps ----

        public void Settings()
        {
            foreach (var key in ViewWords.InOrder(_change.Set.Keys))
            {
                Step(key, () =>
                {
                    var value = _change.Set[key];
                    if (ViewWords.IsApplyTemplate(key))
                    {
                        View.ApplyViewTemplateParameters(Find.View(_doc, value, templates: true));
                        return;
                    }

                    var name = ParameterOf(key);
                    try
                    {
                        var written = ViewWords.Value(key, value);
                        var stored = ParameterWriter.Set(_doc, View, name, written, _unit == null ? (Func<double, double>?)null : _unit.ToFeet);
                        if (AskedValue.Of(stored, View, name, written) is { } asked)
                        {
                            _values.Add((LastAsked.Setting(asked.BuiltIn, name), asked));
                        }
                    }
                    catch (BridgeToolException ex) when (ex.Message.StartsWith("'" + name + "': ", StringComparison.Ordinal))
                    {
                        throw new BridgeToolException(ex.Code, ex.Message.Substring(name.Length + 4)); // the step names the key as the caller wrote it
                    }
                });
            }
        }

        public void Visibility()
        {
            foreach (var (things, hide) in new[] { (_change.Hide, true), (_change.Show, false) })
            {
                var what = hide ? "hide" : "show";
                foreach (var word in things.OfType<string>())
                {
                    Step(what, () => Categories(word, hide));
                }

                if (things.OfType<long>().ToList() is { Count: > 0 } ids)
                {
                    Step(what, () => Elements(ids, hide));
                }
            }
        }

        public void Boxes()
        {
            if (_change.Crop is { } crop)
            {
                Step("crop", () => Crop(crop));
            }

            if (_change.AnnotationCrop is { } annotation)
            {
                Step("annotation_crop", () => AnnotationCrop(annotation, _change.AnnotationOffset));
            }

            if (_change.SectionBox is { } box)
            {
                Step("section_box", () => SectionBox(box));
            }
        }

        /// <summary>Ends the lines of grids and levels at the crop, in this view only (Revit's 2D extents).</summary>
        public void Lines()
        {
            if (_change.Datums is { } beyond)
            {
                Step("datums", () => Lines(beyond));
            }
        }

        public void OnSheet()
        {
            if (_change.Place is { } place)
            {
                Step("place", () => OnSheet(place));
            }
        }

        private void Step(string what, Action step)
        {
            try
            {
                step();
            }
            catch (BridgeToolException ex)
            {
                Problems.Add(CreateViewKinds.Label(View) + ", " + what + ": " + ex.Message);
            }
            catch (RevitException ex)
            {
                Problems.Add(CreateViewKinds.Label(View) + ", " + what + ": Revit refused it: " + ModelEdit.Reason(ex));
            }
        }

        private void Categories(string word, bool hide)
        {
            if (ViewWords.Class(word) is { } all)
            {
                var tab = all switch
                {
                    "annotations" => BuiltInParameter.VIS_GRAPHICS_ANNOTATION,
                    "imports" => BuiltInParameter.VIS_GRAPHICS_IMPORT,
                    "analytical" => BuiltInParameter.VIS_GRAPHICS_ANALYTICAL_MODEL,
                    _ => BuiltInParameter.VIS_GRAPHICS_MODEL,
                };
                if (LeftToTemplate(tab, all))
                {
                    return;
                }

                Unlocked(tab);
                switch (all)
                {
                    case "annotations":
                        View.AreAnnotationCategoriesHidden = hide;
                        break;
                    case "imports":
                        View.AreImportCategoriesHidden = hide;
                        break;
                    case "analytical":
                        View.AreAnalyticalModelCategoriesHidden = hide;
                        break;
                    default:
                        View.AreModelCategoriesHidden = hide;
                        break;
                }

                _classes.Add((all, hide));
                return;
            }

            var category = CategoryNamed(_doc, word);
            if (LeftToTemplate(TabOf(category), "category '" + FullName(category) + "'"))
            {
                return;
            }

            Unlocked(TabOf(category));
            if (View.GetCategoryHidden(category.Id) != hide)
            {
                if (!View.CanCategoryBeHidden(category.Id))
                {
                    throw Conflict("this kind of view (" + ModelTools.KindOf(View.ViewType) + ") does not let the category '" + category.Name + "' be hidden or shown.");
                }

                View.SetCategoryHidden(category.Id, hide);
            }

            _categories.Add((category.Id, FullName(category), hide));
        }

        private void Elements(List<long> ids, bool hide)
        {
            var elements = ids.Select(id => Find.ById(_doc, id, hide ? "to hide" : "to show")).ToList();
            elements = elements.Concat(elements.OfType<Group>().SelectMany(Members)).GroupBy(e => e.Id).Select(g => g.First()).ToList(); // a group alone hides nothing
            var changed = elements.Where(e => e.IsHidden(View) != hide).ToList();
            if (hide && changed.Where(e => !(e is Group) && !e.CanBeHidden(View)).ToList() is { Count: > 0 } stay)
            {
                throw Conflict("Revit cannot hide " + string.Join(", ", stay.Take(10).Select(ParameterWriter.Tag)) + " in this view: not visible in this kind of view, or a part of something else.");
            }

            changed.RemoveAll(e => hide && !e.CanBeHidden(View));
            if (changed.Count > 0)
            {
                var set = changed.Select(e => e.Id).ToList();
                if (hide)
                {
                    View.HideElements(set);
                }
                else
                {
                    View.UnhideElements(set);
                }
            }

            _elements.AddRange(elements.Where(e => !(e is Group)).Select(e => (e.Id, hide)));
        }

        private IEnumerable<Element> Members(Group group) =>
            group.GetMemberIds().Select(_doc.GetElement).Where(e => e != null).SelectMany(e => e is Group inner ? new[] { e }.Concat(Members(inner)) : new[] { e });

        private void Crop(BoxRequest asked)
        {
            NeedsCrop();
            if (asked.Mode is BoxMode.On or BoxMode.Off)
            {
                View.CropBoxActive = asked.Mode == BoxMode.On;
                return;
            }

            if (_doc.GetElement(View.get_Parameter(BuiltInParameter.VIEWER_VOLUME_OF_INTEREST_CROP)?.AsElementId() ?? ElementId.InvalidElementId) is { } scope)
            {
                if (LaterSets(nameof(BuiltInParameter.VIEWER_VOLUME_OF_INTEREST_CROP)))
                {
                    _overruled.Add("crop");
                    Notes.Add("its crop is left to the scope box '" + scope.Name + "' of a later entry");
                    return;
                }

                throw Conflict("the scope box '" + scope.Name + "' decides its crop. Pass set {\"scope_box\": \"none\"} in the same entry.");
            }

            if (View is View3D { IsPerspective: true })
            {
                throw Conflict("a perspective is cropped at its camera, not in the model: pass on or off, or use section_box.");
            }

            var plane = ViewBoxes.PlaneOf(View.CropBox);
            ViewFrame frame;
            if (asked.Mode == BoxMode.Box)
            {
                frame = plane.FrameOf(asked.Min, asked.Max, out var problem) ?? throw ToolArgs.Invalid(problem!);
            }
            else
            {
                var points = ViewBoxes.Reach(View, asked.Fit, () => View.CropBoxActive = false, Notes);
                frame = ViewFrame.Around(points.Select(plane.ToView))!.Grown(asked.Margin);
            }

            ViewBoxes.MakeRectangular(View, Notes);
            var box = View.CropBox;
            box.Min = new XYZ(frame.MinU, frame.MinV, box.Min.Z); // z is the depth of a section, which stays
            box.Max = new XYZ(frame.MaxU, frame.MaxV, box.Max.Z);
            View.CropBox = box;
            View.CropBoxActive = true;
            _crop = (plane, frame);
        }

        private void AnnotationCrop(bool on, double? offset)
        {
            NeedsCrop();
            var shape = View.GetCropRegionShapeManager();
            var active = View.get_Parameter(BuiltInParameter.VIEWER_ANNOTATION_CROP_ACTIVE);
            if (!shape.CanHaveAnnotationCrop || active == null)
            {
                throw Conflict("this kind of view (" + ModelTools.KindOf(View.ViewType) + ") has no annotation crop.");
            }

            if (active.IsReadOnly)
            {
                Unlocked(BuiltInParameter.VIEWER_ANNOTATION_CROP_ACTIVE);
                throw Conflict("Revit does not let it change in this view" + (View.CropBoxActive ? "." : " while its crop is off: pass crop too."));
            }

            active.Set(on ? 1 : 0);
            if (offset is { } far)
            {
                (shape.LeftAnnotationCropOffset, shape.RightAnnotationCropOffset, shape.TopAnnotationCropOffset, shape.BottomAnnotationCropOffset) = (far, far, far, far);
            }
        }

        private void SectionBox(BoxRequest asked)
        {
            if (!(View is View3D { IsTemplate: false } space))
            {
                throw Conflict("only a 3D view has one; a " + (View.IsTemplate ? "view template" : ModelTools.KindOf(View.ViewType)) + " is cut with crop.");
            }

            if (asked.Mode is BoxMode.On or BoxMode.Off)
            {
                space.IsSectionBoxActive = asked.Mode == BoxMode.On;
                return;
            }

            var (min, max) = (asked.Min, asked.Max);
            if (asked.Mode == BoxMode.Fit)
            {
                (min, max) = ViewBoxes.Extents(ViewBoxes.Reach(View, asked.Fit, () => space.IsSectionBoxActive = false, Notes));
                (min, max) = (min.Select(v => v - asked.Margin).ToArray(), max.Select(v => v + asked.Margin).ToArray());
            }

            if (min.Zip(max, (a, b) => b - a).Any(d => d < _doc.Application.ShortCurveTolerance))
            {
                throw ToolArgs.Invalid("the box is flat: min and max must differ in x, y and z" + (asked.Mode == BoxMode.Fit ? "; pass a margin." : "."));
            }

            space.SetSectionBox(new BoundingBoxXYZ { Min = new XYZ(min[0], min[1], min[2]), Max = new XYZ(max[0], max[1], max[2]) });
            space.IsSectionBoxActive = true;
            _sectionBox = (min, max);
        }

        private void Lines(double beyond)
        {
            NeedsCrop();
            if (!View.CropBoxActive)
            {
                throw Conflict("the lines end at the crop, which is off: pass crop in the same entry.");
            }

            if (View is View3D)
            {
                throw Conflict("a 3D view has no lines of its own for grids and levels.");
            }

            var (plane, frame) = (ViewBoxes.PlaneOf(View.CropBox), ViewBoxes.FrameOf(View.CropBox));
            var others = 0;
            foreach (var datum in new[] { typeof(Grid), typeof(Level) }.SelectMany(t => new FilteredElementCollector(_doc, View.Id).OfClass(t)).Cast<DatumPlane>().Where(d => d.CanBeVisibleInView(View)))
            {
                var curves = CurvesOf(datum);
                if (curves.Count != 1 || !(curves[0] is Line line) || !line.IsBound)
                {
                    others++;
                    continue;
                }

                if (!(plane.Cut(ViewBoxes.Numbers(line.GetEndPoint(0)), ViewBoxes.Numbers(line.GetEndPoint(1)), frame, beyond) is { } ends))
                {
                    _missed++;
                    continue;
                }

                datum.SetDatumExtentType(DatumEnds.End0, View, DatumExtentType.ViewSpecific);
                datum.SetDatumExtentType(DatumEnds.End1, View, DatumExtentType.ViewSpecific);
                datum.SetCurveInView(DatumExtentType.ViewSpecific, View, Line.CreateBound(Xyz(ends[0]), Xyz(ends[1])));
                _lines.Add((datum.Id, ends));
            }

            if (others > 0)
            {
                Notes.Add(others + " curved or broken grids keep their ends");
            }

            if (_lines.Count == 0)
            {
                Notes.Add("no straight line of a grid or level that it shows crosses its crop: no ends were changed");
            }
        }

        /// <summary>The line as this view shows it: its own, or the one of the model while it has no other.</summary>
        private IList<Curve> CurvesOf(DatumPlane datum) =>
            datum.GetCurvesInView(DatumExtentType.ViewSpecific, View) is { Count: > 0 } own ? own : datum.GetCurvesInView(DatumExtentType.Model, View);

        private void OnSheet(SheetPlace place)
        {
            if (View is ViewSchedule)
            {
                var tables = Tables();
                if (tables.Count != 1 || place.At == null || (place.Title ?? (object?)place.TitleAt ?? place.TitleLength) != null)
                {
                    throw Conflict(tables.Count == 1 ? "a schedule takes only at, its top left corner." : Stands(tables.Count));
                }

                tables[0].Point = Xyz(place.At);
                return;
            }

            var ports = Ports();
            if (ports.Count != 1)
            {
                throw Conflict(Stands(ports.Count));
            }

            var port = ports[0];
            if (place.Title is { } title)
            {
                var type = TitleType(port, title);
                if (type.Id != port.GetTypeId())
                {
                    port.ChangeTypeId(type.Id);
                }
            }

            if (place.TitleLength is { } length)
            {
                port.LabelLineLength = length;
            }

            _doc.Regenerate();
            if (place.At is { } at)
            {
                port.SetBoxCenter(Xyz(at));
                _doc.Regenerate();
            }

            if (place.TitleAt is { } titleAt)
            {
                port.LabelOffset = Xyz(titleAt) - port.GetBoxOutline().MinimumPoint;
            }
        }

        private static bool Shows(Element? type) => type?.get_Parameter(BuiltInParameter.VIEWPORT_ATTR_SHOW_LABEL)?.AsInteger() != 0;

        private static string Stands(int count) => count == 0
            ? "it stands on no sheet: put it there with model_create_elements, kind viewport."
            : "it stands on " + count + " sheets: move its viewports by id with model_transform_elements.";

        /// <summary>The viewport type for a title that is on, off or named. A model without a type for it gets a copy of the present one.</summary>
        private ElementType TitleType(Viewport port, string title)
        {
            var valid = port.GetValidTypes().Select(_doc.GetElement).OfType<ElementType>().ToList();
            var now = (ElementType)_doc.GetElement(port.GetTypeId());
            var on = string.Equals(title, "on", StringComparison.OrdinalIgnoreCase);
            if (!on && !string.Equals(title, "off", StringComparison.OrdinalIgnoreCase))
            {
                return Find.OneType(valid, title, "viewport type");
            }

            if (Shows(now) == on)
            {
                return now;
            }

            var type = valid.FirstOrDefault(t => Shows(t) == on);
            if (type == null)
            {
                type = now.Duplicate(now.Name + (on ? " (title)" : " (no title)"));
                type.get_Parameter(BuiltInParameter.VIEWPORT_ATTR_SHOW_LABEL).Set(on ? 1 : 0);
            }

            Notes.Add("its viewport type is '" + type.Name + "' now, for the title");
            return type;
        }

        // ---- after the commit ----

        /// <summary>What this entry asked for, one key each, to find what a later entry for the same view asks again.</summary>
        public IReadOnlyCollection<AskedKey> Asked
        {
            get
            {
                var keys = _values.Select(v => new AskedKey(v.Key, TemplatesOver(v.Key)))
                    .Concat(_classes.Select(c => new AskedKey(c.Word)))
                    .Concat(_categories.Select(c => new AskedKey(KeyOf(c), CategoryById(_doc, c.Id) is { } category ? Over(category) : new string[0])))
                    .Concat(_elements.Select(e => new AskedKey(KeyOf(e), _doc.GetElement(e.Id)?.Category is { } category ? Over(category).Concat(new[] { KeyOf(category) }).ToArray() : new string[0])))
                    .ToList();
                void Add(bool asked, string key)
                {
                    if (asked)
                    {
                        keys.Add(new AskedKey(key));
                    }
                }

                Add(_change.Set.Keys.Any(ViewWords.IsApplyTemplate), LastAsked.AppliedTemplate);
                Add(_change.Crop != null, "crop");
                Add(_change.AnnotationCrop != null, "annotation_crop");
                Add(_change.SectionBox != null, "section_box");
                Add(_change.Datums != null, "datums");
                Add(_change.Place?.At != null, "place at");
                Add(_change.Place?.Title != null, "place title");
                Add(_change.Place?.TitleAt != null, "place title_at");
                Add(_change.Place?.TitleLength != null, "place title_length");
                return keys;
            }
        }

        /// <summary>Takes out what a later entry has changed again, before anything is told or compared.</summary>
        public void Forget(List<string> overruled)
        {
            if (overruled.Count == 0)
            {
                return;
            }

            _overruled.UnionWith(overruled);
            _values.RemoveAll(v => _overruled.Contains(v.Key));
            _classes.RemoveAll(c => _overruled.Contains(c.Word));
            _categories.RemoveAll(c => _overruled.Contains(KeyOf(c)));
            _elements.RemoveAll(e => _overruled.Contains(KeyOf(e)));
            Notes.Add(LastAsked.Note(overruled));
        }

        /// <summary>What hides or shows a category besides itself: its class and, for a part of a category, the whole one.</summary>
        private static string[] Over(Category category) => category.Parent is { } whole ? new[] { ClassOf(category), KeyOf(whole) } : new[] { ClassOf(category) };

        /// <summary>The templates that decide a setting: one that is applied once, and the one of the view when it locks this setting.</summary>
        private string[] TemplatesOver(string setting)
        {
            if (setting is ViewWords.Template or "Name")
            {
                return new string[0];
            }

            var parameters = setting == "VIEW_SCALE" ? new[] { setting, nameof(BuiltInParameter.VIEW_SCALE_PULLDOWN_METRIC) } : new[] { setting };
            var locked = Template is { } template && parameters.Any(p => Enum.TryParse<BuiltInParameter>(p, out var parameter) && Locks(template, parameter));
            return locked ? new[] { LastAsked.AppliedTemplate, ViewWords.Template } : new[] { LastAsked.AppliedTemplate };
        }

        private static string KeyOf(Category category) => "category '" + FullName(category) + "'";

        /// <summary>Many categories have a part of one name, such as "Hidden Lines".</summary>
        private static string FullName(Category category) => category.Parent == null ? category.Name : category.Parent.Name + ": " + category.Name;

        private static string KeyOf((ElementId Id, string Name, bool Hide) category) => "category '" + category.Name + "'";

        private static string KeyOf((ElementId Id, bool Hide) element) => "element " + Ids.Of(element.Id);

        private bool Counts(string key) => !_overruled.Contains(key);

        public void Compare(Comparison check)
        {
            _values.ForEach(v => v.Value.Compare(check, View));
            if (_change.Crop is { } crop && Counts("crop"))
            {
                check.Value("crop", View.CropBoxActive == (crop.Mode != BoxMode.Off), crop.Mode == BoxMode.Off ? "off" : "on", View.CropBoxActive ? "on" : "off");
                if (_crop is { } asked)
                {
                    // Both in the plane that was asked in: how deep the crop box of a view lies is nobody's wish.
                    double[] Got(double u, double v)
                    {
                        var at = asked.Plane.ToView(ViewBoxes.PlaneOf(View.CropBox).ToModel(u, v));
                        return asked.Plane.ToModel(at[0], at[1]);
                    }

                    var (frame, got) = (asked.Frame, ViewBoxes.FrameOf(View.CropBox));
                    check.Point("crop, lower left corner", asked.Plane.ToModel(frame.MinU, frame.MinV), Got(got.MinU, got.MinV));
                    check.Point("crop, upper right corner", asked.Plane.ToModel(frame.MaxU, frame.MaxV), Got(got.MaxU, got.MaxV));
                }
            }

            if (_change.AnnotationCrop is { } annotation && Counts("annotation_crop"))
            {
                var active = View.get_Parameter(BuiltInParameter.VIEWER_ANNOTATION_CROP_ACTIVE)?.AsInteger() == 1;
                check.Value("annotation_crop", active == annotation, annotation ? "on" : "off", active ? "on" : "off");
                if (_change.AnnotationOffset is { } offset)
                {
                    if (!check.Length("annotation_crop, offset", offset, View.GetCropRegionShapeManager().LeftAnnotationCropOffset) && offset < 1 / 96.0)
                    {
                        check.Because("Revit's least offset is 1/8 inch");
                    }
                }
            }

            if (_change.SectionBox is { } box && View is View3D space && Counts("section_box"))
            {
                check.Value("section_box", space.IsSectionBoxActive == (box.Mode != BoxMode.Off), box.Mode == BoxMode.Off ? "off" : "on", space.IsSectionBoxActive ? "on" : "off");
                if (_sectionBox is { } asked)
                {
                    var (min, max) = ViewBoxes.Extents(ViewBoxes.Corners(space.GetSectionBox()));
                    check.Point("section_box, min", asked.Min, min);
                    check.Point("section_box, max", asked.Max, max);
                }
            }

            CompareVisibility(check);
            foreach (var (id, ends) in Counts("datums") ? _lines : new List<(ElementId Id, double[][] Ends)>())
            {
                if (_doc.GetElement(id) is DatumPlane datum)
                {
                    var line = CurvesOf(datum).FirstOrDefault();
                    check.Point("line of '" + datum.Name + "', start", ends[0], line == null ? null : ViewBoxes.Numbers(line.GetEndPoint(0)));
                    check.Point("line of '" + datum.Name + "', end", ends[1], line == null ? null : ViewBoxes.Numbers(line.GetEndPoint(1)));
                }
            }

            ComparePlace(check);
        }

        /// <summary>A category or element that was shown can stay invisible for another reason: that is a difference with its cause.</summary>
        private void CompareVisibility(Comparison check)
        {
            string Word(bool hidden) => hidden ? "hidden" : "shown";
            foreach (var (word, hide) in _classes)
            {
                var hidden = IsHidden(word);
                check.Value(word, hidden == hide, Word(hide), Word(hidden));
            }

            foreach (var (id, name, hide) in _categories)
            {
                var why = View.GetCategoryHidden(id) ? "the category" : HiddenClass(CategoryById(_doc, id));
                check.Value("category '" + name + "'", (why != null) == hide, Word(hide), Word(why != null));
                if (why != null && !hide)
                {
                    check.Because(why);
                }
            }

            foreach (var (id, hide) in _elements)
            {
                if (!(_doc.GetElement(id) is { } e))
                {
                    continue;
                }

                var why = e.IsHidden(View) ? "the element is hidden" : hide || e.Category == null ? null
                    : View.GetCategoryHidden(e.Category.Id) ? "its category '" + e.Category.Name + "' is hidden: show that" : HiddenClass(e.Category);
                check.Value("element " + Ids.Of(id), (why != null) == hide, Word(hide), Word(why != null));
                if (why != null && !hide)
                {
                    check.Because(why);
                }
            }
        }

        private string? HiddenClass(Category? category)
        {
            var word = category == null ? null : ClassOf(category);
            return word != null && IsHidden(word) ? "the whole class is hidden: show \"" + word + "\"" : null;
        }

        private static string ClassOf(Category category) => TabOf(category) switch
        {
            BuiltInParameter.VIS_GRAPHICS_ANNOTATION => "annotations",
            BuiltInParameter.VIS_GRAPHICS_IMPORT => "imports",
            BuiltInParameter.VIS_GRAPHICS_ANALYTICAL_MODEL => "analytical",
            _ => "model",
        };

        private bool IsHidden(string word) => word switch
        {
            "annotations" => View.AreAnnotationCategoriesHidden,
            "imports" => View.AreImportCategoriesHidden,
            "analytical" => View.AreAnalyticalModelCategoriesHidden,
            _ => View.AreModelCategoriesHidden,
        };

        private void ComparePlace(Comparison check)
        {
            if (!(_change.Place is { } place))
            {
                return;
            }

            if (View is ViewSchedule)
            {
                if (!Counts("place at"))
                {
                    return;
                }

                check.Point("place, at", Flat(place.At!), Tables().FirstOrDefault() is { } table ? Flat(ViewBoxes.Numbers(table.Point)) : null);
                return;
            }

            if (!(Ports().FirstOrDefault() is { } port))
            {
                return;
            }

            if (place.At is { } at && Counts("place at"))
            {
                check.Point("place, at", Flat(at), Flat(ViewBoxes.Numbers(port.GetBoxCenter())));
            }

            if (place.TitleAt is { } titleAt && Counts("place title_at"))
            {
                check.Point("place, title_at", Flat(titleAt), Flat(ViewBoxes.Numbers(port.GetBoxOutline().MinimumPoint + port.LabelOffset)));
            }

            if (place.TitleLength is { } length && Counts("place title_length"))
            {
                check.Length("place, title_length", length, port.LabelLineLength);
            }

            if (place.Title is "on" or "off" && Counts("place title"))
            {
                var shown = Shows(_doc.GetElement(port.GetTypeId()));
                check.Value("place, title", shown == (place.Title == "on"), place.Title, shown ? "on" : "off");
            }
        }

        /// <summary>Adds to the row of the view what this entry changed, before and after, and what the view template locks.</summary>
        public void Describe(WireObject row, LengthUnit unit)
        {
            var template = Template;
            row["name"] = View.Name;
            if (View.IsTemplate)
            {
                var users = new FilteredElementCollector(_doc).OfClass(typeof(View)).Cast<View>().Where(v => !v.IsTemplate && v.ViewTemplateId == View.Id).Select(v => v.Name).ToList();
                row["is_template"] = true;
                row["views_using"] = users.Count;
                Notes.Add(ViewWords.TemplateNote(users, TakenForView));
            }

            row["template"] = template?.Name;
            if (template != null)
            {
                row["template_locks"] = Lockable.Where(l => Locks(template, l.Parameter)).Select(l => l.Word).Distinct().ToList<object?>();
            }

            if (_before.Count > 0)
            {
                var values = row["set"] as WireObject ?? new WireObject();
                foreach (var value in _before)
                {
                    values[value.Key] = new WireObject { { "before", value.Value }, { "after", ParameterWriter.Read(_doc, View, ParameterOf(value.Key)) } };
                }

                row["set"] = values;
            }

            if (_change.Crop != null)
            {
                row["crop"] = new WireObject { { "before", _cropBefore }, { "after", ViewBoxes.DescribeCrop(View, unit) } };
            }

            if (_change.SectionBox != null)
            {
                row["section_box"] = new WireObject { { "before", _boxBefore }, { "after", ViewBoxes.DescribeSectionBox(View, unit) } };
            }

            foreach (var hide in new[] { true, false })
            {
                var word = hide ? "hidden" : "shown";
                var things = _classes.Where(c => c.Hide == hide).Select(c => (object?)c.Word).Concat(_categories.Where(c => c.Hide == hide).Select(c => (object?)c.Name)).ToList();
                var elements = _elements.Count(e => e.Hide == hide);
                if (elements > 0)
                {
                    things.Add(elements + " element(s)");
                }

                if (things.Count > 0)
                {
                    row[word] = (row[word] as List<object?> ?? new List<object?>()).Concat(things).ToList(); // the view can be in several entries
                }
            }

            if (_change.Datums != null)
            {
                row["datums"] = new WireObject { { "lines", _lines.Count }, { "outside_the_crop", _missed } };
            }

            DescribeSheet(row, unit);
            ShareWithPrimary();
        }

        /// <summary>A new crop changes how much room the view takes on its sheet, so that is told whether or not anybody asked for a place.</summary>
        private void DescribeSheet(WireObject row, LengthUnit unit)
        {
            if (_change.Crop == null && _change.Place == null && !_change.Set.Keys.Any(k => ViewWords.Parameter(k) == "VIEW_SCALE"))
            {
                return;
            }

            var stands = new List<object?>();
            foreach (var port in Ports())
            {
                var (sheet, box) = ((ViewSheet)_doc.GetElement(port.SheetId), port.GetBoxOutline());
                Stand(sheet, port.Id, box.MinimumPoint, box.MaximumPoint);
            }

            foreach (var table in View is ViewSchedule ? Tables() : new List<ScheduleSheetInstance>())
            {
                var sheet = (ViewSheet)_doc.GetElement(table.OwnerViewId);
                if (table.get_BoundingBox(sheet) is { } box)
                {
                    Stand(sheet, table.Id, box.Min, box.Max);
                }
            }

            if (stands.Count > 0)
            {
                row["on_sheet"] = stands;
            }

            void Stand(ViewSheet sheet, ElementId id, XYZ min, XYZ max)
            {
                var (low, high) = CreateViewKinds.Paper(sheet);
                stands.Add(new WireObject
                {
                    { "sheet", sheet.SheetNumber }, { "viewport", Ids.Of(id) }, { "min", ViewBoxes.Wire(new[] { min.X, min.Y }, unit) }, { "max", ViewBoxes.Wire(new[] { max.X, max.Y }, unit) },
                    { "paper", ViewBoxes.Wire(new[] { low.X, low.Y, high.X, high.Y }, unit) },
                });
                if (min.X < low.X - PaperTolerance || min.Y < low.Y - PaperTolerance || max.X > high.X + PaperTolerance || max.Y > high.Y + PaperTolerance)
                {
                    Notes.Add("it reaches over the edge of sheet '" + sheet.SheetNumber + "': see 'on_sheet', then a smaller crop, another scale or place {at}");
                }
            }
        }

        /// <summary>Read, not assumed: a dependent view shares what is visible with its primary view.</summary>
        private void ShareWithPrimary()
        {
            if (_categories.Count > 0 && _doc.GetElement(View.GetPrimaryViewId()) is View primary && _categories.All(c => primary.GetCategoryHidden(c.Id) == c.Hide))
            {
                Notes.Add("it depends on '" + primary.Name + "', and what is hidden or shown is so there too");
            }
        }

        // ---- helpers ----

        /// <summary>A category by OST_ name, by the name Revit shows, also of an imported drawing, or a part of one as "Walls: Common Edges".</summary>
        internal static Category CategoryNamed(Document doc, string name)
        {
            var colon = name.IndexOf(": ", StringComparison.Ordinal);
            if (colon > 0 && Named(doc.Settings.Categories, name.Substring(0, colon)) is { } parent)
            {
                return Named(parent.SubCategories, name.Substring(colon + 2)) ?? throw Find.NoMatch("part of the category '" + parent.Name + "'", name.Substring(colon + 2), parent.SubCategories.Cast<Category>().Select(c => c.Name));
            }

            var id = ModelTools.ResolveCategory(doc, name).Id;
            return CategoryById(doc, id) ?? throw new BridgeToolException(GatewayErrorCodes.NotFound, "This model has no category '" + name + "'.");
        }

        private static Category? Named(CategoryNameMap map, string name) => map.Cast<Category>().FirstOrDefault(c => string.Equals(c.Name, name.Trim(), StringComparison.OrdinalIgnoreCase));

        private static Category? CategoryById(Document doc, ElementId id) => Category.GetCategory(doc, id) ?? doc.Settings.Categories.Cast<Category>().FirstOrDefault(c => c.Id == id);

        /// <summary>The tab of Visibility/Graphics that has the category; a template locks these one by one.</summary>
        private static BuiltInParameter TabOf(Category category)
        {
            var top = category.Parent ?? category;
            return Ids.Of(top.Id) > 0 ? BuiltInParameter.VIS_GRAPHICS_IMPORT // only an imported drawing brings a category of its own
                : top.CategoryType == CategoryType.Annotation ? BuiltInParameter.VIS_GRAPHICS_ANNOTATION
                : top.CategoryType == CategoryType.AnalyticalModel ? BuiltInParameter.VIS_GRAPHICS_ANALYTICAL_MODEL
                : BuiltInParameter.VIS_GRAPHICS_MODEL;
        }

        private View? Template => View.IsTemplate ? null : _doc.GetElement(View.ViewTemplateId) as View;

        private static bool Locks(View template, BuiltInParameter parameter)
        {
            var id = new ElementId(parameter);
            return template.GetTemplateParameterIds().Contains(id) && !template.GetNonControlledTemplateParameterIds().Contains(id);
        }

        private bool LaterSets(string parameter) => Later.Any(j => j._change.Set.Keys.Any(k => ViewWords.Parameter(k) == parameter));

        /// <summary>All settings are written before anything is hidden, so the lock can be of a template that a later entry gives: that one counts.</summary>
        private bool LeftToTemplate(BuiltInParameter tab, string what)
        {
            if (!(Template is { } template) || !Locks(template, tab) || !LaterSets(ViewWords.Template))
            {
                return false;
            }

            Notes.Add(what + " is left to the view template '" + template.Name + "' of a later entry");
            return true;
        }

        private void Unlocked(BuiltInParameter parameter)
        {
            if (Template is { } template && Locks(template, parameter))
            {
                throw Conflict("the view template '" + template.Name + "' locks it. Pass set {\"template\": \"none\"} in the same entry, or change the template itself: views [" + Ids.Of(template.Id) + "].");
            }
        }

        private void NeedsCrop()
        {
            if (!ViewBoxes.HasCrop(View))
            {
                throw Conflict("a " + (View.IsTemplate ? "view template" : ModelTools.KindOf(View.ViewType)) + " has no crop" + (View is ViewSheet ? ": name the views on it." : "."));
            }
        }

        private string ParameterOf(string key)
        {
            var name = ViewWords.Parameter(key);
            return name == ViewWords.Template && View is ViewSchedule ? nameof(BuiltInParameter.VIEW_TEMPLATE_FOR_SCHEDULE) : name;
        }

        private List<Viewport> Ports() => new FilteredElementCollector(_doc).OfClass(typeof(Viewport)).Cast<Viewport>().Where(p => p.ViewId == View.Id && p.SheetId != ElementId.InvalidElementId).ToList();

        private List<ScheduleSheetInstance> Tables() =>
            new FilteredElementCollector(_doc).OfClass(typeof(ScheduleSheetInstance)).Cast<ScheduleSheetInstance>().Where(t => t.ScheduleId == View.Id && !t.IsTitleblockRevisionSchedule).ToList();

        private static XYZ Xyz(double[] p) => new XYZ(p[0], p[1], p.Length > 2 ? p[2] : 0);

        private static double[] Flat(double[] p) => new[] { p[0], p[1] };

        private static BridgeToolException Conflict(string message) => new BridgeToolException(GatewayErrorCodes.Conflict, message);
    }
}
