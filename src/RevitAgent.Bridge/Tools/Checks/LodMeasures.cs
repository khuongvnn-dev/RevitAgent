namespace RevitAgent.Bridge.Tools.Checks
{
    using System;
    using System.Collections.Generic;
    using System.Linq;
    using Autodesk.Revit.DB;
    using Autodesk.Revit.DB.Architecture;
    using Autodesk.Revit.DB.Electrical;
    using Autodesk.Revit.DB.Mechanical;
    using Autodesk.Revit.DB.Plumbing;
    using Autodesk.Revit.DB.Structure;
    using RevitAgent.Contracts.Bridge.Checks;
    using RevitAgent.Contracts.Bridge.Mep;
    using RevitException = Autodesk.Revit.Exceptions.ApplicationException;

    /// <summary>
    /// Measures the answers to <see cref="LodQuestions"/> for the elements of one check. What is slow (the ways of runs through hosts, stairs) is
    /// read once, when the first element asks for it; every rule has its own share of the time (<see cref="RuleClock"/>).
    /// </summary>
    internal sealed class LodMeasures
    {
        private const double Into = ClashKinds.Into;
        private const string Late = "the time was over before all runs were followed through their hosts";
        private const string NoMaterial = "neither its material (class, physical asset, name) nor its family says whether it is concrete, steel or timber";
        private const string NoSolid = "it has no solid that could be measured";

        private static readonly HashSet<string> Holding = new HashSet<string>
        {
            "OST_Walls", "OST_Floors", "OST_Roofs", "OST_Ceilings", "OST_StructuralColumns", "OST_Columns", "OST_StructuralFraming", "OST_StructuralTruss", "OST_StructuralFoundation", "OST_Stairs", "OST_Ramps",
            "OST_Topography", "OST_Toposolid", "OST_BuildingPad", "OST_Hardscape", "OST_Roads",
        };

        private static readonly HashSet<string> Structure = new HashSet<string>
        {
            "OST_Walls", "OST_Floors", "OST_Roofs", "OST_StructuralColumns", "OST_Columns", "OST_StructuralFraming", "OST_StructuralTruss", "OST_StructuralFoundation", "OST_Stairs", "OST_StructConnections",
        };

        private static readonly HashSet<string> Embedding = new HashSet<string> { "OST_Walls", "OST_Floors", "OST_Roofs", "OST_StructuralFoundation" };
        private static readonly HashSet<string> Grounds = new HashSet<string> { "OST_Topography", "OST_Toposolid" };
        private static readonly HashSet<string> Slabs = new HashSet<string> { "OST_Floors", "OST_Roofs", "OST_Ceilings" };
        private static readonly HashSet<string> Standing = new HashSet<string> { "OST_Furniture", "OST_FurnitureSystems", "OST_Casework", "OST_SpecialityEquipment", "OST_FoodServiceEquipment", "OST_MedicalEquipment", "OST_Site" };

        private readonly CheckRun _run;
        private readonly CheckResult _result;
        private readonly LodNeighbours _near;
        private readonly ClashCheck.Pairs _pairs;
        private readonly ModelSource _own;
        private readonly Dictionary<ElementId, StairFacts?> _stairs = new Dictionary<ElementId, StairFacts?>();
        private Passes? _passes;
        private Dictionary<long, double>? _stairsThrough;
        private readonly Dictionary<ElementId, TriMesh> _hosts = new Dictionary<ElementId, TriMesh>();
        private readonly Dictionary<(ElementId Host, Neighbour By), bool?> _goesOn = new Dictionary<(ElementId Host, Neighbour By), bool?>();
        private List<BarSet>? _bars;
        private List<long>? _firstBoards;
        private List<long> _unreadBoards = new List<long>();
        private HashSet<ElementId>? _connected;
        private bool? _hasRooms;

        public LodMeasures(CheckRun run, CheckResult result)
        {
            (_run, _result, _own, _near, _pairs) = (run, result, run.Sources[0], new LodNeighbours(run), new ClashCheck.Pairs(run));
            Clock = new RuleClock(run.Clock);
        }

        public RuleClock Clock { get; }

        /// <summary>Pairs of bodies that clash_free compared, and what near them has no body.</summary>
        public (int Tested, SortedSet<long> WithoutSolid, List<object> WithMesh, SortedSet<long> HostNotCut) Compared => (_pairs.Tested, _pairs.WithoutSolid, _pairs.WithMesh.Values.ToList(), _pairs.HostNotCut);

        /// <summary>Runs that run_support was not asked of, by reason, and how many it was.</summary>
        public SortedDictionary<string, int> RunsNotAsked { get; } = new SortedDictionary<string, int>(StringComparer.Ordinal);

        public int RunsAsked { get; private set; }

        /// <summary>Sets that lie in their host only with the concrete that touches it.</summary>
        public List<long> CornerBars { get; } = new List<long>();

        /// <summary>Fills the answers of the element, and says where one is no.</summary>
        /// <param name="why">Rule and place, only for what fails.</param>
        /// <param name="unmeasured">Rule and reason, for each rule without an answer.</param>
        public void Fill(Element e, string? category, LodFacts facts, List<string> why, Dictionary<string, string> unmeasured)
        {
            var hasEnds = MepReader.IsMep(e, _own);
            var asked = LodQuestions.Of(category, facts.Family, facts.Type, hasEnds, (e as FamilyInstance)?.Host != null);
            facts.Has350Undefined = LodQuestions.IsUndefined(category, asked);
            if (asked.Count == 0)
            {
                return;
            }

            var id = Ids.Of(e.Id);
            var subject = new Subject(this, e, category!);
            foreach (var rule in asked)
            {
                LodAnswer? answer = null;
                if (!_result.Try<RevitException>("measuring " + rule, id, () => answer = Clock.Measure(rule, () => Ask(rule, subject))))
                {
                    answer = subject.Unknown("Revit gave an error while measuring it, see not_checked");
                }
                else if (answer == null)
                {
                    subject.Unknown("no time was left for this rule");
                    NoTime(rule, id);
                }

                facts.Measured[rule] = answer ?? LodAnswer.Unknown;
                if (facts.Measured[rule] == LodAnswer.Unknown && subject.Unmeasured.Length > 0)
                {
                    unmeasured[rule] = subject.Unmeasured;
                }

                if (answer == LodAnswer.No && subject.Why.Length > 0)
                {
                    why.Add(id + " " + rule + ": " + subject.Why);
                }

                (subject.Why, subject.Unmeasured) = (string.Empty, string.Empty);
            }
        }

        /// <summary>Beams and columns whose whole volume a join gave to another element.</summary>
        public SortedSet<long> Swallowed { get; } = new SortedSet<long>();

        private void NoTime(string rule, object id) =>
            _result.NotChecked("no time was left for the rule " + rule + ": narrow the scope (categories, level, ids) or raise max_seconds", id);

        private LodAnswer Ask(string rule, Subject s)
        {
            switch (rule)
            {
                case LodQuestions.EndsBear:
                    return EndsBear(s);
                case LodQuestions.StandsOn:
                    return s.Tell("foot", LodBearing.StandsOn(s.Mesh, s.Near, s.Touch), s.Touch);
                case LodQuestions.Carries:
                    var (load, limit) = LodBearing.Carries(s.Mesh, s.Near, () => _near.RunsNear(s.Element, s.Box), s.Touch);
                    return s.Tell("top", load, limit);
                case LodQuestions.Carried:
                    return s.Tell("underside", LodBearing.CarriedBy(s.Mesh, s.Element is RoofBase, s.Near), Contacts.Touch);
                case LodQuestions.Suspension:
                    return s.Tell("top", LodBearing.HungFrom(s.Mesh, s.Near, _near.IsHanger), Contacts.Touch);
                case LodQuestions.Openings:
                    return Openings(s);
                case LodQuestions.Dowels:
                    return s.Material == null ? s.Unknown(NoMaterial) : s.Material != LodMaterials.Concrete ? LodAnswer.NotForThis
                        : Dowels(s);
                case LodQuestions.SteelConnections:
                    return s.Material == null ? s.Unknown(NoMaterial) : s.Material != LodMaterials.Steel ? LodAnswer.NotForThis
                        : Connected.Contains(s.Element.Id) ? LodAnswer.Yes : s.Tell("connection", Contacts.Nearest(s.Mesh, s.Near.Where(n => n.Category == "OST_StructConnections")), Contacts.Touch);
                case LodQuestions.StairEnds:
                case LodQuestions.StairOpening:
                case LodQuestions.StairRailing:
                    return Stair(rule, s);
                case LodQuestions.HoldsRun:
                    return s.Tell("run", Contacts.Nearest(s.Mesh, _near.RunsNear(s.Element, s.Box)), Contacts.Touch);
                case LodQuestions.HangsOn:
                    return s.Tell("structure", Contacts.Nearest(s.Mesh, s.Near.Where(n => Structure.Contains(n.Category))), Contacts.Touch);
                case LodQuestions.RunSupport:
                    return RunSupport(s);
                case LodQuestions.SleeveFits:
                    return SleeveFits(s);
                case LodQuestions.Supported:
                    return Supported(s);
                case LodQuestions.ServiceConnector:
                    return MepReader.IsMep(s.Element) || Electrical(s.Element).Count > 0 ? LodAnswer.Yes : LodAnswer.No;
                case LodQuestions.Circuit:
                    return Circuit(s);
                case LodQuestions.InRoom:
                    return InRoom(s);
                case LodQuestions.ClashFree:
                    return ClashFree(s);
                case LodQuestions.BarInHost:
                    return BarInHost(s);
                default:
                    return LodAnswer.Unknown;
            }
        }

        private static LodAnswer Both(LodAnswer a, LodAnswer b) =>
            a == LodAnswer.No || b == LodAnswer.No ? LodAnswer.No : a == LodAnswer.Unknown || b == LodAnswer.Unknown ? LodAnswer.Unknown : a == LodAnswer.Yes ? a : b;

        private static LodAnswer EndsBear(Subject s)
        {
            if (!(s.Element.Location is LocationCurve { Curve: { IsBound: true } line }))
            {
                return s.Unknown("it has no location line with two ends");
            }

            if (s.Mesh.Count == 0)
            {
                return s.Unknown(NoSolid);
            }

            var (start, end) = LodBearing.Ends(s.Mesh, s.Source.Point(line.GetEndPoint(0)), s.Source.Point(line.GetEndPoint(1)), s.Near, s.Touch);
            return Both(s.Tell("start", start, s.Touch), s.Tell("end", end, s.Touch));
        }

        /// <summary>The runs of the whole model through this host, and the stairs.</summary>
        private LodAnswer Openings(Subject s)
        {
            var id = Ids.Of(s.Element.Id);
            var passes = Through;
            if (StairsThrough.TryGetValue(id, out var free))
            {
                s.Why = "a stair goes up through it with only " + _run.Unit.Text(free) + " above a tread";
                return LodAnswer.No;
            }

            if (passes.Blocked.TryGetValue(id, out var run))
            {
                s.Why = run;
                return LodAnswer.No;
            }

            return passes.IsLate ? s.Unknown(Late) : passes.Told.WhyNotChecked(id) is { } reason ? s.Unknown("a way through it is not clear: " + reason)
                : passes.Unclear.TryGetValue(id, out var unclear) ? s.Unknown(unclear)
                : passes.NotFollowed.Count > 0 && LodOpenings.NotFollowed(s.Mesh, passes.NotFollowed) is { } run2 ? s.Unknown(run2) : passes.Open.Contains(id) ? LodAnswer.Yes : LodAnswer.NotForThis;
        }

        /// <summary>What carries a horizontal run, on it or on the next part near its ends.</summary>
        private LodAnswer RunSupport(Subject s)
        {
            LodAnswer Not(string reason)
            {
                RunsNotAsked[reason] = RunsNotAsked.TryGetValue(reason, out var count) ? count + 1 : 1;
                return LodAnswer.NotForThis;
            }

            if (s.Element is FabricationPart part && !part.IsAStraight())
            {
                return LodAnswer.NotForThis; // a fitting
            }

            var axis = AxisOf(s.Element);
            if (axis == null && s.Element is not (FlexPipe or FlexDuct))
            {
                return s.Unknown("it has no straight axis with two ends");
            }

            var (from, to) = axis ?? default;
            if (LodSupports.NotAsked(axis != null, from, to) is { } reason)
            {
                return Not(reason);
            }

            if (s.Mesh.Count == 0)
            {
                return s.Unknown(NoSolid);
            }

            if (LodSupports.Free(from, to, s.Near.Where(n => Embedding.Contains(n.Category))) < LodSupports.Long - Contacts.Touch || IsInGround(s, from, to))
            {
                return Not(LodSupports.Embedded);
            }

            RunsAsked++;
            var surfaces = LodNeighbours.SurfacesOf(_own, s.Element);
            var held = LodSupports.Held(surfaces, from, to, Carriers(s.Element, _near.Near(s.Element, s.Mesh.Around ?? s.Box))); // around its insulation
            if (held.Gap > Contacts.Touch)
            {
                foreach (var (end, on) in new[] { (from, (from - to).Unit()), (to, (to - from).Unit()) })
                {
                    if (NextTo(s.Element, end, on, surfaces) is { } next)
                    {
                        held = next;
                        break;
                    }
                }
            }

            return s.Tell("underside", held, Contacts.Touch);
        }

        /// <summary>What carries the next part of the same run within 500 mm of an end; null when nothing does.</summary>
        private Contact? NextTo(Element run, P3 end, P3 on, List<TriMesh> surfaces)
        {
            var reach = new Box(end, end).Grown(LodSupports.NextTo);
            foreach (var next in _run.Graph.Others(Ids.Of(run.Id)).Select(id => _run.Doc.GetElement(Ids.Make(id))).Where(e => e != null && _own.BoxOf(e) is { } box && box.Overlaps(reach)))
            {
                var axis = AxisOf(next);
                if (axis == null && next is FlexPipe or FlexDuct)
                {
                    continue;
                }

                var side = on.Cross(new P3(0, 0, 1)).Unit();
                var (left, right) = Contacts.Extent(surfaces[surfaces.Count - 1], side);
                var stretch = axis is { } line ? LodSupports.Within(line.From, line.To, end) : (end, end + (on * LodSupports.NextTo));
                if (stretch is { } near && LodSupports.Held(LodNeighbours.SurfacesOf(_own, next), near.Item1, near.Item2, Carriers(next, _near.Near(next, reach)), axis == null ? right - left : null) is var held && held.Gap <= Contacts.Touch)
                {
                    return held;
                }
            }

            return null;
        }

        /// <summary>Without what the run is connected to: a pump at its end is no support.</summary>
        private List<Neighbour> Carriers(Element run, IEnumerable<Neighbour> near) => near.Where(n =>
        {
            var (source, e) = _near.Of(n);
            var symbol = (e as FamilyInstance)?.Symbol;
            return LodSupports.MayCarry(n.Category, symbol?.FamilyName, symbol?.Name, _near.IsHanger(n)) && (source.Link != null || !_run.Graph.AreJoined(Ids.Of(run.Id), Ids.Of(e.Id)));
        }).ToList();

        private bool IsInGround(Subject s, P3 from, P3 to)
        {
            var wide = new Box(s.Box.Min - new P3(0, 0, 1000), s.Box.Max + new P3(0, 0, 1000));
            var near = _near.Near(s.Element, wide, 0);
            return LodSupports.IsInGround(from, to, near.Where(n => Grounds.Contains(n.Category)).ToList(), near.Where(n => n.Category is "OST_Floors" or "OST_StructuralFoundation").ToList());
        }

        private (P3 From, P3 To)? AxisOf(Element e)
        {
            if (e is FabricationPart part)
            {
                var ends = part.IsAStraight() ? MepReader.Ends(part) : new List<Connector>();
                return ends.Count == 2 ? (_own.Point(ends[0].Origin), _own.Point(ends[1].Origin)) : null;
            }

            return e is MEPCurve and not (FlexPipe or FlexDuct) && e.Location is LocationCurve { Curve: Line { IsBound: true } line } ? (_own.Point(line.GetEndPoint(0)), _own.Point(line.GetEndPoint(1))) : null;
        }

        private LodAnswer SleeveFits(Subject s)
        {
            if (Through.Sleeves.TryGetValue(Ids.Of(s.Element.Id), out var why))
            {
                s.Why = why;
                return why.Length == 0 ? LodAnswer.Yes : LodAnswer.No;
            }

            return Through.IsLate ? s.Unknown(Late) : s.Mesh.Count == 0 || s.Mesh.IsPartial ? s.Unknown(NoSolid) : LodAnswer.No;
        }

        private Passes Through => _passes ??= ReadPasses();

        private Passes ReadPasses()
        {
            var told = new CheckResult(CheckVocabulary.Penetrations);
            var passes = new Passes(told);
            var hosts = PenetrationCheck.UsualHosts();
            hosts.Add(new ElementId(BuiltInCategory.OST_Ceilings));
            var clock = new CheckClock(Clock.Left(LodQuestions.Openings));
            var gaps = new PenetrationGaps();
            var places = PenetrationCheck.Places(_run, told, hosts, _run.MepElements, clock, gaps);
            passes.Unclear = gaps.Hosts;
            passes.NotFollowed.AddRange(gaps.Runs.Select(r => _near.OfOwn(r)).OfType<Neighbour>());
            foreach (var place in places.Where(p => p.Lying == null))
            {
                var problem = place.Opening == "none" ? place.Passing.Through ? "run " + place.Passing.Runs[0] + " goes through the material" : null
                    : place.Clearance is { } free && free < -Penetrations.Grazes ? "run " + place.Passing.Runs[0] + " is " + _run.Unit.Text(-free) + " too big for its opening" : string.Empty;
                if (place.HostSource.Link == null && place.Opening != "door_or_window" && problem != null)
                {
                    var host = Ids.Of(place.Host.Id);
                    if (problem.Length > 0)
                    {
                        passes.Blocked[host] = problem;
                    }
                    else
                    {
                        passes.Open.Add(host);
                    }
                }

                if (place is { Sleeve: { } sleeve, SleeveBody: { } body } && place.SleeveSource?.Link == null)
                {
                    if (passes.Sleeves.TryGetValue(Ids.Of(body.Id), out var known) && known.Length == 0)
                    {
                        continue; // it is right in another host
                    }

                    passes.Sleeves[Ids.Of(body.Id)] = !sleeve.Encloses ? "it lies on the axis of run " + place.Passing.Runs[0] + " and not around it"
                        : !string.IsNullOrEmpty(problem) ? problem!
                        : sleeve.Missing > PenetrationCheck.ShortSleeve ? "it is " + _run.Unit.Text(sleeve.Missing) + " shorter than the way through " + place.HostSource.IdOf(place.Host) : string.Empty;
                }
            }

            passes.IsLate = told.Stopped;
            return passes;
        }

        /// <summary>The slabs that a stair goes up into, with the smallest free height above its treads.</summary>
        private Dictionary<long, double> StairsThrough
        {
            get
            {
                if (_stairsThrough == null)
                {
                    _stairsThrough = new Dictionary<long, double>();
                    foreach (var stairs in new FilteredElementCollector(_run.Doc).OfClass(typeof(Stairs)).Cast<Stairs>().Where(ModelSource.IsBuilt))
                    {
                        foreach (var (slab, free, _) in StairOf(stairs)?.Blocking ?? new List<(Neighbour Slab, double Free, P3 At)>())
                        {
                            if (_near.Of(slab) is { Source: { Link: null } } own)
                            {
                                _stairsThrough[Ids.Of(own.Element.Id)] = free;
                            }
                        }
                    }
                }

                return _stairsThrough;
            }
        }

        private LodAnswer Stair(string rule, Subject s)
        {
            var stairs = s.Element as Stairs ?? _run.Belonging.WholeOf(s.Element) as Stairs;
            if (stairs == null || !(StairOf(stairs) is { } facts))
            {
                return s.Unknown("it is no stair with runs that have a solid (a family, or one of an old version)");
            }

            switch (rule)
            {
                case LodQuestions.StairEnds:
                    return Both(s.Tell("foot", facts.Ends.Foot, Contacts.Touch), s.Tell("head", facts.Ends.Head, Contacts.Touch));
                case LodQuestions.StairOpening:
                    if (facts.Blocking.Count > 0)
                    {
                        var (slab, free, at) = facts.Blocking[0];
                        s.Why = slab.Id + " (" + slab.Category + ") is only " + _run.Unit.Text(free) + " above the tread at " + s.Text(at);
                    }

                    return facts.Blocking.Count > 0 ? LodAnswer.No : facts.IsClear ? LodAnswer.Yes : s.Unknown("its walking line meets too few treads, or a slab above it has no surface");
                default:
                    s.Why = facts.Railing == LodAnswer.No ? "open at " + s.Text(facts.OpenAt) : string.Empty;
                    return facts.Railing == LodAnswer.Unknown ? s.Unknown("a run has no width of its own (a sketched run), its walking line meets too few treads, or what stands beside it has no surface") : facts.Railing;
            }
        }

        private StairFacts? StairOf(Stairs stairs)
        {
            if (!_stairs.TryGetValue(stairs.Id, out var facts))
            {
                _stairs[stairs.Id] = facts = ReadStair(stairs);
            }

            return facts;
        }

        private StairFacts? ReadStair(Stairs stairs)
        {
            var runs = stairs.GetStairsRuns().Select(_run.Doc.GetElement).OfType<StairsRun>().Select(r => (Run: r, Mesh: LodNeighbours.MeshOf(_own, r))).ToList();
            var whole = LodNeighbours.Together(runs.Select(r => r.Mesh).Concat(stairs.GetStairsLandings().Select(_run.Doc.GetElement).Where(l => l != null).Select(l => LodNeighbours.MeshOf(_own, l))));
            if (runs.Count == 0 || !(whole.Around is { } box))
            {
                return null;
            }

            var around = new Box(box.Min, box.Max + new P3(0, 0, LodStairs.Head));
            var near = _near.Near(stairs, around, LodStairs.WallNear);
            var facts = new StairFacts { Ends = LodStairs.Ends(whole, stairs.ActualRiserHeight, near), IsClear = true };
            var slabs = near.Where(n => Slabs.Contains(n.Category)).ToList();
            var (walls, rails) = (near.Where(n => n.Category == "OST_Walls").ToList(), _near.RailsNear(stairs, around));
            foreach (var (run, mesh) in runs)
            {
                var path = run.GetStairsPath().SelectMany(c => c.Tessellate()).Select(_own.Point).ToList();
                facts.Blocking.AddRange(LodStairs.Blocking(mesh, path, slabs, out var isMeasured));
                facts.IsClear &= isMeasured;
                var side = LodStairs.Railing(mesh, path, run.ActualRunWidth, box.Min.Z, walls, rails, out var at);
                if (side == LodAnswer.No && facts.Railing != LodAnswer.No)
                {
                    facts.OpenAt = at;
                }

                facts.Railing = Both(facts.Railing, side);
            }

            return facts;
        }

        private LodAnswer Supported(Subject s)
        {
            if (s.Category is "OST_DuctTerminal" or "OST_Sprinklers" && MepReader.Ends(s.Element).Any(c => c.IsConnected))
            {
                return LodAnswer.Yes; // a grille and a sprinkler are held by their duct or pipe
            }

            var host = (s.Element as FamilyInstance)?.Host?.Id;
            if (s.Element is FamilyInstance && Standing.Contains(s.Category))
            {
                bool Holds(Neighbour n) => (Holding.Contains(n.Category) || Standing.Contains(n.Category)) && _near.Of(n).Element.Id != s.Element.Id;
                return s.Tell("support", LodBearing.StandsOrHangs(s.Mesh, s.Near.Where(Holds).ToList(), n => _near.Near(_near.Of(n).Element, n.Box).Where(Holds).ToList()), Contacts.Touch);
            }

            return s.Tell("support", Contacts.Nearest(s.Mesh, s.Near.Where(n => Holding.Contains(n.Category) || Standing.Contains(n.Category) || _near.Of(n).Element.Id == host || _near.IsHanger(n))), Contacts.Touch);
        }

        private static List<Connector> Electrical(Element e) =>
            (e as FamilyInstance)?.MEPModel?.ConnectorManager?.Connectors.Cast<Connector>().Where(c => c.Domain == Domain.DomainElectrical).ToList() ?? new List<Connector>();

        /// <summary>On a circuit that a panel feeds. A panel itself may be the first one: then it has to feed circuits. A switch counts as connected by its switch system.</summary>
        private LodAnswer Circuit(Subject s)
        {
            var connectors = Electrical(s.Element);
            if (connectors.Count == 0)
            {
                return LodAnswer.NotForThis;
            }

            var circuits = ElectricReader.CircuitsOf(s.Element);
            var isSwitched = s.Category == "OST_LightingDevices" && connectors.Any(c => c.MEPSystem != null);
            if (_firstBoards == null)
            {
                var first = new List<long>();
                _unreadBoards = CircuitRules.NotRead<Element, RevitException>(new FilteredElementCollector(_run.Doc).OfClass(typeof(FamilyInstance)).OfCategory(BuiltInCategory.OST_ElectricalEquipment), b =>
                {
                    if (ModelSource.IsBuilt(b) && ElectricReader.FedBy(b).Count > 0 && !IsFed(b))
                    {
                        first.Add(Ids.Of(b.Id));
                    }
                }).Select(b => Ids.Of(b.Id)).ToList();
                _firstBoards = first;
            }

            List<long> Others(List<long> boards) => boards.Where(b => b != Ids.Of(s.Element.Id)).ToList();
            var answer = LodSupply.Circuit(IsFed(s.Element), ElectricReader.FedBy(s.Element).Count > 0, isSwitched, circuits.Count > 0, Others(_firstBoards), Others(_unreadBoards), out var why);
            s.Why = why;
            return answer == LodAnswer.Unknown ? s.Unknown(why) : answer;
        }

        /// <summary>By another board: the circuits that it feeds itself do not count.</summary>
        private static bool IsFed(Element e) => ElectricReader.CircuitsOf(e).Any(c => c.BaseEquipment != null);

        private LodAnswer InRoom(Subject s)
        {
            var middle = s.Box.Middle;
            if (RoomAt(s) != null)
            {
                return LodAnswer.Yes;
            }

            var covers = s.Under(middle).Where(n => Slabs.Contains(n.Category) && (n.Mesh.Count == 0 || Contacts.FirstAbove(n.Mesh, middle) != null)).ToList();
            var top = new P3(middle.X, middle.Y, Math.Max(middle.Z, s.Box.Max.Z - Into));
            if (covers.Count == 0 || !LodPlaces.IsInside(top, _near.WallsUnder(covers.Select(n => n.Box).ToList()), covers.Select(n => n.Mesh).ToList()))
            {
                return LodAnswer.NotForThis; // outdoors, on the facade or in an opening of a wall there is no room to be in
            }

            _hasRooms ??= new FilteredElementCollector(_run.Doc).OfCategory(BuiltInCategory.OST_Rooms).WhereElementIsNotElementType().OfType<Room>().Any(r => r.Area > 0);
            if (_hasRooms == false)
            {
                return s.Unknown("the model has no placed room");
            }

            s.Why = "walls or a roof are around it on every side, and no room is there";
            return LodAnswer.No;
        }

        private Room? RoomAt(Subject s)
        {
            var middle = s.Box.Middle;
            return (s.Element as FamilyInstance)?.Room ?? _run.Doc.GetRoomAtPoint(new XYZ(middle.X, middle.Y, s.Box.Min.Z + 0.5)) ?? _run.Doc.GetRoomAtPoint(new XYZ(middle.X, middle.Y, middle.Z));
        }

        /// <summary>Against everything with a body, as the check clash compares it. A stair is its flights and landings, a curtain wall its panels and mullions; a family has its nested ones too.</summary>
        private LodAnswer ClashFree(Subject s)
        {
            var parts = s.Element switch
            {
                Stairs stairs => stairs.GetStairsRuns().Concat(stairs.GetStairsLandings()).Select(_run.Doc.GetElement),
                Wall { CurtainGrid: { } grid } => grid.GetPanelIds().Concat(grid.GetMullionIds()).Select(_run.Doc.GetElement),
                FamilyInstance family => HostSolids.Whole(family),
                _ => new[] { s.Element },
            };
            var bodies = parts.Where(e => e != null).Select(e => (Element: e, Box: _pairs.BodyOf(_own, e))).Where(b => b.Box != null).ToList();
            var met = new List<LodMeeting>();
            var (clock, isLate) = (new CheckClock(Clock.Left(LodQuestions.ClashFree)), false); // a large slab alone can have thousands of neighbours
            foreach (var (body, box) in bodies)
            {
                foreach (var n in _near.SolidsNear(body, box!.Value).Where(n => ClashKinds.AreCompared(s.Category, n.Category)))
                {
                    if (isLate |= clock.IsOver)
                    {
                        break;
                    }

                    var (source, other) = _near.Of(n);
                    if (_pairs.Meet(_own, body, source, other) is { } meeting)
                    {
                        met.Add(meeting);
                    }
                }
            }

            var answer = LodCoordination.Judge(bodies.Count > 0, met, out var why, isLate);
            if (isLate && answer == LodAnswer.Unknown)
            {
                NoTime(LodQuestions.ClashFree, Ids.Of(s.Element.Id));
            }

            s.Why = why;
            return answer == LodAnswer.Unknown ? s.Unknown(why) : answer;
        }

        private List<BarSet> Bars => _bars ??= BarSet.Of(_own);

        /// <summary>One bar, of the member or of a neighbour, has to go from the member into another part of the structure.</summary>
        private LodAnswer Dowels(Subject s)
        {
            if (s.Mesh.Count == 0 || s.Mesh.IsPartial)
            {
                return s.Unknown(NoSolid);
            }

            var anchors = s.Near.Where(n => Structure.Contains(n.Category)).ToList();
            var (unclear, air) = (string.Empty, string.Empty);
            foreach (var set in Bars.Where(b => b.Box.Overlaps(s.Box)))
            {
                foreach (var course in set.Bars.Select(b => LodBars.Follow(b, s.Mesh, anchors)))
                {
                    if (course.Ties)
                    {
                        return LodAnswer.Yes;
                    }

                    unclear = unclear.Length == 0 && course.Inside >= LodBars.Least && course.Unclear is { } id ? "bar " + Ids.Of(set.Element.Id) + " may go into " + id + ", which has no surface that can be measured" : unclear;
                    air = air.Length == 0 && course.Inside >= LodBars.Least && course.InAir >= LodBars.Least ? "bar " + Ids.Of(set.Element.Id) + " leaves it at " + s.Text(course.AirAt) + " into the air" : air;
                }

                unclear = unclear.Length == 0 && set.Unread is { } reason ? "Revit gives no line for bar " + Ids.Of(set.Element.Id) + ": " + reason : unclear;
            }

            s.Why = air.Length > 0 ? air : "no bar goes from it into another part of the structure";
            return unclear.Length > 0 ? s.Unknown(unclear) : LodAnswer.No;
        }

        private LodAnswer BarInHost(Subject s)
        {
            if (!(_run.Belonging.WholeOf(s.Element) is { } host))
            {
                s.Why = "it has no host";
                return LodAnswer.No;
            }

            var set = Bars.FirstOrDefault(b => b.Element.Id == s.Element.Id);
            var body = HostBody(host);
            if (set == null || set.Bars.Count == 0 || body.Count == 0 || body.IsPartial)
            {
                return s.Unknown(set?.Unread is { } reason ? "Revit gives no line for it: " + reason : set == null || set.Bars.Count == 0 ? "Revit gives no line for it" : "its host " + Ids.Of(host.Id) + " has no whole surface");
            }

            var beside = s.Near.Where(n => Structure.Contains(n.Category)).ToList();
            var (own, corner, unclear) = (0, new List<BarCourse>(), (string?)null);
            foreach (var course in set.Bars.Select(b => LodBars.Follow(b, body, beside)))
            {
                if (course.Lies)
                {
                    own++;
                    continue;
                }

                switch (course.LiesIn(n => GoesOn(host, body, n)))
                {
                    case LodAnswer.Yes:
                        corner.Add(course);
                        break;
                    case LodAnswer.No:
                        var length = course.Inside + course.InAir + course.Into.Values.Sum();
                        s.Why = length < 2 * LodBars.Least && course.Into.Count == 0 ? "a bar is only " + _run.Unit.Text(length) + " long, a cut-off that ties nothing, " + _run.Unit.Text(course.Inside) + " of it in its host " + Ids.Of(host.Id)
                            : course.InAir >= LodBars.Least ? "a bar is in the air for " + _run.Unit.Text(course.InAir) + ", first at " + s.Text(course.AirAt)
                            : "a bar lies neither in its host " + Ids.Of(host.Id) + " nor in concrete that touches it" + (course.Into.Count > 0 ? ", but in " + string.Join(", ", course.Into.Keys.Select(n => n.Id + " (" + n.Category + ")")) : string.Empty);
                        return LodAnswer.No;
                    default:
                        unclear ??= course.Unclear is { } id ? "it may lie in " + id + ", which has no surface that can be measured" : "a bar lies in " + string.Join(", ", course.Into.Keys.Select(n => n.Id)) + ", and nothing says whether that is concrete";
                        break;
                }
            }

            if (unclear != null)
            {
                return s.Unknown(unclear);
            }

            var answer = LodBars.OfSet(own, corner.Count);
            if (answer != LodAnswer.Yes)
            {
                s.Why = "no bar of the set lies in its host " + Ids.Of(host.Id) + (corner.Count > 0 ? ", they lie in " + string.Join(", ", corner.SelectMany(c => c.Into.Keys).Distinct().Select(n => n.Id + " (" + n.Category + ")")) : string.Empty);
                return answer == LodAnswer.Unknown ? s.Unknown(s.Why) : answer;
            }

            if (corner.Count > 0)
            {
                CornerBars.Add(Ids.Of(s.Element.Id));
            }

            return LodAnswer.Yes;
        }

        /// <summary>Whether a neighbour of the host of a bar is concrete that touches it; null when nobody can tell its material.</summary>
        private bool? GoesOn(Element host, TriMesh body, Neighbour n)
        {
            if (!_goesOn.TryGetValue((host.Id, n), out var goesOn))
            {
                var material = Subject.MaterialOf(_near.Of(n).Element);
                _goesOn[(host.Id, n)] = goesOn = !(material is null or LodMaterials.Concrete) || MeshGap.Between(body, n.Mesh, Contacts.Touch) == null ? false : material == null ? (bool?)null : true;
            }

            return goesOn;
        }

        /// <summary>A stair is the sum of its runs and landings.</summary>
        private TriMesh HostBody(Element host)
        {
            if (!_hosts.TryGetValue(host.Id, out var body))
            {
                _hosts[host.Id] = body = host is Stairs stairs
                    ? LodNeighbours.Together(stairs.GetStairsRuns().Concat(stairs.GetStairsLandings()).Select(_run.Doc.GetElement).Where(p => p != null).Select(p => LodNeighbours.MeshOf(_own, p)))
                    : LodNeighbours.MeshOf(_own, host);
            }

            return body;
        }

        /// <summary>The members that a structural connection names; one that is only a family has to touch its member.</summary>
        private HashSet<ElementId> Connected => _connected ??= new HashSet<ElementId>(new FilteredElementCollector(_run.Doc)
            .OfClass(typeof(StructuralConnectionHandler)).Where(ModelSource.IsBuilt).Cast<StructuralConnectionHandler>().SelectMany(c => c.GetConnectedElementIds()));

        /// <summary>What runs do to hosts and sleeves; an empty text means that nothing is wrong.</summary>
        private sealed class Passes
        {
            public Passes(CheckResult told) => Told = told;

            public CheckResult Told { get; }

            public bool IsLate { get; set; }

            public Dictionary<long, string> Blocked { get; } = new Dictionary<long, string>();

            public HashSet<long> Open { get; } = new HashSet<long>();

            /// <summary>Hosts with a way through that could not be followed.</summary>
            public Dictionary<long, string> Unclear { get; set; } = new Dictionary<long, string>();

            public List<Neighbour> NotFollowed { get; } = new List<Neighbour>();

            public Dictionary<long, string> Sleeves { get; } = new Dictionary<long, string>();
        }

        private sealed class StairFacts
        {
            public (Contact Foot, Contact Head) Ends { get; set; }

            public List<(Neighbour Slab, double Free, P3 At)> Blocking { get; } = new List<(Neighbour Slab, double Free, P3 At)>();

            /// <summary>Every run was looked at.</summary>
            public bool IsClear { get; set; }

            public LodAnswer Railing { get; set; }

            public P3 OpenAt { get; set; }
        }

        /// <summary>One element with what the rules need of it, read when the first rule asks.</summary>
        private sealed class Subject
        {
            private readonly LodMeasures _all;
            private TriMesh? _mesh;
            private Box? _box;
            private List<Neighbour>? _near;
            private (bool Known, string? Is) _material;

            public Subject(LodMeasures all, Element e, string category) => (_all, Element, Category) = (all, e, category);

            public Element Element { get; }

            public string Category { get; }

            public ModelSource Source => _all._own;

            /// <summary>Why the last answer is no.</summary>
            public string Why { get; set; } = string.Empty;

            /// <summary>Why the last answer is not known.</summary>
            public string Unmeasured { get; set; } = string.Empty;

            public TriMesh Mesh => _mesh ??= ReadMesh();

            /// <summary>Around its body; around its box when it has no solid.</summary>
            public Box Box => _box ??= (Element is FamilyInstance ? Mesh.Around : null) ?? Source.BoxOf(Element) ?? new Box(default, default);

            public List<Neighbour> Near => _near ??= _all._near.Near(Element, Box);

            /// <summary>What its nearest neighbour may be away and still touch it.</summary>
            public double Touch => Material == LodMaterials.Steel ? Contacts.SteelTouch : Contacts.Touch;

            public string? Material
            {
                get
                {
                    if (!_material.Known)
                    {
                        _material = (true, MaterialOf(Element));
                    }

                    return _material.Is;
                }
            }

            public LodAnswer Unknown(string why)
            {
                Unmeasured = why;
                return LodAnswer.Unknown;
            }

            /// <summary>Everything above a point.</summary>
            public IEnumerable<Neighbour> Under(P3 p) => _all._near.Near(Element, new Box(p, new P3(p.X, p.Y, p.Z + 1000)), 0);

            public string Text(P3 p) => "(" + string.Join(", ", _all._run.Unit.Point(p).Select(Contracts.Bridge.Wire.WireValues.AsString)) + ")";

            /// <summary>The answer of a contact; when it is no, how far the nearest one is.</summary>
            public LodAnswer Tell(string where, Contact contact, double touch)
            {
                if (Mesh.Count == 0)
                {
                    return Unknown(NoSolid);
                }

                var answer = contact.Answer(touch);
                if (answer == LodAnswer.Unknown)
                {
                    return Unknown(where + ": " + contact.WhyUnclear);
                }

                if (answer == LodAnswer.No)
                {
                    Why += (Why.Length > 0 ? "; " : string.Empty) + (contact.OnlyTouches is { } other ? "it touches only " + other.Id + " (" + other.Category + "), which nothing holds; " : string.Empty) + where + (contact.By == null
                        ? ": nothing within " + _all._run.Unit.Text(Contacts.Look)
                        : ": " + contact.By.Id + " (" + contact.By.Category + ") is " + _all._run.Unit.Text(contact.Gap) + " away at " + Text(contact.At));
                }

                return answer;
            }

            private TriMesh ReadMesh()
            {
                var mesh = LodNeighbours.MeshOf(Source, Element, out var isSwallowed);
                if (isSwallowed)
                {
                    _all.Swallowed.Add(Ids.Of(Element.Id));
                }

                return mesh;
            }

            public static string? MaterialOf(Element e)
            {
                var member = e as FamilyInstance;
                var type = e.Document.GetElement(e.GetTypeId());
                ElementId Named(Element? of) => of?.get_Parameter(BuiltInParameter.STRUCTURAL_MATERIAL_PARAM)?.AsElementId() ?? ElementId.InvalidElementId;
                var id = new[] { member?.StructuralMaterialId ?? ElementId.InvalidElementId, Named(e), Named(type) }.FirstOrDefault(m => m != ElementId.InvalidElementId) ?? ElementId.InvalidElementId;
                if (id == ElementId.InvalidElementId && (type as HostObjAttributes)?.GetCompoundStructure() is { StructuralMaterialIndex: >= 0 } layers)
                {
                    id = layers.GetMaterialId(layers.StructuralMaterialIndex);
                }

                if (id == ElementId.InvalidElementId && e.GetMaterialIds(false) is { Count: 1 } only)
                {
                    id = only.First();
                }

                var material = e.Document.GetElement(id) as Material;
                var asset = (e.Document.GetElement(material?.StructuralAssetId ?? ElementId.InvalidElementId) as PropertySetElement)?.GetStructuralAsset()?.StructuralAssetClass.ToString();
                return LodMaterials.Of(material == null ? null : OuterFaceCheck.IsConcrete(e.Document, id), material?.MaterialClass, asset, material?.Name, member?.StructuralMaterialType.ToString());
            }
        }
    }
}
