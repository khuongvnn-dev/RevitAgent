namespace RevitAgent.Bridge.Tools.Checks
{
    using System.Collections.Generic;
    using System.Linq;
    using Autodesk.Revit.DB;
    using Autodesk.Revit.DB.Mechanical;
    using Autodesk.Revit.DB.Plumbing;
    using Autodesk.Revit.DB.Structure;
    using RevitAgent.Contracts.Bridge.Checks;
    using RevitAgent.Contracts.Bridge.Wire;
    using RevitException = Autodesk.Revit.Exceptions.ApplicationException;

    /// <summary>model_check lod: measures the facts of every element and lets <see cref="LodRules"/> grade them. Equal results of one type are one finding.</summary>
    internal static class LodCheck
    {
        private const int MaxIds = 20;
        private const int MaxTypes = 5;
        private const int MaxPlaces = 10;

        public static CheckResult Run(CheckRun run)
        {
            var result = new CheckResult(CheckVocabulary.Lod);
            var groups = new Dictionary<string, Group>();
            var measures = new LodMeasures(run, result);
            foreach (var e in run.Bodies)
            {
                result.InScope++;
                if (result.StopIfOver(run.Clock))
                {
                    continue;
                }

                LodGrade grade;
                List<string> requirements;
                var (why, unmeasured) = (new List<string>(), new Dictionary<string, string>());
                try
                {
                    var facts = FactsOf(run, e, measures, why, unmeasured);
                    (grade, requirements) = (LodRules.Grade(facts), facts.RequirementsFailed);
                }
                catch (RevitException ex)
                {
                    result.NotChecked("Revit could not read it: " + ex.Message.Trim(), Ids.Of(e.Id));
                    continue;
                }

                result.Checked++;
                // One finding per family, not one for each of its types: what is missing is a matter of the family.
                var key = string.Join("|", Ids.OrNull(e.Category?.Id), (e as FamilyInstance)?.Symbol?.Family?.Id is { } family ? Ids.Of(family) : Ids.Of(e.GetTypeId()), grade.Key, string.Join(",", requirements));
                if (!groups.TryGetValue(key, out var group))
                {
                    groups[key] = group = new Group(e, grade, requirements);
                }

                group.Why.AddRange(why.Take(MaxPlaces - group.Why.Count));
                foreach (var rule in grade.Unknown)
                {
                    var reason = (rule.Id, unmeasured.TryGetValue(rule.Id, out var text) ? text : LodRules.WhyNotMeasured(rule.Id));
                    if (!group.Unmeasured.TryGetValue(reason, out var ids))
                    {
                        group.Unmeasured[reason] = ids = new List<long>();
                    }

                    ids.Add(Ids.Of(e.Id));
                }

                group.Ids.Add(Ids.Of(e.Id));
                group.Types.Add(e.Document.GetElement(e.GetTypeId())?.Name ?? string.Empty);
            }

            var numbers = new[] { 200, 300, 350 }.Select(l => (Level: l, Count: groups.Values.Where(g => g.Grade.Level == l).Sum(g => g.Ids.Count))).ToList();
            foreach (var (level, count) in numbers)
            {
                result.Summary["lod_" + level] = count;
            }

            if (run.Design is { } design)
            {
                var compared = groups.Values.SelectMany(g => g.Ids).Count(design.Compared.Contains);
                (result.Summary["compared_with_design"], result.Summary["not_compared_with_design"]) = (compared, result.Checked - compared);
                foreach (var id in groups.Values.SelectMany(g => g.Ids).Where(design.ComparedInPart.Contains))
                {
                    result.NotChecked(LodRules.DesignInPart, id);
                }
            }
            else
            {
                result.Notes.Add(LodRules.NoDesign);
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
                var unknown = new WireObject();
                foreach (var rule in g.SelectMany(x => x.Grade.Unknown.Select(r => (r.Id, x.Ids.Count))).GroupBy(r => r.Id))
                {
                    unknown[rule.Key] = rule.Sum(r => r.Count);
                }

                if (unknown.Count > 0)
                {
                    o["not_measured"] = unknown;
                }

                return o;
            }).ToList();

            // Only what misses something is a finding. That nothing measures 350 for a family is said once for all of them.
            foreach (var entry in groups.Where(g => g.Value.Grade.Missing.Count + g.Value.Grade.Unknown.Count > 0))
            {
                var group = entry.Value;
                result.Add((group.Grade.Level * 1e6) - group.Ids.Count, entry.Key + "|" + group.Ids.Count, () => ToWire(run, group), group.Grade.Level < 300);
            }

            var highest = groups.Values.Where(g => g.Grade.NoHigherRule).ToList();
            if (highest.Count > 0)
            {
                result.Summary["no_rule_for_350"] = new WireObject
                {
                    { "elements", highest.Sum(g => g.Ids.Count) },
                    { "families", highest.GroupBy(g => g.Family).OrderByDescending(g => g.Sum(x => x.Ids.Count)).ThenBy(g => g.Key, System.StringComparer.Ordinal).Take(MaxIds).Select(g => g.Key + ": " + g.Sum(x => x.Ids.Count)).ToList() },
                };
            }

            var undefined = groups.Values.Where(g => g.Grade.IsUndefined).ToList();
            if (undefined.Count > 0)
            {
                result.Summary["no_350_defined"] = new WireObject
                {
                    { "elements", undefined.Sum(g => g.Ids.Count) },
                    { "categories", undefined.GroupBy(g => g.First.Category?.Name ?? string.Empty).OrderByDescending(g => g.Sum(x => x.Ids.Count)).ThenBy(g => g.Key, System.StringComparer.Ordinal).Select(g => g.Key + ": " + g.Sum(x => x.Ids.Count)).ToList() },
                };
                result.Notes.Add("no_350_defined: " + LodQuestions.Undefined);
            }

            var bars = new LodBarTally();
            foreach (var bar in run.Elements.Where(e => e is Rebar or RebarInSystem or RebarContainer).Where(e => !CheckRun.IsBody(e)))
            {
                var (facts, why, unmeasured) = (new LodFacts(), new List<string>(), new Dictionary<string, string>());
                measures.Fill(bar, "OST_Rebar", facts, why, unmeasured);
                bars.Add(Ids.Of(bar.Id), facts.Measured[LodQuestions.BarInHost], why, unmeasured.TryGetValue(LodQuestions.BarInHost, out var reason) ? reason : null);
            }

            if (bars.Sets > 0)
            {
                measures.CornerBars.ForEach(bars.CornerBars.Add);
                result.Summary["bars"] = bars.ToWire();
                result.Notes.Add(LodBarTally.Note);
            }

            if (measures.Clock.Used.Count > 0)
            {
                var seconds = new WireObject();
                foreach (var rule in measures.Clock.Used.OrderByDescending(u => u.Value))
                {
                    seconds[rule.Key] = System.Math.Round(rule.Value, 2);
                }

                result.Summary["seconds_by_rule"] = seconds;
            }

            if (measures.RunsAsked + measures.RunsNotAsked.Count > 0)
            {
                var not = new WireObject();
                foreach (var reason in measures.RunsNotAsked)
                {
                    not[reason.Key] = reason.Value;
                }

                result.Summary["run_support"] = new WireObject { { "asked", measures.RunsAsked }, { "not_asked", not.Count > 0 ? not : null } };
                result.Notes.Add(LodSupports.Note);
            }

            if (measures.Clock.Used.ContainsKey(LodQuestions.ClashFree))
            {
                var (tested, bare, meshed, uncut) = measures.Compared;
                result.Summary["clash_free"] = new WireObject
                {
                    { "pairs_tested", tested },
                    { "near_without_solid", bare.Count > 0 ? bare.Take(MaxIds).ToList() : null },
                    { "near_with_mesh", meshed.Count > 0 ? new WireObject { { "elements", meshed.Count }, { "ids", meshed.Take(MaxIds).ToList() } } : null },
                    { "host_not_cut", uncut.Count > 0 ? new WireObject { { "elements", uncut.Count }, { "ids", uncut.Take(MaxIds).ToList() } } : null },
                };
                if (uncut.Count > 0)
                {
                    result.Notes.Add("host_not_cut: these are hosted, and they lie in the material of their host, which has no hole there. That is usual for a box in a wall; a light or a diffuser in a ceiling needs its opening.");
                }

                if (meshed.Count > 0)
                {
                    result.Notes.Add("near_with_mesh: part of these is a mesh, and something comes into its box. Only their solids were compared, so a yes of clash_free says nothing about the mesh: look at them by eye.");
                }

                result.Notes.Add("clash_free compared each element with everything near it that has a body, but not with " + ClashKinds.LeftOut + ". Hosted, connected and joined elements were taken as right.");
            }

            if (measures.Swallowed.Count > 0)
            {
                result.Summary["without_own_solid"] = new WireObject { { "elements", measures.Swallowed.Count }, { "ids", measures.Swallowed.Take(MaxIds).ToList() } };
                result.Notes.Add(JoinOrder.Swallowed);
            }

            run.NameMissingLinks(result); // what is in them may be what an element stands on
            if (run.Sources.Count > 1)
            {
                result.Notes.Add("Pipes, ducts, trays and conduits in links are not looked at by the rule openings.");
            }

            if (numbers.Where(n => n.Level < 350).Sum(n => n.Count) is > 0 and var below)
            {
                result.Notes.Add("result says only whether something is below 300. " + below + " of " + result.Checked + " elements do not have 350: see missing, not_measured and no_350_defined.");
            }

            result.Notes.Add(LodRules.Basis);
            return result;
        }

        /// <summary>Everything the grading table asks for. A new rule gets its fact here.</summary>
        /// <param name="why">Gets where a rule fails: the place and the nearest neighbour.</param>
        /// <param name="unmeasured">Gets why a rule has no answer.</param>
        private static LodFacts FactsOf(CheckRun run, Element e, LodMeasures measures, List<string> why, Dictionary<string, string> unmeasured)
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
                HasMaterial = e.GetMaterialIds(false).Count > 0 || HangerStandIn.HasMaterial(e),
                HasLevelOrHost = run.Belonging.HasPlace(e),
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

            if (MepReader.IsMep(e, run.Sources[0]))
            {
                var ends = MepReader.Ends(e);
                (facts.Ends, facts.OpenEnds) = (ends.Count, ends.Count(c => !c.IsConnected));
                var joints = MepCheck.JointsOf(e, out _, out var unread);
                facts.JointsAgree = joints.Count == 0 && unread == 0 ? (bool?)null : unread == 0 && joints.All(j => j.Differences.Count == 0);
                facts.SizeInTable = MepReader.IsRun(e) ? run.Sizes.Has(e, out _) : null;
            }

            var supply = ElectricReader.Ends(e, run.WithoutFeed);
            (facts.Ends, facts.OpenEnds) = (facts.Ends + supply.Ends, facts.OpenEnds + supply.Open);
            if (run.Design is { } design && design.Compared.Contains(Ids.Of(e.Id)))
            {
                facts.AsDesigned = design.Differing.Contains(Ids.Of(e.Id)) ? LodAnswer.No : LodAnswer.Yes;
            }

            if (run.Rules.Count > 0)
            {
                facts.RequirementsMet = RuleCheck.Judge(run, e, facts.RequirementsFailed);
            }

            facts.CarriesItsOwnLook = !facts.HasMaterial && IsRenderContent(e, type);
            measures.Fill(e, category, facts, why, unmeasured);
            return facts;
        }

        /// <summary>
        /// RPC content: its type names a file for the render appearance and Revit has no solid of it. A plant or person with a body of its own can have that
        /// parameter too, and then it is still asked for a material.
        /// </summary>
        private static bool IsRenderContent(Element e, ElementType? type) =>
            e is FamilyInstance family && type?.get_Parameter(BuiltInParameter.RENDER_RPC_FILENAME) is { HasValue: true } file
            && !string.IsNullOrWhiteSpace(file.StorageType == StorageType.String ? file.AsString() : file.AsValueString())
            && HostSolids.Whole(family).All(part => HostSolids.Solids(part).Count == 0);

        private static WireObject ToWire(CheckRun run, Group group)
        {
            var o = new WireObject { { "lod", group.Grade.Level }, { "category", group.First.Category?.Name }, { "family", group.Family }, { "types", group.Types.Take(MaxTypes).ToList() }, { "elements", group.Ids.Count } };
            if (group.Types.Count > MaxTypes)
            {
                o["more_types"] = group.Types.Count - MaxTypes;
            }

            if (group.Grade.Missing.Count > 0)
            {
                o["missing"] = group.Grade.Missing.Select(r => new WireObject { { "rule", r.Id }, { "for", r.Level }, { "text", r.Missing + (r.Id == "requirements" ? ": " + string.Join(", ", group.Requirements) : string.Empty) } }).ToList();
            }

            if (group.Grade.Unknown.Count > 0)
            {
                o["not_measured"] = group.Grade.Unknown.Select(r => r.Id).ToList();
                o["not_measured_because"] = group.Unmeasured.OrderByDescending(u => u.Value.Count).Take(MaxIds)
                    .Select(u => new WireObject { { "rule", u.Key.Rule }, { "reason", u.Key.Reason }, { "elements", u.Value.Count }, { "ids", u.Value.Take(MaxIds).ToList() } }).ToList();
            }

            if (group.Why.Count > 0)
            {
                o["where"] = group.Why.Take(MaxPlaces).ToList();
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

            /// <summary>Id, rule and place of the first ones that fail.</summary>
            public List<string> Why { get; } = new List<string>();

            /// <summary>The elements for each rule without an answer and its reason.</summary>
            public Dictionary<(string Rule, string Reason), List<long>> Unmeasured { get; } = new Dictionary<(string Rule, string Reason), List<long>>();

            public SortedSet<string> Types { get; } = new SortedSet<string>(System.StringComparer.Ordinal);

            public string Family => (First as FamilyInstance)?.Symbol?.FamilyName ?? (First.Document.GetElement(First.GetTypeId()) as ElementType)?.FamilyName ?? First.Name;
        }
    }
}
