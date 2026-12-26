namespace RevitAgent.Bridge.Tools
{
    using System;
    using System.Collections.Generic;
    using System.Linq;
    using Autodesk.Revit.DB;
    using RevitAgent.Bridge.Tools.Checks;
    using RevitAgent.Contracts.Bridge;
    using RevitAgent.Contracts.Bridge.Checks;
    using RevitAgent.Contracts.Bridge.Look;
    using RevitAgent.Contracts.Bridge.Wire;
    using RevitAgent.Contracts.Protocol;
    using RevitException = Autodesk.Revit.Exceptions.ApplicationException;

    /// <summary>
    /// What a close look shows: reads the arguments, makes the view with its crop or section box, colours the asked elements, writes the
    /// picture and tells what is in it. The arithmetic is in Contracts/Bridge/Look. <see cref="Make"/> and <see cref="Export"/> run inside
    /// what <see cref="LookTool"/> rolls back.
    /// </summary>
    internal sealed class LookScene
    {
        public const int MostElements = 200;

        private const int MostGrey = 3000; // overrides of single elements; more would take longer than the picture
        private const double NoHeight = -1e6; // of a point given as [x,y]
        private const double Storey = 3000 / 304.8;

        // A colour that neither Revit's own graphics nor the common pipe systems use; the gateway looks for it in the picture.
        private static readonly byte[] Ink = { 230, 0, 150 };
        private static readonly byte[] Tint = { 252, 220, 240 };

        private static readonly BuiltInCategory[] CutInPlan =
        {
            BuiltInCategory.OST_Doors, BuiltInCategory.OST_Windows, BuiltInCategory.OST_Walls, BuiltInCategory.OST_CurtainWallPanels, BuiltInCategory.OST_CurtainWallMullions,
            BuiltInCategory.OST_Columns, BuiltInCategory.OST_StructuralColumns, BuiltInCategory.OST_Rooms, BuiltInCategory.OST_MEPSpaces,
        };

        private readonly Document _doc;
        private readonly string _target;
        private readonly int _pixels;
        private readonly LengthUnit _unit;
        private readonly string _from;
        private readonly ViewDetailLevel _detail;
        private readonly string _style;
        private readonly bool _links;
        private readonly bool _highlight;
        private readonly bool _annotations;
        private readonly double? _margin;
        private readonly string? _word;
        private readonly P3? _direction;
        private readonly List<Asked> _asked;
        private readonly Box? _area;

        private View _view = null!;
        private LookFrame _frame = null!;
        private PictureSize _size = null!;
        private PlanCut? _cut;

        public LookScene(ToolArgs args, Document doc, string target, int pixels)
        {
            _doc = doc;
            _target = target;
            _pixels = pixels;
            _unit = LengthUnit.Parse(args) ?? (args.Has("points") || args.Has("margin") ? throw LengthUnit.Missing("'points' and 'margin'") : LengthUnit.Millimeters);
            _from = Word(args, "from", LookWords.From) ?? LookWords.Plan;
            _detail = (ViewDetailLevel)Enum.Parse(typeof(ViewDetailLevel), Word(args, "detail", LookWords.Details) ?? "fine", true);
            _style = StyleOf(args.Str("style"), _from);
            _links = args.Bool("links", true);
            _highlight = args.Bool("highlight", true);
            _annotations = args.Bool("annotations", false);
            _margin = Number(args, "margin") is { } margin ? _unit.ToFeet(margin) : (double?)null;
            (_word, _direction) = LookOf(args);
            _asked = AskedElements(args);
            _area = Area(args);
        }

        public List<object?> Notes { get; } = new List<object?>();

        /// <summary>Makes the view and dresses it; the caller has a transaction open.</summary>
        public void Make()
        {
            _asked.ForEach(a => a.Boxes = a.Parts.Select(p => BoxOf(p, null)).Where(b => b.HasValue).Select(b => b!.Value).ToList());
            if (Boxes().Count == 0)
            {
                throw ToolArgs.Invalid("None of the ids has a shape in the model (" + string.Join("; ", _asked.Take(5).Select(a => a.Id + ": " + Why(a, null).Text())) + "). Nothing was exported.");
            }

            try
            {
                switch (_from)
                {
                    case LookWords.Plan: MakePlan(); break;
                    case LookWords.Top:
                    case LookWords.ThreeD: MakeSolid(); break;
                    default: MakeSection(); break;
                }

                _doc.Regenerate();
                Dress();
                _doc.Regenerate();
            }
            catch (RevitException ex)
            {
                throw new BridgeToolException(GatewayErrorCodes.Conflict, "Revit could not make the temporary view (from " + _from + "): " + ModelEdit.Reason(ex) + " Try another from, or export an existing view (view_id or name). The model is unchanged.");
            }
        }

        /// <summary>Writes the picture and describes it, while the view still exists.</summary>
        public WireObject Export()
        {
            var size = ViewExportTools.WritePng(_doc, _view, _target, _size.Pixels, _size.IsUpright);

            // Read back from Revit, not from what was asked for; the depth is that of the plane where the picture begins.
            var crop = _view.CropBox;
            var (right, up) = (ModelSource.Of(_view.RightDirection), ModelSource.Of(_view.UpDirection));
            var origin = _frame.Middle - (right * _frame.Middle.Dot(right)) - (up * _frame.Middle.Dot(up));
            var corners = new[] { crop.Min.X, crop.Max.X }.SelectMany(x => new[] { crop.Min.Y, crop.Max.Y }.Select(y => ModelSource.Of(crop.Transform.OfPoint(new XYZ(x, y, 0))))).ToList();
            var (width, height) = (corners.Max(c => c.Dot(right)) - corners.Min(c => c.Dot(right)), corners.Max(c => c.Dot(up)) - corners.Min(c => c.Dot(up)));
            var low = origin + (right * corners.Min(c => c.Dot(right))) + (up * corners.Min(c => c.Dot(up)));
            var high = low + (right * width) + (up * height);
            var frame = new WireObject
            {
                { "left_bottom", Point(low) },
                { "right_top", Point(high) },
                { "right", Direction(right) },
                { "up", Direction(up) },
                { "width", Length(width) },
                { "height", Length(height) },
                { "units", _unit.Name },
            };
            if (_cut != null)
            {
                frame["cut_at"] = Length(_cut.Cut);
            }

            var shown = Shown();
            var (visible, hidden) = (_asked.Where(a => a.Parts.Any(p => shown.Contains(p.Id))).ToList(), _asked.Where(a => !a.Parts.Any(p => shown.Contains(p.Id))).ToList());
            var answer = new WireObject
            {
                { "path", _target },
                { "width", size.Item1 },
                { "height", size.Item2 },
                { "document", _doc.Title },
                { "from", _from },
                { "scale", _view.Scale },
                { "frame", frame },
                { "visible", visible.Select(a => (object?)Row(a, low, right, up)).ToList() },
                { "not_visible", hidden.GroupBy(a => Why(a, _view).Text(), a => a.Id).Select(g => (object?)new WireObject { { "ids", g.Select(i => (object?)i).ToList() }, { "reason", g.Key } }).ToList() },
            };
            if (_area is { } area && _asked.Count > 0)
            {
                // With ids the points are easily taken for ignored: say where their area is, or that it is not in the picture.
                if (Scope().ShowsArea(_frame, _cut))
                {
                    answer["area"] = new WireObject { { "box", InFrame(area, low, right, up) } };
                }

                if (Scope().Note(_frame, _cut, Margin(), feet => Length(feet).ToString(System.Globalization.CultureInfo.InvariantCulture) + " " + _unit.Name) is { } note)
                {
                    Notes.Add(note);
                }
            }

            if (_highlight && _asked.Count > 0 && LookWords.DrawsEdges(_style))
            {
                answer["highlight"] = Ink.Select(c => (object?)(long)c).ToList();
            }

            return answer;
        }

        // ---- the views ----

        private void MakePlan()
        {
            var levels = new FilteredElementCollector(_doc).OfClass(typeof(Level)).Cast<Level>().ToList();
            var parts = _asked.SelectMany(a => a.Boxes.Select(b => new PlanCut.Part(b.Min.Z, b.Max.Z, a.Parts.Any(p => CutInPlan.Any(c => CheckRun.Is(p, c))))))
                .Concat(_area is { } area ? new[] { new PlanCut.Part(area.Min.Z, area.Max.Z, true) } : new PlanCut.Part[0]).ToList();
            var index = PlanCut.LevelUnder(levels.Select(l => l.ProjectElevation).ToList(), parts.Min(p => p.Low));
            if (index < 0)
            {
                throw ToolArgs.Invalid("The model has no level, so Revit can make no plan. Use from top.");
            }

            var level = levels[index];
            _cut = PlanCut.Of(level.ProjectElevation, parts);
            var plan = ViewPlan.Create(_doc, TypeOf(ViewFamily.FloorPlan, ElementTypeGroup.ViewTypeFloorPlan), level.Id);
            _view = plan;
            Style();
            var range = plan.GetViewRange();
            foreach (var (plane, z) in new[]
            {
                (PlanViewPlane.TopClipPlane, _cut.Top), (PlanViewPlane.CutPlane, _cut.Cut), (PlanViewPlane.BottomClipPlane, _cut.Bottom), (PlanViewPlane.ViewDepthPlane, _cut.Bottom),
            })
            {
                range.SetLevelId(plane, level.Id);
                range.SetOffset(plane, z - level.ProjectElevation);
            }

            plan.SetViewRange(range);
            _doc.Regenerate();

            // In plan a door reaches as far as its leaf swings, which its body in the model does not tell.
            _asked.ForEach(a => a.Boxes.AddRange(a.Parts.Select(p => BoxOf(p, plan)).Where(b => b.HasValue).Select(b => b!.Value)));
            _frame = LookFrame.Around(Eye.Of(_from), Boxes(), Margin());
            Crop();
        }

        private void MakeSection()
        {
            if (_from == LookWords.Section)
            {
                P3 look;
                try
                {
                    look = Eye.SectionLook(_word, _direction, _asked.Select(a => Axis(a.Element)));
                }
                catch (FormatException ex)
                {
                    throw ToolArgs.Invalid(ex.Message + ". Nothing was exported.");
                }

                var first = _asked.Where(a => a.Boxes.Count > 0).Select(a => (Box?)Around(a.Boxes)).FirstOrDefault() ?? _area!.Value;
                _frame = LookFrame.Cut(Eye.Along(look), Boxes(), Margin(), first.Middle);
            }
            else
            {
                _frame = LookFrame.Around(Eye.Of(_from), Boxes(), Margin());
            }

            // CreateSection looks along the box's +Z, from Min.Z (cut plane) to Max.Z (far clip); with Y up its X runs from right to left.
            var transform = Transform.Identity;
            transform.Origin = Xyz(_frame.Middle);
            transform.BasisX = Xyz(_frame.Eye.Right * -1);
            transform.BasisY = Xyz(_frame.Eye.Up);
            transform.BasisZ = Xyz(_frame.Eye.Look);
            var box = new BoundingBoxXYZ { Transform = transform, Min = new XYZ(-_frame.Width / 2, -_frame.Height / 2, 0), Max = new XYZ(_frame.Width / 2, _frame.Height / 2, _frame.Depth) };
            _view = ViewSection.CreateSection(_doc, TypeOf(ViewFamily.Section, ElementTypeGroup.ViewTypeSection), box);
            Style();
            _doc.Regenerate();
            _size = PictureSize.Of(_frame.Width, _frame.Height, _pixels);
            _view.Scale = _size.Scale;
            _view.CropBoxVisible = true;
        }

        private void MakeSolid()
        {
            var eye = Eye.Of(_from);
            _frame = LookFrame.Solid(eye, Boxes(), Margin());
            var view = View3D.CreateIsometric(_doc, TypeOf(ViewFamily.ThreeDimensional, ElementTypeGroup.ViewType3D));
            _view = view;
            Style();
            var room = _frame.Room!.Value;
            view.SetSectionBox(new BoundingBoxXYZ { Min = Xyz(room.Min), Max = Xyz(room.Max) });
            view.SetOrientation(new ViewOrientation3D(Xyz(_frame.Middle - (eye.Look * (_frame.Depth + 10))), Xyz(eye.Up), Xyz(eye.Look)));
            Try(() => view.SetCategoryHidden(new ElementId(BuiltInCategory.OST_SectionBox), true));
            var white = new Color(255, 255, 255);
            Try(() => view.SetBackground(ViewDisplayBackground.CreateGradient(white, white, white)));
            _doc.Regenerate();
            Crop();
        }

        /// <summary>Crops the view to the frame and shows the border, by which the gateway finds the frame in the picture.</summary>
        private void Crop()
        {
            _size = PictureSize.Of(_frame.Width, _frame.Height, _pixels);
            _view.Scale = _size.Scale;
            _view.CropBoxActive = true;
            var crop = _view.CropBox;
            var back = crop.Transform.Inverse;
            var corners = new[] { -0.5, 0.5 }.SelectMany(u => new[] { -0.5, 0.5 }.Select(v =>
                back.OfPoint(Xyz(_frame.Middle + (_frame.Eye.Right * (u * _frame.Width)) + (_frame.Eye.Up * (v * _frame.Height)))))).ToList();
            crop.Min = new XYZ(corners.Min(c => c.X), corners.Min(c => c.Y), crop.Min.Z);
            crop.Max = new XYZ(corners.Max(c => c.X), corners.Max(c => c.Y), crop.Max.Z);
            _view.CropBox = crop;
            _view.CropBoxVisible = true;
        }

        private ElementId TypeOf(ViewFamily family, ElementTypeGroup group)
        {
            var types = Find.Types(_doc, null, typeof(ViewFamilyType)).Cast<ViewFamilyType>().Where(t => t.ViewFamily == family).ToList();
            var usual = _doc.GetDefaultElementTypeId(group);
            return (types.FirstOrDefault(t => t.Id == usual) ?? types.FirstOrDefault())?.Id
                ?? throw ToolArgs.Invalid("'" + _doc.Title + "' has no view type " + family + ", so this view cannot be made here (a family file has none). Try another from, or export an existing view (view_id or name).");
        }

        // ---- how it looks ----

        private void Style()
        {
            if (_view.ViewTemplateId != ElementId.InvalidElementId)
            {
                _view.ViewTemplateId = ElementId.InvalidElementId;
            }

            Try(() => _view.Discipline = ViewDiscipline.Coordination); // the others hide or grey what is not theirs
            _view.DetailLevel = _detail;
            _view.DisplayStyle = (DisplayStyle)Enum.Parse(typeof(DisplayStyle), _style);
            Try(() => _view.AreAnnotationCategoriesHidden = !_annotations);
            Try(() => _view.AreAnalyticalModelCategoriesHidden = true);
            if (!_links)
            {
                Try(() => _view.SetCategoryHidden(new ElementId(BuiltInCategory.OST_RvtLinks), true));
            }

            if (_asked.Any(a => a.Element is Part))
            {
                Try(() => _view.PartsVisibility = PartsVisibility.ShowPartsAndOriginal);
            }

            if (_doc.IsWorkshared)
            {
                foreach (var workset in _asked.Select(a => a.Element.WorksetId).Distinct().Where(w => _doc.GetWorksetTable().GetWorkset(w) is { Kind: WorksetKind.UserWorkset }))
                {
                    Try(() => _view.SetWorksetVisibility(workset, WorksetVisibility.Visible));
                }
            }
        }

        /// <summary>The asked elements in one colour with a light fill, everything else grey.</summary>
        private void Dress()
        {
            if (!_highlight || _asked.Count == 0)
            {
                return;
            }

            var (ink, tint) = (new Color(Ink[0], Ink[1], Ink[2]), new Color(Tint[0], Tint[1], Tint[2]));
            var bright = new OverrideGraphicSettings().SetProjectionLineColor(ink).SetCutLineColor(ink).SetProjectionLineWeight(4).SetCutLineWeight(5);
            if (new FilteredElementCollector(_doc).OfClass(typeof(FillPatternElement)).Cast<FillPatternElement>().FirstOrDefault(p => p.GetFillPattern().IsSolidFill)?.Id is { } solid)
            {
                bright.SetSurfaceForegroundPatternId(solid).SetSurfaceForegroundPatternColor(tint).SetCutForegroundPatternId(solid).SetCutForegroundPatternColor(tint);
            }

            var asked = new HashSet<ElementId>(_asked.SelectMany(a => a.Parts).Select(p => p.Id));
            foreach (var id in asked)
            {
                Try(() => _view.SetElementOverrides(id, bright));
            }

            // Only what the picture can show: the collector of a view also gives elements beside its crop.
            var region = _frame.Region(_cut);
            var others = new FilteredElementCollector(_doc, _view.Id).WhereElementIsNotElementType().WherePasses(new BoundingBoxIntersectsFilter(new Outline(Xyz(region.Min), Xyz(region.Max))))
                .ToElementIds().Where(id => !asked.Contains(id)).ToList();
            if (others.Count > MostGrey)
            {
                Notes.Add("the picture has " + others.Count + " other elements, too many to grey them: ask for fewer elements or pass a smaller margin");
                return;
            }

            var grey = new OverrideGraphicSettings().SetHalftone(true);
            foreach (var id in others)
            {
                Try(() => _view.SetElementOverrides(id, grey));
            }
        }

        private HashSet<ElementId> Shown() => new HashSet<ElementId>(new FilteredElementCollector(_doc, _view.Id).WhereElementIsNotElementType().ToElementIds());

        /// <summary>A setting that some views or elements do not have: the picture is worth having without it.</summary>
        private static void Try(Action set)
        {
            try
            {
                set();
            }
            catch (RevitException)
            {
            }
        }

        // ---- what is in it ----

        private WireObject Row(Asked a, P3 corner, P3 right, P3 up)
        {
            var row = new WireObject { { "id", a.Id }, { "category", a.Element.Category?.Name }, { "type", CheckRun.TypeName(a.Element) } };
            if (a.Boxes.Count > 0)
            {
                row["box"] = InFrame(Around(a.Boxes), corner, right, up);
            }

            row["highlighted"] = _highlight && LookWords.DrawsEdges(_style) && !(a.Element is SpatialElement);
            return row;
        }

        private List<object?> InFrame(Box box, P3 corner, P3 right, P3 up)
        {
            var (u0, v0, u1, v1) = LookFrame.InPicture(box, corner, right, up);
            return new List<object?> { Length(u0), Length(v0), Length(u1), Length(v1) };
        }

        private WhyHidden Why(Asked a, View? view)
        {
            var e = a.Element;
            var why = new WhyHidden
            {
                From = _from,
                HasBody = a.Boxes.Count > 0,
                OwnerView = e.ViewSpecific ? (_doc.GetElement(e.OwnerViewId) as View)?.Name : null,
                WorksetIsClosed = _doc.IsWorkshared && _doc.GetWorksetTable().GetWorkset(e.WorksetId) is { IsOpen: false },
                OtherOption = e.DesignOption is { IsPrimary: false } option ? option.Name : null,
                IsLeftOutAnnotation = !_annotations && e.Category is { CategoryType: CategoryType.Annotation },
            };
            if (view == null)
            {
                return why;
            }

            Try(() => why.HiddenCategory = e.Category is { } c && view.GetCategoryHidden(c.Id) ? c.Name : null);
            Try(() => why.Phase = view.get_Parameter(BuiltInParameter.VIEW_PHASE)?.AsElementId() is { } phase && e.HasPhases() ? e.GetPhaseStatus(phase).ToString() : null);
            if (a.Boxes.Count > 0)
            {
                var look = _frame.Eye.Look;
                var start = _cut != null ? -_cut.Cut : _frame.Middle.Dot(look); // a plan looks down, so its depth counts from the cut
                var depths = Around(a.Boxes).Corners().Select(p => p.Dot(look) - start).ToList();
                (why.Near, why.Far, why.Depth) = (depths.Min(), depths.Max(), _cut != null ? _cut.Cut - _cut.Bottom : _frame.Depth);
            }

            return why;
        }

        // ---- the arguments ----

        /// <summary>An element of <c>ids</c> with the parts that are elements of their own: only they have the lines of a curtain wall or a group.</summary>
        private sealed class Asked
        {
            public Asked(Element element, List<Element> parts)
            {
                Element = element;
                Parts = parts;
            }

            public Element Element { get; }

            public long Id => Ids.Of(Element.Id);

            /// <summary>The element itself and its parts.</summary>
            public List<Element> Parts { get; }

            public List<Box> Boxes { get; set; } = new List<Box>();
        }

        private List<Asked> AskedElements(ToolArgs args)
        {
            var ids = args.IdList("ids").Distinct().ToList();
            if (ids.Count > MostElements)
            {
                throw ToolArgs.Invalid("ids has " + ids.Count + " elements; look at " + MostElements + " or fewer at once.");
            }

            var missing = ids.Where(i => _doc.GetElement(Ids.Make(i)) == null).ToList();
            if (missing.Count > 0)
            {
                throw new BridgeToolException(GatewayErrorCodes.NotFound, "No element with id " + string.Join(", ", missing.Take(20)) + " in '" + _doc.Title + "'. An element of a link has no id here: pass points around it.");
            }

            var elements = ids.Select(i => _doc.GetElement(Ids.Make(i))).ToList();
            if (elements.FirstOrDefault(e => e is ElementType || e is View) is { } wrong)
            {
                throw ToolArgs.Invalid("Element " + Ids.Of(wrong.Id) + (wrong is View ? " is a view: pass it as view_id." : " is a type: pass the ids of placed elements (model_query_elements)."));
            }

            return elements.Select(e => new Asked(e, WithParts(e))).ToList();
        }

        private List<Element> WithParts(Element e)
        {
            var all = new List<Element>();
            var open = new Stack<Element>(new[] { e });
            while (open.Count > 0)
            {
                var next = open.Pop();
                if (all.Any(a => a.Id == next.Id))
                {
                    continue;
                }

                all.Add(next);
                var parts = next switch
                {
                    FamilyInstance f => f.GetSubComponentIds(),
                    Group g => g.GetMemberIds(),
                    AssemblyInstance a => a.GetMemberIds(),
                    Wall { IsStackedWall: true } s => s.GetStackedWallMemberIds(),
                    Wall { CurtainGrid: { } grid } => grid.GetPanelIds().Concat(grid.GetMullionIds()),
                    _ => Enumerable.Empty<ElementId>(),
                };
                foreach (var part in parts.Select(_doc.GetElement).Where(p => p != null))
                {
                    open.Push(part);
                }
            }

            return all;
        }

        private Box? Area(ToolArgs args)
        {
            var points = Points.List(args.Raw["points"], _unit, "points", NoHeight);
            if (points.Count == 0)
            {
                return _asked.Count > 0 ? (Box?)null : throw ToolArgs.Invalid("Pass 'ids' (elements to look at) or 'points' (an area) with 'from'.");
            }

            var heights = points.Where(p => p.Z > NoHeight / 2).Select(p => p.Z).ToList();
            var own = _asked.SelectMany(a => a.Parts).Select(p => BoxOf(p, null)).Where(b => b.HasValue).ToList();
            if (heights.Count == 0 && own.Count == 0)
            {
                throw ToolArgs.Invalid("'points' need a z here: [x,y,z], z = the floor of the storey; two points with different z give the height.");
            }

            var (low, high) = heights.Count > 0 ? (heights.Min(), heights.Max()) : (own.Min(b => b!.Value.Min.Z), own.Max(b => b!.Value.Max.Z));
            high = high - low < 0.01 ? low + Storey : high;
            return new Box(new P3(points.Min(p => p.X), points.Min(p => p.Y), low), new P3(points.Max(p => p.X), points.Max(p => p.Y), high));
        }

        private static (string?, P3?) LookOf(ToolArgs args)
        {
            var raw = args.Raw["look"];
            if (raw == null)
            {
                return (null, null);
            }

            if (raw is List<object?> || raw is WireObject)
            {
                return (null, ModelSource.Of(Points.Parse(raw, LengthUnit.Feet, "look")));
            }

            return (LookWords.Word(new[] { LookWords.Across, LookWords.Along }, WireValues.AsString(raw)) ?? throw ToolArgs.Invalid("'look' must be across, along or a direction [x,y]."), null);
        }

        private static string? Word(ToolArgs args, string name, string[] words) => args.Str(name) is { } given
            ? LookWords.Word(words, given) ?? throw ToolArgs.Invalid("'" + name + "' must be one of " + string.Join(", ", words) + ".")
            : null;

        private static string StyleOf(string? given, string from)
        {
            var valid = EditVocabulary.VisualStyles.Where(s => Enum.IsDefined(typeof(DisplayStyle), s.Style)).ToList();
            var style = given == null ? LookWords.DefaultStyle(from) : EditVocabulary.VisualStyle(given);
            return valid.Any(s => s.Style == style) ? style! : throw ToolArgs.Invalid("'style' must be one of " + string.Join(", ", valid.Select(s => s.Word)) + ".");
        }

        private static double? Number(ToolArgs args, string name)
        {
            try
            {
                return WireValues.AsDouble(args.Raw[name]) is { } value ? value >= 0 ? value : throw ToolArgs.Invalid("'" + name + "' must not be negative.") : (double?)null;
            }
            catch (FormatException)
            {
                throw ToolArgs.Invalid("'" + name + "' must be a number in units.");
            }
        }

        // ---- geometry ----

        private LookScope Scope() => new LookScope(_asked.SelectMany(a => a.Boxes.Select(b => (a.Id, b))).ToList(), _area);

        private IReadOnlyList<Box> Boxes() => Scope().Boxes;

        private double Margin() => _margin ?? LookFrame.DefaultMargin(Boxes());

        private static Box Around(IEnumerable<Box> boxes) => Box.Around(boxes.SelectMany(b => b.Corners()))!.Value;

        private static Box? BoxOf(Element e, View? view)
        {
            Box? box = null;
            if (e.ViewSpecific || e is Group)
            {
                return box; // the box of a group is that of its members
            }

            Try(() => box = e.get_BoundingBox(view) is { } b
                ? Box.Around(new Box(ModelSource.Of(b.Min), ModelSource.Of(b.Max)).Corners().Select(c => ModelSource.Of(b.Transform.OfPoint(Xyz(c)))))
                : null);
            return box;
        }

        /// <summary>
        /// The direction of an element: of its line; of a door the wall it is in; of a part in a run the way through it; else its longer
        /// side when one is clearly longer (a sleeve). Null for a column or a table.
        /// </summary>
        private static P3? Axis(Element e)
        {
            if (e.Location is LocationCurve { Curve: { IsBound: true } curve })
            {
                return ModelSource.Of(curve.GetEndPoint(1) - curve.GetEndPoint(0));
            }

            if (e is FamilyInstance f)
            {
                if (f.Host is Wall)
                {
                    return ModelSource.Of(f.HandOrientation);
                }

                var ends = f.MEPModel?.ConnectorManager?.Connectors.Cast<Connector>().Where(c => c.ConnectorType == ConnectorType.End).Select(c => MepReader.Out(c)).ToList() ?? new List<P3>();
                if (ends.Any(a => ends.Any(b => a.Dot(b) < -0.99)))
                {
                    return ends.First(a => ends.Any(b => a.Dot(b) < -0.99));
                }
            }

            if (!(BoxOf(e, null) is { } box))
            {
                return null;
            }

            var size = box.Max - box.Min;
            return size.X > 1.3 * size.Y ? new P3(1, 0, 0) : size.Y > 1.3 * size.X ? new P3(0, 1, 0) : (P3?)null;
        }

        private static XYZ Xyz(P3 p) => new XYZ(p.X, p.Y, p.Z);

        private double Length(double feet) => Math.Round(_unit.FromFeet(feet), _unit.Name == "mm" ? 1 : _unit.Name == "cm" || _unit.Name == "in" ? 2 : 4);

        private List<object?> Point(P3 p)
        {
            var flat = _from == LookWords.Plan || _from == LookWords.Top; // the height of a plan means nothing
            return new[] { p.X, p.Y, p.Z }.Take(flat ? 2 : 3).Select(v => (object?)Length(v)).ToList();
        }

        private static List<object?> Direction(P3 p) => new[] { p.X, p.Y, p.Z }.Select(v => (object?)(Math.Round(v, 4) + 0.0)).ToList();
    }
}
