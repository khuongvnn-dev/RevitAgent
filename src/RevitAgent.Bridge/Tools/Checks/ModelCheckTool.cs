namespace RevitAgent.Bridge.Tools.Checks
{
    using System;
    using System.Collections.Generic;
    using System.Linq;
    using RevitAgent.Contracts.Bridge.Checks;
    using RevitAgent.Contracts.Bridge.Wire;

    /// <summary>
    /// model_check: measures a model and reports what it finds; it never changes anything and needs no transaction. The decisions are plain
    /// C# in Contracts/Bridge/Checks, where they are unit-tested; the classes here only read Revit.
    /// </summary>
    internal static class ModelCheckTool
    {
        private static readonly Dictionary<string, Func<CheckRun, CheckResult>> Checks = new Dictionary<string, Func<CheckRun, CheckResult>>
        {
            { CheckVocabulary.OpenEnds, MepCheck.RunOpenEnds },
            { CheckVocabulary.Joints, MepCheck.RunJoints },
            { CheckVocabulary.Duplicates, DuplicateCheck.Run },
            { CheckVocabulary.Clash, ClashCheck.Run },
            { CheckVocabulary.Penetrations, PenetrationCheck.Run },
            { CheckVocabulary.HostsLevels, HostLevelCheck.Run },
            { CheckVocabulary.Rules, RuleCheck.Run },
            { CheckVocabulary.Design, DesignCheck.Run },
            { CheckVocabulary.Lod, LodCheck.Run },
        };

        private static readonly CheckMemory Memory = new CheckMemory();
        private static readonly System.Diagnostics.Stopwatch SinceStart = System.Diagnostics.Stopwatch.StartNew();

        public static object? Run(ToolContext ctx)
        {
            var asked = ctx.Args.List("checks").Select(WireValues.AsString).ToList();
            var unknown = asked.Where(c => CheckVocabulary.Check(c) == null).ToList();
            if (asked.Count == 0 || unknown.Count > 0)
            {
                throw ToolArgs.Invalid((unknown.Count > 0 ? "Unknown check '" + unknown[0] + "'. " : string.Empty) + "'checks' must list one or more of: " + string.Join(", ", CheckVocabulary.All) + ".");
            }

            var run = new CheckRun(ctx);
            var (offset, limit) = (ctx.Args.Offset(), ctx.Args.Long("limit") == 0 ? 0 : ctx.Args.Limit("limit", CheckVocabulary.DefaultLimit, CheckVocabulary.MaxLimit)); // 0: only the counts
            var names = CheckVocabulary.All.Where(c => asked.Any(a => CheckVocabulary.Check(a) == c)).ToList();
            var results = new List<CheckResult>();
            foreach (var name in names)
            {
                run.Clock.Next(names.Count - results.Count);
                results.Add(RunOne(name, run));
            }

            // What is remembered must be what the caller got: a call that comes to a calculated value is thrown away and runs again.
            if (!NetworkCalculation.WasNotQuiet)
            {
                foreach (var (name, result) in names.Zip(results, (n, r) => (Name: n, Result: r)).Where(x => !x.Result.Stopped))
                {
                    result.Change = Memory.Compare(name + "|" + run.Question, result.Keys, offset > 0, SinceStart.Elapsed.TotalSeconds);
                }
            }

            return new WireObject
            {
                { "document", run.Doc.Title },
                { "units", run.Unit.Name },
                { "scope", run.ScopeInfo() },
                { "complete", results.All(r => r.Complete) },
                { "elapsed_ms", (long)(run.Clock.Elapsed * 1000) },
                { "checks", results.Select(r => r.ToWire(run.Clock, offset, limit)).ToList() },
            };
        }

        /// <summary>An error of Revit in one check is told in its result; what the other checks measured is not lost.</summary>
        private static CheckResult RunOne(string name, CheckRun run)
        {
            try
            {
                var result = Checks[name](run);
                run.TellUnread(result);
                return result;
            }
            catch (Autodesk.Revit.Exceptions.ApplicationException ex)
            {
                var result = new CheckResult(name);
                result.NotChecked("Revit ended this check with an error, so nothing of it counts: " + Attempt.Why(ex), "everything");
                run.TellUnread(result);
                return result;
            }
        }
    }
}
