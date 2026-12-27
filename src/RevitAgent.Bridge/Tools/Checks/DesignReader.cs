namespace RevitAgent.Bridge.Tools.Checks
{
    using System;
    using System.Collections.Generic;
    using System.Linq;
    using Autodesk.Revit.DB;
    using RevitAgent.Contracts.Bridge;
    using RevitAgent.Contracts.Bridge.Checks;
    using RevitAgent.Contracts.Bridge.ShopDrawing;
    using RevitAgent.Contracts.Bridge.Wire;
    using RevitAgent.Contracts.Protocol;

    /// <summary>One item of a design, read the way model_create_elements reads it, but without making anything.</summary>
    internal sealed class DesignItem
    {
        public DesignItem(int index, string kind, WireObject raw)
        {
            (Index, Kind, Raw) = (index, kind, raw);
            var sorted = new WireObject();
            foreach (var name in raw.Keys.OrderBy(k => k, StringComparer.Ordinal))
            {
                sorted[name] = raw[name];
            }

            Key = WireJson.Serialize(sorted);
            var asked = raw.Keys.Where(k => raw[k] != null);
            Gaps = new DesignGaps(kind, DesignReader.HasZ(raw["points"]) ? asked.Concat(new[] { DesignGaps.Z }) : asked);
        }

        public int Index { get; }

        public string Kind { get; }

        /// <summary>As the caller wrote it.</summary>
        public WireObject Raw { get; }

        /// <summary>The text of the item, whatever the order of its properties and its place in the list.</summary>
        public string Key { get; }

        /// <summary>With the ids of the levels of this model instead of their names in the design.</summary>
        public WireObject Prepared { get; set; } = new WireObject();

        public CreateItem Asked { get; set; } = null!;

        /// <summary>The type that the item names; null when it names none or the model does not have it.</summary>
        public ElementType? Type { get; set; }

        public List<DesignPart> Parts { get; } = new List<DesignPart>();

        /// <summary>Why no element can be compared with it.</summary>
        public string? NotJudged { get; set; }

        /// <summary>What the model lacks, so that the item cannot be there.</summary>
        public string? Lacks { get; set; }

        /// <summary>What the item asks for and nothing is compared with.</summary>
        public DesignGaps Gaps { get; }

        /// <summary>The item says how high it is.</summary>
        public bool HasHeight { get; set; }

        /// <summary>"wall 'Generic - 200mm' at [0, 0]"</summary>
        public string Label
        {
            get
            {
                var name = new[] { "number", "name", "type", "path", "category" }.Select(n => Raw[n]).FirstOrDefault(v => v != null && !(v is WireObject || v is List<object?>));
                var point = Raw["points"] is List<object?> { Count: > 0 } points ? points[0] is List<object?> || points[0] is WireObject ? points[0] : points : null;
                return Kind + (name == null ? string.Empty : " '" + WireValues.AsString(name) + "'") + (point == null ? string.Empty : " at " + WireJson.Serialize(point));
            }
        }
    }

    /// <summary>
    /// Reads the items of a design with the parsers of model_create_elements, so that an item it would refuse is refused here with the same
    /// words. A type or level that the model does not have is no mistake of the item: the design can be older than the model, or newer.
    /// </summary>
    internal sealed class DesignReader
    {
        private const int MaxErrors = 10;

        private readonly CheckRun _run;
        private readonly LengthUnit? _unit;
        private readonly List<object?> _raw;
        private readonly WallSides _amongItems;
        private readonly WallSides _amongAll;
        private readonly HostFaces _faces = new HostFaces(); // nothing changes the model during a check
        private readonly Dictionary<string, ElementType?> _types = new Dictionary<string, ElementType?>(StringComparer.OrdinalIgnoreCase);
        private readonly Dictionary<string, (Level? Level, double Elevation)> _planned = new Dictionary<string, (Level? Level, double Elevation)>(StringComparer.OrdinalIgnoreCase);

        public DesignReader(CheckRun run)
        {
            _run = run;
            _unit = LengthUnit.Parse(run.Context.Args);
            _raw = run.Context.Args.List("items");
            _amongItems = new WallSides(run.Doc, _raw, Fresh, WallSides.Others.None);
            _amongAll = new WallSides(run.Doc, _raw, Fresh, WallSides.Others.BuiltModel);
        }

        private Document Doc => _run.Doc;

        public LengthUnit? Unit => _unit;

        /// <summary>The ids that answer for an item, for element_items of another one; filled when they are known.</summary>
        public Dictionary<long, List<long>> Answers { get; } = new Dictionary<long, List<long>>();

        public List<DesignItem> Read()
        {
            if (_raw.Count == 0 || _raw.Count > CheckVocabulary.MaxItems)
            {
                throw ToolArgs.Invalid("'items' must list 1 to " + CheckVocabulary.MaxItems + " elements of the design, as in model_create_elements.");
            }

            var (items, errors) = (new List<DesignItem>(), new List<string>());
            var names = EditVocabulary.CreateKinds;
            void Try(int index, Func<string> kind, Action read)
            {
                try
                {
                    read();
                }
                catch (Exception ex) // whatever model_create_elements would answer for this item
                {
                    errors.Add("items[" + index + "] (" + kind() + "): " + ModelEdit.Reason(ex));
                }
            }

            for (var i = 0; i < _raw.Count; i++)
            {
                var kind = "?";
                Try(i, () => kind, () =>
                {
                    var raw = _raw[i] as WireObject ?? throw ToolArgs.Invalid("must be an object with 'kind'.");
                    kind = new ToolArgs(raw).ReqStr("kind").ToLowerInvariant();
                    if (!names.Contains(kind))
                    {
                        throw ToolArgs.Invalid("Unknown kind '" + kind + "'. Use one of: " + string.Join(", ", names) + ".");
                    }

                    if (raw["set"] != null && !(raw["set"] is WireObject))
                    {
                        throw ToolArgs.Invalid("'set' must be an object {parameter: value}.");
                    }

                    items.Add(new DesignItem(i, kind, raw));
                });
            }

            foreach (var level in items.Where(i => i.Kind == "level"))
            {
                Try(level.Index, () => level.Kind, () => ReadOne(level));
            }

            PlanLevels(items);
            foreach (var item in items.Where(i => i.Kind != "level"))
            {
                Try(item.Index, () => item.Kind, () => ReadOne(item));
            }

            return errors.Count == 0 ? items : throw ToolArgs.Invalid(
                "Nothing was checked: " + errors.Count + " of " + _raw.Count + " items cannot be read. " + Told(ItemErrors.Join(errors)));
        }

        private static string Told(List<string> errors) =>
            string.Join(" | ", errors.Take(MaxErrors)) + (errors.Count > MaxErrors ? " | (+" + (errors.Count - MaxErrors) + " more)" : string.Empty);

        /// <summary>The item read once more for the comparison, with the type that the element has: its thickness decides where the middle of a wall is.</summary>
        public CreateItem Again(DesignItem item, ElementType? type)
        {
            var fresh = New(item.Prepared);
            try
            {
                fresh.Outside = item.Asked.Outside;
                Parse(fresh, item, type ?? item.Type);
                return fresh;
            }
            catch (Exception)
            {
                return item.Asked; // the item does not go with that type: compared as it was read first
            }
        }

        /// <summary>Where the outside is for this wall of an item without "flip" when the items alone close an outline; else null.</summary>
        public string? Outside(DesignPart part) => _amongItems.Of(part.Item).Side == null ? null : _amongItems.Each(part.Item)[part.Segment].Side;

        /// <summary>The item with this index as it can be read by itself, for the plan of all walls.</summary>
        private CreateItem? Fresh(int index)
        {
            var item = new DesignItem(index, "wall", (WireObject)_raw[index]!);
            Prepare(item);
            return item.Lacks == null ? New(item.Prepared) : null;
        }

        private CreateItem New(WireObject raw) => new CreateItem(_run.Context, Doc, raw, _unit)
        {
            MadeBy = index => Answers.TryGetValue(index, out var ids) ? ids : Enumerable.Empty<long>(),
            Faces = _faces,
        };

        private void ReadOne(DesignItem item)
        {
            if (DesignKinds.NotCompared.TryGetValue(item.Kind, out var why))
            {
                item.NotJudged = why;
                return;
            }

            if (item.Raw["all"] is { } all && WireValues.AsBool(all) == true)
            {
                item.NotJudged = "'all' names no single room: pass one item with a point for each room, or ask the check hosts_levels for rooms without an area";
                return;
            }

            Prepare(item);
            item.Asked = New(item.Prepared);
            item.Asked.Outside = () => _amongItems.Of(item.Index) is { Side: not null } side ? side : _amongAll.Of(item.Index); // as when it was made
            if (item.Lacks != null || !DesignKinds.Categories.ContainsKey(item.Kind) && !(item.Kind is "family_instance" or "solid" or "inline_part"))
            {
                return; // a type, a material, insulation: looked for by its name or its run
            }

            try
            {
                Parse(item.Asked, item, item.Type);
            }
            catch (BridgeToolException ex) when (ex.Code == GatewayErrorCodes.NotFound)
            {
                item.Lacks = ModelEdit.Reason(ex);
                return;
            }

            if (item.NotJudged == null)
            {
                AddParts(item);
            }
        }

        // ---- names of the design in this model ----

        private void Prepare(DesignItem item)
        {
            var raw = item.Prepared;
            foreach (var entry in item.Raw)
            {
                raw[entry.Key] = entry.Value;
            }

            item.HasHeight = item.Kind == "solid" || raw["elevation"] != null || raw["level"] != null || HasZ(raw["points"]);
            if (raw["type"] is { } type && TypeClass(item.Kind) is { } typeClass)
            {
                item.Type = TypeOf(type, typeClass) ?? (raw["sizes"] != null && typeClass == typeof(FamilySymbol) ? OpeningSizer.TypesOf(Doc, WireValues.AsString(type)).FirstOrDefault() : null)
                    ?? (item.Kind == "family_type" ? SystemTypeOf(type) : null);
                if (item.Type == null && item.Kind == CreateRoofStairKinds.Stair)
                {
                    raw["type"] = null; // its own parser looks for the type
                }
            }

            foreach (var name in new[] { "level", "top_level" })
            {
                if (raw[name] != null)
                {
                    LevelOfModel(item, raw, name);
                }
            }

            if (raw["element"] != null)
            {
                var gone = new CreateItem(_run.Context, Doc, new WireObject { { "element", raw["element"] } }, _unit).IdList("element").Where(id => Doc.GetElement(Ids.Make(id)) == null).ToList();
                if (gone.Count > 0)
                {
                    raw["element"] = null;
                    item.Gaps.Add("this model does not have " + string.Join(", ", gone.Take(5)), "element");
                }
            }
        }

        /// <summary>
        /// A level by its name in the model, else the one that stands where the design has a level of this name. When neither is there, the points
        /// get their height from the design.
        /// </summary>
        private void LevelOfModel(DesignItem item, WireObject raw, string name)
        {
            var key = raw[name];
            var text = WireValues.AsString(key)?.Trim() ?? string.Empty;
            try
            {
                raw[name] = Ids.Of(Find.Level(Doc, key).Id);
            }
            catch (BridgeToolException) when (_planned.TryGetValue(text, out var planned))
            {
                raw[name] = planned.Level == null ? null : (object)Ids.Of(planned.Level.Id);
                if (planned.Level != null)
                {
                    return;
                }

                if (name == "top_level" || item.Kind is CreateRoomKind.Room or CreateRoomKind.Space)
                {
                    item.Lacks = "its " + name + " '" + text + "' is not in the model";
                    return;
                }

                raw["points"] = Raised(raw["points"], (_unit?.FromFeet(planned.Elevation) ?? 0) + (WireValues.AsDouble(raw["elevation"]) ?? 0));
                raw["elevation"] = null;
            }
        }

        private static object? Raised(object? points, double z)
        {
            object? One(object? p) => p is List<object?> { Count: 2 } flat ? new List<object?> { flat[0], flat[1], z } : p;
            return points is List<object?> { Count: > 0 } list && list[0] is List<object?> ? list.Select(One).ToList() : One(points);
        }

        internal static bool HasZ(object? points) => points is List<object?> { Count: > 0 } list && (list[0] is List<object?> { Count: 3 } || list[0] is WireObject { } p && p["z"] != null || (list.Count == 3 && !(list[0] is List<object?> || list[0] is WireObject)));

        /// <summary>Where the levels of the design are in this model: by name, else by height.</summary>
        private void PlanLevels(List<DesignItem> items)
        {
            var own = items.Where(i => i.Parts.Count > 0).ToList(); // only levels are read by now
            var levels = CreateModelKinds.Levels(Doc);
            var match = DesignMatcher.Run(own.SelectMany(i => i.Parts).ToList(), levels.Select(l => DesignThings.Of(l, _run.Sources[0])!).ToList());
            foreach (var part in own.SelectMany(i => i.Parts).Where(p => p.Name != null))
            {
                _planned[part.Name!] = (match.Of(part).Select(t => (Level)Doc.GetElement(Ids.Make(t.Id))).FirstOrDefault(), part.From.Z);
            }
        }

        private static Type? TypeClass(string kind)
        {
            switch (kind)
            {
                case "wall": return typeof(WallType);
                case "pipe": return typeof(Autodesk.Revit.DB.Plumbing.PipeType);
                case "duct": return typeof(Autodesk.Revit.DB.Mechanical.DuctType);
                case "cable_tray": return typeof(Autodesk.Revit.DB.Electrical.CableTrayType);
                case "conduit": return typeof(Autodesk.Revit.DB.Electrical.ConduitType);
                case "floor": return typeof(FloorType);
                case "ceiling": return typeof(CeilingType);
                case "roof": return typeof(RoofType);
                case "stair": return typeof(Autodesk.Revit.DB.Architecture.StairsType);
                case "family_instance":
                case "inline_part":
                case "family_type": return typeof(FamilySymbol);
                case CreateRailingKind.Kind: return typeof(Autodesk.Revit.DB.Architecture.RailingType);
                case "layered_type": return typeof(HostObjAttributes);
                case "mep_type": return typeof(MEPCurveType);
                default: return null;
            }
        }

        private ElementType? SystemTypeOf(object key)
        {
            try
            {
                return CreateResourceKinds.SystemType(Doc, key);
            }
            catch (BridgeToolException)
            {
                return null; // what it was copied from is only a help to find it
            }
        }

        /// <summary>The type by its name, the first one when several have it; null when the model has none.</summary>
        private ElementType? TypeOf(object key, Type typeClass)
        {
            var text = WireValues.AsString(key)?.Trim() ?? string.Empty;
            var cached = typeClass.Name + "|" + (key is string) + "|" + text;
            if (!_types.TryGetValue(cached, out var type))
            {
                try
                {
                    type = Find.Type(Doc, key, "type", typeClass: typeClass);
                }
                catch (BridgeToolException)
                {
                    type = Find.Types(Doc, typeClass: typeClass).FirstOrDefault(t => DesignNames.Answers(text, t.FamilyName, t.Name, Ids.Of(t.Id))); // several have this name
                }

                _types[cached] = type;
            }

            return type;
        }

        /// <summary>The category of a family that the model does not have yet: of what a family_type in the list is copied from, or as the item says.</summary>
        private string? CategoryOf(DesignItem item)
        {
            if (item.Raw["category"] != null) // what the caller says it is comes before what the named family is
            {
                return Ids.BuiltInCategoryName(ModelTools.ResolveCategory(Doc, WireValues.AsString(item.Raw["category"])!).Id);
            }

            if (item.Type?.Category is { } known)
            {
                return Ids.BuiltInCategoryName(known.Id);
            }

            var name = WireValues.AsString(item.Raw["type"]);
            for (var step = 0; step < 5 && name != null; step++)
            {
                var maker = _raw.OfType<WireObject>().FirstOrDefault(r => DesignNames.Same(WireValues.AsString(r["kind"]), "family_type") && WireValues.AsString(r["name"]) is { } made
                    && (DesignNames.Same(made, name) || name.EndsWith(": " + made, StringComparison.OrdinalIgnoreCase)));
                if (maker?["type"] == null)
                {
                    return null;
                }

                if (TypeOf(maker["type"]!, typeof(FamilySymbol))?.Category is { } source)
                {
                    return Ids.BuiltInCategoryName(source.Id);
                }

                name = WireValues.AsString(maker["type"]);
            }

            return null;
        }

        // ---- the place ----

        /// <summary>Fills the Place of <paramref name="item"/> as the handler of its kind does before it makes something.</summary>
        private void Parse(CreateItem item, DesignItem design, ElementType? type)
        {
            var place = item.Place;
            switch (design.Kind)
            {
                case "wall":
                    CreateModelKinds.ReadWall(item, type as WallType ?? Doc.GetElement(Doc.GetDefaultElementTypeId(ElementTypeGroup.WallType)) as WallType
                        ?? Find.Types(Doc, typeClass: typeof(WallType)).Cast<WallType>().First(t => t.Kind == WallKind.Basic));
                    break;
                case "pipe":
                case "duct":
                case "cable_tray":
                case "conduit":
                    CreateMepRoutes.Read(item);
                    break;
                case "level":
                    place.Z = CreateModelKinds.ElevationOf(item);
                    break;
                case "grid":
                    place.Points = CreateModelKinds.GridLine(item);
                    break;
                case "floor":
                case "ceiling":
                    place.Z = CreateSlabKinds.SameZ(item, CreateSlabKinds.ReadLoops(item, notches: true).Loops);
                    break;
                case "ground":
                    CreateSlabKinds.ReadLoops(item);
                    break;
                case "roof":
                    CreateRoofStairKinds.ReadRoof(item);
                    break;
                case CreateRoofStairKinds.Stair:
                    CreateRoofStairKinds.PlanStair(item);
                    break;
                case "solid":
                    CreateSolidKinds.Read(item);
                    break;
                case CreateRoomKind.Room:
                case CreateRoomKind.Space:
                    (place.Level, place.Points) = (CreateRoomKind.LevelOf(item), item.Points(1, 1));
                    break;
                case CreateRailingKind.Kind:
                    Railing(item, design);
                    break;
                case CreateRoomLineKind.Kind:
                    CreateModelKinds.Place(item, 2);
                    design.HasHeight = false; // they lie on their level
                    break;
                case "inline_part":
                    place.Points = item.Points(1, 1, CreateModelKinds.NoZ);
                    break;
                default:
                    Family(item, design, type as FamilySymbol);
                    break;
            }
        }

        /// <summary>Without points it is what stands on the sides of its host, which has no place of its own to look at.</summary>
        private static void Railing(CreateItem item, DesignItem design)
        {
            if (!item.Has("points"))
            {
                return;
            }

            var hosted = design.Raw["element"] != null || design.Raw["element_items"] != null;
            var (_, points) = CreateModelKinds.Place(item, 2, host: CreateModelKinds.HostOf(item));
            if (new RailingPath(points.Select(ModelSource.Of).ToList()).Problem(CheckUnit.Of(item.Unit!.Name)!) is { } problem)
            {
                throw ToolArgs.Invalid(problem + ".");
            }

            design.HasHeight &= !hosted; // the host carries it up and down
        }

        private void Family(CreateItem item, DesignItem design, FamilySymbol? symbol)
        {
            var kind = symbol?.Family.FamilyPlacementType;
            if (kind is FamilyPlacementType.ViewBased or FamilyPlacementType.CurveBasedDetail)
            {
                design.NotJudged = DesignKinds.NotCompared["view"];
                return;
            }

            var count = kind is FamilyPlacementType.CurveBased or FamilyPlacementType.CurveDrivenStructural ? 2 : 1;
            var host = CreateModelKinds.HostOf(item);
            var (_, points) = CreateModelKinds.Place(item, symbol == null ? 1 : count, symbol == null ? 2 : count, host);
            host ??= symbol != null && kind is FamilyPlacementType.WorkPlaneBased or FamilyPlacementType.CurveBased ? InstanceHost.OfFace(item, symbol!, points) : null; // as create finds it
            var ownHeight = item.Has("elevation") || HasZ(item.Key("points"));
            if (!ownHeight && kind is FamilyPlacementType.OneLevelBasedHosted or FamilyPlacementType.WorkPlaneBased or FamilyPlacementType.CurveBased && !IsDoor(symbol))
            {
                design.HasHeight = false; // the sill of a window, a lamp on a ceiling: the host or the type decides
            }

            if (!ownHeight && symbol == null && DesignKinds.HostDecidesHeight(CategoryOf(design)))
            {
                design.HasHeight = false;
            }

            if (host != null && kind is FamilyPlacementType.WorkPlaneBased or FamilyPlacementType.CurveBased)
            {
                item.Place.Given = points;
                points = item.Place.Points = InstanceHost.OnFace(item, host!, points); // create puts it on that face
            }

            if (!design.HasHeight)
            {
                item.Place.Points = points.Select(p => CreateModelKinds.At(p, CreateModelKinds.NoZ)).ToList();
            }
        }

        private static bool IsDoor(FamilySymbol? symbol) => symbol?.Category is { } c && Ids.Of(c.Id) == (long)BuiltInCategory.OST_Doors;

        private void AddParts(DesignItem item)
        {
            var place = item.Asked.Place;
            var level = item.Asked.Has("level") ? place.Level?.Name : null;
            var z = item.HasHeight;
            DesignPart Add(DesignForm form, XYZ from, XYZ to, double? low, double? high = null)
            {
                var part = new DesignPart(item.Index, item.Parts.Count, item.Key, form, ModelSource.Of(from), ModelSource.Of(to))
                {
                    Type = TypeClass(item.Kind) == null ? null : WireValues.AsString(item.Raw["type"]),
                    Level = level,
                    Low = z ? low : null,
                    High = z ? high : null,
                };
                if (DesignKinds.Categories.TryGetValue(item.Kind, out var categories))
                {
                    part.Categories.UnionWith(categories);
                }

                item.Parts.Add(part);
                return part;
            }

            DesignPart Area(IEnumerable<XYZ> points, double? low)
            {
                var all = points.ToList();
                return Add(DesignForm.Area, new XYZ(all.Min(p => p.X), all.Min(p => p.Y), 0), new XYZ(all.Max(p => p.X), all.Max(p => p.Y), 0), low);
            }

            switch (item.Kind)
            {
                case "wall" when place.Loops != null:
                    var face = place.Loops[0];
                    var (left, right) = EndsOf(face);
                    Add(DesignForm.Line, left, right, face.Min(p => p.Z), face.Max(p => p.Z)).InPlan = true;
                    break;
                case "wall":
                    var line = place.Wall!;
                    var middle = line.Centers(place.Points!);
                    for (var i = 1; i < middle.Count; i++)
                    {
                        var wall = Add(DesignForm.Line, middle[i - 1], middle[i], middle[i].Z, line.Top == null ? null : line.Top.ProjectElevation + line.TopOffset);
                        (wall.InPlan, wall.InPieces) = (true, true);
                    }

                    break;
                case "pipe":
                case "duct":
                case "cable_tray":
                case "conduit":
                    var corners = place.Route!.Corners;
                    for (var i = 1; i < corners.Count; i++)
                    {
                        var run = Add(DesignForm.Line, MepElements.P(corners[i - 1]), MepElements.P(corners[i]), null);
                        (run.InPlan, run.InPieces) = (!z, true);
                    }

                    break;
                case CreateRailingKind.Kind when place.Points != null:
                    var path = place.Points.Select(ModelSource.Of).ToList();
                    var rail = path.Count == 2 ? Add(DesignForm.Line, place.Points[0], place.Points[1], place.Points[0].Z) : Area(place.Points, place.Points[0].Z);
                    (rail.Path, rail.InPlan, rail.InPieces) = (path, path.Count == 2, true);
                    break;
                case CreateRailingKind.Kind:
                    break; // looked for by its host
                case CreateRoomLineKind.Kind:
                    for (var i = 1; i < place.Points!.Count; i++)
                    {
                        var border = Add(DesignForm.Line, place.Points[i - 1], place.Points[i], null);
                        (border.InPlan, border.InPieces, border.Level) = (true, true, place.Level!.Name);
                    }

                    break;
                case "level":
                    var at = new XYZ(0, 0, place.Z!.Value);
                    var datum = Add(DesignForm.Point, at, at, null);
                    (datum.Low, datum.Name, datum.ByName, datum.HeightReach) = (place.Z, item.Asked.Str("name"), true, DesignMatcher.Reach);
                    break;
                case "grid":
                    var grid = Add(DesignForm.Line, place.Points![0], place.Points[1], null);
                    (grid.InPlan, grid.Name, grid.ByName, grid.Low) = (true, item.Asked.Str("name"), true, null);
                    break;
                case "floor":
                case "roof":
                    Area(place.Loops![0], place.Z);
                    break;
                case "ceiling":
                    Area(place.Loops![0], item.Asked.Has("elevation") || HasZ(item.Raw["points"]) ? place.Z : null);
                    item.HasHeight = item.Parts[0].Low != null;
                    break;
                case "ground":
                    Area(place.Loops![0], place.Loops[0].Max(p => p.Z));
                    break;
                case CreateRoofStairKinds.Stair:
                    Add(DesignForm.Line, place.Points![0], place.Points[1], place.Points[0].Z, place.Points[0].Z + place.Height!.Value).InPlan = true;
                    break;
                case "solid":
                    Solid(item, Area);
                    break;
                case CreateRoomKind.Room:
                case CreateRoomKind.Space:
                    var room = Add(DesignForm.Point, place.Points![0], place.Points[0], null);
                    (room.Low, room.Level, room.Name) = (null, place.Level!.Name, item.Asked.Str("number"));
                    break;
                case "inline_part":
                    var valve = place.Points![0];
                    Add(DesignForm.Point, valve, valve, valve.Z == CreateModelKinds.NoZ ? null : valve.Z).Categories.UnionWith(CategoryOf(item) is { } own ? new[] { own } : new[] { "OST_PipeAccessory", "OST_DuctAccessory" });
                    item.HasHeight = valve.Z != CreateModelKinds.NoZ;
                    break;
                default:
                    var points = place.Points!;
                    var one = Add(points.Count == 2 ? DesignForm.Line : DesignForm.Point, points[0], points[points.Count - 1], points[0].Z);
                    one.InPlan = points.Count == 2 && !z;
                    if (CategoryOf(item) is { } category)
                    {
                        one.Categories.Add(category);
                    }

                    break;
            }
        }

        /// <summary>The two ends, in plan, of a wall that is given by the corners of its face.</summary>
        internal static (XYZ From, XYZ To) EndsOf(List<XYZ> face)
        {
            XYZ InPlan(XYZ p) => new XYZ(p.X, p.Y, 0);
            var way = face.Select(p => InPlan(p - face[0])).OrderByDescending(p => p.GetLength()).First();
            var along = face.OrderBy(p => p.DotProduct(way)).ToList();
            return (along[0], along[along.Count - 1]);
        }

        private static void Solid(DesignItem item, Func<IEnumerable<XYZ>, double?, DesignPart> area)
        {
            var place = item.Asked.Place;
            var at = place.Points![0];
            XYZ Of(double[] p) => new XYZ(p[0], p[1], p[2]);
            var corners = SolidMeasure.Extents(place.Parts!, new[] { at.X, at.Y, at.Z }, place.Degrees) is { } box
                ? new[] { Of(box.Low), Of(box.High) }
                : place.Parts!.SelectMany(p => new[] { -0.5, 0.5 }.Select(half => at + Of(p.Middle(place.Degrees)) + Of(p.Size).Multiply(half))).ToArray(); // round parts: good enough to find it
            var part = area(corners, corners.Min(c => c.Z));
            part.Solid = true;
            part.Categories.Add(Ids.BuiltInCategoryName(CreateSolidKinds.Read(item.Asked)) ?? "OST_GenericModel");
        }
    }
}
