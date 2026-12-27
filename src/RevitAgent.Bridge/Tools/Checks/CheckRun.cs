namespace RevitAgent.Bridge.Tools.Checks
{
    using System;
    using System.Collections.Generic;
    using System.Linq;
    using Autodesk.Revit.DB;
    using Autodesk.Revit.DB.Mechanical;
    using RevitAgent.Contracts.Bridge.Checks;
    using RevitAgent.Contracts.Bridge.ShopDrawing;
    using RevitAgent.Contracts.Bridge.Wire;
    using RevitAgent.Contracts.Protocol;

    /// <summary>One call of model_check: what is in its scope and what the caller asked for. The checks share what is slow to read.</summary>
    internal sealed class CheckRun
    {
        private readonly bool _scopeGiven;
        private readonly WireObject _leftOut = new WireObject();
        private List<ModelSource>? _sources;
        private RunGraph? _graph;
        private List<Element>? _mep;
        private SizeTables? _sizes;
        private HashSet<long>? _withoutFeed;
        private List<long> _unreadBoards = new List<long>();
        private Belonging? _belonging;
        private readonly Dictionary<string, ElementId> _categories = new Dictionary<string, ElementId>();

        public CheckRun(ToolContext ctx)
        {
            Context = ctx;
            var args = ctx.Args;
            Doc = ctx.Document();
            var unit = args.Str(LengthUnit.Argument);
            Unit = CheckUnit.Of(unit ?? "mm") ?? throw ToolArgs.Invalid("Unknown units '" + unit + "'. Use one of: " + string.Join(", ", Contracts.Bridge.EditVocabulary.LengthUnits) + ".");
            Clearance = Length(args, "clearance");
            var against = args.List("against");
            Against = against.Where(a => !IsId(a)).Select(a => ModelTools.ResolveCategory(Doc, WireValues.AsString(a) ?? string.Empty).Id).ToList();
            AgainstIds = new SortedSet<long>(against.Where(IsId).Select(a => WireValues.AsLong(a)!.Value));
            MustExist(AgainstIds, " to check against (ids are those of this model; name the elements of a link by their category)");
            Sleeves = args.List("sleeves").Select(WireValues.AsString).Where(s => !string.IsNullOrWhiteSpace(s)).Select(s => s!.Trim()).ToList();
            Rules = ReadRules(args);
            Clock = new CheckClock(Math.Max(1, Math.Min(args.Long("max_seconds") ?? CheckVocabulary.DefaultSeconds, CheckVocabulary.MaxSeconds)));
            Elements = Scope(args, out _scopeGiven);
            Question = string.Join("|", new[] { "ids", "categories", "view_id", "level", "against", "sleeves", "rules", "items", LengthUnit.Argument }.Select(n => WireJson.Serialize(args.Raw[n])).Concat(new[] { Doc.PathName, Doc.Title, Clearance.ToString("R", System.Globalization.CultureInfo.InvariantCulture) }));
        }

        public ToolContext Context { get; }

        public Document Doc { get; }

        /// <summary>What the check design found in this call; null when it was not asked or did not end.</summary>
        public DesignReport? Design { get; set; }

        /// <summary>Everything that decides what is found, to compare only calls that asked the same.</summary>
        public string Question { get; }

        public CheckUnit Unit { get; }

        public CheckClock Clock { get; }

        /// <summary>In feet; 0 when the caller asked for none.</summary>
        public double Clearance { get; }

        /// <summary>The categories of the other side; empty when the caller named none.</summary>
        public List<ElementId> Against { get; }

        public SortedSet<long> AgainstIds { get; }

        /// <summary>The caller named the other side, by category or by id.</summary>
        public bool AgainstGiven => Against.Count + AgainstIds.Count > 0;

        /// <summary>Families or categories that count as sleeves; empty: whatever stands around the run.</summary>
        public List<string> Sleeves { get; }

        /// <summary>The requirement table of the caller; empty when he gave none.</summary>
        public List<Requirement> Rules { get; }

        /// <summary>The elements of the model in the scope of the call: what is built, without annotation, links and what belongs to a view.</summary>
        public List<Element> Elements { get; }

        /// <summary>The caller limited the scope himself.</summary>
        public bool ScopeGiven => _scopeGiven;

        public List<RevitLinkInstance> LinksNotLoaded { get; } = new List<RevitLinkInstance>();

        /// <summary>The model first, then its loaded links.</summary>
        public List<ModelSource> Sources => _sources ??= ModelSource.All(Doc, LinksNotLoaded);

        /// <summary>The runs of the whole model, so that a scope that holds only a part of a run does not cut it.</summary>
        public RunGraph Graph => _graph ??= MepReader.Graph(MepElements, Sources[0]);

        /// <summary>Every pipe, duct, tray, conduit, fitting, accessory and piece of equipment of the model with a connector, in the scope or not.</summary>
        public List<Element> MepElements => _mep ??= new FilteredElementCollector(Doc).WhereElementIsNotElementType()
            .WherePasses(new LogicalOrFilter(new List<ElementFilter> { new ElementClassFilter(typeof(MEPCurve)), new ElementClassFilter(typeof(FamilyInstance)), new ElementClassFilter(typeof(FabricationPart)) }))
            .Where(e => ModelSource.IsBuilt(e) && MepReader.IsMep(e, Sources[0])).OrderBy(e => Ids.Of(e.Id)).ToList();

        public SizeTables Sizes => _sizes ??= new SizeTables(Doc);

        /// <summary>Boards that feed circuits while nothing feeds them, when only one of them can be the first of the building.</summary>
        public HashSet<long> WithoutFeed => _withoutFeed ??= ElectricReader.WithoutFeed(Doc, out _unreadBoards);

        /// <summary>Boards that Revit could not read; known after <see cref="WithoutFeed"/>.</summary>
        public IReadOnlyCollection<long> UnreadBoards => _unreadBoards;

        /// <summary>The level of parts and fittings that have none of their own.</summary>
        public Belonging Belonging => _belonging ??= new Belonging(Doc);

        /// <summary>The columns of the model and its links as they stand in the plan; null until all were read (<see cref="OuterSideCheck"/>).</summary>
        public List<(double Low, double High, RoomEdge Edge)>? Columns { get; set; }

        /// <summary>What stands in the building: walls, floors, families, runs, solids; no rooms, lines or insulation (which belongs to its run), and no part of a family.</summary>
        public IEnumerable<Element> Bodies => Elements.Where(IsBody);

        public static bool IsBody(Element e) =>
            !(e is InsulationLiningBase) && !(e is SpatialElement) && !(e is CurveElement) && !(e is Wall { IsStackedWall: true }) && !(e is FamilyInstance { SuperComponent: not null })
            && (e is HostObject || e is FamilyInstance || e is MEPCurve || e is FabricationPart || e is DirectShape || e.Category is { HasMaterialQuantities: true });

        /// <summary>What can be hit or gone through: a body, or a part of a family, that is built.</summary>
        public static bool IsPart(Element e) => e.Category != null && ModelSource.IsBuilt(e) && (IsBody(e) || e is FamilyInstance { SuperComponent: not null });

        /// <summary>The categories of the other side; the usual ones when the caller named none and no element either.</summary>
        public List<ElementId> AgainstOr(IEnumerable<ElementId> usual) => CheckVocabulary.OtherSide(Against, AgainstIds.Count, usual);

        /// <summary>The elements the caller named for the other side by their ids. One that has no body is told to <paramref name="result"/>.</summary>
        public List<Element> AgainstElements(CheckResult result)
        {
            var elements = new List<Element>();
            foreach (var id in AgainstIds)
            {
                var named = Doc.GetElement(Ids.Make(id));
                var parts = (named is Wall { IsStackedWall: true } stacked ? stacked.GetStackedWallMemberIds().Select(Doc.GetElement) : new[] { named }).Where(e => IsPart(e) && Sources[0].BoxOf(e) != null).ToList();
                elements.AddRange(parts);
                if (parts.Count == 0)
                {
                    result.NotChecked("named in 'against', but there is no body to look at: a type, a level, a link, demolished or in another design option", id);
                }
            }

            return elements;
        }

        /// <summary>The category a rule names; NOT_FOUND with the closest names when the model has none like it.</summary>
        public ElementId CategoryOf(string name)
        {
            if (!_categories.TryGetValue(name, out var id))
            {
                _categories[name] = id = ModelTools.ResolveCategory(Doc, name).Id;
            }

            return id;
        }

        public WireObject ScopeInfo()
        {
            var o = new WireObject { { "elements", Elements.Count } };
            if (_leftOut.Count > 0)
            {
                o["left_out"] = _leftOut;
            }

            return o;
        }

        /// <summary>id, category and type of an element, and the link it is in.</summary>
        public WireObject Describe(Element e, ModelSource? source = null)
        {
            var o = new WireObject { { "id", Ids.Of(e.Id) }, { "category", e.Category?.Name }, { "type", TypeName(e) } };
            if (source?.Link is { } link)
            {
                o["link"] = source.Doc.Title;
                o["link_id"] = Ids.Of(link.Id);
            }

            return o;
        }

        public static string? TypeName(Element e) => e.Document.GetElement(e.GetTypeId()) is ElementType t ? Find.TypeName(t) : Tools.Describe.SafeName(e);

        public static bool Is(Element e, BuiltInCategory category) => e.Category is { } c && Ids.Of(c.Id) == (long)category;

        /// <summary>Names what Revit could not read of the model and its links since the last check.</summary>
        public void TellUnread(CheckResult result)
        {
            foreach (var source in _sources ?? new List<ModelSource>())
            {
                source.Unread.Tell(result);
            }
        }

        /// <summary>Names the links whose content nobody can see now.</summary>
        public void NameMissingLinks(CheckResult result)
        {
            _ = Sources;
            foreach (var link in LinksNotLoaded)
            {
                result.NotChecked("a link that is not loaded: what is in it was not looked at", Ids.Of(link.Id));
            }
        }

        private static List<Requirement> ReadRules(ToolArgs args)
        {
            if (!args.Has("rules"))
            {
                return new List<Requirement>();
            }

            var problems = new List<string>();
            var rules = Requirement.Read(args.Raw["rules"] is string text ? WireJson.Parse(text) : args.Raw["rules"], problems);
            return problems.Count == 0 ? rules : throw ToolArgs.Invalid(string.Join("; ", problems) + ".");
        }

        private static bool IsId(object? value) => value is long || (value is string s && long.TryParse(s, out _));

        private double Length(ToolArgs args, string name)
        {
            try
            {
                return WireValues.AsDouble(args.Raw[name]) is { } value
                    ? value >= 0 ? Unit.ToFeet(value) : throw ToolArgs.Invalid("'" + name + "' must not be negative.")
                    : 0;
            }
            catch (FormatException)
            {
                throw ToolArgs.Invalid("'" + name + "' must be a number in units.");
            }
        }

        private void MustExist(IEnumerable<long> ids, string what)
        {
            var missing = ids.Where(i => Doc.GetElement(Ids.Make(i)) == null).ToList();
            if (missing.Count > 0)
            {
                throw new BridgeToolException(GatewayErrorCodes.NotFound, "No element with id " + string.Join(", ", missing.Take(20)) + " in '" + Doc.Title + "'" + what + ".");
            }
        }

        private List<Element> Scope(ToolArgs args, out bool given)
        {
            var ids = args.IdList("ids");
            var categories = args.List("categories").Select(c => ModelTools.ResolveCategory(Doc, WireValues.AsString(c) ?? string.Empty).Id).ToList();
            var view = args.Long("view_id");
            var level = args.Has("level") ? Find.Level(Doc, args.Raw["level"]) : null;
            given = ids.Count > 0 || categories.Count > 0 || view.HasValue || level != null;

            IEnumerable<Element> elements;
            if (ids.Count > 0)
            {
                MustExist(ids, string.Empty);
                elements = ids.Distinct().Select(i => Doc.GetElement(Ids.Make(i)));
                if (categories.Count > 0)
                {
                    elements = elements.Where(e => e.Category != null && categories.Contains(e.Category.Id));
                }
            }
            else
            {
                var collector = view.HasValue ? new FilteredElementCollector(Doc, Find.ById(Doc, view.Value, "view_id").Id) : new FilteredElementCollector(Doc);
                collector = collector.WhereElementIsNotElementType();
                elements = categories.Count > 0 ? collector.WherePasses(new ElementMulticategoryFilter(categories)) : collector;
            }

            var result = new List<Element>();
            int options = 0, demolished = 0, kept = 0;
            var railings = new RailingParts(Doc);
            foreach (var e in elements)
            {
                if (e is ElementType || e.ViewSpecific || e is RevitLinkInstance || !(e.Category is { CategoryType: CategoryType.Model }))
                {
                    continue;
                }

                if (level != null && Belonging.LevelOf(e)?.Id != level.Id)
                {
                    continue;
                }

                if (e.DesignOption is { IsPrimary: false })
                {
                    options++;
                }
                else if (!ModelSource.IsBuilt(e))
                {
                    demolished++;
                }
                else if (railings.IsKept(e))
                {
                    kept++;
                }
                else
                {
                    result.Add(e);
                }
            }

            if (options > 0)
            {
                _leftOut["in_other_design_options"] = options;
            }

            if (demolished > 0)
            {
                _leftOut["demolished"] = demolished;
            }

            if (kept > 0)
            {
                _leftOut["kept_by_revit_for_railing_types"] = kept;
            }

            return result.OrderBy(e => Ids.Of(e.Id)).ToList(); // the same order in every call
        }
    }

    /// <summary>The level an element belongs to, wherever Revit keeps it for that kind of element.</summary>
    internal static class LevelReader
    {
        private static readonly BuiltInParameter[] Names =
        {
            BuiltInParameter.FAMILY_LEVEL_PARAM, BuiltInParameter.INSTANCE_REFERENCE_LEVEL_PARAM, BuiltInParameter.FAMILY_BASE_LEVEL_PARAM, BuiltInParameter.INSTANCE_SCHEDULE_ONLY_LEVEL_PARAM,
            BuiltInParameter.SCHEDULE_LEVEL_PARAM, BuiltInParameter.RBS_START_LEVEL_PARAM, BuiltInParameter.WALL_BASE_CONSTRAINT, BuiltInParameter.ROOF_BASE_LEVEL_PARAM,
            BuiltInParameter.ROOF_CONSTRAINT_LEVEL_PARAM, BuiltInParameter.STAIRS_BASE_LEVEL_PARAM, BuiltInParameter.STAIRS_RAILING_BASE_LEVEL_PARAM, BuiltInParameter.LEVEL_PARAM,
        };

        public static Level? LevelOf(Element e) =>
            e.Document.GetElement(e.LevelId ?? ElementId.InvalidElementId) as Level
            ?? (MepReader.IsRun(e) ? ((MEPCurve)e).ReferenceLevel : null)
            ?? Names.Select(n => e.get_Parameter(n)).Where(p => p is { StorageType: StorageType.ElementId }).Select(p => e.Document.GetElement(p!.AsElementId()) as Level).FirstOrDefault(l => l != null)
            ?? HangerStandIn.LevelOf(e);
    }
}
