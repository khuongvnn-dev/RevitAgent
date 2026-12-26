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
            var first = run.Elements.Where(e => IsPart(e) && (run.ScopeGiven || mep.Contains(e.Category.Id))).Select(e => Thing.Of(own, e)).Where(t => t != null).Select(t => t!).ToList();
            result.InScope = first.Count;
            if (first.Count == 0)
            {
                return result;
            }

            var all = Box.Around(first.SelectMany(t => new[] { t.Box.Min, t.Box.Max }))!.Value.Grown(run.Clearance);
            var second = new List<Thing>();
            var others = run.Against.Count > 0 ? run.Against : run.AgainstIds.Count > 0 ? new List<ElementId>() : mep.Concat(Categories(CheckVocabulary.StructureCategories)).ToList();
            if (others.Count > 0)
            {
                foreach (var source in run.Sources)
                {
                    second.AddRange(source.Near(others, all).Where(IsPart).Select(e => Thing.Of(source, e)).Where(t => t != null).Select(t => t!));
                }
            }

            var known = new HashSet<string>(second.Select(t => t.Key));
            second.AddRange(run.AgainstIds.Select(id => run.Doc.GetElement(Ids.Make(id))).Where(e => e != null && IsPart(e)).Select(e => Thing.Of(own, e)).Where(t => t != null && known.Add(t.Key)).Select(t => t!));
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
            var pairs = first.Select(_ => new List<Thing>()).ToList();
            BoxPairs.Between(first.Select(t => t.Box).ToList(), second.Select(t => t.Box).ToList(), run.Clearance, (i, j) =>
            {
                var (a, b) = (first[i], second[j]);
                var twice = inSecond.Contains(a.Key) && inFirst.Contains(b.Key) && string.CompareOrdinal(a.Key, b.Key) > 0;
                if (a.Key != b.Key && !twice)
                {
                    pairs[i].Add(b);
                }

                return true;
            });

            var sleeves = Sleeves(run, first.Concat(second), result);
            var found = new List<((string A, string B) Keys, ClashPlace Place)>();
            var things = new Dictionary<string, Thing>();
            var tested = 0;
            for (var i = 0; i < first.Count && !result.Stopped; i++)
            {
                var a = first[i];
                var finished = true;
                foreach (var b in sleeves.Contains(a.Key) ? Enumerable.Empty<Thing>() : pairs[i].Where(b => !sleeves.Contains(b.Key) && !Belong(run, a, b)))
                {
                    if (result.StopIfOver(run.Clock))
                    {
                        finished = false;
                        break;
                    }

                    tested++;
                    if (Compare(a, b, run.Clearance, result) is { } place)
                    {
                        found.Add(((RunKey(run, a), RunKey(run, b)), place));
                        things[a.Key] = a;
                        things[b.Key] = b;
                        place.Sides = (a, b);
                    }
                }

                result.Checked += finished ? 1 : 0;
                a.Forget();
            }

            var groups = ClashGroup.Of(found.Select(f => (f.Keys, (ClashPlace)f.Place)));
            foreach (var group in groups)
            {
                result.Add(group.Rank, () => ToWire(run, group));
            }

            result.Summary["against"] = second.Count;
            result.Summary["pairs_tested"] = tested;
            result.Summary["clashes"] = groups.Count(g => g.IsClash);
            result.Summary["too_close"] = groups.Count(g => !g.IsClash);
            result.Summary["places"] = found.Count;
            if (sleeves.Count > 0)
            {
                result.Summary["sleeves_left_out"] = sleeves.Count;
            }

            result.Notes.Add("One finding is one pair of runs with all its places. Connected, joined and hosted elements are not compared"
                + (run.Against.Count + run.AgainstIds.Count > 0 ? "." : "; walls and floors are for the check penetrations unless 'against' names them."));
            return result;
        }

        private static Hit? Compare(Thing a, Thing b, double clearance, CheckResult result)
        {
            double? round = a.Body is { Round: true } x && b.Body is { Round: true } y ? Clashes.RoundGap(x, y) : (double?)null;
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

            double volume = 0, bare = 0, biggest = 0;
            var at = default(P3);
            var failed = false;
            foreach (var (s, inA) in a.Bare.Select(s => (s, true)).Concat(a.Insulation.Select(s => (s, false))))
            {
                foreach (var (o, inB) in b.Bare.Select(s => (s, true)).Concat(b.Insulation.Select(s => (s, false))))
                {
                    try
                    {
                        var common = BooleanOperationsUtils.ExecuteBooleanOperation(s, o, BooleanOperationsType.Intersect);
                        if (common != null && common.Volume > 0)
                        {
                            volume += common.Volume;
                            bare += inA && inB ? common.Volume : 0;
                            if (common.Volume > biggest)
                            {
                                (biggest, at) = (common.Volume, ModelSource.Of(common.ComputeCentroid()));
                            }
                        }
                    }
                    catch (RevitException)
                    {
                        failed = true; // Revit cannot cut some solids that nearly touch; triangles can always be measured
                    }
                }
            }

            var (first, second) = (Ids.Of(a.Element.Id), Ids.Of(b.Element.Id));
            if (volume > Clashes.NoVolume)
            {
                return new Hit(first, second, at, volume, 0, round < 0 ? -round : null, bare <= Clashes.NoVolume);
            }

            if (!failed && clearance <= 0)
            {
                return null;
            }

            var near = MeshGap.Between(a.Mesh, b.Mesh, Math.Max(clearance, Penetrations.Touch));
            return near is { } n && ((n.Distance <= 0 && failed) || (n.Distance > 0 && n.Distance < clearance) || (n.Distance <= 0 && clearance > 0))
                ? new Hit(first, second, n.At, null, n.Distance <= 0 && !failed ? 1e-9 : n.Distance, round < 0 ? -round : null, false)
                : null;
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

            if (a.Source.Link == null && (run.Graph.AreNeighbours(Ids.Of(a.Element.Id), Ids.Of(b.Element.Id)) || run.Graph.AreNeighbours(Ids.Of(x.Id), Ids.Of(y.Id))))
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

        private static bool IsPart(Element e) => e.Category != null && ModelSource.IsBuilt(e) && (CheckRun.IsBody(e) || e is FamilyInstance { SuperComponent: not null });

        private static List<ElementId> Categories(IEnumerable<string> names) => names.Select(c => new ElementId((BuiltInCategory)Enum.Parse(typeof(BuiltInCategory), c))).ToList();

        private static string RunKey(CheckRun run, Thing t) => t.Source.Link == null && MepReader.IsMep(t.Element) ? "run " + run.Graph.RunOf(Ids.Of(t.Element.Id)) : t.Key;

        private static WireObject ToWire(CheckRun run, ClashGroup group)
        {
            var worst = (Hit)group.Worst;
            var (a, b) = worst.Sides;
            WireObject Side(Thing thing, Func<Hit, Thing> of)
            {
                var o = run.Describe(thing.Element, thing.Source);
                if (MepReader.SizeText(thing.Element) is { Length: > 0 } size)
                {
                    o["size"] = size;
                }

                var more = group.Places.Cast<Hit>().Select(of).Where(t => t.Source == thing.Source && t.Element.Id != thing.Element.Id).Select(t => (object?)Ids.Of(t.Element.Id)).Distinct().Take(10).ToList();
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
                { "problem", group.IsClash ? worst.OnlyInsulation ? "clash_with_insulation" : "clash" : "too_close" },
                { "a", Side(a, h => RunKey(run, h.Sides.A) == key ? h.Sides.A : h.Sides.B) },
                { "b", Side(b, h => RunKey(run, h.Sides.A) == key ? h.Sides.B : h.Sides.A) },
                { "at", run.Unit.Point(worst.At) },
            };
            if (group.IsClash)
            {
                result["volume"] = worst.Volume is { } v ? run.Unit.Volume(v) : null;
                if (worst.Volume == null)
                {
                    result["note"] = "Revit could not cut the solids; their surfaces meet, so they clash or only touch.";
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

        /// <summary>A place with the elements it was found on.</summary>
        private sealed class Hit : ClashPlace
        {
            public Hit(long a, long b, P3 at, double? volume, double gap, double? depth, bool onlyInsulation)
                : base(a, b, at, volume, gap, depth, onlyInsulation)
            {
            }

            public (Thing A, Thing B) Sides { get; set; }
        }

        /// <summary>An element with its solids in model coordinates, read when they are needed.</summary>
        private sealed class Thing
        {
            private List<Solid>? _bare;
            private List<Solid>? _insulation;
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

            public List<Solid> Bare => _bare ??= Placed(Element);

            public List<Solid> Insulation => _insulation ??= Covers.SelectMany(Placed).ToList();

            public TriMesh Mesh
            {
                get
                {
                    if (_mesh == null)
                    {
                        _mesh = HostSolids.Mesh(Source, Element);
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
            public void Forget() => (_bare, _insulation, _mesh) = (null, null, null);

            private List<Solid> Placed(Element e) =>
                HostSolids.Solids(e).Select(s => Source.Link == null ? s : SolidUtils.CreateTransformed(s, Source.ToModel)).ToList();
        }
    }
}
