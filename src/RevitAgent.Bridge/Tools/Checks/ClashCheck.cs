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
    /// connected, joined or hosted does not clash; the insulation belongs to its run; a sleeve does not clash with the run in it and the wall around it.
    /// </summary>
    internal static class ClashCheck
    {
        private const int ShownPlaces = 5;

        public static CheckResult Run(CheckRun run)
        {
            var result = new CheckResult(CheckVocabulary.Clash);
            var own = run.Sources[0];
            var mep = Categories(CheckVocabulary.MepCategories);
            var first = Things(own, run.Elements.Where(e => run.ScopeGiven || (e.Category is { } c && mep.Contains(c.Id))), result);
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
                    second.AddRange(Things(source, source.Near(others, all), result));
                }
            }

            var known = new HashSet<string>(second.Select(t => t.Key));
            second.AddRange(Things(own, run.AgainstElements(result), result).Where(t => known.Add(t.Key)));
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

            // Asked before the pairs are compared, because a call that waits for the calculation does everything again.
            bool Unread(Thing t) => t.Element is FamilyInstance && NetworkCalculation.Avoids(t.Element);
            var late = Enumerable.Range(0, first.Count).Any(i => pairs[i].Count > 0 && (Unread(first[i]) || pairs[i].Any(j => Unread(second[j])))) ? NetworkCalculation.Short(run.Doc) : null;

            var sleeves = Sleeves(run, first.Concat(second), result);
            var standing = new List<(string Sleeve, string Host, bool? Uncut)>();
            var found = new List<((string A, string B) Keys, ClashPlace Place)>();
            var tested = 0;
            var hosted = new HashSet<string>(StringComparer.Ordinal); // of the scope, by what they touch
            for (var i = 0; i < first.Count && !result.Stopped; i++)
            {
                var a = first[i];
                var finished = true;
                foreach (var b in pairs[i].Select(j => second[j]))
                {
                    if (result.StopIfOver(run.Clock))
                    {
                        finished = false;
                        break;
                    }

                    result.Try<RevitException>("comparing two elements, so this pair was not looked at", Pair(a, b), () => Look(a, b));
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
                result.Summary["sleeves"] = sleeves.Count;
                result.Summary["sleeves_in_structure"] = standing.Select(s => s.Sleeve).Distinct().Count();
            }

            if (sleeves.Note(standing) is { } note)
            {
                result.Notes.Add(note);
            }

            if (result.Complete)
            {
                var (nothing, why) = ClashPairs.Judge(first.Count, hosted.Count, pairs.Sum(p => p.Count), tested);
                result.InScope = nothing ? 0 : result.InScope;
                if (why != null)
                {
                    result.Notes.Add(why);
                }
            }

            var (blocked, shared) = (groups.Count(g => g.Worst.FreeZone == FreeZones.Blocked), groups.Count(g => g.Worst.FreeZone == FreeZones.Overlap));
            if (blocked + shared > 0)
            {
                result.Summary["free_zones_blocked"] = blocked;
                result.Summary["free_zones_overlap"] = shared;
                result.Notes.Add("A free zone is a solid that a family draws for space to keep free, not the thing itself ('free_zone' says how it was known). Something in it is a finding apart from the clashes; two free zones that share space are listed last and are no problem by themselves.");
            }

            if (groups.Count > 0 && late != null)
            {
                result.Notes.Add("Clearances that a family has as parameters of the instance could not be read, so a free zone may be listed as a clash: " + late + ".");
            }

            result.Notes.Add("One finding is one pair of runs with all its places. Connected, joined and hosted elements are not compared"
                + (run.AgainstGiven ? "." : "; walls and floors are for the check penetrations unless 'against' names them."));
            return result;

            void Look(Thing a, Thing b)
            {
                if (IsOwn(a, b) || IsOwn(b, a) || Belong(run, a, b))
                {
                    if (a.Source == b.Source)
                    {
                        var (x, y) = (Top(a.Element), Top(b.Element));
                        hosted.UnionWith(new[] { (a.Key, IsHost(y, x)), (b.Key, IsHost(x, y)) }.Where(k => k.Item2 && inFirst.Contains(k.Key)).Select(k => k.Key));
                    }

                    return;
                }

                tested++;
                if (sleeves.IsInItsPlace(a.Key, CategoryOf(b)) || sleeves.IsInItsPlace(b.Key, CategoryOf(a)))
                {
                    var (sleeve, host) = sleeves.IsInItsPlace(a.Key, CategoryOf(b)) ? (a, b) : (b, a);
                    if (Compare(a, b, 0, new List<Box>(), result) is { FreeZone: null } fill)
                    {
                        standing.Add((sleeve.Name, host.Name, fill.CommonBox is { } box && !host.Mesh.IsPartial ? SleeveSet.IsUncut(box, host.Mesh) : (bool?)null));
                    }
                }
                else if (Compare(a, b, run.Clearance, Nozzles(run, a, b), result) is { } place)
                {
                    found.Add(((RunKey(run, a), RunKey(run, b)), place));
                    place.Sides = (a, b);
                }
            }

            bool IsOwn(Thing sleeve, Thing other) => other.Source.Link == null && sleeves.IsItsOwn(sleeve.Key, Ids.Of(other.Element.Id), run.Graph);

            static string? CategoryOf(Thing thing) => Ids.BuiltInCategoryName(thing.Element.Category.Id);
        }

        /// <summary>The elements that can be hit. One that Revit cannot read is told, and the others are still compared.</summary>
        private static List<Thing> Things(ModelSource source, IEnumerable<Element> elements, CheckResult result)
        {
            var things = new List<Thing>();
            foreach (var e in elements)
            {
                result.Try<RevitException>("reading it, so it was compared with nothing", source.IdOf(e), () =>
                {
                    if (CheckRun.IsPart(e) && Thing.Of(source, e) is { } thing)
                    {
                        things.Add(thing);
                    }
                });
            }

            return things;
        }

        private static string Pair(Thing a, Thing b) => a.Name + " x " + b.Name;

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
                    result.NotChecked("has no solid to compare", t.Source.IdOf(t.Element));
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
                return new Hit(first, second, hard.At, hard.Volume, 0, round < 0 ? -round : null, bare <= Clashes.NoVolume) { Common = hard.Size, CommonBox = hard.Around, Pieces = hard.Pieces };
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

            if (failed && (a.Mesh.IsPartial || b.Mesh.IsPartial) && !(near is { } touching && touching.Distance <= 0))
            {
                result.NotChecked("Revit can neither cut nor mesh the solids of these two, so whether they clash is not known", Pair(a, b));
            }

            return near is { } n && ((n.Distance <= 0 && failed) || (n.Distance > 0 && n.Distance < clearance) || (n.Distance <= 0 && clearance > 0))
                ? new Hit(first, second, n.At, null, n.Distance <= 0 && !failed ? 1e-9 : n.Distance, round < 0 ? -round : null, false)
                : inZone;
        }

        /// <summary>How deep two elements reach into each other: 0 when they only touch or belong together, null when Revit could not compare them.</summary>
        internal static double? Depth(CheckRun run, ModelSource one, Element first, ModelSource other, Element second)
        {
            if (!(Thing.Of(one, first) is { } a) || !(Thing.Of(other, second) is { } b))
            {
                return null;
            }

            if (Belong(run, a, b))
            {
                return 0;
            }

            var told = new CheckResult(CheckVocabulary.Clash);
            var hit = Compare(a, b, 0, new List<Box>(), told);
            return told.NotCheckedCount > 0 ? (double?)null
                : hit == null || hit.FreeZone != null ? 0
                : hit.Common is { } size ? Math.Min(size.X, Math.Min(size.Y, size.Z)) : null; // the surfaces meet, and nobody can tell how far
        }

        /// <summary>
        /// The sleeves on both sides: named by the caller, or without a connector and close around a run of the model, in the scope or not; and all
        /// others of the same family, because many are made before their run is drawn.
        /// </summary>
        private static SleeveSet Sleeves(CheckRun run, IEnumerable<Thing> all, CheckResult result)
        {
            var named = run.Sleeves.Count > 0;
            var bodies = all.Where(t => t.Element is FamilyInstance && !MepReader.IsMep(t.Element) && (named ? PenetrationCheck.IsNamed(t.Element, run.Sleeves) : PenetrationCheck.MayBeSleeve(t.Element)))
                .GroupBy(t => t.Key).Select(g => g.First()).ToList();
            if (bodies.Count == 0)
            {
                return new SleeveSet(new List<(string, string)>(), new List<(string, long)>());
            }

            var runs = run.MepElements.Where(MepReader.IsRun).Select(e => (Id: Ids.Of(e.Id), Body: MepReader.Body(e, out _))).Where(r => r.Body != null).Select(r => (r.Id, Body: r.Body!)).ToList();
            var around = Around(bodies);
            var families = new HashSet<string>(bodies.Select(b => FamilyOf(b.Element)), StringComparer.Ordinal);
            if (!named)
            {
                // The scope may hold only empty ones; the rest of their family in the model tells what they are.
                var known = new HashSet<string>(around.Select(a => a.Key), StringComparer.Ordinal);
                families.ExceptWith(bodies.Where(b => known.Contains(b.Key)).Select(b => FamilyOf(b.Element)));
                var keys = new HashSet<string>(bodies.Select(b => b.Key), StringComparer.Ordinal);
                var family = families.Count == 0 ? new List<Element>() : new FilteredElementCollector(run.Doc).OfClass(typeof(FamilyInstance))
                    .Where(e => families.Contains(FamilyOf(e)) && !keys.Contains(run.Sources[0].Key(e))).ToList();
                var others = Things(run.Sources[0], family, result);
                var proof = new HashSet<string>(Around(others).Select(a => a.Key), StringComparer.Ordinal);
                families = new HashSet<string>(others.Where(o => proof.Contains(o.Key)).Select(o => FamilyOf(o.Element)), StringComparer.Ordinal);
            }

            return new SleeveSet(bodies.Select(b => (b.Key, FamilyOf(b.Element))), around, families);

            static string FamilyOf(Element e) => (e as FamilyInstance)?.Symbol?.FamilyName ?? string.Empty;

            List<(string Key, long Run)> Around(List<Thing> things)
            {
                var found = new List<(string Key, long Run)>();
                BoxPairs.Between(things.Select(t => t.Box).ToList(), runs.Select(r => r.Body.Box).ToList(), 0, (t, r) =>
                {
                    if (Clashes.IsSleeve(runs[r].Body, things[t].Mesh, named))
                    {
                        found.Add((things[t].Key, runs[r].Id));
                    }

                    return !result.StopIfOver(run.Clock);
                });
                return found;
            }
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

            /// <summary>The box around the biggest part.</summary>
            public Box? Around { get; private set; }

            /// <summary>The extent of the biggest part along x, y and z of the model.</summary>
            public P3? Size => Around is { } around ? around.Max - around.Min : (P3?)null;

            public (Piece? A, Piece? B) Pieces { get; private set; }

            public void Add(Solid common, Piece a, Piece b)
            {
                var volume = common.Volume;
                if (volume > _biggest)
                {
                    var around = BoxOf(common);
                    (_biggest, At, Around, Pieces) = (volume, MiddleOf(common) ?? around?.Middle ?? At, around, (a, b));
                }

                Volume += volume; // last: when Revit fails above, nothing of this body counts
            }

            private static P3? MiddleOf(Solid solid)
            {
                try
                {
                    return ModelSource.Of(solid.ComputeCentroid());
                }
                catch (RevitException)
                {
                    return null; // the volume is known, only the point is less exact then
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

            public Box? CommonBox { get; set; }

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

            /// <summary>The id, and the link it is in, for a note.</summary>
            public string Name => Ids.Of(Element.Id) + (Source.Link == null ? string.Empty : " (" + Source.Doc.Title + ")");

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
                        _mesh = HostSolids.Mesh(Source, Element, Bare.Where(p => ZoneOf(p) == null).Select(p => p.Own));
                        foreach (var cover in Covers)
                        {
                            var more = HostSolids.Mesh(Source, cover);
                            _mesh.Add(more.Points, Enumerable.Range(0, more.Count).Select(more.Corners));
                            _mesh.IsPartial |= more.IsPartial;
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
                if (MepReader.IsMep(e, source))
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
                    try
                    {
                        FindZones();
                    }
                    catch (RevitException ex)
                    {
                        Source.Unread.Add("Revit cannot read its parts, so a clash with it may be only one with a free zone: " + Attempt.Why(ex), Source.IdOf(Element));
                    }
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

                var clearances = new Element[] { instance, instance.Symbol }.Where(e => e != null).SelectMany(e => ParameterReader.All(e))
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

            private List<Piece> Pieces(Element e, bool isCover)
            {
                var pieces = new List<Piece>();
                foreach (var (solid, part) in HostSolids.Parts(Source, e))
                {
                    try
                    {
                        pieces.Add(new Piece(solid, Source.Link == null ? solid : SolidUtils.CreateTransformed(solid, Source.ToModel), part, isCover));
                    }
                    catch (RevitException ex)
                    {
                        Source.Unread.Add("Revit cannot bring its solid from the link into this model, so it was not compared: " + Attempt.Why(ex), Source.IdOf(e));
                    }
                }

                return pieces;
            }
        }
    }
}
