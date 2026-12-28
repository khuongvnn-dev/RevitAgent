namespace RevitAgent.Bridge.Tools.Checks
{
    using System;
    using System.Collections.Generic;
    using System.Linq;
    using Autodesk.Revit.DB;
    using Autodesk.Revit.DB.Architecture;
    using RevitAgent.Contracts.Bridge.Checks;
    using RevitAgent.Contracts.Bridge.Wire;
    using RevitException = Autodesk.Revit.Exceptions.ApplicationException;

    /// <summary>model_check hosts_levels: elements without the level or host they need, or not where these say.</summary>
    internal static class HostLevelCheck
    {
        public static CheckResult Run(CheckRun run)
        {
            var result = new CheckResult(CheckVocabulary.HostsLevels);
            var levels = Levels(run.Doc);
            var counts = new SortedDictionary<string, int>(StringComparer.Ordinal);
            var farRuns = new List<(string Level, long Id, double By)>();
            void Found(Element e, Finding f)
            {
                counts[f.Problem] = counts.TryGetValue(f.Problem, out var n) ? n + 1 : 1;
                result.Add(f.Rank, f.Problem + " " + Ids.Of(e.Id) + f.Mark, () =>
                {
                    var o = MepCheck.With(run.Describe(e), ("problem", f.Problem));
                    if (f.Of != null)
                    {
                        o["of"] = f.Of;
                    }

                    if (f.By is { } by)
                    {
                        o["by"] = run.Unit.Length(by);
                    }

                    return f.More.Aggregate(o, (all, more) => MepCheck.With(all, more));
                });
            }

            foreach (var e in run.Elements.Where(e => CheckRun.IsBody(e) || e is SpatialElement))
            {
                result.InScope++;
                if (result.StopIfOver(run.Clock))
                {
                    continue;
                }

                result.Checked++;
                result.Try<RevitException>("reading its level or host, so not all of it was looked at", Ids.Of(e.Id), () =>
                {
                    foreach (var finding in e is SpatialElement space ? OfSpace(space) : OfElement(run, e, levels, result))
                    {
                        if (finding.Problem == "far_from_level" && CheckVocabulary.IsRunOrFitting(e.Category == null ? null : Ids.BuiltInCategoryName(e.Category.Id)))
                        {
                            farRuns.Add((finding.Of ?? string.Empty, Ids.Of(e.Id), finding.By ?? 0));
                        }
                        else
                        {
                            Found(e, finding);
                        }
                    }
                });
            }

            foreach (var (wall, facts) in OuterSideCheck.Run(run, levels.Select(l => l.ProjectElevation), result))
            {
                Found(wall, new Finding(OuterSideText.Inside, 1) { More = facts });
            }

            foreach (var (member, atStart, by, facts) in OuterFaceCheck.Run(run, levels.Select(l => l.ProjectElevation), result))
            {
                Found(member, new Finding(OuterFaces.Problem, 1) { By = by, More = facts, Mark = atStart ? " start" : " end" });
            }

            foreach (var level in Fold.By(farRuns, largest: true))
            {
                result.Add(10, "runs_far_from_level " + level.Key + ":" + level.Count, () => new WireObject
                {
                    { "listed", "runs_far_from_level" }, { "of", level.Key }, { "count", level.Count }, { "farthest", run.Unit.Length(level.Worst) }, { "ids", level.Ids },
                }, problem: false);
            }

            foreach (var count in counts)
            {
                result.Summary[count.Key] = count.Value;
            }

            if (farRuns.Count > 0)
            {
                result.Summary["runs_far_from_level"] = farRuns.Count;
                result.Notes.Add("Pipes, ducts, trays, conduits and their fittings far from the level they name are listed once per level and are no problem by themselves: a stack goes through all storeys.");
            }

            if (result.InScope > 0)
            {
                result.Notes.Add("Far from its level: the bottom is above the next level or the top below the one before, by more than " + run.Unit.Text(Placing.IntoNextStorey)
                    + "; levels closer than " + run.Unit.Text(Placing.SameStorey) + " count as one storey. Attached walls are not measured at the attached end.");
            }

            return result;
        }

        /// <summary>Where a door or window stands in its wall; NotForThis for anything else.</summary>
        public static LodAnswer InWall(CheckRun run, Element e) =>
            !IsInsert(e) ? LodAnswer.NotForThis
            : (e as FamilyInstance)?.Host is not Wall wall ? LodAnswer.No
            : wall.WallType.Kind == WallKind.Curtain ? LodAnswer.Yes
            : OutsideWall(run.Sources[0], (FamilyInstance)e, wall, out var measured).Count > 0 ? LodAnswer.No
            : measured ? LodAnswer.Yes : LodAnswer.Unknown;

        /// <summary>Whether a wall is tied to something at its top and reaches it.</summary>
        public static LodAnswer ReachesTop(CheckRun run, Element e)
        {
            if (!(e is Wall wall) || wall.IsStackedWallMember)
            {
                return LodAnswer.NotForThis;
            }

            var (_, top) = WallGaps(run, wall);
            return Flag(wall, BuiltInParameter.WALL_TOP_IS_ATTACHED) ? LodAnswer.Yes : TopLevel(wall) == null || top != null ? LodAnswer.No : LodAnswer.Yes;
        }

        private static IEnumerable<Finding> OfSpace(SpatialElement space)
        {
            if (space.Location == null)
            {
                yield return new Finding("not_placed", 1);
            }
            else if (space.Area <= 0)
            {
                var loops = space.GetBoundarySegments(new SpatialElementBoundaryOptions());
                yield return new Finding(loops == null || loops.Count == 0 ? "not_enclosed" : "redundant", 0) { More = { ("level", space.Level?.Name) } };
            }
        }

        private static IEnumerable<Finding> OfElement(CheckRun run, Element e, List<Level> levels, CheckResult result)
        {
            var whole = run.Belonging.WholeOf(e); // a run of a stair, a panel of a curtain wall: judged with that
            var level = run.Belonging.LevelOf(e);
            var instance = e as FamilyInstance;
            var needsHost = instance?.Symbol?.Family?.FamilyPlacementType == FamilyPlacementType.OneLevelBasedHosted;
            if (needsHost && instance!.Host == null)
            {
                yield return new Finding("no_host", 0);
            }
            else if (level == null && whole == null && (e is HostObject || MepReader.IsRun(e) || (instance != null && instance.Host == null)) && !(e is Wall { IsStackedWallMember: true }))
            {
                yield return new Finding(instance == null ? "no_level" : "no_level_and_no_host", 0);
            }

            // Only by a level of its own: the one a fitting takes from the next run does not say where the fitting should be.
            if ((whole == null || e is Wall) && LevelReader.LevelOf(e) is { } own && FarFrom(run.Sources[0], e, own, levels) is { } far)
            {
                yield return new Finding("far_from_level", 1) { By = far, Of = own.Name };
            }

            if (e is Wall wall)
            {
                var (bottom, top) = WallGaps(run, wall);
                var edited = wall.SketchId != ElementId.InvalidElementId;
                if (top is { } t)
                {
                    yield return new Finding("below_its_top_constraint", edited ? 3 : 1) { By = t, Of = TopLevel(wall)?.Name, More = { ("edited_profile", edited ? true : (object?)null) } };
                }

                if (bottom is { } u)
                {
                    yield return new Finding("above_its_base_constraint", edited ? 3 : 1) { By = u, Of = level?.Name, More = { ("edited_profile", edited ? true : (object?)null) } };
                }
            }

            if (instance != null && IsInsert(e) && instance.Host is Wall host && host.WallType.Kind != WallKind.Curtain)
            {
                var outside = OutsideWall(run.Sources[0], instance, host, out var measured);
                foreach (var (what, by) in outside)
                {
                    yield return new Finding(what.Replace(' ', '_'), 1) { By = by, More = { ("wall", Ids.Of(host.Id)) } };
                }

                if (!measured)
                {
                    result.NotChecked("stands in a wall that is not straight, or has no place point: its place in the wall was not measured", Ids.Of(e.Id));
                }
            }
        }

        private static double? FarFrom(ModelSource source, Element e, Level level, List<Level> levels)
        {
            var heights = levels.Select(l => l.ProjectElevation).ToList();
            return source.BoxOf(e) is { } box && Placing.MayBeFar(box.Min.Z, box.Max.Z, level.ProjectElevation, heights) && source.BodyOf(e) is { } body
                ? Placing.FarFromLevel(body.Min.Z, body.Max.Z, level.ProjectElevation, heights) : null;
        }

        internal static bool IsInsert(Element e) => CheckRun.Is(e, BuiltInCategory.OST_Doors) || CheckRun.Is(e, BuiltInCategory.OST_Windows);

        private static List<Level> Levels(Document doc) => new FilteredElementCollector(doc).OfClass(typeof(Level)).Cast<Level>().ToList();

        /// <summary>How far a door or window reaches out of its wall; empty when it does not, or when that cannot be measured.</summary>
        internal static List<(string What, double By)> OutsideWall(ModelSource source, FamilyInstance e, Wall wall, out bool measured)
        {
            measured = false;
            var (own, around) = (source.BoxOf(e), source.BoxOf(wall));
            if (!(wall.Location is LocationCurve { Curve: Line { IsBound: true } line }) || !(e.Location is LocationPoint { Point: { } at }) || !(own is { } b) || !(around is { } w))
            {
                return new List<(string What, double By)>();
            }

            measured = true;
            var width = OpeningSizer.SizeOf(e, isWidth: true) ?? 0;
            List<(string What, double By)> Outside(Box own) =>
                Placing.OutsideWall(ModelSource.Of(at), width, own.Min.Z, own.Max.Z, ModelSource.Of(line.GetEndPoint(0)), ModelSource.Of(line.GetEndPoint(1)), wall.Width, w.Min.Z, w.Max.Z);

            // The body lies in its box, so it is read only when the box is not in the wall: that also holds the invisible lines of the family.
            var found = Outside(b);
            return found.Count > 0 && source.BodyOf(e) is { } body ? Outside(body) : found;
        }

        /// <summary>What is missing between a wall and the heights it names; null where it reaches them, is attached or names none.</summary>
        private static (double? Bottom, double? Top) WallGaps(CheckRun run, Wall wall)
        {
            if (wall.IsStackedWallMember || !(run.Sources[0].BoxOf(wall) is { } box))
            {
                return (null, null);
            }

            var foot = wall.Document.GetElement(wall.get_Parameter(BuiltInParameter.WALL_BASE_CONSTRAINT)?.AsElementId() ?? ElementId.InvalidElementId) as Level;
            var bottom = foot == null || Flag(wall, BuiltInParameter.WALL_BOTTOM_IS_ATTACHED) ? null
                : Placing.Missing(box.Min.Z - foot.ProjectElevation - MepReader.Number(wall, BuiltInParameter.WALL_BASE_OFFSET));
            var top = !(TopLevel(wall) is { } head) || Flag(wall, BuiltInParameter.WALL_TOP_IS_ATTACHED) ? null
                : Placing.Missing(head.ProjectElevation + MepReader.Number(wall, BuiltInParameter.WALL_TOP_OFFSET) - box.Max.Z);
            return (bottom, top);
        }

        private static Level? TopLevel(Wall wall) => wall.Document.GetElement(wall.get_Parameter(BuiltInParameter.WALL_HEIGHT_TYPE)?.AsElementId() ?? ElementId.InvalidElementId) as Level;

        private static bool Flag(Element e, BuiltInParameter name) => e.get_Parameter(name)?.AsInteger() == 1;

        private sealed class Finding
        {
            public Finding(string problem, double rank) => (Problem, Rank) = (problem, rank);

            public string Problem { get; }

            public double Rank { get; }

            public double? By { get; set; }

            public string? Of { get; set; }

            /// <summary>Tells two findings of one element with the same problem apart.</summary>
            public string? Mark { get; set; }

            public List<(string Name, object? Value)> More { get; set; } = new List<(string Name, object? Value)>();
        }
    }
}
