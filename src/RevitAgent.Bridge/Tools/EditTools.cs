namespace RevitAgent.Bridge.Tools
{
    using System;
    using System.Collections.Generic;
    using System.Linq;
    using Autodesk.Revit.DB;
    using RevitAgent.Contracts.Bridge;
    using RevitAgent.Contracts.Bridge.Wire;
    using RevitAgent.Contracts.Protocol;

    /// <summary>model_set_values: writes parameters, names, types and the pinned state of many elements in one transaction.</summary>
    internal static class EditTools
    {
        private const string Tool = "model_set_values";
        private const string Example = "Example: {\"changes\": [{\"ids\": [1234], \"set\": {\"Comments\": \"checked\"}}]}.";
        private const int MaxElements = 1000;
        private const int MaxShown = 50;
        private const int MaxProblems = 10;
        private const int MaxIds = 10;

        public static object? SetValues(ToolContext ctx)
        {
            var doc = ModelEdit.TargetDocument(ctx, Tool);
            var unknown = new List<long>();
            var targets = Targets(doc, ctx.Args, unknown);
            foreach (var target in targets.Take(MaxShown))
            {
                foreach (var key in target.Values.Keys)
                {
                    target.Before[key] = ParameterWriter.Read(doc, target.Element, key);
                }
            }

            var bodies = BodyWatch.Of(doc, targets.Select(t => (t.Element, t.Values.Keys.AsEnumerable())));
            var others = Neighbours.Of(doc, targets.Select(t => t.Element).ToList());
            var bare = new BareNumbers(takesUnits: false);
            return ModelEdit.WithNote(ctx, Tool, () => bare.Note, () => ModelEdit.Run(doc, Tool, () => WriteAll(doc, targets, unknown, bare), () =>
            {
                var result = Result(doc, targets);
                ReadBack.Try(result, () =>
                {
                    ReadBackReport.Attach(result, targets.Where(t => t.Element.IsValidObject).Select(t => (t.Id, t.Compare())).ToList());
                    ReadBackReport.AddOthers(result, others.Changes(null));
                });
                ModelEdit.AddNotes(result, bodies.Notes());
                return result;
            }));
        }

        /// <summary>The elements of all changes, each once, with every value it gets; ids that do not exist go to <paramref name="unknown"/>.</summary>
        private static List<Target> Targets(Document doc, ToolArgs args, List<long> unknown)
        {
            var targets = new List<Target>();
            var byId = new Dictionary<long, Target>();
            var changes = args.List("changes");
            if (changes.Count == 0)
            {
                throw ToolArgs.Invalid("Pass 'changes'. " + Example);
            }

            for (var i = 0; i < changes.Count; i++)
            {
                var where = "changes[" + i + "]";
                var change = new ToolArgs(changes[i] as WireObject ?? throw ToolArgs.Invalid(where + " must be an object with 'ids' and 'set'. " + Example));
                var ids = change.IdList(change.Has("ids") ? "ids" : "id");
                if (ids.Count == 0)
                {
                    throw ToolArgs.Invalid(where + " has no 'ids' (element ids). " + Example);
                }

                var source = SourceStore.Asked(change.Raw["source"]);
                var set = change.Raw["set"] as WireObject ?? new WireObject();
                if (set.Count == 0 && source == null)
                {
                    throw ToolArgs.Invalid(where + " has no 'set' (an object {name: value}). " + Example);
                }

                foreach (var id in ids)
                {
                    if (!byId.TryGetValue(id, out var target))
                    {
                        if (!(doc.GetElement(Ids.Make(id)) is { } element))
                        {
                            unknown.Add(id);
                            continue;
                        }

                        byId[id] = target = new Target(id, element);
                        targets.Add(target);
                    }

                    target.Source = source ?? target.Source;
                    foreach (var value in set)
                    {
                        target.Values[value.Key] = value.Value;
                    }
                }
            }

            if (targets.Count > MaxElements)
            {
                throw ToolArgs.Invalid(targets.Count + " elements in one call; the limit is " + MaxElements + ". Split the call.");
            }

            return targets;
        }

        private static void WriteAll(Document doc, List<Target> targets, List<long> unknown, BareNumbers bare)
        {
            var writer = new ParameterWriter(doc, bare: bare);

            // The type first: a new one can reset other values.
            var jobs = targets.SelectMany(t => t.Values.Keys.OrderBy(k => string.Equals(k, "Type", StringComparison.OrdinalIgnoreCase) ? 0 : 1).Select(k => (Target: t, Key: k))).ToList();
            var refused = Write(writer, jobs);
            if (refused.Count > 0 && refused.Count < jobs.Count)
            {
                // One value can unlock another, whatever their order: Top Constraint = none makes Unconnected Height writable.
                doc.Regenerate();
                refused = Write(writer, refused.Select(r => (r.Target, r.Key)));
            }

            if (refused.Count > 0 || unknown.Count > 0)
            {
                throw Refusal(doc, refused, unknown);
            }

            foreach (var target in targets)
            {
                SourceStore.Write(new[] { target.Element }, target.Source);
            }
        }

        private static List<(Target Target, string Key, BridgeToolException Error)> Write(ParameterWriter writer, IEnumerable<(Target Target, string Key)> jobs)
        {
            var refused = new List<(Target, string, BridgeToolException)>();
            foreach (var (target, key) in jobs)
            {
                try
                {
                    target.Element = writer.Write(target.Element, key, target.Values[key]);
                    if (AskedValue.Of(writer.Stored, target.Element, key, target.Values[key]) is { } asked)
                    {
                        target.Asked.Add(asked);
                    }
                }
                catch (BridgeToolException ex)
                {
                    refused.Add((target, key, ex));
                }
            }

            return refused;
        }

        /// <summary>One error for the whole call; elements with the same problem are named together.</summary>
        private static BridgeToolException Refusal(Document doc, List<(Target Target, string Key, BridgeToolException Error)> refused, List<long> unknown)
        {
            var problems = refused.GroupBy(r => (r.Key, r.Error.Message)).Select(g => "'" + g.Key.Key + "' on " + Who(g.Select(r => r.Target).ToList()) + ": " + g.Key.Message).ToList();
            var codes = refused.Select(r => r.Error.Code).ToList();
            if (unknown.Count > 0)
            {
                problems.Insert(0, "No element in '" + doc.Title + "' has the id " + Some(unknown) + ".");
                codes.Add(GatewayErrorCodes.NotFound);
            }

            return new BridgeToolException(
                codes.Distinct().Count() == 1 ? codes[0] : GatewayErrorCodes.ValidationFailed,
                "Nothing was changed. " + string.Join(" | ", problems.Take(MaxProblems)) + (problems.Count > MaxProblems ? " | " + (problems.Count - MaxProblems) + " more problems." : string.Empty));
        }

        private static string Who(List<Target> targets) =>
            targets.Count == 1 ? targets[0].Tag : targets.Count + " elements (ids " + Some(targets.Select(t => t.Id).ToList()) + ")";

        private static string Some(List<long> ids) => string.Join(", ", ids.Take(MaxIds)) + (ids.Count > MaxIds ? ", ... (" + ids.Count + ")" : string.Empty);

        private static WireObject Result(Document doc, List<Target> targets)
        {
            var elements = new List<object?>();
            foreach (var target in targets.Take(MaxShown))
            {
                var element = target.Element;
                if (!element.IsValidObject)
                {
                    elements.Add(new WireObject { { "id", target.Id }, { "deleted", true } }); // by another change of this call, such as a panel of a wall that got another type
                    continue;
                }

                var values = new WireObject();
                foreach (var before in target.Before)
                {
                    var after = target.Asked.Find(a => a.Key == before.Key) is { } asked ? asked.Shown(element) : ParameterWriter.Read(doc, element, before.Key);
                    values[before.Key] = new WireObject { { "before", before.Value }, { "after", after } };
                }

                var item = new WireObject { { "id", target.Id }, { "name", Describe.SafeName(element) }, { "values", values } };
                if (target.Source != null)
                {
                    item["source"] = SourceStore.Read(element);
                }

                if (Ids.Of(element.Id) != target.Id)
                {
                    item["replaced_id"] = Ids.Of(element.Id);
                }

                elements.Add(item);
            }

            var result = new WireObject { { "changed", targets.Count }, { "elements", elements } };
            if (targets.Count > MaxShown)
            {
                result["truncated"] = true;
            }

            return result;
        }

        private sealed class Target
        {
            public Target(long id, Element element)
            {
                Id = id;
                Element = element;
                Tag = ParameterWriter.Tag(element);
            }

            /// <summary>The id the caller gave.</summary>
            public long Id { get; }

            /// <summary>Id and name before the call, for error messages.</summary>
            public string Tag { get; }

            /// <summary>The element that has the values: another one than the caller named when Revit replaced it for a new type.</summary>
            public Element Element { get; set; }

            /// <summary>Where the caller says the new values come from.</summary>
            public string? Source { get; set; }

            public List<AskedValue> Asked { get; } = new List<AskedValue>();

            public Comparison Compare()
            {
                var check = new Comparison(null);
                Asked.ForEach(a => a.Compare(check, Element));
                return check;
            }

            public WireObject Values { get; } = new WireObject();

            public WireObject Before { get; } = new WireObject();
        }
    }
}
