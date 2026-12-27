namespace RevitAgent.Bridge.Tools
{
    using System;
    using System.Collections.Generic;
    using System.Linq;
    using Autodesk.Revit.Creation;
    using Autodesk.Revit.DB;
    using RevitAgent.Bridge.Tools.Checks;
    using RevitAgent.Contracts.Bridge.AlongRuns;
    using RevitAgent.Contracts.Bridge.Checks;
    using RevitAgent.Contracts.Bridge.ShopDrawing;
    using RevitAgent.Contracts.Bridge.Wire;
    using RevitAgent.Contracts.Protocol;
    using Document = Autodesk.Revit.DB.Document;

    /// <summary>
    /// The kind opening of model_create_elements: a hole through a wall, floor, roof, ceiling or beam at a point or around runs, or a shaft.
    /// <see cref="OpeningPlan"/> decides about the sizes, <see cref="HoleCutter"/> cuts, <see cref="HoleMeasure"/> looks at the faces of the
    /// host afterwards: an opening that is not really through as asked is taken away or fails the item.
    /// </summary>
    internal static class CreateOpeningKind
    {
        public const string Opening = "opening";

        public static readonly Dictionary<string, Func<CreateItem, IEnumerable<Element>>> Handlers = new Dictionary<string, Func<CreateItem, IEnumerable<Element>>>
        {
            { Opening, MakeOpenings },
        };

        private const double Margin = 2; // feet: slabs this near the ends of a shaft are named, too
        private static readonly string[] Hosts = CheckVocabulary.HostCategories.Concat(new[] { "OST_Ceilings" }).ToArray();
        private static readonly string[] Slabs = { "OST_Floors", "OST_Roofs", "OST_Ceilings" };

        private static IEnumerable<Element> MakeOpenings(CreateItem item)
        {
            _ = item.Unit ?? throw LengthUnit.Missing("the size of an opening");
            return item.Has("for") || item.Has("category") ? AroundRuns(item) : item.Has("top_level") ? Shaft(item) : AtPlace(item);
        }

        // ---- around runs ----

        private static IEnumerable<Element> AroundRuns(CreateItem item)
        {
            var problems = new List<string>();
            var rule = SleeveRule.Read(item.ReqKey("rule"), item.Unit!.ToFeet(1), problems, opening: true) ?? throw ToolArgs.Invalid(string.Join("; ", problems) + ".");
            var scope = new RunScope(item, "for", Hosts);
            var only = item.IdList("element");
            var found = scope.Places().Where(p => only.Count == 0 || (p.HostSource.Link == null && only.Contains(Ids.Of(p.Host.Id)))).ToList();
            if (found.Count == 0)
            {
                item.Notes.Add("no run of the scope goes through " + (only.Count == 0 ? scope.HostText : "the elements in 'element'") + ": nothing to cut.");
                scope.NoteNotChecked();
                return new Element[0];
            }

            var had = found.Where(p => p.Hole != null || p.DoorOrWindow != null).ToList();
            var placeOf = found.ToDictionary(p => p.Passing);
            bool Round(PenetrationCheck.Place p) => rule.Shape == null ? !(p.Host is Wall) && p.Passing.Body.Round : rule.Shape == "round";
            var holes = OpeningPlan.Merged(
                found.Except(had).Select(p => OpeningPlan.Around(p.Passing, FrameOf(p.HostSource, p.Host, p.Passing.Crossing.Normal, p.Passing.Body), rule, Round(p), scope.Unit)), rule.Gap, rule);
            if (rule.Shape == null && holes.Any(h => placeOf[h.Crossings[0]].Host is Wall))
            {
                item.Notes.Add("rule.shape not given: rectangular openings in walls, elsewhere the shape of the run.");
            }

            foreach (var hole in holes.Where(h => h.Why == null))
            {
                var place = placeOf[hole.Crossings[0]];
                hole.Why = place.HostSource.Link != null
                    ? "the host is in the link '" + place.HostSource.Doc.Title + "', which cannot be cut from this model: cut this opening there, or place a sleeve here (kind sleeve)"
                    : HoleCutter.Refuses(place.Host);
            }

            var cutter = new HoleCutter(item.Doc, scope.Unit);
            Element HostOf(Hole hole) => placeOf[hole.Crossings[0]].Host;
            var tight = 0;
            foreach (var hole in holes.Where(h => h.Why == null))
            {
                scope.StopWhenLate();
                tight += OpeningPlan.NoteHoleBeside(hole, cutter.FacesOf(HostOf(hole)), rule.Gap, scope.Unit) ? 1 : 0;
            }

            if (tight > 0)
            {
                item.Notes.Add(tight + " opening(s) lie closer to a hole that was there than rule.gap allows, or overlap it: see the notes in 'rows'.");
            }

            var byProfile = holes.Where(h => h.Why == null && HoleCutter.NeedsProfile(HostOf(h), h)).ToList();
            var made = cutter.Cut(holes.Where(h => h.Why == null).Except(byProfile).Select(h => (HostOf(h), h)).ToList(), () => scope.StopWhenLate());
            Report(item, scope, rule, holes, had, placeOf, made, cutter, byProfile.Count > 0);
            if (byProfile.Count > 0)
            {
                NoteUnusedSet(item);
                item.Later = failures =>
                {
                    cutter.CutProfiles(byProfile.Select(h => (HostOf(h), h)).ToList(), failures, mustWork: false, () => scope.StopWhenLate());
                    item.Rows.Clear();
                    Report(item, scope, rule, holes, had, placeOf, made, cutter, false);
                    return new List<ElementId>();
                };
            }

            return Kept(item, made);
        }

        private static void Report(
            CreateItem item, RunScope scope, SleeveRule rule, List<Hole> holes, List<PenetrationCheck.Place> had, Dictionary<RunCrossing, PenetrationCheck.Place> placeOf, Dictionary<Hole, Opening> made, HoleCutter cutter,
            bool unfinished)
        {
            var unit = scope.Unit;
            WireObject Row(PenetrationCheck.Place place, IEnumerable<long> runs, P3 at)
            {
                var row = new WireObject { { "run", runs.First() }, { "host", Ids.Of(place.Host.Id) } };
                if (place.HostSource.Link != null)
                {
                    row["link"] = place.HostSource.Doc.Title;
                }

                if (runs.Skip(1).Any())
                {
                    row["other_runs"] = runs.Skip(1).ToList();
                }

                row["at"] = unit.Point(at);
                return row;
            }

            foreach (var hole in holes.OrderBy(h => h.Why == null).ThenBy(h => h.Notes.Count == 0)) // what needs attention first: a long list is cut at its end
            {
                var place = placeOf[hole.Crossings[0]];
                var row = Row(place, hole.Runs, hole.Center);
                if (hole.Width > 0)
                {
                    row["size"] = SizeText(unit, hole);
                }

                if (hole.Why != null)
                {
                    row["why_not"] = hole.Why;
                }
                else if (!unfinished)
                {
                    if (made.TryGetValue(hole, out var opening))
                    {
                        row["opening"] = Ids.Of(opening.Id);
                    }

                    var faces = cutter.FacesOf(place.Host);
                    var free = hole.Crossings.Select(c => HoleMeasure.ClearanceOf(faces, c)).Where(c => c != null).Select(c => c!.Value).DefaultIfEmpty(double.NaN).Min();
                    row["clearance"] = double.IsNaN(free) ? null : (object)unit.Length(free);
                }

                if (hole.Notes.Count > 0)
                {
                    row["notes"] = hole.Notes;
                }

                item.Rows.Add(row);
            }

            foreach (var place in had)
            {
                var row = Row(place, place.Passing.Runs, place.Passing.Crossing.Middle);
                var free = place.Hole?.Clearance(place.Passing.Body);
                row["why_not"] = place.DoorOrWindow != null ? "goes through the door or window " + Ids.Of(place.DoorOrWindow.Id) + " already"
                    : "goes through a hole already" + (free < rule.Clearance - HoleMeasure.Tolerance ? ", but with " + unit.Text(free!.Value) + " around it instead of " + unit.Text(rule.Clearance) + ": delete that opening and call again" : string.Empty);
                row["clearance"] = free == null ? null : (object)unit.Length(free.Value);
                item.Rows.Add(row);
            }

            if (!unfinished)
            {
                var cut = holes.Count(h => h.Why == null);
                item.Notes.Add(cut + " opening(s) cut and measured for " + holes.Where(h => h.Why == null).SelectMany(h => h.Crossings).Count() + " of " + placeOf.Count + " place(s); " + had.Count + " had one already, "
                    + holes.Where(h => h.Why != null).SelectMany(h => h.Crossings).Count() + " got none (why_not in 'rows').");
                scope.NoteNotChecked();
            }
        }

        // ---- at a point ----

        private static IEnumerable<Element> AtPlace(CreateItem item)
        {
            var doc = item.Doc;
            doc.Regenerate();
            var unit = CheckUnit.Of(item.Unit!.Name)!;
            var size = SizeOf(item);
            var cutter = new HoleCutter(doc, unit);
            var ids = item.IdList("element");
            var host = ids.Count == 0 ? null : ids.Count == 1 ? doc.GetElement(Ids.Make(ids[0])) : throw ToolArgs.Invalid("one opening has one host: pass one id in 'element', and one item per opening.");
            if (ids.Count == 1 && host == null)
            {
                throw new BridgeToolException(GatewayErrorCodes.NotFound, "No element with id " + ids[0] + " in '" + doc.Title + "'.");
            }

            if (size == null)
            {
                return ByOutline(item, cutter, host ?? throw ToolArgs.Invalid("an opening needs 'sizes', [[diameter]] or [[width, height]], and one point: its middle. Or give 'points' = its outline and 'element' = the floor, roof or ceiling."));
            }

            var (width, height, round) = size.Value;
            var turn = item.Number("rotation") ?? 0;
            var given = item.Points(1, 1, CreateModelKinds.NoZ)[0];
            var hasZ = given.Z != CreateModelKinds.NoZ;
            var anyHeight = host is Floor or RoofBase or Ceiling; // it is known, so the point only has to lie over it
            var at = ModelSource.Of(hasZ ? given : anyHeight ? CreateModelKinds.At(given, 0) : CreateModelKinds.Place(item, 1, 1).Points[0]);
            host ??= HostAt(item, cutter, at, turn);
            if (HoleCutter.Refuses(host) is { } why)
            {
                throw ToolArgs.Invalid("element " + Ids.Of(host.Id) + ": " + why + ".");
            }

            var frame = FrameOf(cutter.Source, host, Outside(host), null, turn)!.Value;
            var before = HoleMeasure.Of(cutter.FacesOf(host), frame, at, anyHeight ? HoleMeasure.Anywhere : 1);
            if (before.State != HoleState.Solid)
            {
                throw ToolArgs.Invalid(before.State == HoleState.Through
                    ? "there is a hole of " + HoleMeasure.Size(unit, before.Round, before.Width, before.Height) + " in element " + Ids.Of(host.Id) + " at this place already."
                    : "the point is not in element " + Ids.Of(host.Id) + ": it must be the middle of the opening, with z (or level and elevation) for a wall or beam.");
            }

            var hole = new Hole(cutter.Source.Key(host), frame, before.Middle, round, width, height);
            void Row(Opening? opening) => item.Rows.Add(new WireObject
            {
                { "host", Ids.Of(host.Id) }, { "opening", opening == null ? null : (object)Ids.Of(opening.Id) }, { "at", unit.Point(hole.Center) }, { "size", SizeText(unit, hole) }, { "depth", unit.Length(before.Depth) },
            });
            if (HoleCutter.NeedsProfile(host, hole))
            {
                NoteUnusedSet(item);
                item.Later = failures =>
                {
                    cutter.CutProfiles(new List<(Element, Hole)> { (host, hole) }, failures, mustWork: true, () => StopWhenLate(item));
                    item.Notes.Add("the round hole is in the profile of wall " + Ids.Of(host.Id) + ": Revit has no element for it, and the wall keeps its outline when its height changes.");
                    Row(null);
                    return new List<ElementId>();
                };
                return new Element[0];
            }

            var made = cutter.Cut(new List<(Element, Hole)> { (host, hole) }, () => { });
            if (hole.Why != null)
            {
                throw new BridgeToolException(GatewayErrorCodes.Conflict, "the opening in element " + Ids.Of(host.Id) + " did not become what was asked, so it was taken away: " + hole.Why + ".");
            }

            Row(made[hole]);
            return Kept(item, made);
        }

        /// <summary>The one wall, slab or beam that is solid at a point.</summary>
        private static Element HostAt(CreateItem item, HoleCutter cutter, P3 at, double turn)
        {
            var hosts = cutter.Source.Near(Categories(Hosts), new Box(at, at).Grown(1))
                .Where(e => FrameOf(cutter.Source, e, Outside(e), null, turn) is { } frame && HoleMeasure.Of(cutter.FacesOf(e), frame, at) is { State: HoleState.Solid } seen
                    && Math.Abs((seen.Middle - at).Dot(frame.Cut)) <= (seen.Depth / 2) + Penetrations.Touch)
                .ToList();
            return hosts.Count == 1 ? hosts[0]
                : throw ToolArgs.Invalid((hosts.Count == 0 ? "no wall, floor, roof, ceiling or beam of this model is solid at the point" : "several elements are solid at the point: " + string.Join(", ", hosts.Select(h => Ids.Of(h.Id) + " (" + h.Category?.Name + ")")))
                    + ". Pass the id of the host as 'element'; a point without z lies on the level." + string.Concat(cutter.Source.Unread.Notes().Select(n => " " + n)));
        }

        /// <summary>An opening of any outline in a floor, roof or ceiling, cut plumb.</summary>
        private static IEnumerable<Element> ByOutline(CreateItem item, HoleCutter cutter, Element host)
        {
            if (!(host is Floor or RoofBase or Ceiling))
            {
                throw ToolArgs.Invalid("an opening by its outline goes into a floor, roof or ceiling; element " + Ids.Of(host.Id) + " is a " + host.Category?.Name + ": give one point and 'sizes'.");
            }

            var outline = PlanOutline.Open(item.Points(3));
            PlanOutline.Check(new List<List<XYZ>> { outline }, item.Unit!);
            var probe = new OutlineProbe(outline.Select(p => ModelSource.Of(CreateModelKinds.At(p, 0))).ToList(), HoleMeasure.Anywhere);
            var (faces, z) = (cutter.FacesOf(host), host.get_BoundingBox(null)?.Max.Z ?? 0);
            if (!probe.Meets(faces))
            {
                throw ToolArgs.Invalid("element " + Ids.Of(host.Id) + " has no material inside the outline.");
            }

            var (before, volumes) = (probe.SolidAround(faces), new CutMeasure(host, outline));
            var opening = item.Doc.Create.NewOpening(host, Curves(PlanOutline.CurveLoopOf(outline, z)), false);
            item.Doc.Regenerate();
            if (!volumes.TryJudge(out var wrong))
            {
                wrong = probe.Wrong(cutter.Read(host), before);
            }

            if (wrong != null)
            {
                throw new BridgeToolException(GatewayErrorCodes.Conflict, "the opening in element " + Ids.Of(host.Id) + " did not become what was asked: " + wrong + ".");
            }

            item.Rows.Add(new WireObject { { "host", Ids.Of(host.Id) }, { "opening", Ids.Of(opening.Id) }, { "area", Area(item, outline) } });
            return new Element[] { opening };
        }

        // ---- shafts ----

        private static IEnumerable<Element> Shaft(CreateItem item)
        {
            var (doc, unit) = (item.Doc, CheckUnit.Of(item.Unit!.Name)!);
            var (bottom, top) = (Find.Level(doc, item.ReqKey("level")), Find.Level(doc, item.ReqKey("top_level")));
            var (from, to) = (bottom.ProjectElevation + (item.Length("elevation") ?? 0), top.ProjectElevation + (item.Length("top_offset") ?? 0));
            if (to - from < Penetrations.Touch)
            {
                throw ToolArgs.Invalid("a shaft goes up: 'top_level' with top_offset must lie above 'level' with elevation.");
            }

            var size = SizeOf(item);
            var points = PlanOutline.Open(item.Points(size == null ? 3 : 1, size == null ? int.MaxValue : 1));
            List<P3> corners;
            CurveArray curves;
            if (size is { } s)
            {
                var hole = new Hole(string.Empty, HostFrame.Slab(new P3(0, 0, 1), null, item.Number("rotation") ?? 0), ModelSource.Of(CreateModelKinds.At(points[0], bottom.ProjectElevation)), s.Round, s.Width, s.Height);
                (corners, curves) = (hole.Corners.ToList(), HoleCutter.Profile(hole, hole.Center));
            }
            else
            {
                PlanOutline.Check(new List<List<XYZ>> { points }, item.Unit!);
                (corners, curves) = (points.Select(ModelSource.Of).ToList(), Curves(PlanOutline.CurveLoopOf(points, bottom.ProjectElevation)));
            }

            doc.Regenerate();
            var probe = new OutlineProbe(corners.Select(c => new P3(c.X, c.Y, 0)).ToList(), HoleMeasure.Anywhere);
            var around = Box.Around(corners)!.Value;
            var sources = ModelSource.All(doc, new List<RevitLinkInstance>());
            var slabs = sources
                .SelectMany(source => source.Near(Categories(Slabs), new Box(new P3(around.Min.X, around.Min.Y, from - Margin), new P3(around.Max.X, around.Max.Y, to + Margin))).Select(slab => (Source: source, Slab: slab)))
                .Where(x => probe.Meets(HostSolids.Faces(x.Source, x.Slab)))
                .ToList();
            var shaft = doc.Create.NewOpening(bottom, top, curves);
            foreach (var (name, parameter) in new[] { ("elevation", BuiltInParameter.WALL_BASE_OFFSET), ("top_offset", BuiltInParameter.WALL_TOP_OFFSET) })
            {
                if (item.Length(name) is { } offset && !CreateModelKinds.TrySet(shaft, parameter, offset))
                {
                    throw ToolArgs.Invalid("Revit does not let the shaft have '" + name + "'. Leave it out, or take another level.");
                }
            }

            // Revit cuts the slabs of a shaft when the transaction ends: before that their faces are still whole.
            item.Later = _ =>
            {
                var cut = 0;
                foreach (var (source, slab) in slabs)
                {
                    var row = new WireObject { { "host", Ids.Of(slab.Id) }, { "category", slab.Category?.Name } };
                    if (source.Link != null)
                    {
                        row["link"] = source.Doc.Title;
                        row["why_not"] = "a shaft cuts only what is in this model";
                    }
                    else if (probe.WhyNotCut(HostSolids.Faces(source, slab), from, to, unit) is { } why)
                    {
                        row["why_not"] = why;
                    }
                    else
                    {
                        cut++;
                        row["cut"] = true;
                    }

                    item.Rows.Add(row);
                }

                item.Notes.AddRange(sources.SelectMany(s => s.Unread.Notes()));
                item.Notes.Add("the shaft cuts " + cut + " of " + slabs.Count + " floor(s), roof(s) and ceiling(s) at its place; walls and beams in it stay.");
                return new List<ElementId>();
            };
            return new Element[] { shaft };
        }

        // ---- after the commit ----

        /// <summary>Measures the openings again when Revit has finished the call.</summary>
        public static void Compare(ReadBack.Case c)
        {
            var cutter = new HoleCutter(c.Doc, CheckUnit.Of(c.Item.Unit!.Name)!);
            foreach (var (id, host, hole) in c.Place.Holes)
            {
                if (!(c.Doc.GetElement(id) is Opening opening) || !(c.Doc.GetElement(host) is { } cut))
                {
                    continue;
                }

                var (check, seen) = (c.Check(opening), HoleMeasure.Of(cutter.FacesOf(cut), hole.Frame, hole.Center));
                if (seen.State == HoleState.Through)
                {
                    check.Length(hole.Round ? "diameter" : "width", hole.Width, seen.Width);
                    check.Length("height", hole.Height, seen.Height);
                    var off = seen.Middle - hole.Center;
                    check.Point("middle", Numbers(hole.Center), Numbers(seen.Middle - (hole.Frame.Cut * off.Dot(hole.Frame.Cut)))); // how deep in the host does not count
                }
                else if (seen.State == HoleState.Solid)
                {
                    check.Text("host " + Ids.Of(host), "cut through", "solid");
                }
            }
        }

        private static double[] Numbers(P3 p) => new[] { p.X, p.Y, p.Z };

        // ---- helpers ----

        /// <summary>For the openings at points: each is an item of its own, and up to 500 of them can share one call.</summary>
        private static void StopWhenLate(CreateItem item)
        {
            if (item.Context.Clock.IsOver)
            {
                throw new BridgeToolException(GatewayErrorCodes.Timeout, "more than " + item.Context.Clock.Seconds + " s for this call. Pass fewer round openings in walls per call: each wall takes a step of its own.");
            }
        }

        /// <summary>A round hole in a wall is a part of its profile, so there is no element that could take values.</summary>
        private static void NoteUnusedSet(CreateItem item)
        {
            if (item.Has("set"))
            {
                item.Notes.Add("'set' was not used for the round opening(s) in walls: they are no elements of their own. For a value of the wall itself use model_set_values.");
            }
        }

        private static List<Element> Kept(CreateItem item, Dictionary<Hole, Opening> made)
        {
            var kept = made.Where(m => m.Key.Why == null).ToList();
            item.Place.Holes.AddRange(kept.Select(m => (m.Value.Id, m.Value.Host.Id, m.Key)));
            return kept.Select(m => (Element)m.Value).ToList();
        }

        /// <param name="normal">Of the face that is met; for a wall its own direction counts, so that nothing is cut in at its end.</param>
        private static HostFrame? FrameOf(ModelSource source, Element host, P3 normal, RunBody? run, double turn = 0)
        {
            switch (host)
            {
                case Wall wall:
                    var outside = source.Vector(wall.Orientation);
                    return HostFrame.Wall(Math.Abs(outside.Dot(normal)) > 0.5 ? normal : outside);
                case FamilyInstance member:
                    var axes = member.GetTransform();
                    var column = CheckRun.Is(member, BuiltInCategory.OST_StructuralColumns) || CheckRun.Is(member, BuiltInCategory.OST_Columns);
                    return HostFrame.Member(source.Vector(column ? axes.BasisZ : axes.BasisX), source.Vector(column ? axes.BasisX : axes.BasisY), run);
                default:
                    return HostFrame.Slab(Math.Abs(normal.Z) > 0.1 ? normal : new P3(0, 0, 1), run, turn);
            }
        }

        private static P3 Outside(Element host) => host is Wall wall ? ModelSource.Of(wall.Orientation) : new P3(0, 0, 1);

        private static (double Width, double Height, bool Round)? SizeOf(CreateItem item)
        {
            _ = item.Has("rule"); // at a point its shape only repeats what 'sizes' says; the gateway has compared them
            if (!item.Has("sizes"))
            {
                return null;
            }

            IEnumerable<object?> Flat(object? value) => value is List<object?> list ? list.SelectMany(Flat) : new[] { value };
            try
            {
                var numbers = Flat(item.Key("sizes")).Select(v => WireValues.AsDouble(v) ?? 0).ToList();
                if (numbers.Count is 1 or 2 && numbers.All(n => n > 0))
                {
                    return (item.Unit!.ToFeet(numbers[0]), item.Unit.ToFeet(numbers[numbers.Count - 1]), numbers.Count == 1);
                }
            }
            catch (FormatException)
            {
            }

            throw ToolArgs.Invalid("'sizes' of an opening is [[diameter]] or [[width, height]], more than 0; one item per opening.");
        }

        private static object SizeText(CheckUnit unit, Hole hole) => HoleMeasure.Size(unit, hole.Round, hole.Width, hole.Height);

        private static object Area(CreateItem item, List<XYZ> outline)
        {
            var side = item.Unit!.FromFeet(1);
            return Math.Round(Math.Abs(PlanOutline.Area(outline)) * side * side, 3);
        }

        private static List<ElementId> Categories(IEnumerable<string> names) => names.Select(n => new ElementId((BuiltInCategory)Enum.Parse(typeof(BuiltInCategory), n))).ToList();

        internal static CurveArray Curves(IEnumerable<Curve> loop)
        {
            var curves = new CurveArray();
            foreach (var curve in loop)
            {
                curves.Append(curve);
            }

            return curves;
        }
    }
}
