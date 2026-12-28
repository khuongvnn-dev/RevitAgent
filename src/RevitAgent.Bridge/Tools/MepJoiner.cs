namespace RevitAgent.Bridge.Tools
{
    using System;
    using System.Collections.Generic;
    using System.Linq;
    using System.Runtime.InteropServices;
    using Autodesk.Revit.DB;
    using Autodesk.Revit.DB.Electrical;
    using Autodesk.Revit.DB.Mechanical;
    using Autodesk.Revit.DB.Plumbing;
    using RevitAgent.Contracts.Bridge.Mep;
    using RevitAgent.Contracts.Bridge.Wire;
    using static RevitAgent.Bridge.Tools.MepElements;

    /// <summary>
    /// What the items of one call share about runs: those that were broken in it, with the runs that were cut off them, and the systems of the
    /// model. A later item that names a broken run by its id, or by the item that made it, means all of it.
    /// </summary>
    internal sealed class MepPieces
    {
        private readonly List<KeyValuePair<long, long>> _cuts = new List<KeyValuePair<long, long>>();
        private readonly Dictionary<bool, List<MepSystem>> _systems = new Dictionary<bool, List<MepSystem>>();

        public MepPieces(MepFlowReader? network = null) => Network = network;

        /// <summary>What was read about the flow before the call changed anything.</summary>
        public MepFlowReader? Network { get; }

        public int Count => _cuts.Count;

        /// <summary>What a fitting takes of its runs, by everything it depends on; a call often has many joints of one kind. Cleared when a type changes.</summary>
        public Dictionary<string, double[]> Takes { get; } = new Dictionary<string, double[]>(StringComparer.Ordinal);

        /// <summary>By the same keys why Revit made none even on long runs.</summary>
        public Dictionary<string, string> Refused { get; } = new Dictionary<string, string>(StringComparer.Ordinal);

        /// <summary>The fittings that stand first in the types for the joints of this call.</summary>
        public MepFront Front { get; } = new MepFront();

        /// <summary>How often the types of the parts stand in the model.</summary>
        public PartsInUse Uses { get; } = new PartsInUse();

        /// <summary>The tees whose branch had to bend to one side without anything that tells which, each with the run on that side and the notes of its item.</summary>
        public List<(long Tee, long Run, List<string> Notes)> NoReason { get; } = new List<(long Tee, long Run, List<string> Notes)>();

        /// <summary>Whether a network of this call has a tap: then its systems are read once more after the commit (<see cref="MepLeftoverSystems"/>).</summary>
        public bool Taps { get; set; }

        /// <summary>The systems that a joint left behind, each with why it was not deleted; null when that was tried.</summary>
        public Dictionary<long, string?> KeptSystems { get; } = new Dictionary<long, string?>();

        /// <summary>The end of the call: the types get their rules back, and the items with tees of an uncertain side get one note for all of them.</summary>
        public void Finish()
        {
            Front.GiveBackAll();
            if (MepFit.NoReason(NoReason.Select(t => (t.Tee, t.Run)).ToList()) is { } note)
            {
                foreach (var notes in NoReason.Select(t => t.Notes).Distinct())
                {
                    notes.Add(note);
                }
            }

            NoReason.Clear(); // a call with rooms after new walls ends twice
        }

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
        private const double ProbeLength = 3000 * CreateModelKinds.Millimeter; // of the runs on which a fitting is measured

        private readonly CreateItem _item;
        private readonly Document _doc;
        private readonly MepUnits _units;
        private string _lengths = string.Empty; // of the runs of the joint in hand, for the message about a native error
        private bool _refused; // the last attempt failed on long copies of the runs already: not for want of room
        private bool _misfit; // the last attempt made a fitting whose sizes are not those of what it is joined to
        private bool _anySize; // this attempt takes such a fitting: nothing better can be made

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
            var types = joint.Elements.Select(id => _doc.GetElement(Ids.Make(id))).Where(IsRun).Select(e => _doc.GetElement(e.GetTypeId())).OfType<MEPCurveType>().Where(t => MepCatalog.FittingsOf(t) != null)
                .GroupBy(t => t.Id).Select(g => g.First()).ToList();
            var type = types.FirstOrDefault();
            var word = MepRouting.Find(joint.Fitting);
            var wanted = word != null && word.Word == WantedFor;
            var failed = new List<(string Name, string Reason)>();
            var bent = new List<(FamilySymbol? Part, int Failed)>(); // refused for the angle: a small one between the tee and a run is the last resort
            var odd = new List<FamilySymbol?>(); // of another size than the runs in every order of the ends: only when nothing else can be made
            var routed = wanted && Wanted.Count > 1 ? types.SelectMany(t => Choices(joint, t, word!)).ToList() : new List<FamilySymbol>();
            void Took(FamilySymbol? part)
            {
                if (wanted)
                {
                    NamedParts.Tell(_item, Wanted, part!, routed);
                }
                else if (failed.Count > 0 && part != null)
                {
                    _item.Notes.Add("took '" + Find.TypeName(part) + "' for the " + joint.Text(_units) + ": '" + failed[0].Name + "', which type '" + type!.Name + "' has before it, did not fit: " + MepRouting.Tried(failed) + ".");
                }
            }

            foreach (var part in wanted ? NamedParts.InTurn(_item, Wanted, routed, Sizes(joint).Max()) : Candidates(joint, type, word))
            {
                (_refused, _misfit) = (false, false);
                var reason = Prefer(joint, types, word, part) ?? MakeInOrder(joint, part);
                if (reason != null && _misfit)
                {
                    odd.Add(part);
                }

                if (reason != null && _refused && MepSkew.Applies(joint))
                {
                    var skewed = Try(joint, () => ApplySkew(joint, part, kinks: false));
                    reason = skewed == null ? null : reason.TrimEnd('.') + "; " + skewed;
                    bent.Add((part, failed.Count));
                }

                if (reason == null)
                {
                    Took(part);
                    return null;
                }

                failed.Add((part == null ? FirstName(joint, type, word) : Find.TypeName(part), reason));
            }

            foreach (var (part, place) in bent)
            {
                if ((Prefer(joint, types, word, part) ?? Try(joint, () => ApplySkew(joint, part, kinks: true))) is not { } reason)
                {
                    Took(part);
                    return null;
                }

                if (!failed[place].Reason.EndsWith(reason, StringComparison.Ordinal))
                {
                    failed[place] = (failed[place].Name, failed[place].Reason + "; with a small angle: " + reason);
                }
            }

            foreach (var part in odd)
            {
                if (Prefer(joint, types, word, part) == null && Try(joint, () => Apply(joint, part, null, anySize: true)) == null)
                {
                    Took(part);
                    _item.Notes.Add("the " + joint.Text(_units) + " does not fit: " + MepRouting.Tried(failed) + ". It was made all the same, 'differs' tells where: put a fitting of the right sizes there.");
                    return null;
                }
            }

            if (joint.Fitting == MepFitting.Direct && !joint.Ends[0].Profile.Fits(joint.Ends[1].Profile))
            {
                var with = Make(new MepJoint(MepFitting.Transition, joint.At, joint.Ends, joint.Through, joint.Angle));
                return with == null ? null : "not directly (" + MepRouting.Tried(failed) + "), and with a transition: " + with;
            }

            if (bent.Count > 0)
            {
                _item.Context.Runtime.Log?.Info("not made: " + joint.Text(_units) + ": " + string.Join(" | ", failed.Select(f => "'" + f.Name + "': " + f.Reason)));
            }

            _item.Pieces.Front.GiveBack(types); // the answer lists their own fittings, in their own order
            var why = MepRouting.Tried(failed);
            return (wanted ? why + ". 'type' is '" + failed[0].Name + "': take another one, or leave it out." : MepCatalog.Advice(type, joint.Fitting, joint.Angle, why))
                + (joint.Apart > 0 ? " Or draw" + MepJoints.Bridge(joint.Ends[0], joint.Ends[1], _units) : string.Empty);
        }

        /// <summary>
        /// Makes the fitting, and when its connectors have other sizes than what they are joined to, once more with the ends in each other order
        /// (<see cref="MepTurn"/>): a reducing tee that Revit put the wrong way round. Returns the first reason when none fits.
        /// </summary>
        private string? MakeInOrder(MepJoint joint, FamilySymbol? part)
        {
            _misfit = false;
            if (!(Try(joint, () => Apply(joint, part, null, anySize: false)) is { } first))
            {
                return null;
            }

            if (!_misfit)
            {
                return first;
            }

            var sizes = joint.Through.Select(id => _doc.GetElement(Ids.Make(id))).Where(IsRun).Select(e => Profile(Ends(e)[0])).SelectMany(p => new[] { p, p }).Concat(joint.Ends.Select(e => e.Profile)).ToList();
            foreach (var order in MepTurn.Orders(joint.Fitting, sizes, joint.Ends.All(e => e.IsRun)).Skip(1))
            {
                if (Try(joint, () => Apply(joint, part, order, anySize: false)) == null)
                {
                    _item.Notes.Add("Revit put the " + joint.Text(_units) + " in the wrong way round (" + first + "); it was made again with its ends exchanged, and now its sizes fit.");
                    return null;
                }
            }

            (_refused, _misfit) = (false, true);
            return first;
        }

        /// <summary>Where the sizes of new fittings are not those of what they are joined to, by the comparison of model_check joints; null when all agree.</summary>
        private string? Misfit(IEnumerable<ElementId> fittings)
        {
            try
            {
                var own = new HashSet<ElementId>(fittings);
                return MepTurn.Misfit(own.SelectMany(id => Checks.MepCheck.JointsOf(_doc.GetElement(id), out _, out _)).GroupBy(j => j.Key).Select(g => g.First()).Select(j => (Ids.Of(j.Other.Id), j.A, j.B)), _units);
            }
            catch (Autodesk.Revit.Exceptions.ApplicationException)
            {
                return null; // read again after the commit, for the answer
            }
        }

        /// <summary>What to try in turn; null leaves the choice to Revit. Read only as far as something fails.</summary>
        private IEnumerable<FamilySymbol?> Candidates(MepJoint joint, MEPCurveType? type, MepRoutingWord? word)
        {
            yield return null;
            foreach (var part in type == null || word == null ? new List<FamilySymbol>() : Choices(joint, type, word).Skip(1))
            {
                yield return part;
            }
        }

        private List<FamilySymbol> Choices(MepJoint joint, MEPCurveType type, MepRoutingWord word) =>
            _item.Pieces.Front.Choices(type, word, MepRouting.Group(word, joint.Ends.Select(e => e.Profile.Shape)), Sizes(joint).Max());

        private string FirstName(MepJoint joint, MEPCurveType? type, MepRoutingWord? word) =>
            type == null || word == null || Choices(joint, type, word).FirstOrDefault() is not { } first ? joint.Fitting : Find.TypeName(first);

        private IEnumerable<double> Sizes(MepJoint joint) =>
            joint.Ends.Select(e => e.Profile.Width).Concat(joint.Through.Select(id => _doc.GetElement(Ids.Make(id))).Where(IsRun).Select(e => Nominal((MEPCurve)e).Width));

        /// <summary>Sees to it that Revit takes <paramref name="part"/>, or without one its own choice, for the next joint. Returns why it cannot, or null.</summary>
        private string? Prefer(MepJoint joint, List<MEPCurveType> types, MepRoutingWord? word, FamilySymbol? part)
        {
            if (part == null || word == null)
            {
                _item.Pieces.Front.GiveBack(types);
                return null;
            }

            try
            {
                _item.Pieces.Front.Put(_doc, types, word, MepRouting.Group(word, joint.Ends.Select(e => e.Profile.Shape)), part);
                return null;
            }
            catch (Autodesk.Revit.Exceptions.ApplicationException ex)
            {
                return ModelEdit.Reason(ex);
            }
        }

        private string? Try(MepJoint joint, Func<Made> make)
        {
            string reason;
            var cuts = _item.Pieces.Count;
            using (var attempt = ModelEdit.Attempt(_doc))
            {
                try
                {
                    var made = make();
                    attempt.Commit();
                    Fittings.AddRange(made.Fittings);
                    Runs.AddRange(made.Runs);
                    _item.Notes.AddRange(made.Notes);
                    _item.Direct.AddRange(made.Direct);
                    if (made.Bend is { } bend)
                    {
                        _item.Pieces.NoReason.Add((bend.Tee, bend.Run, _item.Notes));
                    }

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
                catch (SEHException ex)
                {
                    // Nothing more is tried after a native error: CreateTools ends the call and rolls all of it back.
                    throw new SEHException("the " + joint.Text(_units) + ": " + _lengths, ex);
                }

                attempt.RollBack(); // a failed attempt may have cut the runs already
                _item.Pieces.BackTo(cuts);
            }

            return reason;
        }

        /// <summary>
        /// The elements whose ends meet, in the order that Revit wants, each with its end: the run that goes through is broken, and a connector
        /// at a distance gets a run. With <paramref name="bring"/> all ends are brought to the meeting point, else they stay where they are.
        /// </summary>
        private List<(ElementId Id, XYZ At)> Members(MepJoint joint, bool bring, Made made, out MEPCurve? main)
        {
            var at = P(joint.At);
            var members = new List<(ElementId Id, XYZ At)>();
            main = null;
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
                    if (joint.Apart > 0 || !bring)
                    {
                        members.Add((run.Id, EndAt(run, P(end.At)).Origin));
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
            _lengths = string.Join(", ", members.Select(m => _doc.GetElement(m.Id)).Where(IsRun).Select(e => "run " + Ids.Of(e.Id) + " is " + _units.Num(Axis((MEPCurve)e).Length) + " long up to there"));
            return members;
        }

        /// <summary>A tee whose runs do not meet square, when Revit refuses it for that: see <see cref="MepSkewTee"/>.</summary>
        private Made ApplySkew(MepJoint joint, FamilySymbol? part, bool kinks)
        {
            var made = new Made();
            var members = Members(joint, bring: false, made, out _);
            var runs = members.Select(m => (Run: _doc.GetElement(m.Id) as MEPCurve, End: m.At)).Where(r => IsRun(r.Run) && Nominal(r.Run!).Shape == MepProfile.RoundShape).Select(r => (r.Run!, r.End)).ToList();
            if (runs.Count != 3)
            {
                throw new NotJoined("only a tee of three round runs can be made at another angle");
            }

            int? Side()
            {
                var at = joint.At;
                var first = V(Axis(runs[0].Item1).Evaluate(0.5, true)) - at;
                return MepFit.Side(at, first, Toward(joint, at, first), () => NetworkSide(members));
            }

            var tee = new MepSkewTee(_doc, _units, _item.Context.Runtime.Log);
            made.Fittings.Add(tee.Make(runs, P(joint.At), part, ProbeOf(joint, runs.Select(r => r.Item1)), Side, kinks));
            made.Notes.AddRange(tee.Notes);
            made.Bend = tee.Bend;
            foreach (var end in joint.Ends.Where(e => e.IsRun))
            {
                TellMoved(end, made.Notes);
            }

            return made;
        }

        /// <param name="order">The order in which the ends go to Revit; null as they are.</param>
        /// <param name="anySize">Whether a fitting will do whose sizes are not those of the runs.</param>
        private Made Apply(MepJoint joint, FamilySymbol? part, int[]? order, bool anySize)
        {
            _anySize = anySize;
            var made = new Made();
            var members = Members(joint, bring: true, made, out var main);
            var side = default(int?);
            var takes = Takes(joint, part, members, main, order);
            if (takes != null)
            {
                side = Fitted(joint, members, takes);
            }

            var ids = members.Select(m => m.Id).Distinct().ToList();
            var before = ids.ToDictionary(id => id, id => JoinedTo(_doc.GetElement(id)));
            var axes = ids.Select(id => _doc.GetElement(id)).Where(IsRun).ToDictionary(e => e.Id, e => Axis((MEPCurve)e));
            var sizes = axes.Keys.ToDictionary(id => id, id => Nominal((MEPCurve)_doc.GetElement(id)));
            Fit(joint, members, main, made, order);
            _doc.Regenerate();
            CheckRuns(joint, axes, sizes, strict: part != null || joint.Apart > 0, made.Notes); // before anything is moved: a run that is turned round can end in a native error
            Slide(joint, ids, made.Notes);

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

            if (!_anySize && Misfit(made.Fittings) is { } misfit)
            {
                _misfit = true;
                throw new NotJoined(misfit);
            }

            if (made.Fittings.Count == 0 && ids.Count == 2)
            {
                made.Direct.Add((ids[0], ids[1]));
                if (joint.Fitting == MepFitting.Direct && MepNominal.Name(joint.Ends[0].Profile.Width, joint.Ends[1].Profile.Width) is { } nominal)
                {
                    made.Notes.Add("joined " + Ids.Of(ids[0]) + " (" + joint.Ends[0].Profile.Text(_units) + ") and " + Ids.Of(ids[1]) + " (" + joint.Ends[1].Profile.Text(_units) + ") directly: one nominal size, " + nominal + ".");
                }
            }

            foreach (var end in joint.Ends.Where(e => e.IsRun))
            {
                TellMoved(end, made.Notes);
            }

            if (takes != null && made.Fittings.Count > 0)
            {
                Compare(joint, members, axes, takes, side, made);
            }

            return made;
        }

        /// <summary>Compares the fitting with the measured one: to which side its branch bends, and whether Revit changed its length.</summary>
        private void Compare(MepJoint joint, List<(ElementId Id, XYZ At)> members, Dictionary<ElementId, Line> axes, double[] takes, int? side, Made made)
        {
            var runs = members.Select(m => Ids.Of(m.Id)).ToList();
            var taken = members.Select(m => axes[m.Id].Length - Axis((MEPCurve)_doc.GetElement(m.Id)).Length).ToList();
            if (MepFit.Stretched(joint.Fitting, runs, taken, takes, joint.Fitting is MepFitting.Transition or MepFitting.Union, _units) is { } stretched)
            {
                made.Notes.Add(stretched);
            }

            if (!CanTurn(joint, members) || !(MepFit.Bends(taken) is { } bends) || bends == side)
            {
                return;
            }

            // A tee that needed a reducer for its branch has two new fittings.
            var tee = Ids.Of(made.Fittings.FirstOrDefault(id => JoinedTo(_doc.GetElement(id)).Contains(members[bends].Id)) ?? made.Fittings[0]);
            if (side == null)
            {
                made.Bend = (tee, runs[bends]);
            }
            else
            {
                made.Notes.Add("the branch of tee " + tee + " bends to run " + runs[bends] + ", not to " + runs[side.Value] + " as it should: Revit turned it round.");
            }
        }

        // ---- room ----

        /// <summary>
        /// What the fitting takes of each member, in feet: made once on long copies of the runs and undone. Null when that cannot be measured:
        /// a connector of equipment takes part, an elbow has two sizes (it comes with a transition), or Revit makes none on the copies.
        /// </summary>
        private double[]? Takes(MepJoint joint, FamilySymbol? part, List<(ElementId Id, XYZ At)> members, MEPCurve? main, int[]? order)
        {
            var runs = members.Select(m => _doc.GetElement(m.Id)).Where(IsRun).Cast<MEPCurve>().ToList();
            if (runs.Count < members.Count || joint.Fitting == MepFitting.Direct || (joint.Fitting == MepFitting.Elbow && !Nominal(runs[0]).Fits(Nominal(runs[1]))))
            {
                return null;
            }

            var key = Key(joint, part, members, main) + (order == null ? string.Empty : "|" + string.Join(string.Empty, order));
            if (_item.Pieces.Takes.TryGetValue(key, out var known))
            {
                return known;
            }

            if (_item.Pieces.Refused.TryGetValue(key, out var no))
            {
                _refused = true;
                throw new NotJoined(no);
            }

            var length = ProbeOf(joint, runs);
            var cuts = _item.Pieces.Count;
            string reason;
            using (var probe = ModelEdit.Attempt(_doc))
            {
                double[]? takes = null;
                try
                {
                    var copies = members.Select((m, i) => (Id: LongCopy(runs[i], m.At, m.At, Axis(runs[i]).Evaluate(0.5, true) - m.At, length), m.At)).ToList();
                    _doc.Regenerate();
                    Fit(joint, copies, main, new Made(), order);
                    _doc.Regenerate();
                    takes = copies.Select(c => length - Axis((MEPCurve)_doc.GetElement(c.Id)).Length).ToArray();
                    reason = string.Empty;
                }
                catch (Autodesk.Revit.Exceptions.ApplicationException ex)
                {
                    reason = ModelEdit.Reason(ex);
                }
                catch (NotJoined ex)
                {
                    reason = ex.Message;
                }

                probe.RollBack();
                _item.Pieces.BackTo(cuts);
                if (takes != null)
                {
                    return _item.Pieces.Takes[key] = takes;
                }
            }

            // Not on long runs, so hardly on short ones; and there a try is a risk.
            _refused = true;
            if (!MepSkew.Applies(joint) && runs.All(r => Axis(r).Length >= 3 * Largest(joint, runs)))
            {
                return null;
            }

            _item.Pieces.Refused[key] = reason;
            throw new NotJoined(reason);
        }

        private double Largest(MepJoint joint, IEnumerable<MEPCurve> runs) => Sizes(joint).Concat(runs.Select(r => Nominal(r).Width)).Max();

        /// <summary>How long the copies of the runs are on which a fitting is measured.</summary>
        private double ProbeOf(MepJoint joint, IEnumerable<MEPCurve> runs) => Math.Max(10 * Largest(joint, runs), ProbeLength);

        /// <summary>Everything that the measures of a fitting depend on: the types of the runs, their sizes, how they lie, and the fitting when one is given.</summary>
        private string Key(MepJoint joint, FamilySymbol? part, List<(ElementId Id, XYZ At)> members, MEPCurve? main)
        {
            string Text(XYZ p) => string.Join(",", new[] { p.X, p.Y, p.Z }.Select(c => Math.Round(c, 4) + 0.0));
            string Of(MEPCurve run, XYZ at)
            {
                var end = EndAt(run, at);
                return Ids.Of(run.GetTypeId()) + " " + Nominal(run).Text(_units) + " " + Text(end.CoordinateSystem.BasisZ) + (end.Shape == ConnectorProfileType.Round ? string.Empty : " " + Text(end.CoordinateSystem.BasisX)) + " " + Text(at - members[0].At);
            }

            return joint.Fitting + "|" + (part == null ? string.Empty : Ids.Of(part.Id).ToString()) + "|" + string.Join("|", members.Select(m => Of((MEPCurve)_doc.GetElement(m.Id), m.At)))
                + (main != null && joint.Fitting == MepFitting.Takeoff ? "|" + Of(main, members[0].At) : string.Empty);
        }

        /// <summary>A copy of a run, not connected to anything, whose <paramref name="end"/> is at a point and that goes from there far enough for every fitting.</summary>
        public static ElementId LongCopy(MEPCurve run, XYZ end, XYZ at, XYZ away, double length)
        {
            var (doc, axis) = (run.Document, Axis(run));
            var far = at + away.Normalize().Multiply(length);
            var copy = ElementTransformUtils.CopyElement(doc, run.Id, XYZ.Zero).Select(id => doc.GetElement(id)).First(IsRun);
            ((LocationCurve)copy.Location).Curve = axis.GetEndPoint(0).DistanceTo(end) < axis.GetEndPoint(1).DistanceTo(end) ? Line.CreateBound(at, far) : Line.CreateBound(far, at);
            return copy.Id;
        }

        /// <summary>
        /// Checks that the runs have room for what the fitting takes, and arranges the ends for it: a transition or union gets the meeting point
        /// from which the larger run ends where it did, and the two ends of the main are exchanged when the branch of the tee must bend to the
        /// other side. Returns that side (0 or 1), null when nothing tells it.
        /// </summary>
        private int? Fitted(MepJoint joint, List<(ElementId Id, XYZ At)> members, double[] takes)
        {
            if (joint.Fitting is MepFitting.Transition or MepFitting.Union && joint.Apart <= 0)
            {
                Meet(joint, members, takes);
            }

            var lengths = members.Select(m => Axis((MEPCurve)_doc.GetElement(m.Id)).Length).ToList();
            var side = default(int?);
            var taken = takes.ToList();
            if (CanTurn(joint, members) && MepFit.Bends(takes) != null)
            {
                var run = Axis((MEPCurve)_doc.GetElement(members[0].Id));
                var first = V(run.Evaluate(0.5, true) - members[0].At);
                side = MepFit.Side(V(members[0].At), first, Toward(joint, V(members[0].At), first), () => NetworkSide(members));
                if (MepFit.Turned(takes, lengths, CreateModelKinds.MinLength, side))
                {
                    // Which end of the main gets the long side depends only on their order in the call to Revit.
                    (members[0], members[1]) = (members[1], members[0]);
                    (lengths[0], lengths[1]) = (lengths[1], lengths[0]);
                    side = 1 - side;
                }
            }

            return MepFit.Short(joint.Fitting, members.Select(m => Ids.Of(m.Id)).ToList(), lengths, taken, CreateModelKinds.MinLength, _units) is { } tight ? throw new NotJoined(tight) : side;
        }

        /// <summary>Moves the meeting point of two runs in line, so that the larger one gets its end back when the fitting has taken its part.</summary>
        private void Meet(MepJoint joint, List<(ElementId Id, XYZ At)> members, double[] takes)
        {
            var k = MepInline.Kept(joint.Ends[0].Profile, joint.Ends[1].Profile);
            var way = P(joint.Ends[k].Out);
            var at = members[k].At;
            var (kept, other) = ((MEPCurve)_doc.GetElement(members[k].Id), (MEPCurve)_doc.GetElement(members[1 - k].Id));
            var place = at.DotProduct(way);
            var (keptLength, otherLength) = (Axis(kept).Length, Axis(other).Length);
            var move = MepInline.Slide(P(joint.Ends[k].At).DotProduct(way), place - takes[k], place + takes[1 - k], place - keptLength, place + otherLength, CreateModelKinds.MinLength)
                ?? throw new NotJoined("there are " + _units.Num(keptLength + otherLength) + " from the far end of run " + Ids.Of(kept.Id) + " to that of " + Ids.Of(other.Id) + ", and the " + joint.Fitting + " takes " + _units.Num(takes.Sum()) + " of it");
            if (Math.Abs(move) < Exact)
            {
                return;
            }

            var meet = at + way.Multiply(move);
            MoveEnd(kept, at, meet);
            MoveEnd(other, at, meet);
            members[0] = (members[0].Id, meet);
            members[1] = (members[1].Id, meet);
        }

        // ---- which way a tee is put in ----

        private bool CanTurn(MepJoint joint, List<(ElementId Id, XYZ At)> members) =>
            members.Count == 3 && members.All(m => IsRun(_doc.GetElement(m.Id))) && MepFit.Reversible(joint.Fitting, joint.Angle, Nominal((MEPCurve)_doc.GetElement(members[0].Id)), Nominal((MEPCurve)_doc.GetElement(members[1].Id)));

        /// <summary>The property toward as a point: given as one, or the middle of an element. It is read only for a tee that has two ways.</summary>
        private Vec? Toward(MepJoint joint, Vec at, Vec first)
        {
            var given = _item.Key("toward");
            if (given is List<object?> { Count: 1 } one)
            {
                given = one[0];
            }

            Vec point;
            switch (given)
            {
                case null:
                    return null;
                case List<object?> or WireObject:
                    point = V(Points.Parse(given, _item.Unit ?? throw LengthUnit.Missing("'toward'"), "toward", at.Z));
                    break;
                default:
                    var id = long.TryParse(WireValues.AsString(given), out var number) ? number : throw ToolArgs.Invalid("'toward' must be the id of an element or a point [x, y, z].");
                    if (joint.Through.Contains(id))
                    {
                        throw ToolArgs.Invalid("'toward': run " + id + " goes through the tee, so it is on both sides of it. Give a point on the side that the flow leaves to.");
                    }

                    point = Middle(_doc.GetElement(Ids.Make(id)) ?? throw ToolArgs.Invalid("'toward': there is no element " + id + "."));
                    break;
            }

            return !MepFit.Beside(at, first, point) ? point : throw ToolArgs.Invalid("'toward' is beside the tee at " + _units.Point(at) + ". Its main runs along " + MepJoints.Direction(first) + ": give the run, or a point, on the side that the flow leaves to.");
        }

        private static Vec Middle(Element e)
        {
            var ends = Ends(e);
            return IsRun(e) ? V(Axis((MEPCurve)e).Evaluate(0.5, true))
                : ends.Count > 0 ? ends.Select(c => V(c.Origin)).Aggregate((a, b) => a + b) * (1.0 / ends.Count)
                : e.Location is LocationPoint place ? V(place.Point)
                : e.get_BoundingBox(null) is { } box ? V((box.Min + box.Max) / 2)
                : throw ToolArgs.Invalid("'toward': element " + Ids.Of(e.Id) + " has no place; give a point.");
        }

        /// <summary>The side from which the network of a drain leads down, when only one does; else the one that leads to the head of the system.</summary>
        private int? NetworkSide(List<(ElementId Id, XYZ At)> members) => (IsGravity(_doc.GetElement(members[0].Id))
            ? MepDownstream.Side(id => Step(_doc.GetElement(Ids.Make(id))), (Ids.Of(members[0].Id), V(members[0].At)), (Ids.Of(members[1].Id), V(members[1].At)))
            : null) ?? _item.Pieces.Network?.Side(_doc, members);

        /// <summary>Lets Revit make the fitting, the first one that fits in the types of these runs.</summary>
        private void Fit(MepJoint joint, List<(ElementId Id, XYZ At)> members, MEPCurve? main, Made made, int[]? order)
        {
            var create = _doc.Create;
            Connector End(int i) => EndAt(_doc.GetElement(members[order?[i] ?? i].Id), members[order?[i] ?? i].At);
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
                        if (_anySize || Misfit(JoinedTo(large).Intersect(JoinedTo(small))) == null)
                        {
                            attempt.Commit();
                            return;
                        }

                        _misfit = true; // should the two steps below fail, it is still better than an open corner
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
            var before = Direction(near);
            _doc.Create.NewElbowFitting(EndAt(large, at), EndAt(near, at));
            _doc.Regenerate();
            if (Direction(near).DotProduct(before) < 0 || Axis(near).Length < CreateModelKinds.MinLength)
            {
                throw new NotJoined("run " + Ids.Of(small.Id) + " is shorter than the elbow of " + size.Text(_units));
            }

            // The transition follows close behind the elbow.
            var close = EndAt(near, at).Origin + away.Multiply(largest / 2);
            if ((place - close).DotProduct(away) > MinLength)
            {
                MoveEnd(near, place, close);
                MoveEnd(far, place, close);
                place = close;
            }

            Reduce(near.Id, far.Id, place);
            notes.Add("the elbow at " + _units.Point(V(at)) + " has " + size.Text(_units) + "; a transition to " + smaller.Text(_units) + " follows it. New piece: " + Ids.Of(rest) + ".");
        }

        /// <summary>A transition between two runs, with its ends exchanged when Revit gave each the size of the other run.</summary>
        private void Reduce(ElementId near, ElementId far, XYZ at)
        {
            void Transition(ElementId first, ElementId second) => _doc.Create.NewTransitionFitting(EndAt(_doc.GetElement(first), at), EndAt(_doc.GetElement(second), at));
            foreach (var (first, second) in new[] { (near, far), (far, near) })
            {
                using (var attempt = ModelEdit.Attempt(_doc))
                {
                    try
                    {
                        Transition(first, second);
                        _doc.Regenerate();
                        if (Misfit(JoinedTo(_doc.GetElement(near)).Intersect(JoinedTo(_doc.GetElement(far)))) == null)
                        {
                            attempt.Commit();
                            return;
                        }
                    }
                    catch (Autodesk.Revit.Exceptions.ApplicationException)
                    {
                        // the last try below tells why
                    }

                    attempt.RollBack();
                }
            }

            Transition(near, far); // the caller compares it once more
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

            /// <summary>Set for a tee whose branch bends to one side when nothing tells which is right, with the run on that side.</summary>
            public (long Tee, long Run)? Bend { get; set; }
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
