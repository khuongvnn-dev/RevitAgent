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
    /// The kind sleeve of model_create_elements: a sleeve wherever a run of the scope goes through a wall, floor or beam, in the model or in a
    /// link. <see cref="PenetrationCheck"/> finds the places, <see cref="SleevePlan"/> decides about them, this class places the family,
    /// measures what Revit made and takes away what is not as asked. Every place gives one row.
    /// </summary>
    internal static class CreateSleeveKind
    {
        public static readonly Dictionary<string, Func<CreateItem, IEnumerable<Element>>> Handlers = new Dictionary<string, Func<CreateItem, IEnumerable<Element>>>
        {
            { "sleeve", MakeSleeves },
        };

        private const double Enough = 0.01 / 304.8; // nothing is moved for less

        private static IEnumerable<Element> MakeSleeves(CreateItem item)
        {
            var doc = item.Doc;
            var problems = new List<string>();
            var rule = SleeveRule.Read(item.ReqKey("rule"), (item.Unit ?? throw LengthUnit.Missing("'rule'")).ToFeet(1), problems) ?? throw ToolArgs.Invalid(string.Join("; ", problems) + ".");
            var placer = new FamilyPlacer(item, "sleeve");
            var scope = new RunScope(item);
            var found = scope.Places();
            if (rule.Link is { } link)
            {
                found = found.Where(p => p.HostSource.Link != null && p.HostSource.Doc.Title.IndexOf(link, StringComparison.OrdinalIgnoreCase) >= 0).ToList();
            }

            if (found.Count == 0)
            {
                item.Notes.Add("no run of the scope goes through " + scope.HostText + (rule.Link == null ? string.Empty : " in a link named '" + rule.Link + "'") + ": nothing to place.");
                return new Element[0];
            }

            var byCrossing = found.ToDictionary(p => p.Passing);
            var at = found[0].Passing.Crossing.Middle;
            var level = scope.LevelOf(found[0].Passing.Runs[0]);
            var names = rule.Names.Values.ToList();
            var (body, tries) = placer.Probe(ToXyz(at), level, names, names.Count < 2, hanger: false);
            var parameters = SleeveParameters.Find(body, tries, rule.Names, out var why) ?? throw ToolArgs.Invalid("'" + placer.TypeName + "': " + why);
            item.Notes.Add("parameters used: " + parameters.Text + "." + (parameters.WallNote(scope.Unit) is { } wall ? " " + wall : string.Empty));
            var pose = placer.OnPlane ? SleevePose.Any : Math.Abs(parameters.Axis.Z) < 0.01 ? SleevePose.Level : Math.Abs(parameters.Axis.Z) > 0.999 ? SleevePose.Upright
                : throw ToolArgs.Invalid("'" + placer.TypeName + "' stands on a level with a slanting axis; pass another type.");

            var places = SleevePlan.Make(found.Select(p => p.Passing), rule, parameters.IsRound, pose, scope.Unit, c => Taken(byCrossing[c], scope), parameters.Wall);
            var made = new List<Sleeve>();
            foreach (var place in places.Where(p => p.Why == null))
            {
                scope.StopWhenLate();
                try
                {
                    made.Add(new Sleeve(place, parameters, placer, scope.LevelOf(place.Runs.First())));
                }
                catch (Exception ex) when (ex is RevitException || ex is BridgeToolException)
                {
                    place.Why = "Revit could not place it: " + ModelEdit.Reason(ex);
                }
            }

            PutRight(doc, made, rule, scope);
            var kept = made.Where(m => m.Place.Why == null).ToList();
            Report(item, scope, places, kept.ToDictionary(m => m.Place), byCrossing, parameters.IsRound);
            item.Notes.AddRange(SleeveReport.Notes(places, rule, pose, scope.Unit, p => byCrossing[p.Parts[0]].Host.Category?.Name ?? "other"));
            NoteOverlaps(item, scope, places);
            scope.NoteNotChecked();
            return kept.Select(m => (Element)m.Instance).ToList();
        }

        /// <summary>Why the place needs no new sleeve: it has one, or it is a door.</summary>
        private static string? Taken(PenetrationCheck.Place place, RunScope scope)
        {
            var body = place.SleeveBody ?? place.DoorOrWindow;
            if (body == null)
            {
                return null;
            }

            var source = place.Sleeve == null ? place.HostSource : place.SleeveSource;
            return SleeveReport.Taken(place.Sleeve != null, Ids.Of(body.Id), CheckRun.TypeName(body), source?.Link == null ? null : source.Doc.Title,
                place.Sleeve == null ? new List<string>() : place.Problems(scope.Check));
        }

        /// <summary>Moves the sleeves to their places, measured by their bodies, and takes away those that are still not as asked.</summary>
        private static void PutRight(Document doc, List<Sleeve> sleeves, SleeveRule rule, RunScope scope)
        {
            for (var round = 0; round < 2; round++)
            {
                doc.Regenerate();
                foreach (var sleeve in sleeves.Where(s => s.Place.Why == null))
                {
                    if (sleeve.Built(out _) is { } built && sleeve.Place.Middle - ((built.From + built.To) * 0.5) is var by && by.Length > Enough)
                    {
                        FamilyPlacer.Move(sleeve.Instance, ToXyz(by));
                    }
                }
            }

            doc.Regenerate();
            foreach (var sleeve in sleeves)
            {
                var built = sleeve.Built(out var inside);
                var wrong = built == null ? new List<string> { "it has no body" } : SleeveCheck.Problems(sleeve.Place, built, scope.Unit, inside);
                if (wrong.Count > 0)
                {
                    sleeve.Place.Why = "taken away again, Revit made it otherwise: " + string.Join("; ", wrong);
                }

                sleeve.Clearance = inside == null ? 0 : SleeveCheck.Clearance(sleeve.Place.Run, inside);
                if (SleeveCheck.Tight(sleeve.Clearance, rule, scope.Unit) is { } tight)
                {
                    sleeve.Place.NeedsLook = true;
                    sleeve.Place.Notes.Add(tight);
                }
            }

            var gone = sleeves.Where(s => s.Place.Why != null).Select(s => s.Instance.Id).ToList();
            if (gone.Count > 0)
            {
                doc.Delete(gone);
            }
        }

        private static void Report(
            CreateItem item, RunScope scope, List<SleevePlace> places, Dictionary<SleevePlace, Sleeve> made, Dictionary<RunCrossing, PenetrationCheck.Place> byCrossing, bool round)
        {
            var unit = scope.Unit;
            foreach (var place in places.OrderBy(SleeveReport.Order))
            {
                var hosts = place.Parts.Select(p => byCrossing[p]).ToList();
                var row = new WireObject { { "run", place.Runs.First() }, { "host", Ids.Of(hosts[0].Host.Id) } };
                if (hosts[0].HostSource.Link != null)
                {
                    row["link"] = hosts[0].HostSource.Doc.Title;
                }

                if (hosts.Count > 1)
                {
                    row["other_hosts"] = hosts.Skip(1).Select(h => (object?)Ids.Of(h.Host.Id)).ToList();
                }

                if (place.Runs.Skip(1).Any())
                {
                    row["other_runs"] = place.Runs.Skip(1).ToList();
                }

                row["at"] = unit.Point(place.Middle);
                if (made.TryGetValue(place, out var sleeve))
                {
                    row["sleeve"] = Ids.Of(sleeve.Instance.Id);
                    row["size"] = round ? (object)unit.Length(place.Width) : new List<object?> { unit.Length(place.Width), unit.Length(place.Height) };
                    row["length"] = unit.Length(place.Length);
                    row["clearance"] = unit.Length(sleeve.Clearance);
                    if (Math.Abs(place.Length - place.Thickness) > SleeveCheck.Tolerance)
                    {
                        row["host_thickness"] = unit.Length(place.Thickness);
                    }
                }
                else
                {
                    row["why_not"] = place.Why;
                }

                if (place.Close.Count > 0 && place.Why == null)
                {
                    row["close_to"] = place.Close.Select(c => new WireObject { { "run", c.Other.Runs.First() }, { "gap", unit.Length(c.Gap) } }).ToList();
                }

                if (place.Notes.Count > 0 && place.Why == null)
                {
                    row["notes"] = place.Notes;
                }

                item.Rows.Add(row);
            }
        }

        private static void NoteOverlaps(CreateItem item, RunScope scope, List<SleevePlace> places)
        {
            foreach (var (members, width, height) in SleevePlan.Groups(places.Where(p => p.Why == null)))
            {
                if (members.Any(m => m.Close.Any(c => c.Gap < 0)))
                {
                    item.Notes.Add("the sleeves of the runs " + string.Join(", ", members.Select(m => m.Runs.First())) + " overlap: move the runs apart or make one opening of "
                        + scope.Unit.Size(false, width, height) + " for all of them.");
                }
            }
        }

        internal static XYZ ToXyz(P3 p) => new XYZ(p.X, p.Y, p.Z);

        /// <summary>One new instance with the parameters of its place.</summary>
        private sealed class Sleeve
        {
            private readonly SleeveParameters _parameters;
            private readonly bool _swapped;

            public Sleeve(SleevePlace place, SleeveParameters parameters, FamilyPlacer placer, Level level)
            {
                Place = place;
                _parameters = parameters;

                // The family has its axis a and its width c in its own coordinates; in the model they become d and w.
                var a = parameters.Axis;
                var d = !placer.OnPlane && Math.Abs(a.Z) > 0.999 ? a : place.Axis; // on a level it cannot be put on its head, and a sleeve has no direction
                var c = !parameters.IsRound ? parameters.Across : Math.Abs(a.Z) > 0.999 ? new P3(1, 0, 0) : new P3(0, 0, 1).Cross(a).Unit(); // the z of the family stays as upright as it can
                var w = parameters.IsRound || !placer.OnPlane ? new P3(0, 0, 1).Cross(d) : place.Run.Across;
                w = (w - (d * w.Dot(d))).Unit();
                w = w.Length < 0.5 ? (place.Run.Across - (d * place.Run.Across.Dot(d))).Unit() : w;
                if (!parameters.IsRound && !placer.OnPlane && Math.Abs(c.Z) > 0.999)
                {
                    w = new P3(0, 0, 1); // on a level the width can only stay upright, as it is in the family
                }

                P3 Turned(P3 v) => (d * v.Dot(a)) + (w * v.Dot(c)) + (d.Cross(w) * v.Dot(a.Cross(c)));
                _swapped = !parameters.IsRound && Math.Abs(w.Dot(place.Run.Across)) < 0.7;
                var x = placer.OnPlane || Math.Abs(a.Z) > 0.999 ? Turned(new P3(1, 0, 0)) : OnLevel(a, d);
                var sizes = new List<(FoundParameter, double)> { (parameters.Length, parameters.Length.ExactValue(place.Length)) };
                if (parameters.IsRound)
                {
                    sizes.Add((parameters.Diameter!, parameters.Diameter!.NominalValue(place.Width)));
                }
                else
                {
                    var (wide, high) = _swapped ? (place.Height, place.Width) : (place.Width, place.Height);
                    sizes.Add((parameters.Width!, parameters.Width!.NominalValue(parameters.Width.Name == parameters.Height!.Name ? Math.Max(wide, high) : wide)));
                    if (parameters.Width.Name != parameters.Height.Name)
                    {
                        sizes.Add((parameters.Height, parameters.Height.NominalValue(high)));
                    }
                }

                Instance = placer.Place(ToXyz(place.Middle), ToXyz(Turned(new P3(0, 0, 1))), ToXyz(x), level, sizes);
            }

            public SleevePlace Place { get; }

            public FamilyInstance Instance { get; }

            public double Clearance { get; set; }

            /// <summary>The sleeve as its geometry shows it, in the model, with its size as the parameter counts it; null when it has no body.</summary>
            /// <param name="inside">The same with the free space in it, which is less when the parameter is the outside.</param>
            public RunBody? Built(out RunBody? inside)
            {
                inside = null;
                if (FamilyPlacer.Measure(Instance, hanger: false) is not { } shape || shape.IsRound != _parameters.IsRound)
                {
                    return null;
                }

                var toModel = Instance.GetTransform();
                P3 Direction(P3 v) => ModelSource.Of(toModel.OfVector(ToXyz(v)));
                var middle = ModelSource.Of(toModel.OfPoint(ToXyz(shape.Middle)));
                var axis = Direction(shape.IsRound ? shape.Axis : _parameters.Axis);
                double length, width, height;
                double? free = null;
                if (shape.IsRound)
                {
                    length = shape.Length;
                    width = height = _parameters.SizeOf(shape, Place.Width);
                    free = _parameters.InsideOf(shape, width);
                }
                else
                {
                    var (along, across) = (Main(_parameters.Axis), Main(_parameters.Across));
                    length = shape.Size(along);
                    width = shape.Size(across) - _parameters.Width!.Offset;
                    height = shape.Size(3 - along - across) - _parameters.Height!.Offset;
                    (width, height) = _swapped ? (height, width) : (width, height);
                }

                var half = axis * (length / 2);
                RunBody Body(double w, double h) => new RunBody(middle - half, middle + half, shape.IsRound, w, h, Place.Run.Across);
                inside = Body(free ?? width, free ?? height);
                return Body(width, height);
            }

            private static int Main(P3 axis) => Math.Abs(axis.X) > 0.5 ? 0 : Math.Abs(axis.Y) > 0.5 ? 1 : 2;

            /// <summary>Where the x axis of the family points when it is turned around the vertical until <paramref name="a"/> has the direction <paramref name="d"/>.</summary>
            private static P3 OnLevel(P3 a, P3 d)
            {
                var turn = Math.Atan2(d.Y, d.X) - Math.Atan2(a.Y, a.X);
                return new P3(Math.Cos(turn), Math.Sin(turn), 0);
            }
        }
    }
}
