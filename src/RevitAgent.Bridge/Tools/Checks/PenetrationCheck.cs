namespace RevitAgent.Bridge.Tools.Checks
{
    using System;
    using System.Collections.Generic;
    using System.Linq;
    using Autodesk.Revit.DB;
    using Autodesk.Revit.DB.Structure;
    using RevitAgent.Contracts.Bridge.Checks;
    using RevitAgent.Contracts.Bridge.Wire;
    using RevitException = Autodesk.Revit.Exceptions.ApplicationException;

    /// <summary>
    /// model_check penetrations: where runs go through walls, floors, roofs and beams, in the model or in a link, and whether there is a
    /// hole or a sleeve. <see cref="Places"/> gives the places themselves, for tools that want to do something about them.
    /// </summary>
    internal static class PenetrationCheck
    {
        /// <summary>A sleeve that ends this much inside the face is still as long as the host.</summary>
        internal const double ShortSleeve = 10 * Contracts.Bridge.Checks.Penetrations.Touch;

        /// <summary>They enclose a run now and then, but are never its sleeve; fittings of the run itself are left out by their connection.</summary>
        private static readonly HashSet<long> NoSleeves = new HashSet<long>(CheckVocabulary.NeverSleeves.Select(c => (long)(BuiltInCategory)Enum.Parse(typeof(BuiltInCategory), c)));

        private static readonly HashSet<long> DoorsAndWindows = new HashSet<long> { (long)BuiltInCategory.OST_Doors, (long)BuiltInCategory.OST_Windows };

        public static CheckResult Run(CheckRun run)
        {
            var result = new CheckResult(CheckVocabulary.Penetrations) { Of = "runs" };
            var places = Places(run, result);
            int none = 0, holes = 0, sleeves = 0, windows = 0, inside = 0, inLinks = 0;
            var tally = new HostTally();
            LyingRunList.Tell(run, places.Where(p => p.Lying != null).ToList(), result);
            foreach (var place in places.Where(p => p.Lying == null))
            {
                List<string>? read = null;
                if (!result.Try<RevitException>("reading what stands around a run", place.HostSource.IdOf(place.Host), () => read = place.Problems(run)) || read is not { } problems)
                {
                    continue;
                }

                none += place.Opening == "none" ? 1 : 0;
                holes += place.Opening == "hole" ? 1 : 0;
                sleeves += place.Opening == "sleeve" ? 1 : 0;
                windows += place.Opening == "door_or_window" ? 1 : 0;
                inside += place.Passing.Through ? 0 : 1;
                inLinks += place.HostSource.Link == null ? 0 : 1;
                tally.Add(place.Kind, place.HostSource.Link == null ? null : place.HostSource.Doc.Title, place.Opening);

                // A missing opening in a beam or a bearing wall first, partitions last.
                result.Add((place.Opening == "none" ? 0 : 100) + HostKinds.Rank(place.Kind), place.Passing.Chain + ">" + place.Passing.Host + ":" + string.Join(",", place.Passing.Runs) + ":" + place.Opening, () => place.ToWire(run, problems), problems.Count > 0);
            }

            result.Summary["without_opening"] = none;
            result.Summary["with_sleeve"] = sleeves;
            result.Summary["with_hole"] = holes;
            result.Summary["through_doors_or_windows"] = windows;
            result.Summary["end_inside"] = inside;
            result.Summary["hosts_in_links"] = inLinks;
            result.Summary["by_host"] = tally.Rows().Select(r =>
            {
                var o = new WireObject { { "host", r.Kind }, { "crossings", r.Crossings } };
                foreach (var (opening, name) in new[] { ("none", "without_opening"), ("sleeve", "with_sleeve"), ("hole", "with_hole"), ("door_or_window", "through_doors_or_windows") })
                {
                    if (r.Openings.TryGetValue(opening, out var n))
                    {
                        o[name] = n;
                    }
                }

                if (r.Link.Length > 0)
                {
                    o["link"] = r.Link;
                }

                return o;
            }).ToList();
            return result;
        }

        /// <summary>
        /// Every place where a straight run of the scope goes through or into a host, or lies along inside it (<see cref="Place.Lying"/>). What could not
        /// be looked at is told to <paramref name="result"/>.
        /// </summary>
        /// <param name="others">Hosts to look at instead of those the caller named.</param>
        /// <param name="of">Elements whose runs are followed instead of those of the scope; what the caller named in 'against' does not count then.</param>
        /// <param name="clock">When it ends; null: with the check.</param>
        /// <param name="gaps">Gets the runs and the hosts for which it is not known what goes through where.</param>
        public static List<Place> Places(CheckRun run, CheckResult result, ICollection<ElementId>? others = null, IEnumerable<Element>? of = null, CheckClock? clock = null, PenetrationGaps? gaps = null)
        {
            clock ??= run.Clock;
            var (runs, bodies) = (new List<Element>(), new List<RunBody>());
            foreach (var e in (of ?? run.Elements).Where(e => MepReader.IsRun(e) || e is FabricationPart))
            {
                result.InScope++;
                if (MepReader.Body(e, out var why) is { } body)
                {
                    runs.Add(e);
                    bodies.Add(body);
                }
                else
                {
                    result.NotChecked(why, Ids.Of(e.Id));
                    gaps?.Runs.Add(e);
                }
            }

            var places = new List<Place>();
            if (result.InScope == 0)
            {
                return places;
            }

            run.NameMissingLinks(result);
            if (runs.Count == 0)
            {
                return places;
            }

            var boxes = bodies.Select(b => b.Box).ToList();
            var all = Box.Around(boxes.SelectMany(b => new[] { b.Min, b.Max }))!.Value;
            var categories = others ?? run.AgainstOr(UsualHosts());
            var own = run.Sources[0];
            var named = of == null ? run.AgainstElements(result) : new List<Element>();
            var hosts = named.Select(h => (Source: own, Host: h, Box: own.BoxOf(h)!.Value)).ToList();
            foreach (var source in categories.Count > 0 ? run.Sources : new List<ModelSource>())
            {
                hosts.AddRange(source.Near(categories, all).Where(h => !(h is Wall { IsStackedWall: true }) && !(source == own && named.Count > 0 && run.AgainstIds.Contains(Ids.Of(h.Id)))).Select(h => (source, h, source.BoxOf(h))).Where(h => h.Item3 != null).Select(h => (h.source, h.h, h.Item3!.Value)));
            }

            if (hosts.Count == 0)
            {
                result.InScope = 0; // "clean" would sound as if walls had been looked at
                result.Notes.Add("There is no " + (run.AgainstGiven && others == null ? "element of 'against'" : "wall, floor, roof or beam") + " near the runs, neither in the model nor in a loaded link.");
                return places;
            }

            var pairs = new Dictionary<int, List<int>>(); // host -> runs whose axis meets its box
            BoxPairs.Between(boxes, hosts.Select(h => h.Box).ToList(), 0, (r, h) =>
            {
                if (hosts[h].Box.Touches(bodies[r].From, bodies[r].To) && !(hosts[h].Source == own && hosts[h].Host.Id == runs[r].Id))
                {
                    if (!pairs.TryGetValue(h, out var list))
                    {
                        pairs[h] = list = new List<int>();
                    }

                    list.Add(r);
                }

                return true;
            });

            var crossings = new List<RunCrossing>();
            var hostOf = new Dictionary<string, (ModelSource Source, Element Host)>();
            var lying = new Dictionary<RunCrossing, LyingRun>();
            foreach (var pair in pairs.OrderBy(p => p.Key).ToList())
            {
                if (result.StopIfOver(clock))
                {
                    break;
                }

                pairs.Remove(pair.Key);
                var (source, host, _) = hosts[pair.Key];
                result.Try<RevitException>("reading a host in the way of a run, so no way through it was looked for", source.IdOf(host), () => Cross(source, host, pair.Value));
            }

            void Cross(ModelSource source, Element host, List<int> near)
            {
                var faces = HostSolids.Faces(source, host);
                if (faces.Count == 0)
                {
                    result.NotChecked(host is Wall ? "a curtain wall or a wall without a solid stands in the way of a run" : "a host without a solid stands in the way of a run", source.IdOf(host));
                    return;
                }

                var key = source.Key(host);
                hostOf[key] = (source, host);
                var shape = LyingRunList.ShapeOf(source, host);
                TriMesh? mesh = null;
                foreach (var r in near)
                {
                    var id = Ids.Of(runs[r].Id);
                    var ways = Penetrations.Find(bodies[r], faces, out var unclear, () => mesh ??= HostSolids.Mesh(source, host));
                    foreach (var c in ways)
                    {
                        var crossing = new RunCrossing(id, run.Graph.RunOf(id), key, bodies[r], c);
                        crossings.Add(crossing);
                        if (shape is { } known && LyingRuns.Find(bodies[r], c, faces, known.Thickness, known.Axis) is { } along)
                        {
                            lying[crossing] = along;
                        }
                    }

                    if (unclear)
                    {
                        result.NotChecked("goes into a host whose faces are neither flat nor round, so the way through could not be followed", id);
                        if (gaps != null && source == own)
                        {
                            gaps.Hosts[Ids.Of(host.Id)] = "run " + id + " goes into it, and one of its faces is neither flat nor round, so the way through could not be followed";
                        }
                    }
                }
            }

            result.Checked = runs.Count - pairs.Values.SelectMany(r => r).Distinct().Count(); // what is left has a host that was not looked at
            // By the id of the run: Revit gives connectors, and with them the pieces of a run, in another order every time.
            crossings = crossings.OrderBy(c => c.Runs[0]).ThenBy(c => c.Host, StringComparer.Ordinal).ThenBy(c => c.Crossing.From).ToList();
            var lengths = new Dictionary<long, RunBody>();
            for (var r = 0; r < runs.Count; r++)
            {
                lengths[Ids.Of(runs[r].Id)] = bodies[r];
            }

            places.AddRange(Penetrations.Joined(crossings).Select(c => new Place(c, hostOf[c.Host].Source, hostOf[c.Host].Host)
            {
                Lying = lying.TryGetValue(c, out var along) ? along : null,
                LengthInside = c.Runs.Sum(id => LyingRuns.LengthInside(lengths[id], c.Crossing)),
            }));
            FindSleeves(run, places.Where(p => p.Lying == null).ToList(), result, clock);
            return places;
        }

        /// <summary>What a run goes through when nobody names other hosts: walls, floors, roofs and beams.</summary>
        public static List<ElementId> UsualHosts() => CheckVocabulary.HostCategories.Select(c => new ElementId((BuiltInCategory)Enum.Parse(typeof(BuiltInCategory), c))).ToList();

        private static void FindSleeves(CheckRun run, List<Place> places, CheckResult result, CheckClock clock)
        {
            if (places.Count == 0)
            {
                return;
            }

            var ways = places.Select(p => Box.Around(new[] { p.Passing.Crossing.Enter, p.Passing.Crossing.Exit })!.Value).ToList();
            var all = Box.Around(ways.SelectMany(w => new[] { w.Min, w.Max }))!.Value;
            var named = false;
            foreach (var source in run.Sources)
            {
                var bodies = new List<(Element Body, Box Box)>();
                var openings = new Dictionary<int, Box?>(); // the bodies of doors and windows: their boxes also hold invisible lines
                foreach (var e in source.Near(null, all))
                {
                    result.Try<RevitException>("reading a family near a run, so it is not known whether it is a sleeve", source.IdOf(e), () =>
                    {
                        var category = e.Category == null ? 0 : Ids.Of(e.Category.Id);
                        var wanted = run.Sleeves.Count == 0 ? !NoSleeves.Contains(category) : IsNamed(e, run.Sleeves) || DoorsAndWindows.Contains(category);
                        named |= wanted && !DoorsAndWindows.Contains(category);
                        if (wanted && source.BoxOf(e) is { } box)
                        {
                            bodies.Add((e, box));
                        }
                    });
                }

                var meshes = new Dictionary<int, TriMesh>();
                BoxPairs.Between(ways, bodies.Select(b => b.Box).ToList(), Penetrations.Touch, (w, b) =>
                {
                    result.Try<RevitException>("comparing a family with a run, so it is not known whether it is its sleeve", source.IdOf(bodies[b].Body), () => Look(places[w], b));
                    return !result.StopIfOver(clock);
                });

                void Look(Place place, int b)
                {
                    var body = bodies[b].Body;
                    if (source == place.HostSource && body.Id == place.Host.Id)
                    {
                        return; // a host that is a family stands around the run too
                    }

                    if (body.Category is { } kind && DoorsAndWindows.Contains(Ids.Of(kind.Id)))
                    {
                        if (source == place.HostSource && bodies[b].Box.Contains(place.Passing.Crossing.Middle) && place.Hole != null)
                        {
                            if (!openings.TryGetValue(b, out var opening))
                            {
                                openings[b] = opening = source.BodyOf(body);
                            }

                            place.DoorOrWindow = opening is { } around && around.Contains(place.Passing.Crossing.Middle) ? body : place.DoorOrWindow;
                        }

                        return;
                    }

                    if (source.Link == null && run.Sleeves.Count == 0 && place.Passing.Runs.Any(r => run.Graph.AreNeighbours(r, Ids.Of(body.Id))))
                    {
                        return; // a coupling or a valve of the run itself
                    }

                    if (!meshes.TryGetValue(b, out var mesh))
                    {
                        meshes[b] = mesh = HostSolids.Mesh(source, body);
                    }

                    if (mesh.IsPartial && bodies[b].Box.Contains(place.Passing.Crossing.Middle))
                    {
                        place.Unread = source.IdOf(body);
                    }

                    if (Penetrations.Fit(place.Passing.Body, place.Passing.Crossing, mesh, named: run.Sleeves.Count > 0) is { } fit && Penetrations.IsBetter(fit, place.Sleeve))
                    {
                        (place.Sleeve, place.SleeveBody, place.SleeveSource) = (fit, body, source);
                    }
                }
            }

            if (run.Sleeves.Count > 0 && !named)
            {
                result.Notes.Add("No family instance near the runs belongs to '" + string.Join("', '", run.Sleeves) + "' (family or category): leave 'sleeves' out to accept whatever stands around the run.");
            }
        }

        /// <summary>By its category it may be a sleeve.</summary>
        internal static bool MayBeSleeve(Element e) => e.Category == null || !NoSleeves.Contains(Ids.Of(e.Category.Id));

        /// <summary>The family, type or category of the element has one of the names.</summary>
        internal static bool IsNamed(Element e, List<string> names)
        {
            var type = (e as FamilyInstance)?.Symbol;
            var category = e.Category == null ? null : Ids.BuiltInCategoryName(e.Category.Id);
            bool Same(string? a, string b) => string.Equals(a, b, StringComparison.OrdinalIgnoreCase);
            return names.Any(n => Same(category, n) || Same(e.Category?.Name, n) || (type != null && Find.TypeName(type).IndexOf(n, StringComparison.OrdinalIgnoreCase) >= 0));
        }

        /// <summary>One run going through one host.</summary>
        internal sealed class Place
        {
            public Place(RunCrossing passing, ModelSource hostSource, Element host)
            {
                Passing = passing;
                HostSource = hostSource;
                Host = host;
                Hole = Penetrations.HoleAround(passing.Body, passing.Crossing);
            }

            public RunCrossing Passing { get; }

            public ModelSource HostSource { get; }

            public Element Host { get; }

            /// <summary>One of <see cref="HostKinds"/>.</summary>
            public string Kind => HostKinds.Of(Host.Category == null ? null : Ids.BuiltInCategoryName(Host.Category.Id),
                Host is Wall wall ? wall.StructuralUsage != StructuralWallUsage.NonBearing : Host.get_Parameter(BuiltInParameter.FLOOR_PARAM_IS_STRUCTURAL)?.AsInteger() == 1);

            /// <summary>Set for a run that lies along inside the host: it needs no opening there.</summary>
            public LyingRun? Lying { get; set; }

            /// <summary>How much of the run is inside the host.</summary>
            public double LengthInside { get; set; }

            /// <summary>The free opening in the host itself; null when the run goes through the material.</summary>
            public Surround? Hole { get; }

            public Element? DoorOrWindow { get; set; }

            public SleeveFit? Sleeve { get; set; }

            public Element? SleeveBody { get; set; }

            public ModelSource? SleeveSource { get; set; }

            /// <summary>A family at this place whose solid Revit cannot give.</summary>
            public object? Unread { get; set; }

            public string Opening => Sleeve != null ? "sleeve" : DoorOrWindow != null ? "door_or_window" : Hole != null ? "hole" : "none";

            /// <summary>The free distance around the run: in the sleeve, else in the hole.</summary>
            public double? Clearance => Sleeve != null ? Sleeve.Clearance : Hole?.Clearance(Passing.Body);

            public List<string> Problems(CheckRun run)
            {
                var problems = new List<string>();
                if (Opening == "none")
                {
                    problems.Add("no opening and no sleeve" + (Unread == null ? string.Empty : ", unless it is " + Unread + ": Revit cannot read the solid of that"));
                }
                else if (Opening == "door_or_window")
                {
                    problems.Add("goes through a door or a window");
                }

                if (Sleeve is { Encloses: false })
                {
                    problems.Add("the sleeve lies on the axis of the run but does not stand around it");
                }

                if (Clearance is { } free && Penetrations.FitProblem(free, run.Clearance, Sleeve != null ? "sleeve" : "hole", run.Unit) is { } misfit)
                {
                    problems.Add(misfit);
                }

                if (Sleeve != null && Sleeve.Missing > ShortSleeve)
                {
                    problems.Add("the sleeve is " + run.Unit.Text(Sleeve.Missing) + " shorter than the way through the host");
                }

                if (!Passing.Through)
                {
                    problems.Add("the run ends inside the host");
                }

                return problems;
            }

            public WireObject ToWire(CheckRun run, List<string> problems)
            {
                var (body, crossing, unit) = (Passing.Body, Passing.Crossing, run.Unit);
                var first = run.Describe(run.Doc.GetElement(Ids.Make(Passing.Runs[0])));
                if (Passing.Runs.Count > 1)
                {
                    first["other_ids"] = Passing.Runs.Skip(1).ToList();
                }

                first["outside"] = unit.Size(body.Round, body.Width, body.Height);
                if (body.Insulation > 0)
                {
                    first["insulation"] = unit.Length(body.Insulation);
                }

                var o = new WireObject
                {
                    { "run", first },
                    { "host", MepCheck.With(run.Describe(Host, HostSource), ("is", Kind)) },
                    { "at", unit.Point(crossing.Middle) },
                    { "thickness", unit.Length(crossing.Thickness) },
                    { "angle_from_square", Math.Round(crossing.Angle, 1) },
                    { "opening", Opening },
                };
                if (Clearance is { } free)
                {
                    o["clearance"] = unit.Length(free);
                }

                if (Sleeve != null)
                {
                    var sleeve = run.Describe(SleeveBody!, SleeveSource);
                    if (Sleeve.Encloses)
                    {
                        sleeve["opening"] = unit.Size(Sleeve.Round, Sleeve.Width, Sleeve.Height);
                    }

                    o["sleeve"] = sleeve;
                }
                else if (DoorOrWindow != null)
                {
                    o["door_or_window"] = run.Describe(DoorOrWindow, HostSource);
                }

                if (Hole is { Encloses: true })
                {
                    o["hole"] = unit.Size(Hole.Round, Hole.Width, Hole.Height);
                }

                if (problems.Count > 0)
                {
                    o["problems"] = problems;
                }

                return o;
            }
        }
    }

    /// <summary>What <see cref="PenetrationCheck.Places"/> could not follow, for a caller that asks host by host.</summary>
    internal sealed class PenetrationGaps
    {
        /// <summary>The runs without a straight body.</summary>
        public List<Element> Runs { get; } = new List<Element>();

        /// <summary>Hosts of the model itself, with the reason.</summary>
        public Dictionary<long, string> Hosts { get; } = new Dictionary<long, string>();
    }
}
