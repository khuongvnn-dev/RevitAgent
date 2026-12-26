namespace RevitAgent.Bridge.Tools.Checks
{
    using System.Collections.Generic;
    using System.Linq;
    using Autodesk.Revit.DB;
    using RevitAgent.Contracts.Bridge.Checks;
    using RevitAgent.Contracts.Bridge.Wire;

    /// <summary>
    /// model_check design: is what was asked in the model, and nothing else? The items are those of model_create_elements. Nothing is changed and
    /// no transaction is opened; which element answers for which item is decided in <see cref="DesignMatcher"/>.
    /// </summary>
    internal static class DesignCheck
    {
        public static CheckResult Run(CheckRun run)
        {
            var result = new CheckResult(CheckVocabulary.Design) { Of = "items" };
            var reader = new DesignReader(run);
            var items = reader.Read();
            result.InScope = items.Count;
            var parts = items.SelectMany(i => i.Parts).ToList();
            var things = result.StopIfOver(run.Clock) ? new List<DesignThing>() : DesignThings.Near(run, parts, result);
            var match = result.Stopped ? null : DesignMatcher.Run(parts, things, () => result.StopIfOver(run.Clock));
            if (match == null || match.Stopped || result.Stopped)
            {
                result.Notes.Add("The time was over before every item had its element, so no item is judged. Pass a larger max_seconds or fewer items, for example level by level.");
                return result;
            }

            foreach (var item in items)
            {
                reader.Answers[item.Index] = item.Parts.Where(p => !match.IsWrongKind(p)).SelectMany(match.Of).Select(t => t.Id).ToList();
            }

            var report = new DesignReport(result);
            var compare = new DesignCompare(run, reader, match);
            foreach (var item in items)
            {
                var name = "items[" + item.Index + "] (" + item.Kind + ")";
                if (item.NotJudged != null || result.StopIfOver(run.Clock))
                {
                    report.NotJudged(item.Index, item.Kind, item.NotJudged ?? "the time was over before it was compared");
                    continue;
                }

                try
                {
                    report.Item(item.Index, item.Label, item.Key, compare.Judge(item));
                    report.Ignored(item.Index, DesignKinds.NotLookedAt(item.Kind, item.Raw.Keys.Where(k => item.Raw[k] != null)));
                    foreach (var why in item.NotSeen)
                    {
                        result.NotChecked(why, name);
                    }
                }
                catch (System.Exception ex) // one element that Revit cannot read does not hide what became of the others
                {
                    report.NotJudged(item.Index, item.Kind, "it could not be compared: " + ModelEdit.Reason(ex));
                }
            }

            var excused = Excused(run.Doc, items);
            var carriers = new HashSet<long>(things.Where(t => match.Owner(t) != null).Select(t => DesignThings.CurtainOf(run.Doc.GetElement(Ids.Make(t.Id)))).Where(w => w != null).Select(w => Ids.Of(w!.Id))); // a curtain wall made for the door in it
            var comesWith = DesignRailings.OfHosts(run.Doc, items, reader.Answers);
            foreach (var extra in match.Extras.Where(t => !carriers.Contains(t.Id) && !excused(t) && !comesWith(t)))
            {
                var e = run.Doc.GetElement(Ids.Make(extra.Id));
                report.ExtraElement(extra.Id, e.Category?.Name ?? extra.Category, () => Describe(run, extra, e), match.PlaceOf(extra) is { } part ? "it stands where items[" + part.Item + "] is built already: doubled" : null);
            }

            report.Finish();
            run.Design = report;
            return result;
        }

        private static WireObject Describe(CheckRun run, DesignThing extra, Element e)
        {
            var o = run.Describe(e);
            o["level"] = extra.Level();
            o["at"] = run.Unit.Point(extra.Form == DesignForm.Area ? extra.Box.Middle : extra.From);
            return o;
        }

        /// <summary>What an item asks for that is not compared one by one is no extra: the rooms of an item with 'all', the parts of sleeves and hangers.</summary>
        private static System.Func<DesignThing, bool> Excused(Document doc, List<DesignItem> items)
        {
            var levels = new Dictionary<string, HashSet<string>>(); // the category with the levels where 'all' was asked
            foreach (var item in items.Where(i => i.NotJudged != null && i.Kind is CreateRoomKind.Room or CreateRoomKind.Space))
            {
                var category = DesignKinds.Categories[item.Kind][0];
                if (!levels.TryGetValue(category, out var names))
                {
                    levels[category] = names = new HashSet<string>(System.StringComparer.OrdinalIgnoreCase);
                }

                if (item.Raw["level"] is { } key)
                {
                    names.Add(CreateModelKinds.Levels(doc).FirstOrDefault(l => WireValues.AsString(Ids.Of(l.Id)) == WireValues.AsString(key))?.Name ?? WireValues.AsString(key)!.Trim());
                }
            }

            var types = items.Where(i => i.NotJudged != null && i.Kind is "sleeve" or "hanger" or "fitting" or "cap" or "opening").Select(i => WireValues.AsString(i.Raw["type"])).Where(t => !string.IsNullOrWhiteSpace(t)).Distinct().ToList();
            return t => (levels.TryGetValue(t.Category, out var there) && t.Level() is { } name && there.Contains(name)) || types.Any(asked => DesignNames.Answers(asked, t.Family, t.Type, t.TypeId));
        }
    }
}
