namespace RevitAgent.Bridge.Tools.Checks
{
    using System.Collections.Generic;
    using System.Linq;
    using Autodesk.Revit.DB;
    using RevitAgent.Contracts.Bridge.Checks;
    using RevitAgent.Contracts.Bridge.Wire;
    using RevitException = Autodesk.Revit.Exceptions.ApplicationException;

    /// <summary>model_check duplicates: the same thing twice at one place, pieces that lie on each other, pieces too short to be made.</summary>
    internal static class DuplicateCheck
    {
        public static CheckResult Run(CheckRun run)
        {
            var result = new CheckResult(CheckVocabulary.Duplicates);
            var source = run.Sources[0];
            var (things, boxes, lines) = (new List<Element>(), new List<Box>(), new List<(P3 From, P3 To)?>());
            foreach (var e in run.Bodies)
            {
                result.InScope++;
                result.Try<RevitException>("reading its place", Ids.Of(e.Id), () =>
                {
                    if (source.BoxOf(e) is { } box)
                    {
                        var line = LineOf(e);
                        things.Add(e);
                        boxes.Add(box);
                        lines.Add(line);
                    }
                    else
                    {
                        result.NotChecked("has no shape", Ids.Of(e.Id));
                    }
                });
            }

            int same = 0, over = 0, small = 0;
            var visited = 0;
            var finished = BoxPairs.Within(boxes, Duplicates.SamePlace, (i, j) =>
            {
                if (Ids.Of(things[i].Id) > Ids.Of(things[j].Id))
                {
                    (i, j) = (j, i);
                }

                result.Try<RevitException>("comparing two elements", Ids.Of(things[i].Id) + " x " + Ids.Of(things[j].Id), () => Look(i, j));
                return ++visited % 256 != 0 || !result.StopIfOver(run.Clock);
            });

            void Look(int i, int j)
            {
                var (a, b) = (things[i], things[j]);
                var key = Ids.Of(a.Id) + "+" + Ids.Of(b.Id);
                if (lines[i] is { } p && lines[j] is { } q)
                {
                    if (Ids.OrNull(a.Category?.Id)?.Equals(Ids.OrNull(b.Category?.Id)) == true && Duplicates.Overlap(p.From, p.To, q.From, q.To) is { } overlap && ShareHeight(a, boxes[i], boxes[j]) && !Belong(a, b))
                    {
                        over++;
                        result.Add(1 / overlap.Length, key, () => MepCheck.With(Pair(run, "overlap", a, b), ("length", run.Unit.Length(overlap.Length)), ("beside", run.Unit.Length(overlap.Beside))));
                    }
                }
                else if (SameType(a, b) && Duplicates.Apart(boxes[i], boxes[j]) is { } apart)
                {
                    same++;
                    result.Add(0, key, () => MepCheck.With(Pair(run, "same_place", a, b), ("apart", run.Unit.Length(apart)), ("at", run.Unit.Point(boxes[i].Middle))));
                }
            }

            // Many short runs are one habit of who drew them, so they are one finding for each type.
            var shortRuns = new List<(string Type, long Id, double Length)>();
            var firstOf = new Dictionary<string, Element>();
            for (var i = 0; i < things.Count; i++)
            {
                if (lines[i] is { } line)
                {
                    var length = line.From.DistanceTo(line.To);
                    var least = things[i] is Wall wall ? wall.Width : MepReader.IsRun(things[i]) ? Duplicates.ShortRun : 0;
                    if (length < least)
                    {
                        small++;
                        var e = things[i];
                        if (MepReader.IsRun(e))
                        {
                            var type = Ids.Of(e.GetTypeId()).ToString(System.Globalization.CultureInfo.InvariantCulture);
                            shortRuns.Add((type, Ids.Of(e.Id), length));
                            firstOf[type] = e;
                            continue;
                        }

                        result.Add(1000 + length, "short " + Ids.Of(e.Id), () => MepCheck.With(run.Describe(e), ("problem", "short"), ("length", run.Unit.Length(length)), ("shorter_than", run.Unit.Length(least))));
                    }
                }
            }

            foreach (var type in Fold.By(shortRuns, largest: false))
            {
                result.Add(1000 + type.Worst, "short runs " + type.Key + ":" + type.Count, () => new WireObject
                {
                    { "problem", "short" }, { "category", firstOf[type.Key].Category?.Name }, { "type", CheckRun.TypeName(firstOf[type.Key]) }, { "count", type.Count },
                    { "shortest", run.Unit.Length(type.Worst) }, { "shorter_than", run.Unit.Length(Duplicates.ShortRun) }, { "ids", type.Ids },
                });
            }

            result.Checked = finished ? things.Count : 0;
            result.Summary["same_place"] = same;
            result.Summary["overlap"] = over;
            result.Summary["short"] = small;
            result.Notes.Add("Rules: same type and the same box within " + run.Unit.Text(Duplicates.SamePlace) + "; walls, runs or beams on one line that share more than " + run.Unit.Text(Duplicates.SameLine)
                + "; runs shorter than " + run.Unit.Text(Duplicates.ShortRun) + " (one finding per type, 'short' counts them all), walls shorter than their own thickness.");
            return result;
        }

        private static WireObject Pair(CheckRun run, string problem, Element a, Element b) => new WireObject { { "problem", problem }, { "a", run.Describe(a) }, { "b", run.Describe(b) } };

        /// <summary>The axis of a straight wall (in plan), run or beam.</summary>
        private static (P3 From, P3 To)? LineOf(Element e)
        {
            if (!(e.Location is LocationCurve { Curve: Line { IsBound: true } line }) || !(e is Wall || MepReader.IsRun(e) || CheckRun.Is(e, BuiltInCategory.OST_StructuralFraming)))
            {
                return null;
            }

            var (a, b) = (ModelSource.Of(line.GetEndPoint(0)), ModelSource.Of(line.GetEndPoint(1)));
            return e is Wall ? (new P3(a.X, a.Y, 0), new P3(b.X, b.Y, 0)) : (a, b);
        }

        /// <summary>Walls on one line in plan can stand on top of each other.</summary>
        private static bool ShareHeight(Element e, Box a, Box b) => !(e is Wall) || System.Math.Min(a.Max.Z, b.Max.Z) - System.Math.Max(a.Min.Z, b.Min.Z) > Duplicates.SameLine;

        /// <summary>A storefront lies in its wall on purpose, and the members of a stacked wall stand on each other.</summary>
        private static bool Belong(Element a, Element b) =>
            a is Wall x && b is Wall y && (Holds(x, y) || Holds(y, x) || (x.IsStackedWallMember && y.IsStackedWallMember && x.StackedWallOwnerId == y.StackedWallOwnerId));

        private static bool Holds(Wall wall, Wall inside) => inside.WallType.Kind == WallKind.Curtain && wall.FindInserts(false, false, true, true).Contains(inside.Id);

        private static bool SameType(Element a, Element b)
        {
            var (x, y) = (a.GetTypeId(), b.GetTypeId());
            return x == y && (x != ElementId.InvalidElementId || (a.GetType() == b.GetType() && a.Category?.Id == b.Category?.Id));
        }
    }
}
