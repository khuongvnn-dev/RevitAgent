namespace RevitAgent.Bridge.Tools.Checks
{
    using System.Collections.Generic;
    using System.Linq;
    using Autodesk.Revit.DB;
    using Autodesk.Revit.DB.Mechanical;
    using Autodesk.Revit.DB.Plumbing;
    using RevitAgent.Contracts.Bridge.Checks;
    using RevitAgent.Contracts.Bridge.Wire;
    using RevitException = Autodesk.Revit.Exceptions.ApplicationException;

    /// <summary>model_check lod: measures the facts of every element and lets <see cref="LodRules"/> grade them. Equal results of one type are one finding.</summary>
    internal static class LodCheck
    {
        private const int MaxIds = 20;

        public static CheckResult Run(CheckRun run)
        {
            var result = new CheckResult(CheckVocabulary.Lod);
            var groups = new Dictionary<string, Group>();
            foreach (var e in run.Bodies)
            {
                result.InScope++;
                if (result.StopIfOver(run.Clock))
                {
                    continue;
                }

                LodGrade grade;
                List<string> requirements;
                try
                {
                    var facts = FactsOf(run, e);
                    (grade, requirements) = (LodRules.Grade(facts), facts.RequirementsFailed);
                }
                catch (RevitException ex)
                {
                    result.NotChecked("Revit could not read it: " + ex.Message.Trim(), Ids.Of(e.Id));
                    continue;
                }

                result.Checked++;
                var key = string.Join("|", Ids.OrNull(e.Category?.Id), Ids.Of(e.GetTypeId()), grade.Level, string.Join(",", grade.Missing.Concat(grade.Unknown).Select(r => r.Id)), string.Join(",", requirements));
                if (!groups.TryGetValue(key, out var group))
                {
                    groups[key] = group = new Group(e, grade, requirements);
                }

                group.Ids.Add(Ids.Of(e.Id));
            }

            var numbers = new[] { 200, 300, 350 }.Select(l => (Level: l, Count: groups.Values.Where(g => g.Grade.Level == l).Sum(g => g.Ids.Count))).ToList();
            foreach (var (level, count) in numbers)
            {
                result.Summary["lod_" + level] = count;
            }

            result.Summary["categories"] = groups.Values.GroupBy(g => g.First.Category?.Name ?? string.Empty).OrderBy(g => g.Key).Select(g =>
            {
                var o = new WireObject { { "category", g.Key } };
                foreach (var level in g.GroupBy(x => x.Grade.Level).OrderBy(x => x.Key))
                {
                    o["lod_" + level.Key] = level.Sum(x => x.Ids.Count);
                }

                var missing = new WireObject();
                foreach (var rule in g.SelectMany(x => x.Grade.Missing.Select(r => (r.Id, x.Ids.Count))).GroupBy(r => r.Id))
                {
                    missing[rule.Key] = rule.Sum(r => r.Count);
                }

                o["missing"] = missing.Count > 0 ? missing : null;
                return o;
            }).ToList();

            foreach (var group in groups.Values)
            {
                result.Add((group.Grade.Level * 1e6) - group.Ids.Count, () => ToWire(run, group), group.Grade.Level < 300);
            }

            result.Notes.Add(LodRules.Basis);
            return result;
        }

        /// <summary>Everything the grading table asks for. A new rule gets its fact here.</summary>
        private static LodFacts FactsOf(CheckRun run, Element e)
        {
            var type = e.Document.GetElement(e.GetTypeId()) as ElementType;
            var category = e.Category == null ? null : Ids.BuiltInCategoryName(e.Category.Id);
            var facts = new LodFacts
            {
                Group = LodRules.GroupOf(category),
                Family = (e as FamilyInstance)?.Symbol?.FamilyName,
                Type = type?.Name,
                IsPlaceholder = e is Pipe { IsPlaceholder: true } || e is Duct { IsPlaceholder: true },
                IsSolid = e is DirectShape,
                NoCategoryMeaning = CheckRun.Is(e, BuiltInCategory.OST_GenericModel),
                HasMaterial = e.GetMaterialIds(false).Count > 0,
                HasLevelOrHost = LevelReader.LevelOf(e) != null || (e as FamilyInstance)?.Host != null,
                InWall = HostLevelCheck.InWall(run, e),
                ReachesTop = HostLevelCheck.ReachesTop(run, e),
            };
            if (type is HostObjAttributes attributes && attributes.GetCompoundStructure() is { } structure)
            {
                var layers = structure.GetLayers();
                facts.Layers = layers.Count;
                facts.ZeroLayers = layers.Count(l => l.Width <= 0 && l.Function != MaterialFunctionAssignment.Membrane);
                facts.LayersWithoutMaterial = layers.Count(l => l.MaterialId == ElementId.InvalidElementId);
            }

            if (MepReader.IsMep(e))
            {
                var ends = MepReader.Ends(e);
                (facts.Ends, facts.OpenEnds) = (ends.Count, ends.Count(c => !c.IsConnected));
                var joints = MepCheck.JointsOf(e, out _, out var unread);
                facts.JointsAgree = joints.Count == 0 && unread == 0 ? (bool?)null : unread == 0 && joints.All(j => j.Differences.Count == 0);
                facts.SizeInTable = MepReader.IsRun(e) ? run.Sizes.Has(e, out _) : null;
            }

            if (run.Rules.Count > 0)
            {
                facts.RequirementsMet = RuleCheck.Judge(run, e, facts.RequirementsFailed);
            }

            return facts;
        }

        private static WireObject ToWire(CheckRun run, Group group)
        {
            var o = new WireObject { { "lod", group.Grade.Level }, { "category", group.First.Category?.Name }, { "type", CheckRun.TypeName(group.First) }, { "elements", group.Ids.Count } };
            if (group.Grade.Missing.Count > 0)
            {
                o["missing"] = group.Grade.Missing.Select(r => new WireObject { { "rule", r.Id }, { "for", r.Level }, { "text", r.Missing + (r.Id == "requirements" ? ": " + string.Join(", ", group.Requirements) : string.Empty) } }).ToList();
            }

            if (group.Grade.Unknown.Count > 0)
            {
                o["not_measured"] = group.Grade.Unknown.Select(r => r.Id).ToList();
            }

            if (group.Grade.NoHigherRule)
            {
                o["note"] = "no rule for 350 applies to it, so 350 is not claimed";
            }

            o["ids"] = group.Ids.Take(MaxIds).ToList();
            return o;
        }

        private sealed class Group
        {
            public Group(Element first, LodGrade grade, List<string> requirements) => (First, Grade, Requirements) = (first, grade, requirements);

            public Element First { get; }

            public LodGrade Grade { get; }

            public List<string> Requirements { get; }

            public List<long> Ids { get; } = new List<long>();
        }
    }
}
