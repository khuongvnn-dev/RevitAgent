namespace RevitAgent.Bridge.Tools
{
    using System.Collections.Generic;
    using System.Diagnostics;
    using System.Linq;
    using Autodesk.Revit.DB;
    using RevitAgent.Contracts.Bridge;
    using RevitAgent.Contracts.Bridge.Checks;
    using RevitAgent.Contracts.Bridge.Wire;

    /// <summary>The actions join, unjoin and cut_joined: which elements are joined, and which of two joined ones keeps the volume they share.</summary>
    internal static partial class TransformTools
    {
        private const double CubicMeter = 1 / (0.3048 * 0.3048 * 0.3048); // cubic feet

        private static WireObject Join(Document doc, List<ElementId> ids, string action, long? target)
        {
            if (target.HasValue && ids.Contains(Find.ById(doc, target.Value, "target").Id))
            {
                throw ToolArgs.Invalid("'target' is one of 'ids' too: it takes the other element of the join. Nothing was changed.");
            }

            if (action == JoinOrder.Join && target == null)
            {
                throw ToolArgs.Invalid("'join' needs as 'target' the id of the element that 'ids' are joined to.");
            }

            var plan = JoinOrder.Plan(action, ids.Select(Ids.Of).ToList(), id => JoinOrders.JoinedTo(doc, id), (by, of) => JoinOrders.Cuts(doc, by, of), target);
            if (action == JoinOrder.Cut && plan.Pairs.Count + plan.Done.Count == 0)
            {
                throw ToolArgs.Invalid("Nothing was changed: " + (plan.Between.Count > 0
                    ? "these elements are joined only to each other. Give the ones that shall cut as 'ids' and the other one as 'target'."
                    : "not joined to " + (target.HasValue ? Label(doc, Ids.Make(target.Value)) : "anything") + ": " + Labels(doc, plan.Alone) + ". Join them first (action join, target)."));
            }

            var others = plan.Pairs.Concat(plan.Done).Select(p => p.Of).Distinct().Where(id => !ids.Contains(Ids.Make(id))).ToList();
            var (before, unread) = Volumes(doc, ids.Select(Ids.Of).Concat(others));
            return ModelEdit.Run(
                doc,
                Tool,
                () =>
                {
                    if (plan.Pairs.Count > 0)
                    {
                        Apply(doc, plan.Pairs.Select(p => p.By).Distinct().Select(Ids.Make).ToList(), action == JoinOrder.Cut ? "turn the join order of" : action, set =>
                        {
                            foreach (var pair in plan.Pairs.Where(p => set.Contains(Ids.Make(p.By))))
                            {
                                JoinOrders.Do(doc, action, pair);
                            }
                        });
                    }
                },
                () =>
                {
                    var notes = new List<string>();
                    NoteShown(notes, ids.Count);
                    var (after, left) = Volumes(doc, ids.Select(Ids.Of).Concat(others).Where(id => before[id].HasValue));
                    bool IsJoined((long By, long Of) p) => JoinOrders.JoinedTo(doc, p.By).Contains(p.Of);
                    var held = plan.Pairs.Where(p => action switch { JoinOrder.Join => !IsJoined(p), JoinOrder.Unjoin => IsJoined(p), _ => !IsJoined(p) || !JoinOrders.Cuts(doc, p.By, p.Of) }).ToList();
                    Note(notes, "Revit gave no error but did not " + (action == JoinOrder.Cut ? "turn the join order of" : action) + ": ", Pairs(held));
                    Note(notes, action == JoinOrder.Join ? "Joined before: " : "In this order before: ", Pairs(plan.Done));
                    Note(notes, "Both are in 'ids', so their order stays; name one as 'target' to change it: ", Pairs(plan.Between));
                    Note(notes, "Not joined to " + (target.HasValue ? "the target: " : "anything: "), plan.Alone.Select(id => Label(doc, Ids.Make(id))).ToList());
                    Note(notes, "Nothing is left of these, the elements that cut them hold their volume: ", after.Where(v => v.Value is { } now && JoinOrder.IsNothing(now) && before[v.Key] is { } was && !JoinOrder.IsNothing(was)).Select(v => Label(doc, Ids.Make(v.Key))).ToList());
                    if (unread + left > 0)
                    {
                        notes.Add("Not measured, to save time: the volumes of " + (unread + left) + " elements, which are empty here. The change itself is done for all.");
                    }

                    WireObject Row(long id) => JoinRow(doc, id, before[id], after.TryGetValue(id, out var now) ? now : null);
                    var result = new WireObject
                    {
                        { "action", action },
                        { "count", ids.Count },
                        { "changed", plan.Pairs.Count - held.Count },
                        { "volume_unit", "m3" },
                        { "elements", ids.Take(MaxShown).Select(id => Row(Ids.Of(id))).ToList() },
                        { "others", others.Take(MaxShown).Select(Row).ToList() },
                    };
                    if (others.Count > MaxShown)
                    {
                        result["others_total"] = others.Count;
                    }

                    return NewElements.WithNotes(result, notes);
                });
        }

        /// <summary>The volumes of up to 1000 elements and all that is joined to them: the answer must come before the call is over, because the change is made.</summary>
        private static (Dictionary<long, double?> Volumes, int Left) Volumes(Document doc, IEnumerable<long> ids)
        {
            var clock = Stopwatch.StartNew();
            return JoinOrder.Read(ids, id => doc.GetElement(Ids.Make(id)) is { } e ? JoinOrders.Volume(e) : null, () => clock.ElapsedMilliseconds > JoinOrders.MaxMs);
        }

        /// <summary>An element with its volume before and after, what it cuts and what cuts it.</summary>
        private static WireObject JoinRow(Document doc, long id, double? before, double? after)
        {
            var joined = doc.GetElement(Ids.Make(id)) == null ? new List<long>() : JoinOrders.JoinedTo(doc, id);
            var cuts = joined.ToLookup(o => JoinOrders.Cuts(doc, id, o));
            object? Shown(double? volume) => volume.HasValue ? System.Math.Round(volume.Value / CubicMeter, 6) : null;
            return new WireObject
            {
                { "id", id },
                { "name", doc.GetElement(Ids.Make(id)) is { } e ? Describe.SafeName(e) : null },
                { "volume_before", Shown(before) },
                { "volume_after", Shown(after) },
                { "cuts", cuts[true].Take(MaxListed).ToList() },
                { "cut_by", cuts[false].Take(MaxListed).ToList() },
            };
        }

        private static void Note(List<string> notes, string what, List<string> which)
        {
            if (which.Count > 0)
            {
                notes.Add(what + Listed(which) + ".");
            }
        }

        private static List<string> Pairs(IEnumerable<(long By, long Of)> pairs) => pairs.Select(p => p.By + " with " + p.Of).ToList();

        private static string Labels(Document doc, IEnumerable<long> ids) => Listed(ids.Select(id => Label(doc, Ids.Make(id))).ToList());
    }
}
