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
    /// a family it draws stand-ins of simple shapes that say so in their name.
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
        private const string StandInName = "STAND-IN hanger";

        private static IEnumerable<Element> MakeHangers(CreateItem item)
        {
            var doc = item.Doc;
            var problems = new List<string>();
            var rule = HangerRule.Read(item.ReqKey("rule"), (item.Unit ?? throw LengthUnit.Missing("'rule'")).ToFeet(1), problems) ?? throw ToolArgs.Invalid(string.Join("; ", problems) + ".");
            var placer = PlacerOf(item);
            var scope = new RunScope(item);
            foreach (var (key, value) in rule.Chosen)
            {
                item.Notes.Add("rule." + key + " not given: used " + scope.Unit.Text(value) + ".");
            }

            Fit? fit = null;
            Fit FitFor(HangerRun run) => fit ??= FitOf(item, scope, rule, placer!, run);
            var lines = LinesOf(scope, rule, run => placer == null || !FitFor(run).Shape.HasRing, out var hosts);
            var hangers = new List<Hanger>();
            foreach (var line in lines.Where(l => l.Why == null))
            {
                hangers.AddRange(line.Hangers);
            }

            if (hangers.Count > MaxHangers)
            {
                throw ToolArgs.Invalid(hangers.Count + " hangers are too many for one call (" + MaxHangers + "): take one 'level' or one size, or ids in 'element'.");
            }

            FindThere(scope, placer, hangers);
            FindStructure(item, scope, rule, hosts, lines);
            var open = hangers.Where(h => h.Why == null).ToList();
            var made = open.Count == 0 ? new List<Element>() : placer == null ? StandIns(item, scope, open) : Families(item, scope, FitFor(open[0].Run), placer, open);
            Report(item, scope, lines, placer == null);
            return made;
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
        private static List<Line> LinesOf(RunScope scope, HangerRule rule, Func<HangerRun, bool> onBar, out HostsAbove hosts)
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
            var bare = lines.Where(l => l.Why == null && l.Row!.Places.Count == 0).ToDictionary(l => l.Geometry);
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
        /// Hangers that stand at these places already, from an earlier call or a call that was given up but went through: the same item sent
        /// again must not hang everything twice.
        /// </summary>
        private static void FindThere(RunScope scope, FamilyPlacer? placer, List<Hanger> hangers)
        {
            if (hangers.Count == 0)
            {
                return;
            }

            var around = Box.Around(hangers.Select(h => h.At))!.Value.Grown(1);
            var own = scope.Check.Sources[0];
            var there = own.Near(new List<ElementId> { new ElementId(BuiltInCategory.OST_GenericModel) }, around).Where(e => e is DirectShape && e.Name == StandInName)
                .Concat(placer == null ? new List<Element>() : own.Near(null, around).Where(placer.IsSame))
                .Select(e => (Element: e, Shape: FamilyPlacer.MeasureHanger(e))).Where(t => t.Shape != null).ToList();
            foreach (var hanger in there.Count == 0 ? new List<Hanger>() : hangers)
            {
                scope.StopWhenLate();
                if (there.FirstOrDefault(t => t.Shape!.StandsAt(hanger.Run.Body, hanger.At)) is { Element: { } e, Shape: { } shape })
                {
                    var misfit = shape.Misfit(hanger.Run.Body, scope.Unit);
                    hanger.Why = HangerShape.Taken(Ids.Of(e.Id), e is DirectShape, placer != null, misfit);
                    (hanger.HasOne, hanger.OneFits) = (true, misfit == null);
                }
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

        private static List<Element> Families(CreateItem item, RunScope scope, Fit fit, FamilyPlacer placer, List<Hanger> hangers)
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
            doc.Regenerate();
            foreach (var hanger in placed.Where(_ => rod != null))
            {
                if (Shape(hanger) is { } now)
                {
                    var wanted = hanger.Underside - now.HoldsRunAt(hanger.Run.Body, hanger.At);
                    var value = ParameterReader.Lookup(hanger.Element!, rod!.Name)!.AsDouble() + ((wanted - now.Height) / rod.Factor);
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
                foreach (var hanger in placed)
                {
                    if (Shape(hanger) is { } now && hanger.At - now.Middle is var by && new P3(by.X, by.Y, now.HoldsRunAt(hanger.Run.Body, hanger.At) - now.HoldsAt) is var move && move.Length > Enough)
                    {
                        FamilyPlacer.Move((FamilyInstance)hanger.Element!, CreateSleeveKind.ToXyz(move));
                    }
                }
            }

            doc.Regenerate();
            foreach (var hanger in placed)
            {
                Verify(hanger, scope);
            }

            var gone = placed.Where(h => h.Why != null).Select(h => h.Element!.Id).ToList();
            if (gone.Count > 0)
            {
                doc.Delete(gone);
            }

            return placed.Where(h => h.Why == null).Select(h => h.Element!).ToList();

            static HangerShape? Shape(Hanger hanger) => FamilyPlacer.MeasureHanger(hanger.Element!);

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

                if (now.Doubt(hanger.Run.Body, s.Unit) is { } doubt)
                {
                    hanger.Notes.Add(doubt);
                }

                hanger.Rod = now.Height;
                hanger.ToStructure = hanger.Underside - now.Top;
            }
        }

        /// <summary>A bar under the run on two rods up to the structure, each hanger one element of the kind solid.</summary>
        private static List<Element> StandIns(CreateItem item, RunScope scope, List<Hanger> hangers)
        {
            var made = new List<Element>();
            foreach (var hanger in hangers)
            {
                scope.StopWhenLate();
                var run = hanger.Run.Body;
                var bottom = hanger.At.Z - HangerShape.Below(run);
                var (bar, thick, rod) = (HangerShape.BarFor(run), 5 * Millimeter, 5 * Millimeter);
                var height = hanger.Underside - bottom;
                double N(double feet) => item.Unit!.FromFeet(feet);
                WireObject Rod(double side) => new WireObject
                {
                    { "shape", "cylinder" }, { "radius", N(rod) }, { "height", N(height + thick) }, { "base", new List<object?> { 0.0, N(side * HangerShape.RodsFor(run)), N(-thick) } },
                };
                var solid = new CreateItem(item.Context, item.Doc, new WireObject
                {
                    { "kind", "solid" },
                    { "name", StandInName },
                    { "category", "OST_GenericModel" },
                    { "points", new List<object?> { new List<object?> { N(hanger.At.X), N(hanger.At.Y), N(bottom) } } },
                    { "rotation", Math.Atan2(run.Along.Y, run.Along.X) * 180 / Math.PI },
                    { "parts", new List<object?> { new WireObject { { "shape", "box" }, { "size", new List<object?> { N(40 * Millimeter), N(bar), N(thick) } }, { "base", new List<object?> { 0.0, 0.0, N(-thick) } } }, Rod(1), Rod(-1) } },
                }, item.Unit);
                hanger.Element = CreateSolidKinds.Handlers["solid"](solid).Single();
                hanger.Rod = height;
                made.Add(hanger.Element);
            }

            item.Notes.Add(made.Count + " stand-ins of simple shapes named '" + StandInName + "' (Generic Models), no family: say so in your report, so that the owner can replace them.");
            return made;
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
                    var stand = line.Hangers.Where(h => h.Why == null || h.HasOne).Select(h => line.Geometry.At(h.At)).ToList();
                    row["spacing_asked"] = unit.Length(line.Spacing);
                    row["largest_gap"] = unit.Length(Gap(stand, line.Geometry.Length));
                    if (line.Row!.Why != null)
                    {
                        row["why_not"] = line.Row.Why + (line.InTheWay == null ? string.Empty : ": " + line.InTheWay);
                    }

                    row["hangers"] = line.Hangers.Select(h => Wire(h, unit)).ToList();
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

            if (hanger.Notes.Count > 0)
            {
                o["notes"] = hanger.Notes;
            }

            return o;
        }

        /// <summary>The longest part without a hanger, among those that were really made.</summary>
        private static double Gap(List<double> places, double length)
        {
            var stops = new List<double> { 0 }.Concat(places).Concat(new[] { length }).ToList();
            return stops.Skip(1).Zip(stops, (b, a) => b - a).Max();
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

            public IEnumerable<HangerLine> Lines => Chain?.Lines ?? new List<HangerLine> { Geometry };

            public double Length => Chain?.Length ?? Geometry.Length;

            /// <summary>Of the rows: chains and what is not by the rule first, then the good lines, then those that need no hanger.</summary>
            public int Order => Chain != null ? 0 : Geometry.IsRiser ? 3 : Between != null ? 4 : IsRight ? 2 : 1;

            public List<Hanger> Hangers { get; } = new List<Hanger>();

            private bool IsRight => Why == null && Row!.Why == null && Hangers.All(h => h.HasOne ? h.OneFits : h.Why == null && h.Notes.Count == 0 && Math.Abs(h.ToStructure) <= SleeveCheck.Tolerance);
        }

        private sealed class Fit
        {
            public Fit(HangerShape shape, bool turnedOver, FoundParameter? rod, FoundParameter? diameter, FoundParameter? width) =>
                (Shape, TurnedOver, Rod, Diameter, Width) = (shape, turnedOver, rod, diameter, width);

            public HangerShape Shape { get; }

            public bool TurnedOver { get; }

            public FoundParameter? Rod { get; }

            public FoundParameter? Diameter { get; }

            public FoundParameter? Width { get; }
        }

        private sealed class Hanger
        {
            public Hanger(HangerRun run, P3 at) => (Run, At) = (run, at);

            public HangerRun Run { get; }

            /// <summary>On the axis of the run.</summary>
            public P3 At { get; }

            public double Underside { get; set; }

            public Element? Host { get; set; }

            public ModelSource? HostSource { get; set; }

            public Element? Element { get; set; }

            /// <summary>From the part that holds the run up to the top.</summary>
            public double Rod { get; set; }

            /// <summary>What is missing between the top and the underside of the structure.</summary>
            public double ToStructure { get; set; }

            public string? Why { get; set; }

            /// <summary>A hanger stood here before the call.</summary>
            public bool HasOne { get; set; }

            public bool OneFits { get; set; }

            public List<string> Notes { get; } = new List<string>();
        }
    }
}
