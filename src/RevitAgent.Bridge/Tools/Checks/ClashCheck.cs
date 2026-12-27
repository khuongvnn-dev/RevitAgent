namespace RevitAgent.Bridge.Tools.Checks
{
    using System;
    using System.Collections.Generic;
    using System.Linq;
    using Autodesk.Revit.DB;
    using Autodesk.Revit.DB.Architecture;
    using Autodesk.Revit.DB.Structure;
    using RevitAgent.Contracts.Bridge.Checks;
    using RevitAgent.Contracts.Bridge.Wire;
    using RevitException = Autodesk.Revit.Exceptions.ApplicationException;

    /// <summary>
    /// model_check clash: the scope against other categories, in the model and in its links. Boxes choose the pairs, solids decide. What is
    /// connected, joined or hosted does not clash; the insulation belongs to its run; a sleeve does not clash with the run in it and the wall around it.
    /// When the caller names nothing, everything with a body is compared with everything else (<see cref="ClashKinds"/>); the rule clash_free of lod
    /// compares its pairs here too (<see cref="Pairs"/>).
    /// </summary>
    internal static class ClashCheck
    {
        private const int ShownPlaces = 5;
        private const int ShownKinds = 12;

        public static CheckResult Run(CheckRun run)
        {
            var result = new CheckResult(CheckVocabulary.Clash);
            var own = run.Sources[0];
            var mep = new HashSet<ElementId>(Categories(CheckVocabulary.MepCategories));
            var solid = new HashSet<ElementId>(Categories(ClashKinds.Solid));
            // Runs and equipment first: when the time is over, at least they were compared.
            var asked = (run.ScopeGiven ? run.Elements.AsEnumerable() : run.Elements.Where(e => e.Category is { } c && solid.Contains(c.Id) && !IsOnlyParts(e)).OrderBy(e => mep.Contains(e.Category.Id) ? 0 : 1)).ToList();
            var first = Things(own, asked, result, run.Clock);
            result.InScope = result.Stopped ? asked.Count : first.Count;
            if (first.Count == 0)
            {
                return result;
            }

            var all = Box.Around(first.SelectMany(t => new[] { t.Box.Min, t.Box.Max }))!.Value.Grown(run.Clearance);
            var second = new List<Thing>();
            var others = run.AgainstOr(solid);
            if (others.Count > 0)
            {
                foreach (var source in run.Sources)
                {
                    second.AddRange(Things(source, source.Near(others, all).Where(e => run.AgainstGiven || !IsOnlyParts(e)), result, run.Clock));
                }
            }

            var known = new HashSet<string>(second.Select(t => t.Key));
            second.AddRange(Things(own, run.AgainstElements(result), result, run.Clock).Where(t => known.Add(t.Key)));
            run.NameMissingLinks(result);
            Tell(run, second, solid, result);
            if (second.Count == 0 && !result.Stopped)
            {
                result.InScope = 0;
                result.Notes.Add("There is nothing of the other side ('against') near the scope.");
                return result;
            }

            // Both sides may hold the same element; every pair is looked at once.
            var inFirst = new HashSet<string>(first.Select(t => t.Key));
            var inSecond = new HashSet<string>(second.Select(t => t.Key));
            var pairs = first.Select(_ => new SortedSet<int>()).ToList();
            var ways = 0; // of runs through walls, floors and roofs
            BoxPairs.Between(first.Select(t => t.Box).ToList(), second.Select(t => t.Box).ToList(), run.Clearance, (i, j) =>
            {
                var (a, b) = (first[i], second[j]);
                var twice = inSecond.Contains(a.Key) && inFirst.Contains(b.Key) && Ids.Of(a.Element.Id) > Ids.Of(b.Element.Id);
                if (a.Key != b.Key && !twice)
                {
                    if (!run.AgainstGiven && ClashKinds.IsForPenetrations(a.Category, b.Category))
                    {
                        ways++;
                    }
                    else
                    {
                        pairs[i].Add(j);
                    }
                }

                return true;
            });

            // Asked before the pairs are compared, because a call that waits for the calculation does everything again.
            bool Unread(Thing t) => t.Element is FamilyInstance && NetworkCalculation.Avoids(t.Element);
            var late = Enumerable.Range(0, first.Count).Any(i => pairs[i].Count > 0 && (Unread(first[i]) || pairs[i].Any(j => Unread(second[j])))) ? NetworkCalculation.Short(run.Doc) : null;

            var sleeves = Sleeves(run, first.Concat(second), result);
            var natural = new Natural(run, sleeves, first.Concat(second));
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
                // Layers and structure that are drawn through each other are many and large; what hits something else comes before them.
                result.Add(group.Rank + (IsNotJoined(group) ? 5e8 : 0), group.Key + ":" + group.Places.Count + (group.IsClash ? string.Empty : group.Worst.FreeZone ?? "close"), () => ToWire(run, group), group.Worst.FreeZone != FreeZones.Overlap);
            }

            result.Summary["against"] = second.Count;
            result.Summary["pairs_tested"] = tested;
            result.Summary["clashes"] = groups.Count(g => g.IsClash);
            result.Summary["too_close"] = groups.Count(g => g.Worst.Gap > 0);
            if (groups.Count > 0)
            {
                var kinds = new WireObject();
                foreach (var kind in groups.Where(g => g.IsClash).GroupBy(g => string.Join(" x ", new[] { ((Hit)g.Worst).Sides.A, ((Hit)g.Worst).Sides.B }.Select(t => t.Element.Category?.Name ?? string.Empty).OrderBy(n => n, StringComparer.Ordinal))).OrderByDescending(g => g.Count()).ThenBy(g => g.Key, StringComparer.Ordinal).Take(ShownKinds))
                {
                    kinds[kind.Key] = kind.Count();
                }

                result.Summary["clashes_by_category"] = kinds.Count > 0 ? kinds : null;
            }

            if (groups.Count(IsNotJoined) is > 0 and var loose)
            {
                result.Summary["not_joined"] = loose;
                result.Notes.Add("not_joined counts walls, slabs, roofs, ceilings, beams, columns and foundations that fill the same space and are not joined: a take-off counts it twice. Move them, or join them (model_transform_elements, action join; cut_joined says who cuts).");
            }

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
                var (nothing, why) = ClashPairs.Judge(first.Count, hosted.Count, pairs.Sum(p => p.Count), tested, ways);
                result.InScope = nothing && run.AgainstGiven ? 0 : result.InScope;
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
                + (run.AgainstGiven || ways == 0 ? "." : "; how runs go through walls, floors and roofs (" + ways + " pairs near each other) is for the check penetrations unless 'against' names them."));
            return result;

            static bool IsNotJoined(ClashGroup group) => group.IsClash && ClashKinds.CanBeJoined(((Hit)group.Worst).Sides.A.Category, ((Hit)group.Worst).Sides.B.Category);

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
                if (sleeves.IsInItsPlace(a.Key, b.Category) || sleeves.IsInItsPlace(b.Key, a.Category))
                {
                    var (sleeve, host) = sleeves.IsInItsPlace(a.Key, b.Category) ? (a, b) : (b, a);
                    if (Compare(a, b, 0, new List<Box>(), result) is { FreeZone: null } fill)
                    {
                        standing.Add((sleeve.Name, host.Name, fill.CommonBox is { } box && !host.Mesh.IsPartial ? SleeveSet.IsUncut(box, host.Mesh) : (bool?)null));
                    }
                }
                else if (Compare(a, b, run.Clearance, Nozzles(run, a, b), result) is { } place && !natural.Is(a, b, place))
                {
                    found.Add(((RunKey(run, a), RunKey(run, b)), place));
                    place.Sides = (a, b);
                }
            }

            bool IsOwn(Thing sleeve, Thing other) => other.Source.Link == null && sleeves.IsItsOwn(sleeve.Key, Ids.Of(other.Element.Id), run.Graph);
        }

        /// <summary>What was compared with what, and what was not: a clean answer is meant only for that.</summary>
        private static void Tell(CheckRun run, List<Thing> second, HashSet<ElementId> solid, CheckResult result)
        {
            result.Summary["compared_with"] = second.Select(t => t.Element.Category?.Name ?? string.Empty).Distinct().OrderBy(n => n, StringComparer.Ordinal).ToList();
            if (run.AgainstGiven)
            {
                result.Notes.Add("The scope was compared only with what 'against' names (compared_with).");
                return;
            }

            if (!run.ScopeGiven)
            {
                var left = new WireObject();
                foreach (var kind in run.Elements.Where(e => e.Category is { } c && !solid.Contains(c.Id) && !(e is StairsRun || e is StairsLanding) && (CheckRun.IsBody(e) || e is Railing or ContinuousRail or Rebar or RebarInSystem or RebarContainer)).GroupBy(e => e.Category.Name).OrderBy(g => g.Key, StringComparer.Ordinal))
                {
                    left[kind.Key] = kind.Count();
                }

                result.Summary["not_compared"] = left.Count > 0 ? left : null;
            }

            result.Notes.Add((run.ScopeGiven ? "The scope was compared with everything near it that has a body" : "Everything that has a body was compared with everything else") + ", but not with " + ClashKinds.LeftOut + ".");
        }

        /// <summary>A curtain wall, or a roof of glass: it has no body, its panels and mullions are compared.</summary>
        private static bool IsOnlyParts(Element e) => e is Wall { CurtainGrid: not null } || (e as FootPrintRoof)?.CurtainGrids is { Size: > 0 } || (e as ExtrusionRoof)?.CurtainGrids is { Size: > 0 } || e is CurtainSystem;

        /// <summary>The elements that can be hit. One that Revit cannot read is told, and the others are still compared.</summary>
        private static List<Thing> Things(ModelSource source, IEnumerable<Element> elements, CheckResult result, CheckClock? clock = null)
        {
            var things = new List<Thing>();
            foreach (var e in elements)
            {
                if (clock != null && result.StopIfOver(clock))
                {
                    break;
                }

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
        /// <param name="keepsLumps">For an answer that needs the depth of each common body, not only of the biggest.</param>
        private static Hit? Compare(Thing a, Thing b, double clearance, List<Box> nozzles, CheckResult result, bool keepsLumps = false)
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

            var (hard, zone) = (new Common(keepsLumps), new Common(false));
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
                return new Hit(first, second, hard.At, hard.Volume, 0, round < 0 ? -round : null, bare <= Clashes.NoVolume) { Common = hard.Size, CommonBox = hard.Around, Whole = hard.Whole, Pieces = hard.Pieces, Lumps = hard.Lumps, IsPartial = failed };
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

        /// <summary>
        /// Compares one pair at a time for the rule clash_free of lod, with the solids and the exceptions of this check. Solids and answers are kept,
        /// because every pair is asked from both sides.
        /// </summary>
        internal sealed class Pairs
        {
            private readonly CheckRun _run;
            private readonly Dictionary<string, Thing?> _things = new Dictionary<string, Thing?>(StringComparer.Ordinal);
            private readonly Dictionary<(string A, string B), LodMeeting?> _known = new Dictionary<(string A, string B), LodMeeting?>();
            private Natural? _natural;

            public Pairs(CheckRun run) => _run = run;

            /// <summary>Pairs whose solids were compared.</summary>
            public int Tested { get; private set; }

            /// <summary>Near something that was asked, but without a body to compare.</summary>
            public SortedSet<long> WithoutSolid { get; } = new SortedSet<long>();

            /// <summary>Part of it is a mesh that something enters, and only its solids were compared: the ids by key.</summary>
            public SortedDictionary<string, object> WithMesh { get; } = new SortedDictionary<string, object>(StringComparer.Ordinal);

            /// <summary>Hosted elements that lie in the material of their host. That is right for a box in a wall and wrong for a light in a ceiling, so it is told and not judged.</summary>
            public SortedSet<long> HostNotCut { get; } = new SortedSet<long>();

            /// <summary>With insulation; null when it has no body.</summary>
            public Box? BodyOf(ModelSource source, Element e) => Of(source, e) is { Bare.Count: > 0 } thing ? thing.Box : (Box?)null;

            /// <summary>What the first one meets in the second; null when nothing is to tell.</summary>
            public LodMeeting? Meet(ModelSource one, Element first, ModelSource other, Element second)
            {
                if (!(Of(one, first) is { } a) || !(Of(other, second) is { } b) || a.Key == b.Key || !a.Box.Overlaps(b.Box))
                {
                    return null;
                }

                if (a.Bare.Count == 0 || b.Bare.Count == 0)
                {
                    if (!ClashKinds.MayClash(a.Box, b.Box) || Belong(_run, a, b))
                    {
                        return null;
                    }

                    if (HasItsBodyElsewhere(second) || ClashKinds.IsGround(b.Category)) // what stands on a ground of triangles is in its box
                    {
                        TellMesh(a, b);
                        return null;
                    }

                    WithoutSolid.UnionWith(new[] { a, b }.Where(t => t.Bare.Count == 0 && t.Source.Link == null).Select(t => Ids.Of(t.Element.Id)));
                    return new LodMeeting(b.Source.IdOf(b.Element), b.Category ?? string.Empty) { IsUnclear = true, Text = ", which has no solid (a mesh, or only lines)" };
                }

                var key = string.CompareOrdinal(a.Key, b.Key) < 0 ? (a.Key, b.Key) : (b.Key, a.Key);
                if (!_known.TryGetValue(key, out var met))
                {
                    _known[key] = met = Look(a, b);
                }

                return met == null ? null : new LodMeeting(b.Source.IdOf(b.Element), b.Category ?? string.Empty) { IsClash = met.IsClash, IsUnclear = met.IsUnclear, Text = met.Text };
            }

            private void TellMesh(Thing a, Thing b)
            {
                foreach (var (thing, other) in new[] { (a, b), (b, a) })
                {
                    if (thing.MeshBox is { } mesh && ClashKinds.MayClash(mesh, other.Box))
                    {
                        WithMesh[thing.Key] = thing.Source.IdOf(thing.Element);
                    }
                }
            }

            private LodMeeting? Look(Thing a, Thing b)
            {
                if (Belong(_run, a, b))
                {
                    LookAtHost(a, b);
                    return null;
                }

                Tested++;
                TellMesh(a, b);
                var told = new CheckResult(CheckVocabulary.Clash);
                var hit = Compare(a, b, 0, Nozzles(_run, a, b), told, keepsLumps: true);
                if (told.NotCheckedCount > 0 || hit is { FreeZone: null, Common: null })
                {
                    return new LodMeeting(b.Key, string.Empty) { IsUnclear = true }; // the surfaces meet, and nobody can tell how far
                }

                if (!(DeepIn(a, b, hit) is { } deep))
                {
                    return hit is { IsPartial: true } ? new LodMeeting(b.Key, string.Empty) { IsUnclear = true } : null; // Revit failed on one of their solids
                }

                var text = " " + string.Join(" x ", _run.Unit.Point(deep.Size).Select(WireValues.AsString)) + " " + _run.Unit.Name + " at (" + string.Join(", ", _run.Unit.Point(deep.At).Select(WireValues.AsString)) + ")";
                return new LodMeeting(b.Key, string.Empty) { IsClash = true, Text = text + (hit!.OnlyInsulation ? ", insulation only" : ClashKinds.CanBeJoined(a.Category, b.Category) ? ", not joined" : string.Empty) };
            }

            /// <summary>The common body that is a clash: the deepest, not the biggest; null when none is.</summary>
            private (P3 Size, P3 At)? DeepIn(Thing a, Thing b, Hit? hit)
            {
                if (hit is not { FreeZone: null, Common: { } common })
                {
                    return null;
                }

                var (depth, deep) = (0.0, (Size: common, hit.At));
                var goesIn = false;
                foreach (var (lump, one, other) in hit.Lumps ?? new List<(Solid, Piece, Piece)>())
                {
                    if (Common.BoxOf(lump) is { } box && ClashKinds.Depth(box.Corners().ToList(), Enumerable.Empty<P3>()) > Math.Max(depth, ClashKinds.Into) && DepthOf(lump, box) is var own && own > depth)
                    {
                        (depth, deep) = (own, (box.Max - box.Min, Common.MiddleOf(lump) ?? box.Middle));
                    }

                    if (depth <= ClashKinds.Into && !goesIn && GoesIn(a, b, hit, lump, one, other))
                    {
                        (goesIn, deep) = (true, (Common.BoxOf(lump) is { } thin ? thin.Max - thin.Min : common, Common.MiddleOf(lump) ?? hit.At));
                    }
                }

                if (!goesIn && !ClashKinds.IsClash(depth, hit.Volume ?? 0, Math.Min(a.Volume, b.Volume)))
                {
                    return null;
                }

                _natural ??= new Natural(_run);
                return _natural.IsSleeveInPlace(a, b) || _natural.Is(a, b, hit) ? ((P3 Size, P3 At)?)null : deep;
            }

            /// <summary>Across its own flat faces too: a sliver along a wall at 30 degrees is thin, though its box is not.</summary>
            private static double DepthOf(Solid lump, Box box)
            {
                try
                {
                    return ClashKinds.Depth(HostSolids.Corners(lump).Select(ModelSource.Of).ToList(), lump.Faces.OfType<PlanarFace>().Select(f => ModelSource.Of(f.FaceNormal)));
                }
                catch (RevitException)
                {
                    return ClashKinds.Depth(box.Corners().ToList(), Enumerable.Empty<P3>());
                }
            }

            /// <summary>A thin part of one of them, a rod, a flange or a sheet, goes into the other one.</summary>
            private static bool GoesIn(Thing a, Thing b, Hit hit, Solid lump, Piece one, Piece other)
            {
                try
                {
                    var common = Piece.ShapeOf(lump);
                    return ClashKinds.GoesIn(common, one.Shape, other.Shape)
                        && !ClashKinds.OnlyTouch(a.Bare.Concat(a.Insulation).Select(p => p.Shape).ToList(), b.Bare.Concat(b.Insulation).Select(p => p.Shape).ToList(), common.Ways);
                }
                catch (RevitException)
                {
                    hit.IsPartial = true; // without another clash the answer is that nobody knows
                    return false;
                }
            }

            /// <summary>No solid of its own, and nothing to miss: its parts are compared themselves, or a join gave its volume to another element that is.</summary>
            private static bool HasItsBodyElsewhere(Element e)
            {
                try
                {
                    return IsOnlyParts(e) || (e is FamilyInstance family && family.GetSubComponentIds().Count > 0) || JoinGeometryUtils.GetJoinedElements(e.Document, e).Count > 0;
                }
                catch (RevitException)
                {
                    return false; // a kind that can never be joined
                }
            }

            /// <summary>What is hosted is right in its host, but only its family can cut the hole: one that does not is told.</summary>
            private void LookAtHost(Thing a, Thing b)
            {
                var (x, y) = (Top(a.Element), Top(b.Element));
                var hosted = IsHost(x, y) ? y : IsHost(y, x) ? x : null;
                if (hosted != null && DeepIn(a, b, Compare(a, b, 0, new List<Box>(), new CheckResult(CheckVocabulary.Clash), keepsLumps: true)) != null)
                {
                    HostNotCut.Add(Ids.Of(hosted.Id));
                }
            }

            private Thing? Of(ModelSource source, Element e)
            {
                var key = source.Key(e);
                if (!_things.TryGetValue(key, out var thing))
                {
                    _things[key] = thing = Thing.Of(source, e);
                }

                return thing;
            }
        }

        /// <summary>What fills the space of another one and is right there: a sleeve in its wall, a run in its sleeve, a hanger and its run or what it hangs on.</summary>
        private sealed class Natural
        {
            private readonly CheckRun _run;
            private readonly SleeveSet _sleeves;
            private readonly List<(string Key, Box Box)> _bodies;

            public Natural(CheckRun run, SleeveSet sleeves, IEnumerable<Thing> things) =>
                (_run, _sleeves, _bodies) = (run, sleeves, sleeves.Count == 0 ? new List<(string, Box)>() : things.Where(t => sleeves.Contains(t.Key)).GroupBy(t => t.Key).Select(g => (g.Key, g.First().Box)).ToList());

            /// <summary>With the sleeves of the whole model.</summary>
            public Natural(CheckRun run)
                : this(run, All(run))
            {
            }

            private Natural(CheckRun run, List<Thing> things)
                : this(run, Sleeves(run, things, new CheckResult(CheckVocabulary.Clash)), things)
            {
            }

            public bool IsSleeveInPlace(Thing a, Thing b) => _sleeves.IsInItsPlace(a.Key, b.Category) || _sleeves.IsInItsPlace(b.Key, a.Category) || IsOwn(a.Key, b) || IsOwn(b.Key, a);

            public bool Is(Thing a, Thing b, Hit hit) => hit.Gap <= 0 && hit.FreeZone == null && hit.Whole is { } common && (IsInSleeve(a, b, common) || IsInSleeve(b, a, common) || IsHeld(a, b, hit, common) || IsHeld(b, a, hit, common));

            private static List<Thing> All(CheckRun run) => new FilteredElementCollector(run.Doc).OfClass(typeof(FamilyInstance))
                .Where(e => CheckRun.IsPart(e) && !MepReader.IsMep(e) && PenetrationCheck.MayBeSleeve(e)).Select(e => Thing.Of(run.Sources[0], e)).Where(t => t != null).Select(t => t!).ToList();

            private bool IsOwn(string sleeve, Thing other) => other.Source.Link == null && _sleeves.IsItsOwn(sleeve, Ids.Of(other.Element.Id), _run.Graph);

            private bool IsInSleeve(Thing run, Thing host, Box common) =>
                CheckVocabulary.IsRunOrFitting(run.Category) && Array.IndexOf(CheckVocabulary.SleeveHosts, host.Category) >= 0
                && ClashKinds.IsInSleeve(common, _bodies.Where(s => s.Box.Overlaps(common) && IsOwn(s.Key, run)).Select(s => s.Box));

            private static bool IsHeld(Thing hanger, Thing other, Hit hit, Box common)
            {
                if (!LodNeighbours.IsHanger(hanger.Element, hanger.Category))
                {
                    return false;
                }

                bool Touches() => MeshGap.Between(hanger.Mesh, HostSolids.Mesh(other.Source, other.Element, other.Bare.Select(p => p.Own)), Contacts.Touch) != null;
                return ClashKinds.IsAnchored(other.Category, hanger.Box, common) || ClashKinds.IsHeld(CheckVocabulary.IsRunOrFitting(other.Category), hit.OnlyInsulation, hit.OnlyInsulation && Touches());
            }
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
            if (x.Id == y.Id || IsHost(x, y) || IsHost(y, x) || Fastens(x, y) || Fastens(y, x))
            {
                return true;
            }

            if (a.Source.Link == null)
            {
                // The flights of one stair, the panels and mullions of one wall.
                var (wholeA, wholeB) = (run.Belonging.WholeOf(x)?.Id ?? x.Id, run.Belonging.WholeOf(y)?.Id ?? y.Id);
                if (wholeA == wholeB)
                {
                    return true;
                }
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

        /// <summary>Bolts and welds go through what they connect.</summary>
        private static bool Fastens(Element e, Element other) => e is StructuralConnectionHandler connection && connection.GetConnectedElementIds().Contains(other.Id);

        /// <summary>The family a nested part belongs to.</summary>
        private static Element Top(Element e)
        {
            while (e is FamilyInstance { SuperComponent: { } parent })
            {
                e = parent;
            }

            return e;
        }

        /// <summary>Some came with a later Revit.</summary>
        private static List<ElementId> Categories(IEnumerable<string> names) =>
            names.Select(n => Enum.TryParse(n, out BuiltInCategory category) ? new ElementId(category) : null).Where(id => id != null).Select(id => id!).ToList();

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

            if (group.IsClash && ClashKinds.CanBeJoined(a.Category, b.Category))
            {
                result["not_joined"] = true;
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
            private BodyShape? _shape;

            public Piece(Solid own, Solid placed, string? part, bool isCover) => (Own, Placed, Part, IsCover) = (own, placed, part, isCover);

            /// <summary>In the coordinates of its own document.</summary>
            public Solid Own { get; }

            public Solid Placed { get; }

            /// <summary>In the model.</summary>
            public BodyShape Shape => _shape ??= ShapeOf(Placed);

            /// <summary>The name of its sub-category.</summary>
            public string? Part { get; }

            public bool IsCover { get; }

            /// <summary>Set by <see cref="Thing.ZoneOf"/>.</summary>
            public string? Zone { get; set; }

            public bool MayBeZone { get; set; }

            public static BodyShape ShapeOf(Solid solid) =>
                new BodyShape(HostSolids.Corners(solid).Select(ModelSource.Of).ToList(), solid.Faces.OfType<PlanarFace>().Select(f => (ModelSource.Of(f.FaceNormal), ModelSource.Of(f.Origin))));
        }

        /// <summary>What two elements fill together, added up over their solids.</summary>
        private sealed class Common
        {
            private double _biggest;

            public Common(bool keepsLumps) => Lumps = keepsLumps ? new List<(Solid, Piece, Piece)>() : null;

            /// <summary>Each connected body of it, with the two solids that share it.</summary>
            public List<(Solid Body, Piece A, Piece B)>? Lumps { get; }

            public double Volume { get; private set; }

            public P3 At { get; private set; }

            /// <summary>The box around the biggest part.</summary>
            public Box? Around { get; private set; }

            /// <summary>The box around all of it.</summary>
            public Box? Whole { get; private set; }

            /// <summary>The extent of the biggest part along x, y and z of the model.</summary>
            public P3? Size => Around is { } around ? around.Max - around.Min : (P3?)null;

            public (Piece? A, Piece? B) Pieces { get; private set; }

            public void Add(Solid common, Piece a, Piece b)
            {
                var volume = common.Volume;
                var around = BoxOf(common);
                Whole = Box.Around(new[] { Whole, around }.Where(b => b != null).SelectMany(b => new[] { b!.Value.Min, b.Value.Max }));
                if (volume > _biggest)
                {
                    (_biggest, At, Around, Pieces) = (volume, MiddleOf(common) ?? around?.Middle ?? At, around, (a, b));
                }

                Lumps?.AddRange(Split(common).Select(s => (s, a, b)));
                Volume += volume; // last: when Revit fails above, nothing of this body counts
            }

            private static IEnumerable<Solid> Split(Solid common)
            {
                try
                {
                    return SolidUtils.SplitVolumes(common);
                }
                catch (RevitException)
                {
                    return new[] { common };
                }
            }

            public static P3? MiddleOf(Solid solid)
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

            /// <summary>Around everything that both fill, not only the biggest part.</summary>
            public Box? Whole { get; set; }

            /// <summary>Kept only for clash_free.</summary>
            public List<(Solid Body, Piece A, Piece B)>? Lumps { get; set; }

            /// <summary>Revit could not cut some of their solids, so there may be more.</summary>
            public bool IsPartial { get; set; }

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
            private string? _category;
            private double? _volume;
            private List<P3> _meshPoints = new List<P3>();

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

            /// <summary>OST_ name.</summary>
            public string? Category => _category ??= Element.Category == null ? null : Ids.BuiltInCategoryName(Element.Category.Id);

            /// <summary>Without insulation.</summary>
            public double Volume => _volume ??= Bare.Sum(p => p.Placed.Volume);

            /// <summary>Around its meshes, which cannot be cut; null when all of it is solid.</summary>
            public Box? MeshBox
            {
                get
                {
                    _bare ??= Pieces(Element, isCover: false); // reads them too
                    return Box.Around(_meshPoints);
                }
            }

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
                var meshes = new List<Mesh>();
                foreach (var (solid, part) in HostSolids.Parts(Source, e, meshes: meshes))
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

                _meshPoints = isCover ? _meshPoints : meshes.SelectMany(m => m.Vertices).Select(Source.Point).ToList();
                return pieces;
            }
        }
    }
}
