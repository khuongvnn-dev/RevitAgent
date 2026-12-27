namespace RevitAgent.Bridge.Tools
{
    using System;
    using System.Collections.Generic;
    using System.Linq;
    using Autodesk.Revit.DB;
    using RevitAgent.Bridge.Tools.Checks;
    using RevitAgent.Contracts.Bridge.AlongRuns;
    using RevitAgent.Contracts.Bridge.Checks;
    using RevitAgent.Contracts.Bridge.Wire;
    using RevitAgent.Contracts.Protocol;
    using RevitException = Autodesk.Revit.Exceptions.ApplicationException;

    /// <summary>
    /// The kind hanger of model_create_elements: hangers along the runs of the scope by the spacing rule of the caller, each up to the slab or
    /// beam above it. <see cref="HangerLine"/> gives the places, this class looks what is above, places the family and measures it. Without
    /// a family it draws stand-ins of simple shapes that say so in their name. The body of each new hanger is compared with what is around it.
    /// </summary>
    internal static class CreateHangerKind
    {
        public static readonly Dictionary<string, Func<CreateItem, IEnumerable<Element>>> Handlers = new Dictionary<string, Func<CreateItem, IEnumerable<Element>>>
        {
            { "hanger", MakeHangers },
        };

        private const double Millimeter = 1 / 304.8;
        private const double Enough = 0.01 * Millimeter;
        private const int MaxHangers = 1500;
        private const string StandInName = HangerNames.StandIn;
        private const double StandInDeep = 40 * Millimeter;
        private const double StandInThick = 5 * Millimeter; // of the bar, and the radius of its rods
        private const double NearHost = 50 * Millimeter; // the top of a hanger is at the structure
        private const double Around = 2; // feet around the runs in which a hanger can reach something

        private static IEnumerable<Element> MakeHangers(CreateItem item)
        {
            var doc = item.Doc;
            var problems = new List<string>();
            var rule = HangerRule.Read(item.ReqKey("rule"), (item.Unit ?? throw LengthUnit.Missing("'rule'")).ToFeet(1), problems) ?? throw ToolArgs.Invalid(string.Join("; ", problems) + ".");
            var placer = PlacerOf(item);
            if (rule.Replace && placer == null)
            {
                throw ToolArgs.Invalid("rule.replace puts a hanger family in the place of other hangers. With type '" + HangerRule.StandIn + "' it would take real hangers away: leave it out.");
            }

            var scope = new RunScope(item);
            foreach (var (key, value) in rule.Chosen)
            {
                item.Notes.Add("rule." + key + " not given: used " + scope.Unit.Text(value) + ".");
            }

            Fit? fit = null;
            Fit FitFor(HangerRun run) => fit ??= FitOf(item, scope, rule, placer!, run);
            var lines = LinesOf(scope, rule, run => placer == null || !FitFor(run).Shape.HasRing, out var hosts, out var ground);
            var hangers = new List<Hanger>();
            foreach (var line in lines.Where(l => l.Why == null))
            {
                hangers.AddRange(line.Hangers);
            }

            if (hangers.Count > MaxHangers)
            {
                throw ToolArgs.Invalid(hangers.Count + " hangers are too many for one call (" + MaxHangers + "): take one 'level' or one size, or ids in 'element'.");
            }

            var there = FindThere(item, scope, rule, placer, fit?.HasTypeSizes == true, hosts, lines);
            FindStructure(item, scope, rule, hosts, lines);
            var open = hangers.Where(h => h.Why == null).ToList();
            var made = new List<Element>();
            if (open.Count > 0 || there.Count > 0)
            {
                var old = TakeAway(item, lines);
                var obstacles = new HangerObstacles(scope, lines.Where(l => l.Hangers.Count > 0).SelectMany(l => l.Lines).Select(l => Box.Around(new[] { l.From, l.Point(l.Length), l.From + new P3(0, 0, rule.Reach) })!.Value.Grown(Around)).ToList());
                foreach (var other in there.Where(t => !old.Contains(t.Id)))
                {
                    if (item.Doc.GetElement(Ids.Make(other.Id)) is { } e && HangerObstacles.BodyOf(e, other.Shape.Middle, other.Shape.Along) is { } body)
                    {
                        other.Body = body;
                        obstacles.Add(e, body, other.Shape.Middle, other.Run);
                    }
                }

                if (open.Count > 0)
                {
                    var aside = new Aside(scope, rule, hosts, obstacles, lines);
                    made = placer == null ? StandIns(item, scope, open, aside) : Families(item, scope, FitFor(open[0].Run), placer, open, aside);
                }

                NeedAllReplaced(item, rule, lines, scope.Unit);
                FindHits(item, scope, hosts, lines, obstacles);
                NoteNothingBelow(item, ground, lines);
            }

            Report(item, scope, lines, placer == null);
            return made;
        }

        /// <summary>For the answer of the call: a hanger that reaches into something is not as asked, wherever it stands.</summary>
        internal static void Compare(ReadBack.Case c)
        {
            foreach (var e in c.Elements.Where(e => e != null))
            {
                var hits = c.Place.Hits.Where(h => h.Hanger == e.Id).ToList();
                if (c.Place.NotCompared.Contains(e.Id))
                {
                    c.Check(e).Skip("clear of walls, structure, runs and other hangers", "it has no solid");
                }
                else if (hits.Count == 0)
                {
                    c.Check(e).Value("clear of walls, structure, runs and other hangers", true, null, null);
                }

                foreach (var (_, with, into, because) in hits)
                {
                    c.Check(e).Value("clear of " + with, false, "clear", into + " inside it");
                    c.Check(e).Because(because);
                }
            }
        }

        /// <summary>Null for stand-ins.</summary>
        private static FamilyPlacer? PlacerOf(CreateItem item)
        {
            if (string.Equals(WireValues.AsString(item.ReqKey("type"))?.Trim().Replace(' ', '-').Replace('_', '-'), HangerRule.StandIn, StringComparison.OrdinalIgnoreCase))
            {
                return null;
            }

            try
            {
                return new FamilyPlacer(item, "hanger");
            }
            catch (BridgeToolException ex) when (ex.Code == GatewayErrorCodes.NotFound)
            {
                throw new BridgeToolException(ex.Code, ex.Message + " No hanger family is loaded? Look for one with family_search (words: hanger, clevis, trapeze, support) and load it; if there is none, type \""
                    + HangerRule.StandIn + "\" draws bars and rods of simple shapes (kind solid) at the same places, named '" + StandInName + "'.", ex.Details);
            }
        }

        // ---- where ----

        /// <param name="onBar">Whether the run lies on a bar between two rods, instead of in a ring under one.</param>
        private static List<Line> LinesOf(RunScope scope, HangerRule rule, Func<HangerRun, bool> onBar, out HostsAbove hosts, out HangerGround ground)
        {
            var (runs, elements) = (new List<HangerRun>(), new Dictionary<long, MEPCurve>());
            foreach (var curve in scope.Check.Elements.OfType<MEPCurve>().Where(MepReader.IsRun))
            {
                if (MepReader.Body(curve, out _) is { } body)
                {
                    var id = Ids.Of(curve.Id);
                    var round = curve.get_Parameter(BuiltInParameter.RBS_PIPE_DIAMETER_PARAM)?.AsDouble() ?? curve.get_Parameter(BuiltInParameter.RBS_CONDUIT_DIAMETER_PARAM)?.AsDouble() ?? body.Width - (2 * body.Insulation);
                    runs.Add(new HangerRun(id, scope.Check.Graph.RunOf(id), body, body.Round ? round : Math.Max(body.Width, body.Height) - (2 * body.Insulation)));
                    elements[id] = curve;
                }
            }

            hosts = new HostsAbove(scope, runs.Select(r => r.Body), rule.Reach);
            ground = new HangerGround(scope, runs.Select(r => r.Body));
            var inside = scope.Places(andUsual: true).SelectMany(p => p.Passing.Runs.Select(r => (Run: r, p.Passing.Crossing))).ToLookup(p => p.Run, p => p.Crossing);
            var lines = new List<Line>();
            foreach (var geometry in HangerLine.Of(runs, scope.Check.Graph.AreNeighbours))
            {
                var line = new Line(geometry);
                lines.Add(line);
                if (geometry.IsRiser)
                {
                    line.Why = "it rises: hangers carry level runs, a riser stands on supports";
                    continue;
                }

                if (!(rule.SpacingFor(geometry.Pieces[0].Size) is { } spacing))
                {
                    line.Why = "its size " + scope.Unit.Text(geometry.Pieces[0].Size) + " is beyond the last row of rule.spacing (" + scope.Unit.Text(rule.LargestSize) + ")";
                    continue;
                }

                foreach (var piece in geometry.Pieces)
                {
                    foreach (var c in inside[piece.Id])
                    {
                        var (enter, exit) = (geometry.At(c.Enter), geometry.At(c.Exit));
                        geometry.Block(Math.Min(enter, exit) - Overhead.Beside, Math.Max(enter, exit) + Overhead.Beside);
                    }

                    foreach (var tap in Taps(elements[piece.Id]))
                    {
                        var at = geometry.At(tap.At);
                        geometry.Block(at - tap.Half - rule.FromFitting, at + tap.Half + rule.FromFitting);
                    }
                }

                scope.StopWhenLate();
                line.Overhead = hosts.Over(geometry, onBar(geometry.Pieces[0]) ? geometry.Pieces.Max(p => HangerShape.RodsFor(p.Body)) : 0);
                line.Overhead.Blocked.ForEach(b => geometry.Block(b.From, b.To));
                line.LeftOut.AddRange(ground.Along(geometry).Concat(hosts.InFloors(line.Overhead)).OrderBy(o => o.From));
                line.LeftOut.ForEach(o => geometry.LeaveOut(o.From, o.To));
                if (line.LeftOut.Count > 0 && geometry.Hanging.All(h => h.To - h.From < 2 * rule.FromFitting))
                {
                    line.Why = "needs none, it lies " + string.Join("; ", line.LeftOut.Select(o => o.Why).Distinct());
                    continue;
                }

                line.Row = geometry.Row(spacing, rule.FromEnd, rule.FromFitting);
                line.InTheWay = line.Row.Why == null ? null : hosts.Text(line.Overhead.Behind(line.Row.Places));
                line.Spacing = spacing;
                line.Hangers.AddRange(line.Row.Places.Select(p => new Hanger(geometry.PieceAt(p), geometry.Point(p))));
            }

            HangChains(scope, rule, lines);
            return lines;
        }

        /// <summary>
        /// Lines that are too short for a hanger by the rule: right for one piece between two fittings, but a chain of them that is longer than
        /// the spacing gets one hanger, and one row of its own.
        /// </summary>
        private static void HangChains(RunScope scope, HangerRule rule, List<Line> lines)
        {
            var bare = lines.Where(l => l.Why == null && l.Row!.Places.Count == 0 && l.LeftOut.Count == 0).ToDictionary(l => l.Geometry);
            foreach (var chain in HangerChain.Of(bare.Keys, scope.Check.Graph.AreJoined))
            {
                var members = chain.Lines.Select(l => bare[l]).ToList();
                var spacing = members.Min(m => m.Spacing);
                if (!chain.NeedsHanger(spacing, rule.FromEnd))
                {
                    members.ForEach(m => m.Between = chain);
                    continue;
                }

                var row = new Line(chain.Holder ?? chain.Lines[0]) { Chain = chain, Spacing = spacing, Row = members[0].Row, NeedsMore = chain.NeedsMore(spacing, rule.FromEnd) };
                (row.Overhead, row.InTheWay) = (bare[row.Geometry].Overhead, members.Select(m => m.InTheWay).FirstOrDefault(w => w != null));
                if (chain.Holder is { } holder)
                {
                    var hanger = new Hanger(holder.PieceAt(chain.At), holder.Point(chain.At));
                    hanger.Notes.Add("closer to a fitting than rule.from_fitting: the pieces here are short, and without it " + scope.Unit.Text(chain.Length) + " would hang nowhere");
                    row.Hangers.Add(hanger);
                }

                lines.RemoveAll(members.Contains);
                lines.Add(row);
            }
        }

        /// <summary>The branches that go off the side of a run, without a fitting that cuts it.</summary>
        private static IEnumerable<(P3 At, double Half)> Taps(MEPCurve run)
        {
            foreach (var c in run.ConnectorManager.Connectors.Cast<Connector>().Where(c => c.ConnectorType == ConnectorType.Curve))
            {
                double half;
                try
                {
                    half = c.Shape == ConnectorProfileType.Round ? c.Radius : Math.Max(c.Width, c.Height) / 2;
                }
                catch (RevitException)
                {
                    half = 0; // a tap without a size of its own
                }

                yield return (ModelSource.Of(c.Origin), half);
            }
        }

        /// <summary>
        /// Hangers that stand along these lines already: stand-ins of the tool, instances of this family, families that are hangers by their name, and
        /// whatever holds a run and reaches the structure above it. One at a place keeps the new one away, so that the same item sent again, also
        /// after a call that was given up but went through, hangs nothing twice. One of another type is named, or is to be replaced when the
        /// rule says so and it is a hanger for certain.
        /// </summary>
        /// <param name="anySize">The sizes are types of the family, so every type of it is the one asked for.</param>
        private static List<There> FindThere(CreateItem item, RunScope scope, HangerRule rule, FamilyPlacer? placer, bool anySize, HostsAbove hosts, List<Line> lines)
        {
            var hanging = lines.Where(l => l.Why == null && l.Between == null && l.Hangers.Count > 0).ToList();
            if (hanging.Count == 0)
            {
                return new List<There>();
            }

            var around = Box.Around(hanging.SelectMany(l => new[] { l.Geometry.From, l.Geometry.Point(l.Geometry.Length) }))!.Value.Grown(1);
            var own = scope.Check.Sources[0];
            bool IsHanger(Element e) => HangerStandIn.Is(e) || placer?.IsSame(e) == true || (e is FamilyInstance f && HangerNames.IsHanger(f.Symbol.FamilyName, f.Symbol.Name));
            var grid = new BoxGrid(hanging.Select(l => Box.Around(new[] { l.Geometry.From, l.Geometry.Point(l.Geometry.Length) })!.Value.Grown(Around)));
            List<Line> Beside(Element e)
            {
                scope.StopWhenLate();
                return own.BoxOf(e) is { } box ? grid.Near(box).Select(i => hanging[i]).ToList() : new List<Line>();
            }

            bool IsSleeve(FamilyInstance f) => HangerNames.IsSleeve(f.Symbol.FamilyName, f.Symbol.Name, f.Category?.Name);
            bool MayHold(FamilyInstance f) => !MepReader.IsMep(f) && own.BoxOf(f) is { } box && !IsSleeve(f) && Beside(f).Any(l => box.Touches(l.Geometry.From, l.Geometry.Point(l.Geometry.Length)));

            // The name says both hanger and sleeve, and no rod goes up: in a wall, floor or beam it is a sleeve, and elsewhere it is not certain.
            bool MaySleeve(Element e, HangerShape shape) => shape.IsTube && e is FamilyInstance f && placer?.IsSame(f) != true && IsSleeve(f);
            bool IsInHost(Element e, HangerShape shape) => Beside(e).Any(l => shape.PlaceOn(l.Geometry) is { } at && !l.Geometry.CanStand(at, 0));

            // Without a name that says hanger, what goes around the run in a wall, floor or beam is its sleeve: no hanger stands there.
            bool ReachesUp(Element e, HangerShape shape) => !shape.IsTube && Beside(e).Any(l => shape.PlaceOn(l.Geometry) is { } at && (!shape.HasRing || l.Geometry.CanStand(at, 0)) && hosts.Underside(l.Geometry.Point(at), out _) is { } above && Math.Abs(above.Z - shape.Top) <= NearHost);
            var there = own.Near(HangerStandIn.Categories, around).Where(HangerStandIn.Is).Concat(own.Near(null, around).OfType<FamilyInstance>().Where(f => f.SuperComponent == null && (IsHanger(f) || MayHold(f)))).Where(e => Beside(e).Count > 0)
                .Select(e => (Element: e, Shape: FamilyPlacer.MeasureHanger(e))).Where(t => t.Shape != null && (IsHanger(t.Element) ? !(MaySleeve(t.Element, t.Shape) && IsInHost(t.Element, t.Shape)) : ReachesUp(t.Element, t.Shape)))
                .Select(t => new There(
                    Ids.Of(t.Element.Id), t.Element is FamilyInstance f ? Find.TypeName(f.Symbol) : StandInName, t.Element is DirectShape,
                    placer == null ? t.Element is DirectShape : anySize ? placer.IsSame(t.Element) : placer.IsSameType(t.Element), IsHanger(t.Element) && !MaySleeve(t.Element, t.Shape!), t.Shape!))
                .OrderByDescending(t => t.IsOwn).ToList();
            var (others, beside) = (new List<There>(), new HashSet<There>());
            var hung = new HashSet<long>(hanging.SelectMany(l => l.Carried));
            foreach (var line in there.Count == 0 ? new List<Line>() : hanging)
            {
                scope.StopWhenLate();
                var here = there.Select(t => (There: t, At: t.Shape.PlaceOn(line.Geometry))).ToList();
                foreach (var (other, on) in here.Where(t => t.At != null))
                {
                    other.Run ??= line.Geometry.PieceAt(on!.Value);
                    if (other.IsOwn || !line.Geometry.Hanging.Any(h => on >= h.From && on <= h.To))
                    {
                        continue;
                    }

                    beside.Add(other);
                    if (rule.Replace && Stays(other) == null)
                    {
                        line.Old[other.Id] = on!.Value;
                    }
                }

                foreach (var hanger in line.Hangers)
                {
                    var at = line.Geometry.At(hanger.At);
                    hanger.There = here.Where(t => !line.Old.ContainsKey(t.There.Id) && (HangerShape.IsAt(t.At, at) || t.There.Shape.StandsAt(hanger.Run.Body, hanger.At))).Select(t => t.There).FirstOrDefault();
                }

                // Those that an earlier call moved out of the way of something stand for the place they come from. A bracket that only looks like a
                // hanger counts where it stands, not farther away.
                var places = line.Hangers.Select(h => line.Geometry.At(h.At)).ToList();
                var free = here.Where(t => t.At != null && (t.There.IsOwn || t.There.IsCertain) && !line.Old.ContainsKey(t.There.Id) && line.Hangers.All(h => h.There != t.There)).ToList();
                foreach (var pair in HangerMove.Stood(line.Geometry, places, Enumerable.Range(0, places.Count).Where(i => line.Hangers[i].There != null).ToList(), free.Select(f => f.At!.Value).ToList(), line.Spacing))
                {
                    var (hanger, at) = (line.Hangers[pair.Key], free[pair.Value].At!.Value);
                    (hanger.There, hanger.Run, hanger.At) = (free[pair.Value].There, line.Geometry.PieceAt(at), line.Geometry.Point(at));
                }

                foreach (var hanger in line.Hangers.Where(h => h.There != null))
                {
                    var found = hanger.There!;
                    var misfit = found.Shape.Misfit(hanger.Run.Body, scope.Unit);
                    hanger.Why = !found.IsOwn && rule.Replace ? HangerShape.TakenByOther(found.Id, found.Type, false, (Stays(found) ?? "it does not hold the run as a hanger does") + ", so it stays")
                        : found.IsOwn || found.IsStandIn ? HangerShape.Taken(found.Id, found.IsStandIn, placer != null, misfit)
                        : HangerShape.TakenByOther(found.Id, found.Type, placer != null && found.IsCertain, misfit);
                    (hanger.HasOne, hanger.OneFits, hanger.OwnIsWrong) = (true, found.IsOwn && misfit == null, found.IsOwn && misfit != null);
                    if (!found.IsOwn)
                    {
                        others.Add(found);
                    }
                }
            }

            // A hanger that goes may carry a run of the item on a second tier too: that run needs a new one there as well.
            foreach (var other in there.Where(t => hanging.Any(l => l.Old.ContainsKey(t.Id))))
            {
                if (HangerObstacles.BodyOf(item.Doc.GetElement(Ids.Make(other.Id)), other.Shape.Middle, other.Shape.Along) is not { } body)
                {
                    continue;
                }

                foreach (var line in hanging.Where(l => !l.Old.ContainsKey(other.Id)))
                {
                    var at = line.Geometry.At(other.Shape.Middle);
                    if (line.Geometry.Hanging.Any(h => at >= h.From && at <= h.To) && body.Spans(other.Shape.Middle, line.Geometry.PieceAt(at).Body))
                    {
                        line.Old[other.Id] = at;
                    }
                }
            }

            if (HangerNames.LeftOutFor(others.Select(o => (o.Type, o.Id)), placer != null && !rule.Replace && others.All(o => o.IsCertain)) is { } note)
            {
                item.Notes.Add(note);
            }

            beside.ExceptWith(others);
            beside.RemoveWhere(b => hanging.Any(l => l.Old.ContainsKey(b.Id)));
            if (beside.Count > 0)
            {
                item.Notes.Add(beside.Count + " more hanger(s) of another type stand on these runs beside the places of this rule: " + HangerNames.Ids(beside.Select(b => b.Id)) + ".");
            }

            var kept = rule.Replace ? beside.Concat(others).Distinct().Select(k => (k.Id, Why: Stays(k))).Where(k => k.Why != null).OrderBy(k => k.Id).ToList() : new List<(long Id, string? Why)>();
            if (kept.Count > 0)
            {
                item.Notes.Add("rule.replace: " + kept.Count + " hanger(s) of another type stay: " + string.Join("; ", kept.GroupBy(k => k.Why).Take(5).Select(g => HangerNames.Ids(g.Select(k => k.Id)) + ", " + g.Key)) + ".");
            }

            return there;

            // Why a hanger of another type is not to be deleted; null when it may go. A person pins or groups what must stay, and a run that gets
            // no new hanger here would hang nowhere.
            string? Stays(There other)
            {
                if (!other.IsLookedAt)
                {
                    var e = item.Doc.GetElement(Ids.Make(other.Id));
                    var also = !other.IsCertain || e.Pinned || e.GroupId != ElementId.InvalidElementId ? null : HangerObstacles.AlsoOn(scope, e, other.Shape, hung);
                    (other.IsLookedAt, other.Stays) = (true, !other.IsCertain ? "its name does not say that it is a hanger" : e.Pinned ? "it is pinned" : e.GroupId != ElementId.InvalidElementId ? "it is part of a group"
                        : also == null ? "what lies on it cannot be read" : also.Count > 0 ? HangerNames.AlsoHolds(also) : null);
                }

                return other.Stays;
            }
        }

        /// <summary>
        /// Deletes the hangers that this item replaces, also where one of the type asked for stands beside them already. When a new one cannot be
        /// made in the end, the whole call is rolled back.
        /// </summary>
        private static HashSet<long> TakeAway(CreateItem item, List<Line> lines)
        {
            var old = new HashSet<long>(lines.SelectMany(l => l.Old.Keys));
            if (old.Count == 0)
            {
                return old;
            }

            var deleted = item.Doc.Delete(old.Select(Ids.Make).ToList());
            item.Notes.Add("rule.replace: deleted " + old.Count + " hanger(s) of another type, " + HangerNames.Ids(old)
                + (deleted.Count > old.Count ? ", and with them " + (deleted.Count - old.Count) + " element(s) that depend on them, such as parts, tags and dimensions" : string.Empty) + ".");
            item.Doc.Regenerate();
            return old;
        }

        /// <summary>No hanger goes without a new one near its place. A place that was bare before may stay so.</summary>
        private static void NeedAllReplaced(CreateItem item, HangerRule rule, List<Line> lines, CheckUnit unit)
        {
            var (lost, bare) = (new List<string>(), 0);
            foreach (var line in lines.Where(l => l.Old.Count > 0))
            {
                double At(Hanger h) => line.Geometry.At(h.At);
                var none = line.Hangers.Where(h => h.Why != null && (!h.HasOne || h.OwnIsWrong)).ToList();
                var old = line.Old.OrderBy(o => o.Value).ToList();
                bare += none.Count;
                lost.AddRange(HangerMove.Lost(old.Select(o => o.Value).ToList(), line.Hangers.Except(none).Select(At).ToList(), line.Spacing, rule.FromEnd).Select(i =>
                    "hanger " + old[i].Key + " on run " + line.Geometry.PieceAt(old[i].Value).Id + " at [" + string.Join(", ", unit.Point(line.Geometry.Point(old[i].Value)).Select(WireValues.AsString)) + "]: "
                    + (none.OrderBy(h => Math.Abs(At(h) - old[i].Value)).FirstOrDefault()?.Why ?? "the rule has no place near it")));
            }

            if (lost.Count > 0)
            {
                throw new BridgeToolException(GatewayErrorCodes.Conflict, "rule.replace: " + lost.Count + " hanger(s) of another type would go without a new one near their place, so none was taken away: "
                    + string.Join("; ", lost.Take(5)) + (lost.Count > 5 ? " (+" + (lost.Count - 5) + " more)" : string.Empty) + ". Leave these runs out ('element' takes ids), or send the item without rule.replace.");
            }

            if (bare > 0)
            {
                item.Notes.Add("rule.replace: " + bare + " place(s) on these runs get no hanger, 'why_not' in 'rows' says why. No hanger was taken away there without a new one near its place.");
            }
        }

        /// <summary>The underside of the slab or beam above every hanger, in the model or in a link, with a free way up to it.</summary>
        private static void FindStructure(CreateItem item, RunScope scope, HangerRule rule, HostsAbove hosts, List<Line> lines)
        {
            if (!scope.Check.AgainstGiven && lines.Any(l => l.Hangers.Any(h => h.Why == null)))
            {
                item.Notes.Add("hosts not given: hung from floors, beams and roofs, also in links.");
            }

            foreach (var line in lines)
            {
                foreach (var hanger in line.Hangers.Where(h => h.Why == null))
                {
                    scope.StopWhenLate();
                    if (hosts.Underside(hanger.At, out var inside) is { } found)
                    {
                        (hanger.Underside, hanger.Host, hanger.HostSource) = found;
                        hanger.Why = hosts.Text(line.Overhead!.Obstacle(line.Geometry.At(hanger.At)));
                    }
                    else
                    {
                        hanger.Why = inside ? "the run is inside a slab or beam here" : "no slab or beam within " + scope.Unit.Text(rule.Reach) + " above (rule.reach, hosts)";
                    }
                }
            }
        }

        // ---- making them ----

        /// <summary>What a probe of the family tells: how it holds a run, and the parameters for its sizes.</summary>
        private static Fit FitOf(CreateItem item, RunScope scope, HangerRule rule, FamilyPlacer placer, HangerRun run)
        {
            var names = rule.Names.Values.ToList();
            var (at, level) = (CreateSleeveKind.ToXyz(run.Body.From), scope.LevelOf(run.Id));
            var (body, tries) = placer.Probe(at, level, names, true, hanger: true);
            var turnedOver = placer.OnPlane && HangerShape.Of(body)!.IsUpsideDown;
            if (turnedOver)
            {
                (body, tries) = placer.Probe(at, level, names, true, hanger: true, turnedOver: true);
            }

            var problems = new List<string>();
            var shape = HangerShape.Of(body)!;
            var (rod, diameter, width) = HangerShape.Find(body, tries, rule.Names, problems);
            if (problems.Count > 0)
            {
                throw ToolArgs.Invalid("'" + placer.TypeName + "': " + string.Join("; ", problems) + ".");
            }

            return new Fit(shape, turnedOver, rod, diameter, width);
        }

        private static List<Element> Families(CreateItem item, RunScope scope, Fit fit, FamilyPlacer placer, List<Hanger> hangers, Aside aside)
        {
            var doc = item.Doc;
            var unit = scope.Unit;
            var (shape, turnedOver, rod, diameter, width) = (fit.Shape, fit.TurnedOver, fit.Rod, fit.Diameter, fit.Width);
            item.Notes.Add("the family holds the run " + (shape.HasRing ? "in its ring" : "on its largest upper face") + "; parameters used: "
                + string.Join(", ", new[] { ("rod", rod), ("diameter", diameter), ("width", width) }.Where(p => p.Item2 != null).Select(p => p.Item1 + " = '" + p.Item2!.Name + "'").DefaultIfEmpty("none")) + ".");
            if (rod == null || rod.OnType)
            {
                item.Notes.Add(rod == null ? "no parameter changes the height of this family, so its rods end where they end: see to_structure in 'rows'."
                    : "the rod length '" + rod.Name + "' belongs to the type, so all hangers have the same: see to_structure in 'rows'. A family with a rod length per instance reaches every slab.");
                rod = null;
            }

            foreach (var hanger in hangers)
            {
                scope.StopWhenLate();
                var run = hanger.Run.Body;
                var sizes = new List<(FoundParameter, double)>();
                if (diameter != null)
                {
                    sizes.Add((diameter, diameter.ExactValue(HangerShape.RingFor(run))));
                }

                if (width != null)
                {
                    sizes.Add((width, width.ExactValue(HangerShape.BarFor(run))));
                }

                var turn = Math.Atan2(run.Along.Y, run.Along.X) - Math.Atan2(shape.Along.Y, shape.Along.X);
                try
                {
                    hanger.Element = placer.Place(CreateSleeveKind.ToXyz(hanger.At), turnedOver ? XYZ.BasisZ.Negate() : XYZ.BasisZ, new XYZ(Math.Cos(turn), Math.Sin(turn), 0), scope.LevelOf(hanger.Run.Id), sizes);
                }
                catch (Exception ex) when (ex is RevitException || ex is BridgeToolException)
                {
                    hanger.Why = "Revit could not place it: " + ModelEdit.Reason(ex);
                }
            }

            var placed = hangers.Where(h => h.Element != null).ToList();
            Settle(placed);
            foreach (var hanger in placed.Where(h => h.Why == null))
            {
                hanger.Body = HangerObstacles.BodyOf(hanger.Element!, hanger.At, hanger.Run.Body.Along);
            }

            var moved = aside.Step(rod != null);
            if (moved.Count > 0)
            {
                Settle(moved);
                foreach (var hanger in moved.Where(h => h.Why == null))
                {
                    hanger.Body = HangerObstacles.BodyOf(hanger.Element!, hanger.At, hanger.Run.Body.Along);
                }
            }

            var gone = placed.Where(h => h.Why != null).Select(h => h.Element!.Id).ToList();
            if (gone.Count > 0)
            {
                doc.Delete(gone);
            }

            return placed.Where(h => h.Why == null).Select(h => h.Element!).ToList();

            static HangerShape? Shape(Hanger hanger) => FamilyPlacer.MeasureHanger(hanger.Element!);

            // Gives the rods their length, moves each hanger until it holds its run, and measures it.
            void Settle(List<Hanger> some)
            {
                doc.Regenerate();
                foreach (var hanger in some.Where(_ => rod != null))
                {
                    if (Shape(hanger) is { } now && FamilyPlacer.Target(hanger.Element!, rod!) is { } length)
                    {
                        var wanted = hanger.Underside - now.HoldsRunAt(hanger.Run.Body, hanger.At);
                        var value = length.AsDouble() + ((wanted - now.Height) / rod!.Factor);
                        try
                        {
                            FamilyPlacer.Set(hanger.Element!, rod, value);
                        }
                        catch (Exception ex) when (ex is RevitException || ex is BridgeToolException)
                        {
                            hanger.Notes.Add("its rod could not be made " + unit.Text(value) + " long");
                        }
                    }
                }

                for (var round = 0; round < 2; round++)
                {
                    doc.Regenerate();
                    foreach (var hanger in some)
                    {
                        if (Shape(hanger) is { } now && hanger.At - now.Middle is var by && new P3(by.X, by.Y, now.HoldsRunAt(hanger.Run.Body, hanger.At) - now.HoldsAt) is var move && move.Length > Enough)
                        {
                            FamilyPlacer.Move((FamilyInstance)hanger.Element!, CreateSleeveKind.ToXyz(move));
                        }
                    }
                }

                doc.Regenerate();
                foreach (var hanger in some)
                {
                    Verify(hanger, scope);
                }
            }

            void Verify(Hanger hanger, RunScope s)
            {
                if (!(Shape(hanger) is { } now))
                {
                    hanger.Why = "taken away again: it has no body";
                    return;
                }

                var beside = new P3(now.Middle.X - hanger.At.X, now.Middle.Y - hanger.At.Y, now.HoldsAt - now.HoldsRunAt(hanger.Run.Body, hanger.At)).Length;
                if (beside > SleeveCheck.Tolerance)
                {
                    hanger.Why = "taken away again: Revit put it " + s.Unit.Text(beside) + " beside its place";
                    return;
                }

                if (now.Misfit(hanger.Run.Body, s.Unit) is { } misfit)
                {
                    hanger.Why = "taken away again: " + misfit;
                    return;
                }

                if (now.Doubt(hanger.Run.Body, s.Unit) is { } doubt && !hanger.Notes.Contains(doubt))
                {
                    hanger.Notes.Add(doubt);
                }

                hanger.Rod = now.Height;
                hanger.ToStructure = hanger.Underside - now.Top;
            }
        }

        /// <summary>A bar under the run on two rods up to the structure, each hanger one element of the kind solid.</summary>
        private static List<Element> StandIns(CreateItem item, RunScope scope, List<Hanger> hangers, Aside aside)
        {
            foreach (var hanger in hangers)
            {
                hanger.Body = HangerBody.Bar(hanger.Run.Body, StandInDeep, StandInThick, StandInThick, hanger.Underside - hanger.At.Z);
            }

            aside.Step(rodsGrow: true);
            var made = new List<Element>();
            var (material, category) = (HangerStandIn.MaterialFor(item), BuiltInCategory.OST_GenericModel);
            foreach (var hanger in hangers)
            {
                scope.StopWhenLate();
                var (run, element) = (hanger.Run.Body, item.Doc.GetElement(Ids.Make(hanger.Run.Id)));
                category = HangerStandIn.CategoryFor(item.Doc, element);
                var bottom = hanger.At.Z - HangerShape.Below(run);
                var height = hanger.Underside - bottom;
                double N(double feet) => item.Unit!.FromFeet(feet);
                WireObject Rod(double side) => new WireObject
                {
                    { "shape", "cylinder" }, { "radius", N(StandInThick) }, { "height", N(height + StandInThick) }, { "base", new List<object?> { 0.0, N(side * HangerShape.RodsFor(run)), N(-StandInThick) } },
                };
                var solid = new CreateItem(item.Context, item.Doc, new WireObject
                {
                    { "kind", "solid" },
                    { "name", StandInName },
                    { "category", category.ToString() },
                    { "material", Ids.Of(material.Id) },
                    { "points", new List<object?> { new List<object?> { N(hanger.At.X), N(hanger.At.Y), N(bottom) } } },
                    { "rotation", Math.Atan2(run.Along.Y, run.Along.X) * 180 / Math.PI },
                    {
                        "parts", new List<object?>
                        {
                            new WireObject { { "shape", "box" }, { "size", new List<object?> { N(StandInDeep), N(HangerShape.BarFor(run)), N(StandInThick) } }, { "base", new List<object?> { 0.0, 0.0, N(-StandInThick) } } }, Rod(1), Rod(-1),
                        }
                    },
                }, item.Unit);
                hanger.Element = CreateSolidKinds.Handlers["solid"](solid).Single();
                HangerStandIn.Tie((DirectShape)hanger.Element, scope.LevelOf(hanger.Run.Id), element);
                hanger.Rod = height;
                made.Add(hanger.Element);
            }

            item.Doc.Regenerate(); // so that their bodies can be compared with what is around them
            item.Notes.Add(made.Count + " stand-ins of simple shapes named '" + StandInName + "' (" + (made.Count > 0 ? made[0].Category?.Name : category.ToString()) + "), no family: say so in your report, so that the owner can replace them.");
            return made;
        }

        // ---- what is around them ----

        /// <summary>
        /// What the finished hangers reach into: walls, structure, other runs and each other. Those that stood there before are looked at too:
        /// "has one already" must not read as "all is well".
        /// </summary>
        private static void FindHits(CreateItem item, RunScope scope, HostsAbove hosts, List<Line> lines, HangerObstacles obstacles)
        {
            var all = lines.SelectMany(l => l.Hangers.Select(h => (Line: l, Hanger: h))).Where(p => p.Hanger.Element != null && p.Hanger.Why == null).ToList();
            var made = all.Where(p => p.Hanger.Body != null).ToList();
            item.Place.NotCompared.UnionWith(all.Where(p => p.Hanger.Body == null).Select(p => p.Hanger.Element!.Id));
            foreach (var (line, hanger) in made)
            {
                scope.StopWhenLate();
                hanger.Hits = obstacles.Hits(hanger.Body!, hanger.At, line.Carried, hanger.HostKey, hanger.Underside);
            }

            BoxPairs.Within(made.Select(m => m.Hanger.Body!.BoxAt(m.Hanger.At)).ToList(), 0, (i, j) =>
            {
                var (a, b) = (made[i].Hanger, made[j].Hanger);
                if (a.Body!.Into(a.At, b.Body!, b.At) is { } into)
                {
                    HangerHit With(Hanger other) => new HangerHit("new:" + Ids.Of(other.Element!.Id), "hanger " + Ids.Of(other.Element.Id), into, other.Run, () => obstacles.MeshOf(other.Element));
                    a.Hits.Add(With(b));
                    b.Hits.Add(With(a));
                }

                return true;
            });

            var close = new List<(HangerRun A, HangerRun B)>();
            var before = new Dictionary<There, List<HangerHit>>();
            foreach (var (line, hanger) in lines.SelectMany(l => l.Hangers.Select(h => (l, h))))
            {
                if (!(hanger.There is { Body: { } body } stood) || !(item.Doc.GetElement(Ids.Make(stood.Id)) is { } e))
                {
                    continue;
                }

                scope.StopWhenLate();
                if (!before.TryGetValue(stood, out var hits))
                {
                    var over = hosts.Underside(line.Geometry.Point(line.Geometry.At(stood.Shape.Middle)), out _);
                    before[stood] = hits = obstacles.HitsOf(e, body, stood.Shape, line.Carried, over is var (_, above, source) ? source.Key(above) : null, over?.Z);
                }

                hanger.Hits = hits;
                close.AddRange(hits.Where(h => h.Run != null && SharedHangers.AreSideBySide(hanger.Run.Body, h.Run.Body)).Select(h => (hanger.Run, h.Run!)));
            }

            var wrong = before.Where(b => b.Value.Count > 0).Select(b => b.Key.Id).ToList();
            if (wrong.Count > 0)
            {
                item.Notes.Add(wrong.Count + " hanger(s) that stood there already reach into something, " + HangerNames.Ids(wrong) + ": 'hits' in 'rows' names it.");
            }

            foreach (var (line, hanger) in made)
            {
                scope.StopWhenLate();
                obstacles.Confirm(hanger.Element!, hanger.Hits);
                foreach (var hit in hanger.Hits)
                {
                    var side = hit.Run != null && SharedHangers.AreSideBySide(hanger.Run.Body, hit.Run.Body);
                    item.Place.Hits.Add((hanger.Element!.Id, hit.With, scope.Unit.Text(hit.Into),
                        side ? "the runs " + hanger.Run.Id + " and " + hit.Run!.Id + " lie side by side: they need a shared hanger" : HangerNames.WhyStill(hanger.Moved != 0, hanger.Searched, hanger.BesideSame, line.Chain != null)));
                    if (side)
                    {
                        close.Add((hanger.Run, hit.Run!));
                    }
                }
            }

            var hitting = made.Count(m => m.Hanger.Hits.Count > 0);
            if (hitting > 0)
            {
                item.Notes.Add(hitting + " hanger(s) reach into something: 'hits' in 'rows' and 'differs' name it. Fittings and equipment are not compared here; model_check clash does.");
            }

            item.Notes.AddRange(SharedHangers.Of(close).Select(s => s.Text(scope.Unit)));
        }

        /// <summary>
        /// Without a ground in the model nobody can say that a run lies in it. That nothing is below a hanger, while there is a floor below others,
        /// is worth a look.
        /// </summary>
        private static void NoteNothingBelow(CreateItem item, HangerGround ground, List<Line> lines)
        {
            var made = ground.IsKnown ? new List<Hanger>() : lines.SelectMany(l => l.Hangers).Where(h => h.Element != null && h.Why == null).ToList();
            var bare = made.Where(h => !ground.FloorBelow(h.At)).ToList();
            if (bare.Count == 0 || bare.Count == made.Count)
            {
                return;
            }

            bare.ForEach(h => h.Notes.Add("no floor is below it, and the model has no ground: is the run in the ground here?"));
            item.Notes.Add(bare.Count + " hanger(s) have no floor below them, unlike the others, and the model shows no ground: delete them if their run lies in it, " + HangerNames.Ids(bare.Select(h => Ids.Of(h.Element!.Id))) + ".");
        }

        // ---- the answer ----

        private static void Report(CreateItem item, RunScope scope, List<Line> lines, bool standIn)
        {
            var unit = scope.Unit;
            foreach (var line in lines.OrderBy(l => l.Order).ThenByDescending(l => l.Length))
            {
                var row = new WireObject { { "runs", line.Lines.SelectMany(l => l.Pieces).Select(p => (object?)p.Id).ToList() }, { "length", unit.Length(line.Length) } };
                if (line.Why != null)
                {
                    row["why_not"] = line.Why;
                }
                else if (line.Between is { } between)
                {
                    row["why_not"] = line.Row!.Why + "; needs none: "
                        + (between.Lines.Count == 1 ? string.Empty : "with the pieces next to it it is " + unit.Text(between.Length) + " long, and ") + "from the hanger before it to the one behind it is less than the spacing";
                }
                else if (line.Chain is { } chain)
                {
                    row["chain_of"] = chain.Lines.Count; // short pieces between fittings
                    row["ends"] = new List<object?> { unit.Point(chain.Ends.From), unit.Point(chain.Ends.To) };
                    row["spacing_asked"] = unit.Length(line.Spacing);
                    if (line.Hangers.Count == 0)
                    {
                        row["why_not"] = line.InTheWay ?? "fittings or hosts leave no free part for a hanger";
                    }
                    else if (line.NeedsMore)
                    {
                        row["why_not"] = "one hanger is too few for this length: place more by hand (family_instance)";
                    }

                    row["hangers"] = line.Hangers.Select(h => Wire(h, unit)).ToList();
                }
                else
                {
                    row["spacing_asked"] = unit.Length(line.Spacing);
                    row["largest_gap"] = unit.Length(line.Geometry.LargestGap(line.Hangers.Where(h => h.Why == null || h.HasOne).Select(h => line.Geometry.At(h.At))));
                    if (line.LeftOut.Count > 0)
                    {
                        row["left_out"] = line.LeftOut.Select(o => new WireObject
                        {
                            { "from", unit.Point(line.Geometry.Point(o.From)) }, { "to", unit.Point(line.Geometry.Point(o.To)) }, { "why", o.Why },
                        }).ToList();
                    }

                    if (line.Row!.Why != null)
                    {
                        row["why_not"] = line.Row.Why + (line.InTheWay == null ? string.Empty : ": " + line.InTheWay);
                    }

                    row["hangers"] = line.Hangers.Select(h => Wire(h, unit)).ToList();
                }

                if (line.Old.Count > 0)
                {
                    row["replaced"] = line.Old.Keys.OrderBy(i => i).Select(i => (object?)i).ToList();
                }

                if (standIn && line.Hangers.Any(h => h.Element != null))
                {
                    row["stand_in"] = true;
                }

                item.Rows.Add(row);
            }

            var all = lines.SelectMany(l => l.Hangers).ToList();
            int Lines(Func<Line, bool> which) => lines.Where(which).Sum(l => l.Lines.Count());
            item.Notes.Add(all.Count(h => h.Why == null) + " hanger(s) along " + lines.Count(l => l.Hangers.Any(h => h.Why == null)) + " of " + Lines(_ => true) + " straight line(s); " + all.Count(h => h.HasOne) + " place(s) had one already; " + all.Count(h => h.Why != null && !h.HasOne)
                + " got none; " + Lines(l => l.Geometry.IsRiser) + " line(s) rise and need supports instead; " + Lines(l => l.Between != null) + " are so short that they need none; "
                + lines.Count(l => l.Order < 2) + " row(s) need a look (first in 'rows').");
            var without = lines.Where(l => l.LeftOut.Count > 0).ToList();
            foreach (var (some, where) in new[] { (without.Where(l => l.LeftOut.Any(o => o.Ground)), "in the ground"), (without.Where(l => l.LeftOut.Any(o => !o.Ground)), "inside a floor") })
            {
                if (some.SelectMany(l => l.Carried).ToList() is { Count: > 0 } runs)
                {
                    item.Notes.Add("no hangers where runs lie " + where + ": " + HangerNames.Ids(runs) + " ('left_out' or 'why_not' in 'rows').");
                }
            }

            if (lines.Count(l => l.Chain != null) is var chains && chains > 0)
            {
                item.Notes.Add(chains + " chain(s) of short pieces between fittings are longer than the spacing: each has one hanger at the middle of its longest free part, closer to a fitting than rule.from_fitting ('chain_of' in 'rows').");
            }

            scope.NoteNotChecked();
        }

        private static WireObject Wire(Hanger hanger, CheckUnit unit)
        {
            var o = new WireObject { { "at", unit.Point(hanger.At) } };
            if (hanger.Why != null)
            {
                o["why_not"] = hanger.Why;
                AddHits();
                return o;
            }

            o["id"] = Ids.Of(hanger.Element!.Id);
            o["rod"] = unit.Length(hanger.Rod);
            o["host"] = Ids.Of(hanger.Host!.Id);
            if (hanger.HostSource!.Link != null)
            {
                o["link"] = hanger.HostSource.Doc.Title;
            }

            if (Math.Abs(hanger.ToStructure) > SleeveCheck.Tolerance)
            {
                o["to_structure"] = unit.Length(hanger.ToStructure); // above 0: the rod ends below the slab
            }

            AddHits();
            if (hanger.Moved != 0)
            {
                o["moved"] = unit.Length(hanger.Moved); // along the run, out of the way of something
            }

            if (hanger.Notes.Count > 0)
            {
                o["notes"] = hanger.Notes;
            }

            return o;

            void AddHits()
            {
                if (hanger.Hits.Count > 0)
                {
                    o["hits"] = hanger.Hits.Select(h => new WireObject { { "with", h.With }, { "into", unit.Length(h.Into) } }).ToList();
                }
            }
        }

        /// <summary>Moves hangers that reach into something to another place on their line, before or after they are made.</summary>
        private sealed class Aside
        {
            private readonly RunScope _scope;
            private readonly HangerRule _rule;
            private readonly HostsAbove _hosts;
            private readonly HangerObstacles _obstacles;
            private readonly List<Line> _lines;

            public Aside(RunScope scope, HangerRule rule, HostsAbove hosts, HangerObstacles obstacles, List<Line> lines) =>
                (_scope, _rule, _hosts, _obstacles, _lines) = (scope, rule, hosts, obstacles, lines);

            /// <summary>The hangers that got another place; the caller brings those that are made already there.</summary>
            /// <param name="rodsGrow">The rods can reach a structure at another height.</param>
            public List<Hanger> Step(bool rodsGrow)
            {
                var moved = new List<Hanger>();
                foreach (var line in _lines.Where(l => l.Why == null && l.Chain == null && l.Between == null)) // the one hanger of a chain has no other place
                {
                    var everywhere = new HashSet<string>(); // what runs along the line is in the way at every place: one search is enough
                    foreach (var hanger in line.Hangers.Where(h => h.Why == null && h.Body != null))
                    {
                        _scope.StopWhenLate();
                        var hits = _obstacles.Hits(hanger.Body!, hanger.At, line.Carried, hanger.HostKey, hanger.Underside);
                        if (hanger.Element != null)
                        {
                            _obstacles.Confirm(hanger.Element, hits);
                        }

                        hanger.BesideSame = hits.Any(h => everywhere.Contains(h.Key));
                        if (hits.Count == 0 || hanger.BesideSame)
                        {
                            continue;
                        }

                        TriMesh? mesh = null;
                        TriMesh Mesh() => mesh ??= _obstacles.MeshNow(hanger.Element!);
                        var (at, others) = (line.Geometry.At(hanger.At), line.Hangers.Where(h => h != hanger && (h.Why == null || h.HasOne)).Select(h => line.Geometry.At(h.At)));
                        if (HangerMove.Nearest(line.Geometry, at, others, line.Spacing, _rule.FromFitting, x => Free(line, hanger, x, rodsGrow, Mesh)) is { } place)
                        {
                            var p = line.Geometry.Point(place);
                            var (z, host, source) = _hosts.Underside(p, out _)!.Value;
                            hanger.Body = rodsGrow ? hanger.Body!.Longer(Grown(hanger, p, z)) : hanger.Body;
                            (hanger.Run, hanger.At, hanger.Underside, hanger.Host, hanger.HostSource, hanger.Moved) = (line.Geometry.PieceAt(place), p, z, host, source, place - at);
                            moved.Add(hanger);
                        }
                        else
                        {
                            hanger.Searched = true;
                            everywhere.UnionWith(hits.Select(h => h.Key));
                        }
                    }
                }

                return moved;
            }

            private static double Grown(Hanger hanger, P3 p, double underside) => underside - p.Z - (hanger.Underside - hanger.At.Z);

            /// <param name="mesh">The surface of a hanger that is made: its boxes alone would find a hit between its rods.</param>
            private bool Free(Line line, Hanger hanger, double at, bool rodsGrow, Func<TriMesh> mesh)
            {
                _scope.StopWhenLate();
                var p = line.Geometry.Point(at);
                if (line.Overhead!.Obstacle(at) != null || !(_hosts.Underside(p, out _) is var (z, host, source)))
                {
                    return false;
                }

                var grown = Grown(hanger, p, z);
                if (!rodsGrow && Math.Abs(grown) > SleeveCheck.Tolerance)
                {
                    return false;
                }

                var hits = _obstacles.Hits(rodsGrow ? hanger.Body!.Longer(grown) : hanger.Body!, p, line.Carried, source.Key(host), z);
                if (hits.Count > 0 && hanger.Element != null && Math.Abs(grown) <= Overhead.Step) // with other rods it has another surface
                {
                    HangerObstacles.Confirm(mesh().Moved(p - hanger.At), hits);
                }

                return hits.Count == 0;
            }
        }

        /// <summary>A hanger that stood on the runs before the call.</summary>
        private sealed class There
        {
            public There(long id, string type, bool isStandIn, bool isOwn, bool isCertain, HangerShape shape) =>
                (Id, Type, IsStandIn, IsOwn, IsCertain, Shape) = (id, type, isStandIn, isOwn, isCertain, shape);

            public long Id { get; }

            public string Type { get; }

            public bool IsStandIn { get; }

            /// <summary>What the item asks for: a stand-in, or this family and type.</summary>
            public bool IsOwn { get; }

            /// <summary>A stand-in or a hanger family by its name. Something else that only looks like one is never deleted.</summary>
            public bool IsCertain { get; }

            /// <summary>Why rule.replace leaves it; null when it may go. Only after <see cref="IsLookedAt"/>.</summary>
            public string? Stays { get; set; }

            public bool IsLookedAt { get; set; }

            /// <summary>One of the runs of the item that it holds.</summary>
            public HangerRun? Run { get; set; }

            /// <summary>Null when it has no solid, or was taken away.</summary>
            public HangerBody? Body { get; set; }

            public HangerShape Shape { get; }
        }

        private sealed class Line
        {
            public Line(HangerLine geometry) => Geometry = geometry;

            public HangerLine Geometry { get; }

            public HangerRow? Row { get; set; }

            public double Spacing { get; set; }

            public string? Why { get; set; }

            /// <summary>What the rods must keep out of.</summary>
            public Overhead? Overhead { get; set; }

            /// <summary>The host that leaves no place where the rule wants a hanger, in words.</summary>
            public string? InTheWay { get; set; }

            /// <summary>For the row of a whole chain: all its lines; <see cref="Geometry"/> is the one that holds the hanger.</summary>
            public HangerChain? Chain { get; set; }

            /// <summary>The chain this line belongs to, when that is short enough to hang from its neighbours.</summary>
            public HangerChain? Between { get; set; }

            public bool NeedsMore { get; set; }

            /// <summary>The parts in the ground or in a floor.</summary>
            public List<BarePart> LeftOut { get; } = new List<BarePart>();

            /// <summary>Hangers of another type that this line gets new ones for, and where along it they stand.</summary>
            public Dictionary<long, double> Old { get; } = new Dictionary<long, double>();

            /// <summary>The ids of its runs.</summary>
            public List<long> Carried => Lines.SelectMany(l => l.Pieces).Select(p => p.Id).ToList();

            public IEnumerable<HangerLine> Lines => Chain?.Lines ?? new List<HangerLine> { Geometry };

            public double Length => Chain?.Length ?? Geometry.Length;

            /// <summary>Of the rows: chains and what is not by the rule first, then the good lines, then those that need no hanger.</summary>
            public int Order => Chain != null ? 0 : Geometry.IsRiser || (Why != null && LeftOut.Count > 0) ? 3 : Between != null ? 4 : IsRight ? 2 : 1;

            public List<Hanger> Hangers { get; } = new List<Hanger>();

            private bool IsRight => Why == null && Row!.Why == null && Hangers.All(h => h.HasOne ? h.OneFits && h.Hits.Count == 0 : h.Why == null && h.Notes.Count == 0 && h.Hits.Count == 0 && Math.Abs(h.ToStructure) <= SleeveCheck.Tolerance);
        }

        private sealed class Fit
        {
            public Fit(HangerShape shape, bool turnedOver, FoundParameter? rod, FoundParameter? diameter, FoundParameter? width) =>
                (Shape, TurnedOver, Rod, Diameter, Width) = (shape, turnedOver, rod, diameter, width);

            /// <summary>Each size of the run has a type of its own, so another type of the family is no other hanger.</summary>
            public bool HasTypeSizes => Diameter?.OnType == true || Width?.OnType == true;

            public HangerShape Shape { get; }

            public bool TurnedOver { get; }

            public FoundParameter? Rod { get; }

            public FoundParameter? Diameter { get; }

            public FoundParameter? Width { get; }
        }

        private sealed class Hanger
        {
            public Hanger(HangerRun run, P3 at) => (Run, At) = (run, at);

            public HangerRun Run { get; set; }

            /// <summary>On the axis of the run.</summary>
            public P3 At { get; set; }

            /// <summary>How far it was moved along the run, out of the way of something.</summary>
            public double Moved { get; set; }

            /// <summary>No other place was free.</summary>
            public bool Searched { get; set; }

            /// <summary>In the way of it is what left another hanger of the line no place: that search was not repeated.</summary>
            public bool BesideSame { get; set; }

            /// <summary>Measured from <see cref="At"/>.</summary>
            public HangerBody? Body { get; set; }

            /// <summary>What it reaches into where it stands.</summary>
            public List<HangerHit> Hits { get; set; } = new List<HangerHit>();

            public double Underside { get; set; }

            public Element? Host { get; set; }

            public ModelSource? HostSource { get; set; }

            public string? HostKey => Host == null ? null : HostSource!.Key(Host);

            public Element? Element { get; set; }

            /// <summary>From the part that holds the run up to the top.</summary>
            public double Rod { get; set; }

            /// <summary>What is missing between the top and the underside of the structure.</summary>
            public double ToStructure { get; set; }

            public string? Why { get; set; }

            /// <summary>The hanger that stood here before the call.</summary>
            public There? There { get; set; }

            public bool HasOne { get; set; }

            public bool OneFits { get; set; }

            /// <summary>One of the type asked for stood here, but it does not hold the run as it should.</summary>
            public bool OwnIsWrong { get; set; }

            public List<string> Notes { get; } = new List<string>();
        }
    }
}
