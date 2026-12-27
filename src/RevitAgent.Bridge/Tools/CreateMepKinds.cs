namespace RevitAgent.Bridge.Tools
{
    using System;
    using System.Collections.Generic;
    using System.Linq;
    using Autodesk.Revit.DB;
    using Autodesk.Revit.DB.Mechanical;
    using Autodesk.Revit.DB.Plumbing;
    using RevitAgent.Contracts.Bridge.Mep;
    using RevitAgent.Contracts.Bridge.Wire;
    using RevitAgent.Contracts.Protocol;
    using static RevitAgent.Bridge.Tools.MepElements;

    /// <summary>
    /// The kinds of model_create_elements that make a system out of runs: fitting (joins what meets), inline_part (valve, damper, meter),
    /// insulation, cap and mep_type (a pipe or duct type with its routing preferences).
    /// </summary>
    internal static class CreateMepKinds
    {
        public static readonly Dictionary<string, Func<CreateItem, IEnumerable<Element>>> Handlers = new Dictionary<string, Func<CreateItem, IEnumerable<Element>>>
        {
            { "fitting", MakeFittings },
            { "inline_part", MakeInlinePart },
            { "insulation", MakeInsulation },
            { "cap", MakeCaps },
            { "mep_type", MakeType },
        };

        private const int MaxParts = 300; // every pair of them is compared
        private const double Millimeter = CreateModelKinds.Millimeter;

        // ---- fitting ----

        /// <summary>Joins the elements wherever their ends meet. An end that nothing meets stays open and is in the report; a joint that Revit refuses fails the item.</summary>
        private static IEnumerable<Element> MakeFittings(CreateItem item)
        {
            var doc = item.Doc;
            var units = Units(item);
            var ids = Elements(item, "the elements to join");
            if (ids.Count > MaxParts)
            {
                throw ToolArgs.Invalid(ids.Count + " elements are too many for one item; join at most " + MaxParts + ".");
            }

            // Fittings and insulation of an earlier item are named together with its runs.
            var parts = Parts(doc, ids.Where(id => ids.Count == 1 || Ends(doc.GetElement(id)).Count > 0));
            if (parts.Select(p => p.Id).Distinct().Count() < 2)
            {
                throw ToolArgs.Invalid("a fitting joins two or more elements. " + (parts.Count == 0 ? "None of these has a connector." : OpenEnds(parts, units)));
            }

            var (sort, wanted) = Wanted(item, ids);
            var plan = MepJoints.Plan(parts, MepJoiner.Tolerance(item), MepJoiner.Junction(item) ?? (sort is MepFitting.Tee or MepFitting.Takeoff ? sort : null), units, nominal: sort != MepFitting.Transition);
            if (plan.Joints.Count == 0)
            {
                throw ToolArgs.Invalid(plan.Problems.Count > 0 ? string.Join(" ", plan.Problems.Take(5)) : "no ends of these elements meet. " + OpenEnds(parts, units));
            }

            if (sort != null && !plan.Joints.Any(j => j.Fitting == sort))
            {
                throw ToolArgs.Invalid("'" + Find.TypeName(wanted[0]) + "' is for the sort " + sort + "; these elements need " + string.Join(", ", plan.Joints.Take(5).Select(j => j.Text(units))) + ". Pass a 'type' of that sort, or leave it out.");
            }

            var joiner = new MepJoiner(item) { Wanted = wanted, WantedFor = sort };
            var failed = plan.Joints.Select(j => (Joint: j, Reason: joiner.Make(j))).Where(f => f.Reason != null).Select(f => "no " + f.Joint.Text(units) + ": " + f.Reason).ToList();
            if (failed.Count > 0)
            {
                throw new BridgeToolException(GatewayErrorCodes.Conflict, failed.Count + " of " + plan.Joints.Count + " joints failed. " + string.Join(" ", failed.Take(5)));
            }

            item.Notes.AddRange(plan.Notes);
            item.Notes.AddRange(plan.Problems.Take(20).Select(p => "not joined: " + p));
            item.Around.AddRange(ids);
            StayConnected(item, joiner.Fittings);
            var fittings = joiner.Fittings.Select(id => doc.GetElement(id)).ToList();
            item.ApplySet(fittings);
            if (fittings.Count == 0)
            {
                item.Notes.Add("joined " + plan.Joints.Count + " place(s) without a fitting: the connectors touch.");
            }

            return fittings.Concat(joiner.Runs.Select(id => doc.GetElement(id))).ToList();
        }

        /// <summary>The fitting that 'type' names: one type, or a family, then its types are tried in turn (<see cref="NamedParts"/>). And what it is: elbow, tee...</summary>
        private static (string? Sort, IReadOnlyList<FamilySymbol> Types) Wanted(CreateItem item, List<ElementId> ids)
        {
            if (!item.Has("type"))
            {
                return (null, new FamilySymbol[0]);
            }

            var doc = item.Doc;
            var run = ids.Select(id => doc.GetElement(id)).Where(IsRun).Select(e => doc.GetElement(e.GetTypeId())).OfType<MEPCurveType>().FirstOrDefault(t => MepCatalog.FittingsOf(t) != null)
                ?? throw ToolArgs.Invalid("'type' names the fitting for a pipe, duct, cable tray or conduit; none of these elements is one.");
            var loaded = MepCatalog.Loaded(run, MepRouting.Words.Where(w => w.PartTypes.Count > 0 && w.Word != MepRouting.Cap));
            var name = WireValues.AsString(item.Key("type"));
            var named = loaded.Where(l => string.Equals(l.Symbol.FamilyName, name, StringComparison.OrdinalIgnoreCase)).ToList();
            if (named.Count == 0)
            {
                var one = Find.OneType(loaded.Select(l => l.Symbol), item.Key("type"), "fitting");
                named = loaded.Where(l => l.Symbol.Id == one.Id).ToList();
            }

            return (named[0].Word, named.Select(l => l.Symbol).ToList());
        }

        private static string OpenEnds(List<MepPart> parts, MepUnits units)
        {
            var ends = parts.SelectMany(p => p.Free).ToList();
            return ends.Count == 0 ? "They have no free end." : "Free ends: " + string.Join("; ", ends.Take(12).Select(e => e.Element + " at " + units.Point(e.At) + " looking along " + MepJoints.Direction(e.Out) + ", " + e.Profile.Text(units)
                + (e.System == null ? string.Empty : ", " + e.System))) + (ends.Count > 12 ? " (+" + (ends.Count - 12) + " more)" : string.Empty) + "." + NoEnds(parts);
        }

        /// <summary>The elements without a free end by name: an earlier call has often joined them, and the list of the free ends does not show that.</summary>
        private static string NoEnds(List<MepPart> parts)
        {
            var closed = parts.GroupBy(p => p.Id).Where(p => p.All(e => e.Free.Count == 0)).Select(p => p.Key).ToList();
            return closed.Count == 0 ? string.Empty : " Without a free end, so connected already: " + string.Join(", ", closed.Take(12)) + (closed.Count > 12 ? " (+" + (closed.Count - 12) + " more)" : string.Empty) + ".";
        }

        /// <summary>Asks again before the commit whether the new parts are still there and connected: a later item can undo an earlier one.</summary>
        private static void StayConnected(CreateItem item, IEnumerable<ElementId> made)
        {
            int Connected(ElementId id) => Ends(item.Doc.GetElement(id)).Count(c => c.IsConnected);
            var now = made.ToDictionary(id => id, Connected);
            item.Check = () =>
            {
                var lost = now.Where(p => Connected(p.Key) < p.Value).Select(p => Ids.Of(p.Key)).ToList();
                return lost.Count == 0 ? null : "a later item of this call took away or disconnected " + string.Join(", ", lost) + ".";
            };
        }

        // ---- inline_part ----

        /// <summary>A part in a run: the run is broken, the part turned along it and given its size, and both sides are connected to it.</summary>
        private static IEnumerable<Element> MakeInlinePart(CreateItem item)
        {
            var doc = item.Doc;
            var units = Units(item);
            var types = NamedParts.Of(item);
            var hasHeight = item.Points(1, 1, CreateModelKinds.NoZ)[0].Z != CreateModelKinds.NoZ;
            var point = item.Points(1, 1)[0];
            var tolerance = MepJoiner.Tolerance(item);
            var runs = Elements(item, "the run that the part sits on").Select(id => doc.GetElement(id)).Where(IsRun).Cast<MEPCurve>().ToList();
            var nearest = runs.Select(r => (Run: r, Place: MepInline.Project(V(Axis(r).GetEndPoint(0)), V(Axis(r).GetEndPoint(1)), V(point), hasHeight))).Where(r => r.Place != null)
                .OrderBy(r => r.Place!.Value.Beside).FirstOrDefault();
            if (nearest.Run == null)
            {
                throw ToolArgs.Invalid(runs.Count == 0 ? "'element' must be a straight pipe, duct, cable tray or conduit." : "the run is vertical: give points[0] a z.");
            }

            var run = nearest.Run;
            var (along, beside) = nearest.Place!.Value;
            var axis = Axis(run);
            var start = axis.GetEndPoint(0);
            var way = axis.Direction;
            var at = start + way.Multiply(along);
            item.Place.Points = new List<XYZ> { at };
            if (beside > tolerance + 1e-6)
            {
                throw ToolArgs.Invalid("points[0] is " + units.Num(beside) + " beside run " + Ids.Of(run.Id) + "; the nearest point on it is " + units.Point(V(at)) + ". Pass a point on the run, or a larger 'tolerance'.");
            }

            var domain = Ends(run)[0].Domain;
            var size = Profile(Ends(run)[0]);
            var part = Placed(item, types, run, at, MepJoiner.LevelOf(run), size, domain);
            var symbol = part.Symbol;
            (MepEnd First, MepEnd Second) Sides() => MepInline.Pair(PartEnds(part, domain))
                ?? throw ToolArgs.Invalid("'" + Find.TypeName(symbol) + "' has no two connectors in one line for a " + DomainOf(Ends(run)[0]) + ": it is no in-line part.");
            var line = Sides();
            TurnTo(doc, part, line.Second.At - line.First.At, V(way));
            line = Sides();
            if (size.Shape != MepProfile.RoundShape)
            {
                var twist = MepInline.Twist(V(EndAt(part, P(line.First.At)).CoordinateSystem.BasisX), V(Ends(run)[0].CoordinateSystem.BasisX), V(way));
                Rotate(doc, part, P(line.First.At), way, twist);
            }

            Rotate(doc, part, P(line.First.At), way, (item.Number("rotation") ?? 0) * Math.PI / 180);
            line = Sides();

            // The middle between the two connectors goes to the point, whatever the insertion point of the family is.
            var middle = (line.First.At + line.Second.At) * 0.5;
            ElementTransformUtils.MoveElement(doc, part.Id, at - P(middle));
            doc.Regenerate();
            line = Sides();
            var (before, after) = (Math.Max(0, (V(at) - line.First.At).Dot(V(way))), Math.Max(0, (line.Second.At - V(at)).Dot(V(way))));
            if ((line.First.At - V(at)).Beside(V(way)).Length > Millimeter || (line.Second.At - V(at)).Beside(V(way)).Length > Millimeter)
            {
                throw new BridgeToolException(GatewayErrorCodes.Conflict, "Revit did not let '" + Find.TypeName(symbol) + "' be turned into the line of run " + Ids.Of(run.Id) + ": its family may be fixed upright or need a host.");
            }

            if (MepInline.NoRoom("'" + Find.TypeName(symbol) + "'", axis.Length, along, before, after, units) is { } tight)
            {
                throw ToolArgs.Invalid(tight);
            }

            var joiner = new MepJoiner(item);
            var (front, back) = Halves(doc, run, joiner, at, way);
            joiner.MoveEnd(front, at, P(line.First.At));
            joiner.MoveEnd(back, at, P(line.Second.At));
            var transitions = new List<Element>();
            foreach (var (half, end) in new[] { (front, line.First), (back, line.Second) })
            {
                transitions.AddRange(Join(item, half, part, P(end.At)));
            }

            doc.Regenerate();
            var open = new[] { line.First, line.Second }.Where(e => !EndAt(part, P(e.At)).IsConnected).ToList();
            if (open.Count > 0)
            {
                throw new BridgeToolException(GatewayErrorCodes.Conflict, "'" + Find.TypeName(symbol) + "' is not connected at " + string.Join(" and ", open.Select(e => units.Point(e.At))) + ".");
            }

            var rest = front.Id == run.Id ? back : front;
            item.Notes.Add("broke run " + Ids.Of(run.Id) + ": the other piece is " + Ids.Of(rest.Id) + ". Both are connected to the part.");
            item.Around.AddRange(new[] { front.Id, back.Id });
            item.ApplySet(new[] { part });
            StayConnected(item, new[] { part.Id });
            return new Element[] { part, rest }.Concat(transitions).ToList();
        }

        /// <summary>
        /// Connects a run with a part of the same size, or of the same nominal size: a 1" valve on DN 25 goes directly on the pipe, and where Revit
        /// refuses that, with a transition. Returns the transitions; the notes tell what was done.
        /// </summary>
        private static List<Element> Join(CreateItem item, MEPCurve run, FamilyInstance part, XYZ at)
        {
            var (doc, units) = (item.Doc, Units(item));
            var (size, own) = (Profile(EndAt(run, at)), Profile(EndAt(part, at)));
            if (own.Fits(size))
            {
                EndAt(run, at).ConnectTo(EndAt(part, at));
                return new List<Element>();
            }

            var before = JoinedTo(run);
            List<Element> New() => JoinedTo(run).Except(before).Where(id => id != part.Id).Select(id => doc.GetElement(id)).Where(IsFitting).ToList();
            var refused = "Revit left them unconnected or changed a size";
            using (var attempt = ModelEdit.Attempt(doc))
            {
                try
                {
                    EndAt(run, at).ConnectTo(EndAt(part, at));
                    doc.Regenerate();
                    if (EndAt(part, at).IsConnected && Profile(EndAt(run, at)).Fits(size))
                    {
                        attempt.Commit();
                        item.Notes.Add("the part has " + own.Text(units) + ", the run " + size.Text(units) + ": one nominal size, " + MepNominal.Name(own.Width, size.Width) + ", connected directly.");
                        return New();
                    }
                }
                catch (Autodesk.Revit.Exceptions.ApplicationException ex)
                {
                    refused = ModelEdit.Reason(ex);
                }

                attempt.RollBack();
            }

            try
            {
                doc.Create.NewTransitionFitting(EndAt(run, at), EndAt(part, at));
                doc.Regenerate();
            }
            catch (Autodesk.Revit.Exceptions.ApplicationException ex)
            {
                throw new BridgeToolException(GatewayErrorCodes.Conflict, "'" + Find.TypeName(part.Symbol) + "' has " + own.Text(units) + " and the run " + size.Text(units) + ", one nominal size, but Revit connected them neither directly ("
                    + refused + ") nor with a transition (" + ModelEdit.Reason(ex) + "). Use a type of " + size.Text(units) + ".");
            }

            var made = New();
            item.Notes.Add("the part has " + own.Text(units) + ", the run " + size.Text(units) + ": one nominal size, " + MepNominal.Name(own.Width, size.Width) + ". Revit did not connect them directly (" + refused + "), so transition "
                + string.Join(", ", made.Select(e => Ids.Of(e.Id))) + " is between them.");
            return made;
        }

        /// <summary>Breaks a run; the piece on the side of its start comes first.</summary>
        private static (MEPCurve Front, MEPCurve Back) Halves(Document doc, MEPCurve run, MepJoiner joiner, XYZ at, XYZ way)
        {
            var rest = (MEPCurve)doc.GetElement(joiner.Break(run, at));
            double Middle(MEPCurve half) => (Axis(half).Evaluate(0.5, true) - at).DotProduct(way);
            return Middle(run) < Middle(rest) ? (run, rest) : (rest, run);
        }

        // ---- a family instance on a run ----

        /// <summary>The first of the named types that takes the size of the run.</summary>
        /// <param name="run">Its type says which of several is meant; null when the part goes on no run.</param>
        private static FamilyInstance Placed(CreateItem item, IReadOnlyList<FamilySymbol> types, MEPCurve? run, XYZ at, Level level, MepProfile size, Domain domain)
        {
            if (types.Count == 1)
            {
                Activate(types[0]);
                return Placed(item, types[0], at, level, size, domain, nominal: true);
            }

            BridgeToolException? first = null;
            var routed = NamedParts.Routed(item, run == null ? null : item.Doc.GetElement(run.GetTypeId()) as MEPCurveType, types[0], size);
            var turns = NamedParts.InTurn(item, types, routed, size.Width).ToList();

            // A type of exactly the size of the run goes before one that only has the same nominal size.
            foreach (var (type, nominal) in new[] { false, true }.Take(domain == Domain.DomainPiping ? 2 : 1).SelectMany(n => turns.Select(t => (t, n))))
            {
                using (var attempt = ModelEdit.Attempt(item.Doc))
                {
                    try
                    {
                        Activate(type);
                        var part = Placed(item, type, at, level, size, domain, nominal);
                        attempt.Commit();
                        NamedParts.Tell(item, types, type, routed);
                        return part;
                    }
                    catch (BridgeToolException ex)
                    {
                        first ??= ex;
                    }

                    attempt.RollBack();
                }
            }

            throw new BridgeToolException(first!.Code, first.Message + " The other types of the family do not fit either: " + string.Join(", ", types.Select(t => t.Name)) + ".");
        }

        private static void Activate(FamilySymbol symbol)
        {
            if (!symbol.IsActive)
            {
                symbol.Activate();
                symbol.Document.Regenerate();
            }
        }

        /// <summary>A new instance whose connectors have the size of the run. A family without a size that can change must have it already.</summary>
        /// <param name="nominal">Whether the same nominal size of a pipe will do: 1" for DN 25.</param>
        private static FamilyInstance Placed(CreateItem item, FamilySymbol symbol, XYZ at, Level level, MepProfile size, Domain domain, bool nominal)
        {
            var doc = item.Doc;
            var units = Units(item);
            var part = doc.Create.NewFamilyInstance(new XYZ(at.X, at.Y, at.Z - level.ProjectElevation), symbol, level, Autodesk.Revit.DB.Structure.StructuralType.NonStructural)
                ?? throw new BridgeToolException(GatewayErrorCodes.Conflict, "Revit did not place '" + Find.TypeName(symbol) + "' and gave no reason.");
            doc.Regenerate();
            var ends = Ends(part).Where(c => c.Domain == domain).ToList();
            if (ends.Count == 0)
            {
                throw ToolArgs.Invalid("'" + Find.TypeName(symbol) + "' has no connector for this run.");
            }

            foreach (var id in ends.Select(c => c.Id).ToList())
            {
                Resize(part.MEPModel.ConnectorManager.Lookup(id), size);
                doc.Regenerate();
            }

            bool Fits(MepProfile p) => p.Fits(size) || (nominal && domain == Domain.DomainPiping && MepNominal.IsPair(p, size));
            var profiles = Ends(part).Where(c => c.Domain == domain).Select(Profile).ToList();
            var other = profiles.FirstOrDefault(p => !Fits(p));
            return other == null || (profiles.Count > 2 && profiles.Count(Fits) >= 2)
                ? part
                : throw ToolArgs.Invalid("'" + Find.TypeName(symbol) + "' has a connector of " + other.Text(units) + ", the run " + size.Text(units)
                    + ", and Revit did not let the size of the part be changed. Use a type of that size, or make one with kind family_type.");
        }

        /// <summary>Works only when the size of the connector is tied to a parameter of the instance; the caller compares afterwards.</summary>
        private static void Resize(Connector connector, MepProfile size)
        {
            if (Profile(connector).Fits(size))
            {
                return;
            }

            try
            {
                if (connector.Shape == ConnectorProfileType.Round && size.Shape == MepProfile.RoundShape)
                {
                    connector.Radius = size.Width / 2;
                }
                else if (connector.Shape != ConnectorProfileType.Round && size.Shape != MepProfile.RoundShape)
                {
                    connector.Width = size.Width;
                    connector.Height = size.Height;
                }
            }
            catch (Autodesk.Revit.Exceptions.ApplicationException)
            {
                // the size belongs to the type
            }
        }

        internal static List<MepEnd> PartEnds(FamilyInstance part, Domain domain) =>
            Ends(part).Where(c => c.Domain == domain).OrderBy(c => c.Id).Select(c => new MepEnd(Ids.Of(part.Id), V(c.Origin), V(c.CoordinateSystem.BasisZ), Profile(c), false)).ToList();

        private static void TurnTo(Document doc, FamilyInstance part, Vec from, Vec to)
        {
            var (axis, angle) = MepInline.Turn(from, to);
            Rotate(doc, part, Ends(part)[0].Origin, P(axis), angle);
        }

        private static void Rotate(Document doc, FamilyInstance part, XYZ center, XYZ axis, double angle)
        {
            if (Math.Abs(angle) > 1e-6)
            {
                ElementTransformUtils.RotateElement(doc, part.Id, Line.CreateUnbound(center, axis), angle);
                doc.Regenerate();
            }
        }

        // ---- insulation ----

        /// <summary>Insulation on pipes and ducts and on the fittings and accessories connected to them.</summary>
        private static IEnumerable<Element> MakeInsulation(CreateItem item)
        {
            var doc = item.Doc;
            var thickness = item.Length("thickness") ?? throw ToolArgs.Invalid("Missing 'thickness' of the insulation.");
            if (thickness <= 0 || !InsulationLiningBase.IsValidThickness(thickness))
            {
                throw ToolArgs.Invalid("'thickness' " + Units(item).Num(thickness) + " is not valid for insulation.");
            }

            var named = Elements(item, "the pipes or ducts").Select(id => doc.GetElement(id)).ToList();
            var others = named.OfType<MEPCurve>().SelectMany(Ends).Where(c => c.IsConnected).SelectMany(c => c.AllRefs.Cast<Connector>()).Select(c => c.Owner)
                .Where(e => IsFitting(e) && !named.Any(n => n.Id == e.Id)).GroupBy(e => e.Id).Select(g => g.First()).ToList();
            var hosts = named.Concat(others).Select(e => (Element: e, Pipe: Ends(e).Any(c => c.Domain == Domain.DomainPiping), Duct: Ends(e).Any(c => c.Domain == Domain.DomainHvac)))
                .Where(h => (h.Pipe || h.Duct) && (h.Element is MEPCurve || IsFitting(h.Element))).ToList();
            if (hosts.Count == 0)
            {
                throw ToolArgs.Invalid("none of these elements is a pipe, a duct or a fitting of one: nothing else takes insulation.");
            }

            var pipeType = hosts.Any(h => h.Pipe) ? TypeFor<PipeInsulationType>(item, "pipe insulation type") : ElementId.InvalidElementId;
            var ductType = hosts.Any(h => !h.Pipe) ? TypeFor<DuctInsulationType>(item, "duct insulation type") : ElementId.InvalidElementId;
            var made = new List<Element>();
            var had = new List<long>();
            foreach (var host in hosts)
            {
                var id = host.Element.Id;
                if (InsulationLiningBase.GetInsulationIds(doc, id).Count > 0)
                {
                    had.Add(Ids.Of(id));
                }
                else
                {
                    made.Add(host.Pipe ? PipeInsulation.Create(doc, id, pipeType, thickness) : DuctInsulation.Create(doc, id, ductType, thickness));
                }
            }

            item.Notes.Add("insulated " + made.Count + " element(s)" + (others.Count > 0 ? ", " + others.Count + " of them fittings and accessories connected to the runs" : string.Empty) + ".");
            if (MepInsulation.Without(named.Where(e => !hosts.Any(h => h.Element.Id == e.Id)).Select(e => (Ids.Of(e.Id), e.Category?.Name ?? e.GetType().Name, e is InsulationLiningBase))) is { } without)
            {
                item.Notes.Add(without);
            }

            if (had.Count > 0)
            {
                item.Notes.Add("already insulated and left as they are: " + string.Join(", ", had.Take(20)) + (had.Count > 20 ? " (+" + (had.Count - 20) + " more)" : string.Empty)
                    + ". Change their insulation with model_set_values (Insulation Thickness of the insulation element).");
            }

            return made;
        }

        private static ElementId TypeFor<T>(CreateItem item, string what)
            where T : ElementType
        {
            var types = Find.Types(item.Doc, typeClass: typeof(T)).OrderBy(t => t.Name, StringComparer.OrdinalIgnoreCase).ToList();
            if (types.Count == 0)
            {
                throw new BridgeToolException(GatewayErrorCodes.NotFound, "The model has no " + what + ". It comes with a project template; it cannot be made from nothing.");
            }

            if (item.Has("type"))
            {
                return Find.OneType(types, item.Key("type"), what).Id;
            }

            item.Notes.Add("type not given: used '" + types[0].Name + "'" + (types.Count > 1 ? " (also: " + string.Join(", ", types.Skip(1).Take(10).Select(t => "'" + t.Name + "'")) + ")" : string.Empty) + ".");
            return types[0].Id;
        }

        // ---- cap ----

        /// <summary>Caps on the open ends of the elements, or only on the ends nearest to points.</summary>
        private static IEnumerable<Element> MakeCaps(CreateItem item)
        {
            var doc = item.Doc;
            var units = Units(item);
            var ids = Elements(item, "the elements with open ends");
            var open = Parts(doc, ids.Where(id => ids.Count == 1 || Ends(doc.GetElement(id)).Count > 0)).SelectMany(p => p.Free).ToList();
            if (item.Has("points"))
            {
                var tolerance = MepJoiner.Tolerance(item);
                open = item.Points(1).Select(p => open.OrderBy(e => e.At.To(V(p))).FirstOrDefault(e => e.At.To(V(p)) <= tolerance + 1e-6)
                    ?? throw ToolArgs.Invalid("no open end at " + units.Point(V(p)) + ". " + (open.Count == 0 ? "All ends are connected." : "Nearest: " + units.Point(open.OrderBy(e => e.At.To(V(p))).First().At) + "."))).Distinct().ToList();
            }

            if (open.Count == 0)
            {
                throw ToolArgs.Invalid("these elements have no open end.");
            }

            var given = item.Has("type") ? NamedParts.Of(item) : null;
            var made = new List<Element>();
            if (given == null && !item.Has("points"))
            {
                foreach (var pipe in open.GroupBy(e => e.Element).Select(g => doc.GetElement(Ids.Make(g.Key))).Where(e => e is Pipe).ToList())
                {
                    made.AddRange(CapPipe(doc, pipe));
                }

                open = open.Where(e => !EndAt(doc.GetElement(Ids.Make(e.Element)), P(e.At)).IsConnected).ToList();
            }

            foreach (var end in open)
            {
                var owner = doc.GetElement(Ids.Make(end.Element));
                var like = owner as MEPCurve ?? Ends(owner).Where(c => c.IsConnected).SelectMany(c => c.AllRefs.Cast<Connector>()).Select(c => c.Owner).OfType<MEPCurve>().FirstOrDefault();
                var type = like == null ? null : doc.GetElement(like.GetTypeId()) as MEPCurveType;
                var word = MepRouting.Find(MepRouting.Cap)!;
                var types = given ?? (type == null ? new List<FamilySymbol>() : MepCatalog.InType(type, word).OfType<FamilySymbol>().Take(1).ToList());
                made.Add(types.Count > 0 ? Cap(item, types, owner, end, like) : throw ToolArgs.Invalid(type == null
                    ? "element " + end.Element + " is connected to no run whose type names a cap: pass a cap family type as 'type'."
                    : MepCatalog.Advice(type, MepRouting.Cap, 0, "no cap for the open end of " + end.Element) + " Or pass a loaded cap as 'type'."));
            }

            item.Notes.Add("capped " + made.Count + " open end(s).");
            item.Around.AddRange(ids);
            StayConnected(item, made.Select(m => m.Id));
            return made;
        }

        /// <summary>Revit's own way to cap a pipe, with the cap of its type; none when it cannot, then the cap is placed like any other part.</summary>
        private static List<Element> CapPipe(Document doc, Element pipe)
        {
            List<ElementId> Fittings() => Ends(pipe).Where(c => c.IsConnected).SelectMany(c => c.AllRefs.Cast<Connector>()).Select(c => c.Owner).Where(IsFitting).Select(e => e.Id).Distinct().ToList();
            using (var attempt = ModelEdit.Attempt(doc))
            {
                try
                {
                    var before = Fittings();
                    PlumbingUtils.PlaceCapOnOpenEnds(doc, pipe.Id, ElementId.InvalidElementId);
                    doc.Regenerate();
                    if (Ends(pipe).All(c => c.IsConnected))
                    {
                        attempt.Commit();
                        return Fittings().Except(before).Select(id => doc.GetElement(id)).ToList();
                    }
                }
                catch (Autodesk.Revit.Exceptions.ApplicationException)
                {
                    // the caller finds the cap itself, or says that the type has none
                }

                attempt.RollBack();
                return new List<Element>();
            }
        }

        /// <param name="run">The run that ends here, or the one that is connected to the fitting that does.</param>
        private static Element Cap(CreateItem item, IReadOnlyList<FamilySymbol> types, Element owner, MepEnd end, MEPCurve? run)
        {
            var doc = item.Doc;
            var at = P(end.At);
            var domain = EndAt(owner, at).Domain;
            var level = (run == null ? null : MepJoiner.LevelOf(run)) ?? doc.GetElement(owner.LevelId) as Level ?? CreateModelKinds.Levels(doc).FirstOrDefault() ?? throw ToolArgs.Invalid("The model has no level.");
            var cap = Placed(item, types, run, at, level, end.Profile, domain);
            TurnTo(doc, cap, PartEnds(cap, domain)[0].Out, -end.Out);
            var mouth = PartEnds(cap, domain)[0];
            if (end.Profile.Shape != MepProfile.RoundShape)
            {
                var twist = MepInline.Twist(V(EndAt(cap, P(mouth.At)).CoordinateSystem.BasisX), V(EndAt(owner, at).CoordinateSystem.BasisX), end.Out);
                Rotate(doc, cap, P(mouth.At), P(end.Out), twist);
                mouth = PartEnds(cap, domain)[0];
            }

            ElementTransformUtils.MoveElement(doc, cap.Id, at - P(mouth.At));
            doc.Regenerate();
            EndAt(owner, at).ConnectTo(EndAt(cap, at));
            doc.Regenerate();
            if (MepNominal.IsPair(mouth.Profile, end.Profile))
            {
                item.Notes.Add("the cap has " + mouth.Profile.Text(Units(item)) + ", the end " + end.Profile.Text(Units(item)) + ": one nominal size, " + MepNominal.Name(mouth.Profile.Width, end.Profile.Width) + ".");
            }

            return EndAt(cap, at).IsConnected
                ? cap
                : throw new BridgeToolException(GatewayErrorCodes.Conflict, "'" + Find.TypeName(cap.Symbol) + "' did not connect to the open end of " + end.Element + " at " + Units(item).Point(end.At) + ".");
        }

        // ---- mep_type ----

        /// <summary>
        /// A pipe, duct, cable tray or conduit type with its own routing preferences, copied from another one. A type that has the name already
        /// gets the preferences, so that a call can be repeated or a type repaired.
        /// </summary>
        private static IEnumerable<Element> MakeType(CreateItem item)
        {
            var doc = item.Doc;
            item.Pieces.Front.GiveBackAll(); // or a copy would get a fitting that is first only for the moment
            var types = Find.Types(doc).OfType<MEPCurveType>().Where(t => MepCatalog.FittingsOf(t) != null).ToList();
            var source = (MEPCurveType)Find.OneType(types, item.ReqKey("type"), "pipe, duct, cable tray or conduit type");
            var name = item.ReqStr("name");
            var routing = item.Key("routing") as WireObject ?? (item.Has("routing") ? throw ToolArgs.Invalid("'routing' must be an object {part: type name or id}.") : new WireObject());
            if (item.Has("routing") && MepRouting.Problem(routing.Keys) is { } problem)
            {
                throw ToolArgs.Invalid(problem + ".");
            }

            var type = types.FirstOrDefault(t => t.GetType() == source.GetType() && string.Equals(t.Name, name, StringComparison.OrdinalIgnoreCase));
            item.Notes.Add(type == null ? "copied '" + Find.TypeName(source) + "'." : "'" + Find.TypeName(type) + "' (id " + Ids.Of(type.Id) + ") was in the model: changed its routing.");
            type ??= (MEPCurveType)source.Duplicate(name);
            foreach (var entry in routing)
            {
                var word = MepRouting.Find(entry.Key)!;
                var chosen = (entry.Value as List<object?> ?? new List<object?> { entry.Value }).Select(key => Part(type, word, key)).ToList();
                Route(type, word, chosen);
                item.Place.Routing.Add((word, chosen.Select(MepCatalog.Name).ToList()));
            }

            if (MepJoiner.Junction(item) is { } junction)
            {
                Prefer(type, junction);
            }

            doc.Regenerate(); // later items of the same call use this type
            item.Pieces.Takes.Clear();
            item.Pieces.Refused.Clear();
            var parts = MepRouting.Words.Where(w => MepCatalog.UsesRouting(type) ? w.PartTypes.Count > 0 || type is PipeType : MepCatalog.ParameterFor(type, w) != null).Select(w => (w.Word, Names: MepCatalog.InType(type, w).Select(MepCatalog.Name).ToList())).ToList();
            item.Notes.Add("routing: " + string.Join(", ", parts.Where(p => p.Names.Count > 0).Select(p => p.Word + " '" + string.Join("' then '", p.Names) + "'"))
                + (parts.Any(p => p.Names.Count == 0) ? "; without: " + string.Join(", ", parts.Where(p => p.Names.Count == 0).Select(p => p.Word)) : string.Empty) + ".");
            return new[] { type };
        }

        private static Element Part(MEPCurveType type, MepRoutingWord word, object? key)
        {
            var doc = type.Document;
            if (word.Word == MepRouting.Segment)
            {
                return type is PipeType
                    ? Find.One(new FilteredElementCollector(doc).OfClass(typeof(PipeSegment)).Cast<PipeSegment>(), key, "pipe segment", s => s.Name)
                    : throw ToolArgs.Invalid("Only a pipe type has a segment.");
            }

            var loaded = MepCatalog.Loaded(type, word);
            if (loaded.Count == 0)
            {
                throw new BridgeToolException(GatewayErrorCodes.NotFound, "The model has no family that can be the " + word.Word + " of '" + Find.TypeName(type) + "' (part type " + string.Join(", ", word.PartTypes)
                    + "). Find one with family_search and load it with kind family.");
            }

            var symbol = (FamilySymbol)Find.OneType(loaded, key, word.Word);
            Activate(symbol);
            return symbol;
        }

        /// <summary>Replaces the parts of one sort; the first one is tried first, for all sizes.</summary>
        private static void Route(MEPCurveType type, MepRoutingWord word, List<Element> parts)
        {
            if (!MepCatalog.UsesRouting(type))
            {
                if (!(MepCatalog.ParameterFor(type, word) is { IsReadOnly: false } parameter && parameter.Set(parts[0].Id)))
                {
                    throw ToolArgs.Invalid("'" + Find.TypeName(type) + "' takes no " + word.Word + ".");
                }

                return;
            }

            var routing = type.RoutingPreferenceManager;
            var group = (RoutingPreferenceRuleGroupType)Enum.Parse(typeof(RoutingPreferenceRuleGroupType), word.Group);
            for (var i = 0; i < parts.Count; i++)
            {
                var rule = new RoutingPreferenceRule(parts[i].Id, string.Empty);
                rule.AddCriterion(PrimarySizeCriterion.All());
                routing.AddRule(group, rule, i);
            }

            // The old ones go last: a type is never without a segment.
            for (var i = routing.GetNumberOfRules(group) - 1; i >= parts.Count; i--)
            {
                if (type.Document.GetElement(routing.GetRule(group, i).MEPPartId) is not { } old || MepCatalog.Is(old, word))
                {
                    routing.RemoveRule(group, i);
                }
            }
        }

        private static void Prefer(MEPCurveType type, string junction)
        {
            if (!MepCatalog.UsesRouting(type))
            {
                throw ToolArgs.Invalid("'junction' is for pipe and duct types.");
            }

            type.RoutingPreferenceManager.PreferredJunctionType = junction == MepFitting.Takeoff ? PreferredJunctionType.Tap : PreferredJunctionType.Tee;
        }

        /// <summary>The elements that an item names, with the pieces that earlier items cut off them.</summary>
        private static List<ElementId> Elements(CreateItem item, string what)
        {
            var ids = item.Pieces.With(item.IdList("element"));
            return ids.Count > 0
                ? ids.Select(id => Find.ById(item.Doc, id, "element").Id).ToList()
                : throw ToolArgs.Invalid("Missing 'element' (ids) or 'element_items' (indexes of earlier items): " + what + ".");
        }
    }
}
