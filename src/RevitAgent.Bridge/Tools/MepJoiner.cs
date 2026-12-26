namespace RevitAgent.Bridge.Tools
{
    using System;
    using System.Collections.Generic;
    using System.Linq;
    using Autodesk.Revit.DB;
    using Autodesk.Revit.DB.Electrical;
    using Autodesk.Revit.DB.Mechanical;
    using Autodesk.Revit.DB.Plumbing;
    using RevitAgent.Contracts.Bridge.Mep;
    using static RevitAgent.Bridge.Tools.MepElements;

    /// <summary>
    /// What the items of one call share about runs: those that were broken in it, with the runs that were cut off them, and the systems of the
    /// model. A later item that names a broken run by its id, or by the item that made it, means all of it.
    /// </summary>
    internal sealed class MepPieces
    {
        private readonly List<KeyValuePair<long, long>> _cuts = new List<KeyValuePair<long, long>>();
        private readonly Dictionary<bool, List<MepSystem>> _systems = new Dictionary<bool, List<MepSystem>>();

        public int Count => _cuts.Count;

        public void Add(ElementId run, ElementId piece) => _cuts.Add(new KeyValuePair<long, long>(Ids.Of(run), Ids.Of(piece)));

        /// <summary>Forgets the cuts after the first <paramref name="count"/>: they were rolled back.</summary>
        public void BackTo(int count) => _cuts.RemoveRange(count, _cuts.Count - count);

        /// <summary>The ids and everything that was cut off them, in the order of the cuts.</summary>
        public List<long> With(IEnumerable<long> ids)
        {
            var all = ids.Distinct().ToList();
            foreach (var cut in _cuts.Where(c => all.Contains(c.Key)).ToList())
            {
                if (!all.Contains(cut.Value))
                {
                    all.Add(cut.Value);
                }
            }

            return all;
        }

        /// <summary>The system types with the number of their runs before this call; counted once, because a call can have hundreds of routes.</summary>
        public List<MepSystem> Systems(Document doc, bool pipes)
        {
            if (!_systems.TryGetValue(pipes, out var types))
            {
                _systems[pipes] = types = SystemTypes(doc, pipes);
            }

            return types;
        }

        /// <summary>The elements without the pieces of a run that was there before them: such a piece has the sizes of that run and keeps its source.</summary>
        public List<Element> Own(IReadOnlyCollection<Element> elements)
        {
            var ids = new HashSet<long>(elements.Select(e => Ids.Of(e.Id)));
            long First(long id) => _cuts.Where(c => c.Value == id).Select(c => (long?)First(c.Key)).FirstOrDefault() ?? id;
            return elements.Where(e => ids.Contains(First(Ids.Of(e.Id)))).ToList();
        }
    }

    /// <summary>
    /// Makes the joints that <see cref="MepJoints"/> planned: brings the ends to the meeting point, breaks the run that goes through, lets
    /// Revit make the fitting and reads back whether everything is connected. A joint that fails leaves the model as it was.
    /// </summary>
    internal sealed class MepJoiner
    {
        private const double Exact = CreateModelKinds.Millimeter / 100;
        private const double MinLength = 5 * CreateModelKinds.Millimeter; // what must be left of a run

        private readonly CreateItem _item;
        private readonly Document _doc;
        private readonly MepUnits _units;

        public MepJoiner(CreateItem item)
        {
            _item = item;
            _doc = item.Doc;
            _units = Units(item);
        }

        /// <summary>The new fittings.</summary>
        public List<ElementId> Fittings { get; } = new List<ElementId>();

        /// <summary>New runs: what was cut off a broken run, and straight pieces from a connector of equipment.</summary>
        public List<ElementId> Runs { get; } = new List<ElementId>();

        /// <summary>The property tolerance in feet.</summary>
        public static double Tolerance(CreateItem item)
        {
            var tolerance = item.Length("tolerance") ?? MepJoints.DefaultTolerance;
            return tolerance >= 0 ? tolerance : throw ToolArgs.Invalid("'tolerance' must not be negative.");
        }

        /// <summary>The property junction: "tee", "takeoff" or null.</summary>
        public static string? Junction(CreateItem item)
        {
            var word = item.Str("junction")?.ToLowerInvariant();
            return word is null or MepFitting.Tee or MepFitting.Takeoff ? word : throw ToolArgs.Invalid("'junction' must be tee or takeoff (got '" + word + "').");
        }

        /// <summary>The fittings that the call names for joints of the sort <see cref="WantedFor"/>, instead of those that the type of the run uses.</summary>
        public IReadOnlyList<FamilySymbol> Wanted { get; set; } = new FamilySymbol[0];

        public string? WantedFor { get; set; }

        /// <summary>
        /// Makes one joint. Returns why it could not be made, or null. Revit takes the first fitting that the type of the run has for this size
        /// and gives up when it does not fit, for example because it is longer than a short run; here the next ones get their turn.
        /// </summary>
        public string? Make(MepJoint joint)
        {
            var type = joint.Elements.Select(id => _doc.GetElement(Ids.Make(id))).Where(IsRun).Select(e => _doc.GetElement(e.GetTypeId())).OfType<MEPCurveType>().FirstOrDefault(t => MepCatalog.FittingsOf(t) != null);
            var word = MepRouting.Find(joint.Fitting);
            var wanted = word != null && word.Word == WantedFor;
            var failed = new List<(string Name, string Reason)>();
            foreach (var part in Candidates(joint, type, word, wanted))
            {
                if (Try(joint, word, part) is not { } reason)
                {
                    if (failed.Count > 0 && !wanted)
                    {
                        _item.Notes.Add("took '" + Find.TypeName(part!) + "' for the " + joint.Text(_units) + ": '" + failed[0].Name + "', which type '" + type!.Name + "' has before it, did not fit: " + MepRouting.Tried(failed) + ".");
                    }

                    return null;
                }

                failed.Add((part == null ? FirstName(joint, type, word) : Find.TypeName(part), reason));
            }

            var why = MepRouting.Tried(failed);
            return (wanted ? why + ". 'type' is '" + failed[0].Name + "': take another one, or leave it out." : MepCatalog.Advice(type, joint.Fitting, joint.Angle, why))
                + (joint.Apart > 0 ? " Or draw" + MepJoints.Bridge(joint.Ends[0], joint.Ends[1], _units) : string.Empty);
        }

        /// <summary>What to try in turn; null leaves the choice to Revit. Read only as far as something fails.</summary>
        private IEnumerable<FamilySymbol?> Candidates(MepJoint joint, MEPCurveType? type, MepRoutingWord? word, bool wanted)
        {
            if (wanted)
            {
                return Wanted;
            }

            IEnumerable<FamilySymbol?> Others()
            {
                yield return null;
                foreach (var part in type == null || word == null ? new List<FamilySymbol>() : Choices(joint, type, word).Skip(1))
                {
                    yield return part;
                }
            }

            return Others();
        }

        private List<FamilySymbol> Choices(MepJoint joint, MEPCurveType type, MepRoutingWord word) =>
            MepCatalog.Choices(type, word, MepRouting.Group(word, joint.Ends.Select(e => e.Profile.Shape)), Sizes(joint).Max());

        private string FirstName(MepJoint joint, MEPCurveType? type, MepRoutingWord? word) =>
            type == null || word == null || Choices(joint, type, word).FirstOrDefault() is not { } first ? joint.Fitting : Find.TypeName(first);

        private IEnumerable<double> Sizes(MepJoint joint) =>
            joint.Ends.Select(e => e.Profile.Width).Concat(joint.Through.Select(id => _doc.GetElement(Ids.Make(id))).Where(IsRun).Select(e => Nominal((MEPCurve)e).Width));

        private string? Try(MepJoint joint, MepRoutingWord? word, FamilySymbol? part)
        {
            string reason;
            var cuts = _item.Pieces.Count;
            using (var attempt = ModelEdit.Attempt(_doc))
            {
                try
                {
                    var made = Apply(joint, word, part);
                    attempt.Commit();
                    Fittings.AddRange(made.Fittings);
                    Runs.AddRange(made.Runs);
                    _item.Notes.AddRange(made.Notes);
                    _item.Direct.AddRange(made.Direct);
                    return null;
                }
                catch (Autodesk.Revit.Exceptions.ApplicationException ex)
                {
                    reason = ModelEdit.Reason(ex);
                }
                catch (NotJoined ex)
                {
                    reason = ex.Message;
                }

                attempt.RollBack(); // a failed attempt may have cut the runs already
                _item.Pieces.BackTo(cuts);
            }

            return reason;
        }

        private Made Apply(MepJoint joint, MepRoutingWord? word, FamilySymbol? part)
        {
            var at = P(joint.At);
            var made = new Made();
            var members = new List<(ElementId Id, XYZ At)>(); // whose ends meet, in the order that Revit wants
            MEPCurve? main = null;
            foreach (var id in joint.Through)
            {
                main = RunAt(id, at);
                at = Axis(main).Project(at).XYZPoint; // an earlier joint may have moved this run by a few millimetres
                if (joint.Fitting != MepFitting.Takeoff)
                {
                    var rest = Break(main, at);
                    made.Runs.Add(rest);
                    members.Add((main.Id, at));
                    members.Add((rest, at));
                    made.Notes.Add("broke run " + id + " at " + _units.Point(joint.At) + ": the piece behind it is " + Ids.Of(rest) + ".");
                }
            }

            foreach (var end in joint.Ends)
            {
                if (end.IsRun)
                {
                    var run = RunOf(end);
                    if (joint.Apart > 0)
                    {
                        members.Add((run.Id, P(end.At)));
                        continue;
                    }

                    MoveEnd(run, P(end.At), at);
                    members.Add((run.Id, at));
                }
                else if (end.At.To(joint.At) <= MepJoint.Touch)
                {
                    members.Add((Ids.Make(end.Element), at));
                }
                else
                {
                    var like = main ?? joint.Ends.Where(e => e.IsRun).Select(e => (MEPCurve)_doc.GetElement(Ids.Make(e.Element))).First();
                    var riser = AddRun(end, at, like);
                    made.Runs.Add(riser);
                    made.Direct.Add((riser, Ids.Make(end.Element)));
                    members.Add((riser, at));
                    made.Notes.Add("added run " + Ids.Of(riser) + ", " + _units.Num(end.At.To(joint.At)) + " long, from the connector of " + end.Element + " to " + _units.Point(joint.At) + ".");
                }
            }

            _doc.Regenerate();
            var ids = members.Select(m => m.Id).Distinct().ToList();
            var before = ids.ToDictionary(id => id, id => JoinedTo(_doc.GetElement(id)));
            var axes = ids.Select(id => _doc.GetElement(id)).Where(IsRun).ToDictionary(e => e.Id, e => Axis((MEPCurve)e));
            var sizes = axes.Keys.ToDictionary(id => id, id => Nominal((MEPCurve)_doc.GetElement(id)));
            Fit(joint, word, part, members, main, made);
            _doc.Regenerate();
            Slide(joint, ids, made.Notes);
            CheckRuns(joint, axes, sizes, strict: part != null || joint.Apart > 0, made.Notes);

            made.Fittings.AddRange(NewFittings(ids, before));
            var loose = ids.Where(id => !JoinedTo(_doc.GetElement(id)).Any(n => made.Fittings.Contains(n) || ids.Contains(n))).ToList();
            if (loose.Count > 0)
            {
                throw new NotJoined("Revit made the " + joint.Fitting + " but left " + string.Join(", ", loose.Select(Ids.Of)) + " unconnected");
            }

            if (part != null && !made.Fittings.Any(id => _doc.GetElement(id).GetTypeId() == part.Id))
            {
                throw new NotJoined("Revit did not take it");
            }

            if (made.Fittings.Count == 0 && ids.Count == 2)
            {
                made.Direct.Add((ids[0], ids[1]));
            }

            foreach (var end in joint.Ends.Where(e => e.IsRun))
            {
                TellMoved(end, made.Notes);
            }

            return made;
        }

        /// <summary>Lets Revit make the fitting. A <paramref name="part"/> is put before the other fittings of the types of these runs for this moment.</summary>
        private void Fit(MepJoint joint, MepRoutingWord? word, FamilySymbol? part, List<(ElementId Id, XYZ At)> members, MEPCurve? main, Made made)
        {
            var restore = new List<Action>();
            if (part != null && word != null)
            {
                if (!part.IsActive)
                {
                    part.Activate();
                }

                var group = MepRouting.Group(word, joint.Ends.Select(e => e.Profile.Shape));
                var types = members.Select(m => _doc.GetElement(m.Id)).Concat(new Element?[] { main }).Where(IsRun).Select(e => e!.GetTypeId()).Distinct().Select(id => (MEPCurveType)_doc.GetElement(id));
                restore.AddRange(types.Select(t => MepCatalog.PutFirst(t, word, group, part)));
                _doc.Regenerate();
            }

            var create = _doc.Create;
            Connector End(int i) => EndAt(_doc.GetElement(members[i].Id), members[i].At);
            switch (joint.Fitting)
            {
                case MepFitting.Elbow:
                    Turn(End(0), End(1), members[0].At, made.Runs, made.Notes);
                    break;
                case MepFitting.Tee:
                    create.NewTeeFitting(End(0), End(1), End(2));
                    break;
                case MepFitting.Cross:
                    create.NewCrossFitting(End(0), End(1), End(2), End(3));
                    break;
                case MepFitting.Transition:
                    create.NewTransitionFitting(End(0), End(1));
                    break;
                case MepFitting.Takeoff:
                    create.NewTakeoffFitting(End(0), main);
                    break;
                case MepFitting.Union:
                    Unite(End(0), End(1), made.Notes);
                    break;
                default:
                    End(0).ConnectTo(End(1));
                    break;
            }

            restore.ForEach(own => own());
        }

        /// <summary>
        /// Revit puts a transition or union to one side of the place where both ends met, so one run gets longer and the other one shorter by the
        /// length of the fitting. This moves it along the axis until the larger run ends where it did before.
        /// </summary>
        private void Slide(MepJoint joint, List<ElementId> runs, List<string> notes)
        {
            if (!(joint.Fitting is MepFitting.Transition or MepFitting.Union) || joint.Ends.Count != 2 || joint.Ends.Any(e => !e.IsRun))
            {
                return;
            }

            var k = MepInline.Kept(joint.Ends[0].Profile, joint.Ends[1].Profile);
            var (kept, other) = (_doc.GetElement(runs[k]), _doc.GetElement(runs[1 - k]));
            var fitting = JoinedTo(kept).Select(id => _doc.GetElement(id)).FirstOrDefault(e => IsFitting(e) && JoinedTo(e).Contains(other.Id));
            if (fitting == null)
            {
                return; // connected end to end, or with more than one fitting
            }

            var way = P(joint.Ends[k].Out);
            var id = fitting.Id;
            bool Meets(Connector c, ElementId e) => c.IsConnected && c.AllRefs.Cast<Connector>().Any(r => r.Owner.Id == e);
            double? Between(Element e) => Ends(_doc.GetElement(id)).Where(c => Meets(c, e.Id)).Select(c => (double?)c.Origin.DotProduct(way)).FirstOrDefault();
            double Far(Element e) => Ends(e).Where(c => !Meets(c, id)).Select(c => c.Origin.DotProduct(way)).First();
            var (atKept, atOther) = (Between(kept)!.Value, Between(other)!.Value);
            var slide = MepInline.Slide(P(joint.Ends[k].At).DotProduct(way), atKept, atOther, Far(kept), Far(other), CreateModelKinds.MinLength);
            if (slide == null || Math.Abs(slide.Value) < Exact)
            {
                return; // too short for it: the check of the runs says so
            }

            using (var attempt = ModelEdit.Attempt(_doc))
            {
                try
                {
                    ElementTransformUtils.MoveElement(_doc, id, way.Multiply(slide.Value));
                    _doc.Regenerate();
                    if (Between(other) != null && Between(kept) is { } now && Math.Abs(now - atKept - slide.Value) < MepJoint.Touch)
                    {
                        attempt.Commit();
                        return;
                    }
                }
                catch (Autodesk.Revit.Exceptions.ApplicationException)
                {
                    // it stays where Revit put it
                }

                attempt.RollBack();
            }

            notes.Add("the " + joint.Fitting + " " + Ids.Of(id) + " is " + _units.Num(Math.Abs(slide.Value)) + " along the run from where the end of " + Ids.Of(kept.Id) + " was; Revit did not let it be moved.");
        }

        /// <summary>Whether the runs are still runs: not turned round because the fitting is longer, not pulled aside, and of the same size.</summary>
        /// <param name="strict">For a fitting that Revit did not choose itself: one that pulls a run aside is the wrong one.</param>
        private void CheckRuns(MepJoint joint, Dictionary<ElementId, Line> axes, Dictionary<ElementId, MepProfile> sizes, bool strict, List<string> notes)
        {
            foreach (var axis in axes)
            {
                var id = Ids.Of(axis.Key);
                if (!(_doc.GetElement(axis.Key) is MEPCurve run) || Direction(run).DotProduct(axis.Value.Direction) < 0 || Axis(run).Length < CreateModelKinds.MinLength)
                {
                    throw new NotJoined("run " + id + " is shorter than the " + joint.Fitting);
                }

                var aside = new[] { 0, 1 }.Max(i => (V(Axis(run).GetEndPoint(i)) - V(axis.Value.GetEndPoint(0))).Beside(V(axis.Value.Direction)).Length);
                if (strict && aside > MepJoints.DefaultTolerance)
                {
                    throw new NotJoined("it moves run " + id + " " + _units.Num(aside) + " aside");
                }

                if (aside > CreateModelKinds.Millimeter)
                {
                    notes.Add("Revit moved run " + id + " " + _units.Num(aside) + " aside for the " + joint.Fitting + ".");
                }

                if (!Nominal(run).Fits(sizes[axis.Key]))
                {
                    notes.Add("Revit changed the size of run " + id + " from " + sizes[axis.Key].Text(_units) + " to " + Nominal(run).Text(_units) + " for the " + joint.Fitting + ".");
                }
            }
        }

        /// <summary>Tells when a run is longer than before or lies beside its old line. That a fitting takes a piece off its end goes without saying.</summary>
        private void TellMoved(MepEnd end, List<string> notes)
        {
            var id = _item.Pieces.With(new[] { end.Element }).Where(i => IsRun(_doc.GetElement(Ids.Make(i))))
                .OrderByDescending(i => Tip(i).Dot(end.Out)).First();
            Vec Tip(long run) => new[] { 0, 1 }.Select(i => V(Axis((MEPCurve)_doc.GetElement(Ids.Make(run))).GetEndPoint(i))).OrderByDescending(p => p.Dot(end.Out)).First();
            var way = Tip(id) - end.At;
            var (longer, aside) = (way.Dot(end.Out), way.Beside(end.Out).Length);
            if (longer > CreateModelKinds.Millimeter || aside > CreateModelKinds.Millimeter)
            {
                notes.Add("the end of run " + id + " went " + string.Join(" and ", new[]
                {
                    longer > CreateModelKinds.Millimeter ? _units.Num(longer) + " farther" : null,
                    aside > CreateModelKinds.Millimeter ? _units.Num(aside) + " aside" : null,
                }.Where(t => t != null)) + ", to " + _units.Point(Tip(id)) + ".");
            }
        }

        /// <summary>
        /// An elbow. When the two runs have different sizes and Revit makes none for that, a piece of the smaller run gets the size of the
        /// larger one, and with it the elbow, and a transition follows.
        /// </summary>
        private void Turn(Connector first, Connector second, XYZ at, List<ElementId> runs, List<string> notes)
        {
            if (Profile(first).Fits(Profile(second)) || !IsRun(first.Owner) || !IsRun(second.Owner))
            {
                _doc.Create.NewElbowFitting(first, second);
                return;
            }

            if (Profile(first).Shape != Profile(second).Shape)
            {
                throw new NotJoined("the two runs have different shapes (" + Profile(first).Shape + " and " + Profile(second).Shape + ")");
            }

            var firstIsLarge = Profile(first).Width * Profile(first).Height >= Profile(second).Width * Profile(second).Height;
            var large = (MEPCurve)(firstIsLarge ? first : second).Owner;
            var small = (MEPCurve)(firstIsLarge ? second : first).Owner;
            var (size, smaller) = (Nominal(large), Nominal(small));
            using (var attempt = ModelEdit.Attempt(_doc))
            {
                try
                {
                    _doc.Create.NewElbowFitting(EndAt(large, at), EndAt(small, at));
                    _doc.Regenerate();
                    if (EndAt(large, at).IsConnected && EndAt(small, at).IsConnected && Nominal(large).Fits(size) && Nominal(small).Fits(smaller))
                    {
                        attempt.Commit();
                        return;
                    }
                }
                catch (Autodesk.Revit.Exceptions.ApplicationException)
                {
                    // made in two steps below
                }

                attempt.RollBack();
            }

            // Only the piece at the corner changes its size: the other end of the run may be connected already.
            var axis = Axis(small);
            var away = axis.GetEndPoint(0).DistanceTo(at) < axis.GetEndPoint(1).DistanceTo(at) ? axis.Direction : axis.Direction.Negate();
            var largest = Math.Max(size.Width, size.Height);
            var place = at + away.Multiply(Math.Min(3 * largest, axis.Length / 2));
            var rest = Break(small, place);
            runs.Add(rest);
            var pieces = new[] { small, (MEPCurve)_doc.GetElement(rest) }.OrderBy(r => Axis(r).Evaluate(0.5, true).DistanceTo(at)).ToList();
            var (near, far) = (pieces[0], pieces[1]);
            CreateMepRoutes.SetSize(near, size);
            _doc.Regenerate();
            _doc.Create.NewElbowFitting(EndAt(large, at), EndAt(near, at));
            _doc.Regenerate();

            // The transition follows close behind the elbow.
            var close = EndAt(near, at).Origin + away.Multiply(largest / 2);
            if ((place - close).DotProduct(away) > MinLength)
            {
                MoveEnd(near, place, close);
                MoveEnd(far, place, close);
                place = close;
            }

            _doc.Create.NewTransitionFitting(EndAt(near, place), EndAt(far, place));
            notes.Add("the elbow at " + _units.Point(V(at)) + " has " + size.Text(_units) + "; a transition to " + smaller.Text(_units) + " follows it. New piece: " + Ids.Of(rest) + ".");
        }

        /// <summary>A union, or the two ends connected directly when the type has none: they are one line without a gap.</summary>
        private void Unite(Connector first, Connector second, List<string> notes)
        {
            var (a, b, at) = (first.Owner, second.Owner, first.Origin);
            string reason;
            using (var attempt = ModelEdit.Attempt(_doc))
            {
                try
                {
                    _doc.Create.NewUnionFitting(EndAt(a, at), EndAt(b, at));
                    attempt.Commit();
                    return;
                }
                catch (Autodesk.Revit.Exceptions.ApplicationException ex)
                {
                    reason = ModelEdit.Reason(ex);
                }

                attempt.RollBack();
            }

            EndAt(a, at).ConnectTo(EndAt(b, at));
            notes.Add(Ids.Of(a.Id) + " and " + Ids.Of(b.Id) + " are connected end to end without a union: " + reason.TrimEnd('.') + ".");
        }

        // ---- runs ----

        /// <summary>The piece of a run that goes through a point: an earlier joint may have cut the run.</summary>
        private MEPCurve RunAt(long id, XYZ at) =>
            _item.Pieces.With(new[] { id }).Select(i => _doc.GetElement(Ids.Make(i))).Where(IsRun).Cast<MEPCurve>().OrderBy(r => Axis(r).Distance(at)).FirstOrDefault()
            ?? throw new NotJoined("run " + id + " is gone");

        /// <summary>Breaks a run in two and returns the new one. They are not connected at the break.</summary>
        public ElementId Break(MEPCurve run, XYZ at)
        {
            var axis = Axis(run);
            if (Math.Min(axis.GetEndPoint(0).DistanceTo(at), axis.GetEndPoint(1).DistanceTo(at)) < MinLength)
            {
                throw new NotJoined("run " + Ids.Of(run.Id) + " ends there, or an earlier joint has taken that place");
            }

            var rest = run switch
            {
                Pipe => PlumbingUtils.BreakCurve(_doc, run.Id, at),
                Duct => MechanicalUtils.BreakCurve(_doc, run.Id, at),
                _ => Split(run, at),
            };
            if (rest == null || rest == ElementId.InvalidElementId)
            {
                throw new NotJoined("Revit did not break run " + Ids.Of(run.Id));
            }

            _doc.Regenerate();
            _item.Pieces.Add(run.Id, rest);
            SourceStore.Write(new[] { _doc.GetElement(rest) }, SourceStore.Read(run));
            return rest;
        }

        /// <summary>The same for trays and conduits, for which Revit has no such function: a copy takes over the second half and its connection.</summary>
        private ElementId Split(MEPCurve run, XYZ at)
        {
            var (start, end) = (Axis(run).GetEndPoint(0), Axis(run).GetEndPoint(1));
            var far = EndAt(run, end);
            var partner = far.IsConnected ? far.AllRefs.Cast<Connector>().FirstOrDefault(c => c.ConnectorType == ConnectorType.End && c.Owner.Id != run.Id) : null;
            var (owner, place) = (partner?.Owner, partner?.Origin);
            if (partner != null)
            {
                far.DisconnectFrom(partner);
            }

            var copy = (MEPCurve)ElementTransformUtils.CopyElement(_doc, run.Id, XYZ.Zero).Select(id => _doc.GetElement(id)).First(IsRun);
            ((LocationCurve)run.Location).Curve = Line.CreateBound(start, at);
            ((LocationCurve)copy.Location).Curve = Line.CreateBound(at, end);
            _doc.Regenerate();
            if (owner != null)
            {
                EndAt(copy, end).ConnectTo(EndAt(owner, place!));
            }

            return copy.Id;
        }

        /// <summary>The run, or the piece of it, whose free end is the given one.</summary>
        private MEPCurve RunOf(MepEnd end)
        {
            var from = P(end.At);
            return _item.Pieces.With(new[] { end.Element }).Select(i => _doc.GetElement(Ids.Make(i))).Where(IsRun).Cast<MEPCurve>()
                .OrderBy(r => Ends(r).Where(c => !c.IsConnected).Select(c => c.Origin.DistanceTo(from)).DefaultIfEmpty(double.MaxValue).Min()).First();
        }

        /// <summary>Brings the end of a run to a point: along its axis; sideways the whole run when its other end is free, else only this end.</summary>
        public void MoveEnd(MEPCurve run, XYZ from, XYZ to)
        {
            var axis = Axis(run);
            var atStart = axis.GetEndPoint(0).DistanceTo(from) < axis.GetEndPoint(1).DistanceTo(from);
            var (near, far) = atStart ? (axis.GetEndPoint(0), axis.GetEndPoint(1)) : (axis.GetEndPoint(1), axis.GetEndPoint(0));
            if (near.DistanceTo(to) < Exact)
            {
                return;
            }

            var side = P(V(to - far).Beside(V(axis.Direction)));
            if (side.GetLength() > Exact && !EndAt(run, far).IsConnected)
            {
                ElementTransformUtils.MoveElement(_doc, run.Id, side);
                far += side;
            }

            if (far.DistanceTo(to) < MinLength || (to - far).DotProduct(near - far) < 0)
            {
                throw new NotJoined("run " + Ids.Of(run.Id) + " is too short");
            }

            ((LocationCurve)run.Location).Curve = atStart ? Line.CreateBound(to, far) : Line.CreateBound(far, to);
            _doc.Regenerate();
        }

        /// <summary>A new run from a connector that cannot move to a point in front of it, with the size and system of the connector.</summary>
        private ElementId AddRun(MepEnd end, XYZ to, MEPCurve like)
        {
            var from = EndAt(_doc.GetElement(Ids.Make(end.Element)), P(end.At));
            var level = LevelOf(like).Id;
            MEPCurve run;
            switch (like)
            {
                case Pipe:
                    run = Pipe.Create(_doc, like.GetTypeId(), level, from, to);
                    break;
                case Duct:
                    run = Duct.Create(_doc, DuctTypeFor((Duct)like, from.Shape).Id, level, from, to);
                    break;
                default:
                    run = like is Conduit ? Conduit.Create(_doc, like.GetTypeId(), from.Origin, to, level) : CableTray.Create(_doc, like.GetTypeId(), from.Origin, to, level);
                    CreateMepRoutes.SetSize(run, Profile(from));
                    break;
            }

            _doc.Regenerate();
            var start = EndAt(run, P(end.At));
            if (!start.IsConnected)
            {
                start.ConnectTo(EndAt(_doc.GetElement(Ids.Make(end.Element)), P(end.At)));
            }

            return run.Id;
        }

        private DuctType DuctTypeFor(Duct like, ConnectorProfileType shape)
        {
            if (like.DuctType.Shape == shape)
            {
                return like.DuctType;
            }

            var usual = _doc.GetDefaultElementTypeId(ElementTypeGroup.DuctType);
            return Find.Types(_doc, typeClass: typeof(DuctType)).Cast<DuctType>().Where(t => t.Shape == shape).OrderByDescending(t => t.Id == usual).FirstOrDefault()
                ?? throw new NotJoined("the model has no duct type with the shape of the connector (" + shape.ToString().ToLowerInvariant() + ")");
        }

        /// <summary>The level of a run, else the nearest at or below it.</summary>
        public static Level LevelOf(MEPCurve run)
        {
            var levels = CreateModelKinds.Levels(run.Document);
            var z = Axis(run).GetEndPoint(0).Z;
            return run.ReferenceLevel ?? levels.LastOrDefault(l => l.ProjectElevation < z + CreateModelKinds.Millimeter) ?? levels.FirstOrDefault()
                ?? throw ToolArgs.Invalid("The model has no level. Create one first (kind 'level').");
        }

        // ---- what is connected to what ----

        /// <summary>The fitting that joins the members, and the transitions that Revit put beside it.</summary>
        private List<ElementId> NewFittings(List<ElementId> members, Dictionary<ElementId, List<ElementId>> before)
        {
            var known = new HashSet<ElementId>(members.Concat(before.Values.SelectMany(n => n)));
            var found = new List<ElementId>();
            var next = new Queue<ElementId>(members);
            while (next.Count > 0)
            {
                foreach (var id in JoinedTo(_doc.GetElement(next.Dequeue())).Where(n => !known.Contains(n) && IsFitting(_doc.GetElement(n))))
                {
                    known.Add(id);
                    found.Add(id);
                    next.Enqueue(id);
                }
            }

            return found;
        }

        /// <summary>What one attempt made; it counts only when the attempt is kept.</summary>
        private sealed class Made
        {
            public List<ElementId> Fittings { get; } = new List<ElementId>();

            public List<ElementId> Runs { get; } = new List<ElementId>();

            public List<string> Notes { get; } = new List<string>();

            public List<(ElementId A, ElementId B)> Direct { get; } = new List<(ElementId A, ElementId B)>();
        }

        /// <summary>A joint that cannot be made for a reason that this class found itself.</summary>
        internal sealed class NotJoined : Exception
        {
            public NotJoined(string reason)
                : base(reason)
            {
            }
        }
    }
}
