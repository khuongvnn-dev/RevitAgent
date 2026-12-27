namespace RevitAgent.Bridge.Tools
{
    using System;
    using System.Collections.Generic;
    using System.Linq;
    using Autodesk.Revit.DB;
    using RevitAgent.Contracts.Bridge.AlongRuns;
    using RevitAgent.Contracts.Bridge.Checks;
    using RevitAgent.Contracts.Bridge.Wire;

    /// <summary>
    /// Hangers that runs side by side share: one bar under all of them on two rods outside. <see cref="SharedRuns"/> finds the stretches, this part
    /// turns each into a row of its own and leaves to the runs only what lies beside it.
    /// </summary>
    internal static partial class CreateHangerKind
    {
        private const double BesideShared = 50 * Millimeter; // a hanger of one run keeps this far from the stretch with shared ones

        private static readonly IReadOnlyDictionary<string, string> NoNames = new Dictionary<string, string>();

        private static void Share(CreateItem item, RunScope scope, HangerRule rule, HostsAbove hosts, List<Line> lines, Standing standing, Makers makers)
        {
            var able = Hanging(lines).Where(l => l.Chain == null).ToList();
            if (rule.Shared == 0 || able.Count < 2 || (makers.HasRing && rule.Shared == null))
            {
                return;
            }

            var alone = new List<There>();
            var wide = rule.Shared == null ? makers.FixedWidth : null;
            var stretches = SharedRuns.Of(
                able.Select(l => (l.Geometry, l.Spacing)).ToList(), (a, b, gap) => SharedRuns.AreClose(a, b, gap, rule.Shared, wide), makers.Main.Placer == null, Math.Max(2 * rule.FromFitting, StandInDeep));
            foreach (var shared in stretches)
            {
                scope.StopWhenLate();
                var members = able.Where(l => shared.Lines.Contains(l.Geometry)).ToList();
                var there = standing.All.Where(t => shared.IsAlone(t.Shape)).ToList();
                if (there.Count > 0 && !(rule.Replace && there.All(t => standing.Stays(t) == null)))
                {
                    alone.AddRange(there); // a shared one between them would hit them
                    makers.HaveTheirOwn.UnionWith(shared.Runs);
                    continue;
                }

                var row = new Line(shared.Geometry) { Shared = shared, Spacing = shared.Spacing };
                foreach (var member in members)
                {
                    foreach (var (from, to) in member.Blocked)
                    {
                        row.Geometry.Block(row.Geometry.At(member.Geometry.Point(from)), row.Geometry.At(member.Geometry.Point(to)));
                    }
                }

                row.Overhead = hosts.Over(row.Geometry, (shared.Width / 2) + HangerShape.LeastMargin - HangerShape.FromEnd);
                row.Overhead.Blocked.ForEach(b => row.Geometry.Block(b.From, b.To));
                row.Overhead.Bare.ForEach(b => row.Geometry.NothingAbove(b.From, b.To));
                row.Row = row.Geometry.Row(row.Spacing, rule.FromEnd, rule.FromFitting);
                if (!row.Row.Places.Any(p => hosts.Underside(row.Geometry.Point(p), out _) != null))
                {
                    continue; // no place, or nothing above the middle between the runs: each looks for itself
                }

                row.Maker = makers.For(shared.Width, out var why);
                row.MakerNote = why;
                row.InTheWay = InTheWay(scope, rule, hosts, row);
                row.Hangers.AddRange(row.Row.Places.Select(p => new Hanger(row.Geometry.PieceAt(p), row.Geometry.Point(p)) { Shared = shared, Carried = shared.At(p), Maker = row.Maker, Shifted = row.Geometry.HasBare ? row.Row.Shift(p) : 0 }));
                there.ForEach(t => row.Old[t.Id] = row.Geometry.At(t.Shape.Middle));
                lines.Add(row);
                members.ForEach(m => m.SharedBy.Add(row));
            }

            foreach (var line in able.Where(l => l.SharedBy.Count > 0))
            {
                foreach (var (from, to) in line.SharedBy.Select(s => s.Shared!.On(line.Geometry)))
                {
                    line.Geometry.Block(from - BesideShared, to + BesideShared);
                }

                line.Row = line.Geometry.RowBeside(line.SharedPlaces, line.Spacing, rule.FromEnd, rule.FromFitting);
                line.InTheWay = line.Row.Why == null ? null : line.InTheWay;
                line.Hangers.Clear();
                line.Hangers.AddRange(line.Row.Places.Select(p => new Hanger(line.Geometry.PieceAt(p), line.Geometry.Point(p)) { Shifted = line.Geometry.HasBare ? line.Row.Shift(p) : 0 }));
            }

            if (alone.Count > 0)
            {
                item.Notes.Add("runs side by side have hangers of their own, " + HangerNames.Ids(alone.Select(t => t.Id)) + ", so they get no shared ones. "
                    + (makers.Main.Placer == null ? "To have shared ones, delete these and send the item again."
                        : rule.Replace ? "rule.replace leaves them: " + string.Join("; ", alone.Select(t => standing.Stays(t)).Where(w => w != null).Distinct().Take(3)) + "."
                        : "rule.replace true deletes them and puts shared ones there."));
            }
        }

        /// <summary>Measures on the finished hanger which of its runs it really holds, and whether its rods stand beside them.</summary>
        private static void LookAtShared(CreateItem item, RunScope scope, Hanger hanger)
        {
            if (hanger.Carried == null)
            {
                return;
            }

            var shape = FamilyPlacer.MeasureHanger(hanger.Element!);
            var cut = RodHits(scope, hanger.Body!, hanger.At, hanger.Carried).ToList();
            var held = hanger.Carried.Select(c => c.Run).Where(r => shape != null && cut.All(h => h.Run != r) && SharedRuns.Holds(shape, r)).Select(r => r.Id).ToList();
            hanger.Hits.AddRange(cut);
            item.Place.Carried.Add((hanger.Element!.Id, hanger.Carried.Select(c => c.Run.Id).ToList(), held));
        }

        /// <summary>The runs of a shared hanger that have a rod in them. They touch its bar, so the search for hits leaves them out.</summary>
        private static IEnumerable<HangerHit> RodHits(RunScope scope, HangerBody body, P3 at, List<CarriedRun>? carried)
        {
            foreach (var run in (carried ?? new List<CarriedRun>()).Select(c => c.Run))
            {
                scope.StopWhenLate();
                if (body.RodInto(at, run.Body) is { } into)
                {
                    yield return new HangerHit("run:" + run.Id, "run " + run.Id, into, run, () => null, isRun: true);
                }
            }
        }

        /// <summary>The hangers that stood on the runs before the call.</summary>
        private sealed class Standing
        {
            private readonly CreateItem _item;
            private readonly RunScope _scope;
            private readonly HashSet<long> _hung;

            /// <param name="hanging">The lines that get hangers.</param>
            public Standing(CreateItem item, RunScope scope, List<There> all, IEnumerable<Line> hanging) =>
                (_item, _scope, All, _hung) = (item, scope, all, new HashSet<long>(hanging.SelectMany(l => l.Carried)));

            public List<There> All { get; }

            /// <summary>
            /// Why a hanger is not to be deleted; null when it may go. A person pins or groups what must stay, and a run that gets no new hanger here
            /// would hang nowhere.
            /// </summary>
            public string? Stays(There other)
            {
                if (!other.IsLookedAt)
                {
                    var e = _item.Doc.GetElement(Ids.Make(other.Id));
                    var held = HangerNames.Keeps(other.IsCertain, e.Pinned, e.GroupId != ElementId.InvalidElementId, e.AssemblyInstanceId != ElementId.InvalidElementId, e.DesignOption != null);
                    var also = held != null ? null : HangerObstacles.AlsoOn(_scope, e, other.Shape, _hung);
                    (other.IsLookedAt, other.Stays) = (true, held ?? (also == null ? "what lies on it cannot be read" : also.Count > 0 ? HangerNames.AlsoHolds(also) : null));
                }

                return other.Stays;
            }
        }

        /// <summary>A family type with what its probe told, or the stand-in.</summary>
        private sealed class Maker
        {
            private readonly Document _doc;

            public Maker(Document doc, FamilyPlacer? placer, Fit? fit, string? standsFor = null) => (_doc, Placer, Fit, StandsFor) = (doc, placer, fit, standsFor);

            /// <summary>Null for stand-ins.</summary>
            public FamilyPlacer? Placer { get; }

            /// <summary>Null when it was not needed yet.</summary>
            public Fit? Fit { get; }

            /// <summary>For stand-ins: the family type that is too narrow. So the item sent again knows them from those that it is to replace.</summary>
            public string? StandsFor { get; }

            public bool Owns(There other) => Placer == null ? other.IsStandIn && (StandsFor == null || (_doc.GetElement(Ids.Make(other.Id)) is { } shape && HangerStandIn.TypeFor(shape) == StandsFor))
                : _doc.GetElement(Ids.Make(other.Id)) is { } e && (Fit?.HasTypeSizes == true ? Placer.IsSame(e) : Placer.IsSameType(e));
        }

        /// <summary>Finds what a shared hanger is made with: the type of the item, a wider hanger type of the model, or a stand-in.</summary>
        private sealed class Makers
        {
            private readonly CreateItem _item;
            private readonly RunScope _scope;
            private readonly HangerRule _rule;
            private readonly Func<HangerRun, Fit> _fitFor;
            private readonly HangerRun? _probed;
            private List<Maker>? _others;
            private Maker? _standIn;
            private int _left; // hanger types that were not measured
            private int _hosted; // and those that cannot be placed along a run

            public Makers(CreateItem item, RunScope scope, HangerRule rule, FamilyPlacer? placer, Func<HangerRun, Fit> fitFor, List<Line> lines)
            {
                (_item, _scope, _rule, _fitFor) = (item, scope, rule, fitFor);
                _probed = lines.SelectMany(l => l.Hangers).Select(h => h.Run).FirstOrDefault();
                Main = new Maker(item.Doc, placer, placer == null || _probed == null ? null : fitFor(_probed));
            }

            /// <summary>What the item asks for.</summary>
            public Maker Main { get; }

            public bool HasRing => Main.Fit?.Shape.HasRing == true;

            /// <summary>Of a bar that has the same length for every run; null for the others.</summary>
            public double? FixedWidth => Main.Fit is { Width: null, Shape: { HasRing: false } shape } ? shape.Wide : (double?)null;

            /// <summary>Runs side by side that keep hangers of their own, because these stood there.</summary>
            public HashSet<long> HaveTheirOwn { get; } = new HashSet<long>();

            /// <param name="why">Why it is not what the item asks for; null when it is.</param>
            public Maker For(double width, out string? why)
            {
                why = null;
                if (Main.Placer == null || CanBe(Main, width))
                {
                    return Main;
                }

                var able = Others().Where(m => CanBe(m, width)).OrderBy(m => m.Fit!.Width != null).ThenBy(m => m.Fit!.Shape.Wide).FirstOrDefault();
                why = "the runs side by side need shared hangers at least " + _scope.Unit.Text(width + (2 * HangerShape.LeastMargin)) + " wide. '" + Main.Placer.TypeName + "' "
                    + (HasRing ? "holds one run" : "is " + _scope.Unit.Text(Main.Fit!.Shape.Wide) + " wide")
                    + (able == null ? HangerTypes.NoneWider(_others!.Count, _left, _hosted)
                        : ", so '" + able.Placer!.TypeName + "' is there.");
                return able ?? (_standIn ??= new Maker(_item.Doc, null, null, Main.Placer.TypeId)); // one maker, so that they are made together
            }

            /// <summary>For the note about runs that need a shared hanger and have none.</summary>
            public string WhyNoneFor(HangerRule rule, IReadOnlyCollection<long> runs) =>
                rule.Shared == 0 ? "rule.shared is false, so none was made: leave it out."
                : runs.Any(HaveTheirOwn.Contains) ? "Hangers of their own stand there already, see the note about them."
                : HasRing && rule.Shared == null ? "This type holds one run: pass a trapeze as type, or rule.shared true for a wider hanger family of the model or stand-ins."
                : "None was made: one bar carries runs side by side that fall alike and lie at most 150 mm higher than the lowest one, for at least twice rule.from_fitting. Place one with kind family_instance and delete the hangers that hit.";

            private static bool CanBe(Maker maker, double width) => maker.Fit is { Shape: { HasRing: false } shape } fit && (fit.Width != null || shape.IsWideFor(width));

            /// <summary>The other hanger types of the model that can be placed and hold runs on a bar.</summary>
            private List<Maker> Others()
            {
                if (_others != null)
                {
                    return _others;
                }

                var others = _others = new List<Maker>();
                var able = new FilteredElementCollector(_item.Doc).OfClass(typeof(FamilySymbol)).Cast<FamilySymbol>().Where(t => !Main.Placer!.IsType(t) && HangerNames.IsHanger(t.FamilyName, t.Name))
                    .ToLookup(t => t.Family.FamilyPlacementType is FamilyPlacementType.OneLevelBased or FamilyPlacementType.WorkPlaneBased);
                var types = able[true].ToList();
                _hosted = able[false].Count();
                _left = HangerTypes.Try(types.Select(t => (t.FamilyName, t.Name)).ToList(), Main.Placer!.FamilyName, HasRing, Measure).Left;
                return others;

                // False when the other types of the family need no look.
                bool Measure(int number)
                {
                    _scope.StopWhenLate();
                    var type = types[number];
                    try
                    {
                        var placer = new FamilyPlacer(_item, type);
                        var fit = FitOf(_scope, Main.Placer!.IsOfFamily(type) ? _rule.Names : NoNames, placer, _probed!);
                        others.Add(new Maker(_item.Doc, placer, fit));
                        return !fit.Shape.HasRing && fit.Width == null;
                    }
                    catch (BridgeToolException ex) when (ex.Code != Contracts.Protocol.GatewayErrorCodes.Timeout)
                    {
                        _item.Notes.Add("the hanger type '" + Find.TypeName(type) + "' could not be measured, so it was not used for shared hangers: " + ex.Message);
                        return true;
                    }
                }
            }
        }
    }
}
