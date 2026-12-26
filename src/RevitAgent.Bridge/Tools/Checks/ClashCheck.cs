namespace RevitAgent.Bridge.Tools.Checks
{
    using System;
    using System.Collections.Generic;
    using System.Linq;
    using Autodesk.Revit.DB;
    using RevitAgent.Contracts.Bridge.Checks;
    using RevitAgent.Contracts.Bridge.Wire;
    using RevitException = Autodesk.Revit.Exceptions.ApplicationException;

    /// <summary>
    /// model_check clash: the scope against other categories, in the model and in its links. Boxes choose the pairs, solids decide. What is
    /// connected, joined or hosted does not clash; the insulation belongs to its run; a sleeve does not clash with the run in it.
    /// </summary>
    internal static class ClashCheck
    {
        private const int ShownPlaces = 5;

        public static CheckResult Run(CheckRun run)
        {
            var result = new CheckResult(CheckVocabulary.Clash);
            var own = run.Sources[0];
            var mep = Categories(CheckVocabulary.MepCategories);
            var first = run.Elements.Where(e => CheckRun.IsPart(e) && (run.ScopeGiven || mep.Contains(e.Category.Id))).Select(e => Thing.Of(own, e)).Where(t => t != null).Select(t => t!).ToList();
            result.InScope = first.Count;
            if (first.Count == 0)
            {
                return result;
            }

            var all = Box.Around(first.SelectMany(t => new[] { t.Box.Min, t.Box.Max }))!.Value.Grown(run.Clearance);
            var second = new List<Thing>();
            var others = run.AgainstOr(mep.Concat(Categories(CheckVocabulary.StructureCategories)));
            if (others.Count > 0)
            {
                foreach (var source in run.Sources)
                {
                    second.AddRange(source.Near(others, all).Where(CheckRun.IsPart).Select(e => Thing.Of(source, e)).Where(t => t != null).Select(t => t!));
                }
            }

            var known = new HashSet<string>(second.Select(t => t.Key));
            second.AddRange(run.AgainstElements(result).Select(e => Thing.Of(own, e)).Where(t => t != null && known.Add(t.Key)).Select(t => t!));
            run.NameMissingLinks(result);
            if (second.Count == 0)
            {
                result.InScope = 0;
                result.Notes.Add("There is nothing of the other side ('against') near the scope.");
                return result;
            }

            // Both sides may hold the same element; every pair is looked at once.
            var inFirst = new HashSet<string>(first.Select(t => t.Key));
            var inSecond = new HashSet<string>(second.Select(t => t.Key));
            var pairs = first.Select(_ => new SortedSet<int>()).ToList();
            BoxPairs.Between(first.Select(t => t.Box).ToList(), second.Select(t => t.Box).ToList(), run.Clearance, (i, j) =>
            {
                var (a, b) = (first[i], second[j]);
                var twice = inSecond.Contains(a.Key) && inFirst.Contains(b.Key) && Ids.Of(a.Element.Id) > Ids.Of(b.Element.Id);
                if (a.Key != b.Key && !twice)
                {
                    pairs[i].Add(j);
                }

                return true;
            });

            var sleeves = Sleeves(run, first.Concat(second), result);
            var found = new List<((string A, string B) Keys, ClashPlace Place)>();
            var tested = 0;
            for (var i = 0; i < first.Count && !result.Stopped; i++)
            {
                var a = first[i];
                var finished = true;
                foreach (var b in sleeves.Contains(a.Key) ? Enumerable.Empty<Thing>() : pairs[i].Select(j => second[j]).Where(b => !sleeves.Contains(b.Key) && !Belong(run, a, b)))
                {
                    if (result.StopIfOver(run.Clock))
                    {
                        finished = false;
                        break;
                    }

                    tested++;
                    if (Compare(a, b, run.Clearance, Nozzles(run, a, b), result) is { } place)
                    {
                        found.Add(((RunKey(run, a), RunKey(run, b)), place));
                        place.Sides = (a, b);
                    }
                }

                result.Checked += finished ? 1 : 0;
                a.Forget();
            }

            var groups = ClashGroup.Of(found.Select(f => (f.Keys, (ClashPlace)f.Place)));
            foreach (var group in groups)
            {
                result.Add(group.Rank, group.Key + ":" + group.Places.Count + (group.IsClash ? string.Empty : group.Worst.FreeZone ?? "close"), () => ToWire(run, group), group.Worst.FreeZone != FreeZones.Overlap);
            }

            result.Summary["against"] = second.Count;
            result.Summary["pairs_tested"] = tested;
            result.Summary["clashes"] = groups.Count(g => g.IsClash);
            result.Summary["too_close"] = groups.Count(g => g.Worst.Gap > 0);
            result.Summary["places"] = found.Count;
            if (sleeves.Count > 0)
            {
                result.Summary["sleeves_left_out"] = sleeves.Count;
            }

            var (blocked, shared) = (groups.Count(g => g.Worst.FreeZone == FreeZones.Blocked), groups.Count(g => g.Worst.FreeZone == FreeZones.Overlap));
            if (blocked + shared > 0)
            {
                result.Summary["free_zones_blocked"] = blocked;
                result.Summary["free_zones_overlap"] = shared;
                result.Notes.Add("A free zone is a solid that a family draws for space to keep free, not the thing itself ('free_zone' says how it was known). Something in it is a finding apart from the clashes; two free zones that share space are listed last and are no problem by themselves.");
            }

            result.Notes.Add("One finding is one pair of runs with all its places. Connected, joined and hosted elements are not compared"
                + (run.AgainstGiven ? "." : "; walls and floors are for the check penetrations unless 'against' names them."));
            return result;
        }

        /// <param name="nozzles">Where the two may touch, because they are connected to the same equipment there.</param>
        private static Hit? Compare(Thing a, Thing b, double clearance, List<Box> nozzles, CheckResult result)
        {
            double? round = null;
            (double Gap, P3 At)? beyond = null;
            if (a.Body is { Round: true } x && b.Body is { Round: true } y)
            {
                beyond = nozzles.Count > 0 ? Clashes.RoundGapBeyond(x, y, nozzles) : null;
                round = nozzles.Count == 0 ? Clashes.RoundGap(x, y) : beyond?.Gap ?? double.MaxValue;
            }

            if (round > clearance)
            {
                return null; // solids need not be read
            }

            if (a.Bare.Count == 0 || b.Bare.Count == 0)
            {
                foreach (var t in new[] { a, b }.Where(t => t.Bare.Count == 0 && !t.Told))
                {
                    t.Told = true;
                    result.NotChecked("has no solid to compare", Ids.Of(t.Element.Id));
                }

                return null;
            }

            var (hard, zone) = (new Common(), new Common());
            var bare = 0.0;
            var failed = false;
            foreach (var p in a.Bare.Concat(a.Insulation))
            {
                foreach (var q in b.Bare.Concat(b.Insulation))
                {
                    try
                    {
                        var common = BooleanOperationsUtils.ExecuteBooleanOperation(p.Placed, q.Placed, BooleanOperationsType.Intersect);
                        if (common != null && common.Volume > 0 && !(nozzles.Count > 0 && Common.BoxOf(common) is { } at && Clashes.IsAtNozzles(nozzles, at)))
                        {
                            var free = a.ZoneOf(p) != null || b.ZoneOf(q) != null;
                            (free ? zone : hard).Add(common, p, q);
                            bare += free || p.IsCover || q.IsCover ? 0 : common.Volume;
                        }
                    }
                    catch (RevitException)
                    {
                        failed = true; // Revit cannot cut some solids that nearly touch; triangles can always be measured
                    }
                }
            }

            var (first, second) = (Ids.Of(a.Element.Id), Ids.Of(b.Element.Id));
            if (hard.Volume > Clashes.NoVolume)
            {
                return new Hit(first, second, hard.At, hard.Volume, 0, round < 0 ? -round : null, bare <= Clashes.NoVolume) { Common = hard.Size, Pieces = hard.Pieces };
            }

            var inZone = zone.Volume <= Clashes.NoVolume ? null : new Hit(first, second, zone.At, zone.Volume, 0, null, false)
            {
                Common = zone.Size,
                Pieces = zone.Pieces,
                FreeZone = a.ZoneOf(zone.Pieces.A!) != null && b.ZoneOf(zone.Pieces.B!) != null ? FreeZones.Overlap : FreeZones.Blocked,
            };
            if (!failed && clearance <= 0)
            {
                return inZone;
            }

            var near = MeshGap.Between(a.Mesh, b.Mesh, Math.Max(clearance, Penetrations.Touch));
            if (near is { } closest && Clashes.IsAtNozzles(nozzles, new Box(closest.At, closest.At)))
            {
                near = beyond is { } far ? (Math.Max(0, far.Gap), far.At) : ((double Distance, P3 At)?)null;
            }

            return near is { } n && ((n.Distance <= 0 && failed) || (n.Distance > 0 && n.Distance < clearance) || (n.Distance <= 0 && clearance > 0))
                ? new Hit(first, second, n.At, null, n.Distance <= 0 && !failed ? 1e-9 : n.Distance, round < 0 ? -round : null, false)
                : inZone;
        }

        /// <summary>The sleeves on both sides: named by the caller, or without a connector and close around a run.</summary>
        private static HashSet<string> Sleeves(CheckRun run, IEnumerable<Thing> all, CheckResult result)
        {
            var candidates = all.Where(t => t.Element is FamilyInstance && !MepReader.IsMep(t.Element)).GroupBy(t => t.Key).Select(g => g.First()).ToList();
            var sleeves = new HashSet<string>();
            if (run.Sleeves.Count > 0)
            {
                sleeves.UnionWith(candidates.Where(c => PenetrationCheck.IsNamed(c.Element, run.Sleeves)).Select(c => c.Key));
                return sleeves;
            }

            // Any run of the model makes a sleeve of what stands around it, not only those of the scope: so a beam with a hole must not be asked.
            candidates.RemoveAll(c => !PenetrationCheck.MayBeSleeve(c.Element));
            var runs = run.MepElements.Where(MepReader.IsRun).Select(e => MepReader.Body(e, out _)).Where(b => b != null).Select(b => b!).ToList();
            BoxPairs.Between(candidates.Select(c => c.Box).ToList(), runs.Select(r => r.Box).ToList(), 0, (c, r) =>
            {
                if (!sleeves.Contains(candidates[c].Key) && Clashes.IsSleeve(runs[r], candidates[c].Mesh))
                {
                    sleeves.Add(candidates[c].Key);
                }

                return !result.StopIfOver(run.Clock);
            });
            return sleeves;
        }

        /// <summary>The space at the nozzles of the equipment that both are connected to. Farther away they can clash like any other two.</summary>
        private static List<Box> Nozzles(CheckRun run, Thing a, Thing b)
        {
            var result = new List<Box>();
            if (a.Source.Link != null || b.Source.Link != null)
            {
                return result;
            }

            foreach (var (x, y) in new[] { (a.Element, b.Element), (Top(a.Element), Top(b.Element)) }.Distinct())
            {
                foreach (var end in run.Graph.SharedEnds(Ids.Of(x.Id), Ids.Of(y.Id)))
                {
                    var others = MepReader.Nozzles(y, end);
                    result.AddRange(MepReader.Nozzles(x, end).SelectMany(p => others.Select(q => Clashes.BesideNozzles(p.At, p.Half, q.At, q.Half))).Where(n => n != null).Select(n => n!.Value));
                }
            }

            return result;
        }

        private static bool Belong(CheckRun run, Thing a, Thing b)
        {
            if (a.Source != b.Source)
            {
                return false;
            }

            var (x, y) = (Top(a.Element), Top(b.Element));
            if (x.Id == y.Id || IsHost(x, y) || IsHost(y, x))
            {
                return true;
            }

            if (a.Source.Link == null && (run.Graph.AreJoined(Ids.Of(a.Element.Id), Ids.Of(b.Element.Id)) || run.Graph.AreJoined(Ids.Of(x.Id), Ids.Of(y.Id))))
            {
                return true;
            }

            try
            {
                return JoinGeometryUtils.AreElementsJoined(a.Source.Doc, a.Element, b.Element);
            }
            catch (RevitException)
            {
                return false; // kinds that can never be joined
            }
        }

        private static bool IsHost(Element e, Element of) => (of as FamilyInstance)?.Host?.Id == e.Id;

        /// <summary>The family a nested part belongs to.</summary>
        private static Element Top(Element e)
        {
            while (e is FamilyInstance { SuperComponent: { } parent })
            {
                e = parent;
            }

            return e;
        }

        private static List<ElementId> Categories(IEnumerable<string> names) => names.Select(c => new ElementId((BuiltInCategory)Enum.Parse(typeof(BuiltInCategory), c))).ToList();

        private static string RunKey(CheckRun run, Thing t) => t.Source.Link == null && MepReader.IsMep(t.Element) ? "run " + run.Graph.RunOf(Ids.Of(t.Element.Id)) : t.Key;

        private static WireObject ToWire(CheckRun run, ClashGroup group)
        {
            var worst = (Hit)group.Worst;
            var (a, b) = worst.Sides;
            WireObject Side(Thing thing, Piece? piece, Func<Hit, Thing> of)
            {
                var o = run.Describe(thing.Element, thing.Source);
                if (piece?.Part != null)
                {
                    o["part"] = piece.Part; // the sub-category of the solid that is hit: a frame, a door, a handle
                }

                if (piece?.Zone != null)
                {
                    o["free_zone"] = piece.Zone;
                }
                else if (piece?.MayBeZone == true)
                {
                    o["hint"] = "maybe a free zone: a sub-category of its own, wholly beside the rest of the family";
                }

                if (MepReader.SizeText(thing.Element) is { Length: > 0 } size)
                {
                    o["size"] = size;
                }

                var more = group.Places.Cast<Hit>().Select(of).Where(t => t.Source == thing.Source && t.Element.Id != thing.Element.Id).Select(t => Ids.Of(t.Element.Id)).Distinct().OrderBy(id => id).Take(10).ToList();
                if (more.Count > 0)
                {
                    o["other_ids"] = more;
                }

                return o;
            }

            // The sides of a place may be swapped against the worst one, because a run can be first here and second there.
            var key = RunKey(run, a);
            var result = new WireObject
            {
                { "problem", worst.FreeZone != null ? "free_zone_" + worst.FreeZone : group.IsClash ? worst.OnlyInsulation ? "clash_with_insulation" : "clash" : "too_close" },
                { "a", Side(a, worst.Pieces.A, h => RunKey(run, h.Sides.A) == key ? h.Sides.A : h.Sides.B) },
                { "b", Side(b, worst.Pieces.B, h => RunKey(run, h.Sides.A) == key ? h.Sides.B : h.Sides.A) },
                { "at", run.Unit.Point(worst.At) },
            };
            if (worst.Gap <= 0)
            {
                result["volume"] = worst.Volume is { } v ? run.Unit.Volume(v) : null;
                if (worst.Volume == null)
                {
                    result["note"] = "Revit could not cut the solids; their surfaces meet, so they clash or only touch.";
                }

                if (worst.Common is { } common)
                {
                    result["common_size"] = run.Unit.Point(common);
                }

                if (worst.Depth is { } depth)
                {
                    result["depth"] = run.Unit.Length(depth);
                }
            }
            else
            {
                result["gap"] = run.Unit.Length(worst.Gap);
            }

            if (group.Places.Count > 1)
            {
                result["places"] = group.Places.Count;
                result["more_at"] = group.Places.Skip(1).Take(ShownPlaces).Select(p => run.Unit.Point(p.At)).ToList();
            }

            return result;
        }

        /// <summary>One solid of an element, or of its insulation.</summary>
        private sealed class Piece
        {
            public Piece(Solid own, Solid placed, string? part, bool isCover) => (Own, Placed, Part, IsCover) = (own, placed, part, isCover);

            /// <summary>In the coordinates of its own document.</summary>
            public Solid Own { get; }

            public Solid Placed { get; }

            /// <summary>The name of its sub-category.</summary>
            public string? Part { get; }

            public bool IsCover { get; }

            /// <summary>Set by <see cref="Thing.ZoneOf"/>.</summary>
            public string? Zone { get; set; }

            public bool MayBeZone { get; set; }
        }

        /// <summary>What two elements fill together, added up over their solids.</summary>
        private sealed class Common
        {
            private double _biggest;

            public double Volume { get; private set; }

            public P3 At { get; private set; }

            /// <summary>The extent of the biggest part along x, y and z of the model.</summary>
            public P3? Size { get; private set; }

            public (Piece? A, Piece? B) Pieces { get; private set; }

            public void Add(Solid common, Piece a, Piece b)
            {
                Volume += common.Volume;
                if (common.Volume > _biggest)
                {
                    (_biggest, At, Pieces) = (common.Volume, ModelSource.Of(common.ComputeCentroid()), (a, b));
                    Size = BoxOf(common) is { } around ? around.Max - around.Min : (P3?)null;
                }
            }

            public static Box? BoxOf(Solid solid)
            {
                var box = solid.GetBoundingBox();
                return Box.Around(new Box(ModelSource.Of(box.Min), ModelSource.Of(box.Max)).Corners().Select(c => ModelSource.Of(box.Transform.OfPoint(new XYZ(c.X, c.Y, c.Z)))));
            }
        }

        /// <summary>A place with the elements it was found on.</summary>
        private sealed class Hit : ClashPlace
        {
            public Hit(long a, long b, P3 at, double? volume, double gap, double? depth, bool onlyInsulation)
                : base(a, b, at, volume, gap, depth, onlyInsulation)
            {
            }

            public (Thing A, Thing B) Sides { get; set; }

            /// <summary>The two solids with the biggest common body.</summary>
            public (Piece? A, Piece? B) Pieces { get; set; }
        }

        /// <summary>An element with its solids in model coordinates, read when they are needed.</summary>
        private sealed class Thing
        {
            private List<Piece>? _bare;
            private List<Piece>? _insulation;
            private bool _zonesKnown;
            private TriMesh? _mesh;

            private Thing(ModelSource source, Element element, Box box, List<Element> covers, RunBody? body)
            {
                (Source, Element, Box, Covers, Body) = (source, element, box, covers, body);
                Key = source.Key(element);
            }

            public ModelSource Source { get; }

            public Element Element { get; }

            public string Key { get; }

            /// <summary>With insulation.</summary>
            public Box Box { get; }

            public RunBody? Body { get; }

            public bool Told { get; set; }

            private List<Element> Covers { get; }

            public List<Piece> Bare => _bare ??= Pieces(Element, isCover: false);

            public List<Piece> Insulation => _insulation ??= Covers.SelectMany(c => Pieces(c, isCover: true)).ToList();

            /// <summary>The surface with insulation and without free zones.</summary>
            public TriMesh Mesh
            {
                get
                {
                    if (_mesh == null)
                    {
                        _mesh = HostSolids.Mesh(Source, Bare.Where(p => ZoneOf(p) == null).Select(p => p.Own));
                        foreach (var cover in Covers)
                        {
                            var more = HostSolids.Mesh(Source, cover);
                            _mesh.Add(more.Points, Enumerable.Range(0, more.Count).Select(more.Corners));
                        }
                    }

                    return _mesh;
                }
            }

            public static Thing? Of(ModelSource source, Element e)
            {
                if (!(source.BoxOf(e) is { } box))
                {
                    return null;
                }

                var covers = new List<Element>();
                if (MepReader.IsMep(e))
                {
                    try
                    {
                        covers.AddRange(InsulationLiningBase.GetInsulationIds(source.Doc, e.Id).Select(source.Doc.GetElement).Where(c => c != null));
                    }
                    catch (RevitException)
                    {
                        // a kind of element that cannot be insulated
                    }
                }

                var boxes = covers.Select(source.BoxOf).Where(b => b != null).Select(b => b!.Value).Concat(new[] { box });
                var body = MepReader.IsRun(e) && source.Link == null ? MepReader.Body(e, out _) : null;
                return new Thing(source, e, Box.Around(boxes.SelectMany(b => new[] { b.Min, b.Max }))!.Value, covers, body);
            }

            /// <summary>Frees the solids of an element that every pair was tested with; they are read again if another one needs them.</summary>
            public void Forget() => (_bare, _insulation, _mesh, _zonesKnown) = (null, null, null, false);

            /// <summary>How it is known that the solid is only space to keep free; null for a part of the thing itself.</summary>
            public string? ZoneOf(Piece piece)
            {
                if (!_zonesKnown)
                {
                    _zonesKnown = true;
                    FindZones();
                }

                return piece.Zone;
            }

            private void FindZones()
            {
                foreach (var piece in Bare.Where(p => FreeZones.IsName(p.Part)))
                {
                    piece.Zone = "sub-category '" + piece.Part + "'";
                }

                var left = Bare.Where(p => p.Zone == null).ToList();
                if (left.Count < 2 || !(Element is FamilyInstance instance))
                {
                    return;
                }

                var clearances = new Element[] { instance, instance.Symbol }.Where(e => e != null).SelectMany(e => e.Parameters.Cast<Parameter>())
                    .Where(p => p.StorageType == StorageType.Double && FreeZones.IsName(p.Definition?.Name) && IsLength(p.Definition!.GetDataType()))
                    .Select(p => (p.Definition.Name, p.AsDouble())).OrderBy(p => p.Name, StringComparer.Ordinal).ToList();
                if (clearances.Count == 0 && left.All(p => p.Part == null))
                {
                    return;
                }

                // A sphere has no edges and so no box here; it is no free zone.
                var toFamily = instance.GetTransform().Inverse;
                var rest = left
                    .Select(p => (Piece: p, Box: Box.Around(p.Own.Edges.Cast<Edge>().SelectMany(e => e.Tessellate()).Select(x => ModelSource.Of(toFamily.OfPoint(x))))))
                    .Where(p => p.Box != null).Select(p => (p.Piece, Box: p.Box!.Value)).ToList();
                var found = FreeZones.Find(rest.Select(p => p.Box).ToList(), clearances);
                for (var i = 0; i < rest.Count; i++)
                {
                    rest[i].Piece.Zone = found[i] is { } name ? "parameter '" + name + "'" : null;
                }

                rest.RemoveAll(p => p.Piece.Zone != null);
                var maybe = FreeZones.MayBe(rest.Select(p => (p.Box, p.Piece.Part)).ToList());
                for (var i = 0; i < rest.Count; i++)
                {
                    rest[i].Piece.MayBeZone = maybe[i];
                }
            }

            /// <summary>Any length: families for services also use the specs for sizes of pipes, ducts and trays.</summary>
            private static bool IsLength(ForgeTypeId spec) => !spec.Empty() && UnitUtils.IsMeasurableSpec(spec) && UnitUtils.IsValidUnit(spec, UnitTypeId.Millimeters);

            private List<Piece> Pieces(Element e, bool isCover) =>
                HostSolids.Parts(e).Select(p => new Piece(p.Solid, Source.Link == null ? p.Solid : SolidUtils.CreateTransformed(p.Solid, Source.ToModel), p.Part, isCover)).ToList();
        }
    }
}
