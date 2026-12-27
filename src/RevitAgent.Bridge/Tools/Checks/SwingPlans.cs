namespace RevitAgent.Bridge.Tools.Checks
{
    using System.Collections.Generic;
    using System.Linq;
    using Autodesk.Revit.DB;
    using RevitAgent.Contracts.Bridge;
    using RevitAgent.Contracts.Protocol;
    using RevitException = Autodesk.Revit.Exceptions.ApplicationException;

    /// <summary>
    /// Plans made only to see how doors and windows open, when no plan of the project shows it. One plan tells every type on its level, and it is
    /// undone before the check goes on (<see cref="TemporaryView"/>). In an original, or in a Revit that the owner has not released, none is made.
    /// </summary>
    internal sealed class SwingPlans
    {
        private const int MaxPlans = 8;
        private const int MaxSame = 3; // instances of one type to read: one can be cut by another element

        private readonly CheckRun _run;
        private readonly Dictionary<ElementId, DoorSwing> _known;
        private readonly HashSet<ElementId> _drawNone = new HashSet<ElementId>(); // types that a plan of ours shows, without a swing
        private readonly Dictionary<ElementId, string?> _planned = new Dictionary<ElementId, string?>(); // the levels, with the reason when Revit made no plan
        private readonly List<string> _levels = new List<string>();
        private string? _change;

        /// <param name="known">The swings found so far, by type.</param>
        public SwingPlans(CheckRun run, Dictionary<ElementId, DoorSwing> known) => (_run, _known) = (run, known);

        /// <summary>What was done, for the notes of the check; null when nothing was.</summary>
        public string? Note => _levels.Count == 0 ? null
            : "No plan of the project shows how some families open, so a temporary one (detail level Fine) was made and undone for: " + string.Join(", ", _levels) + "." + (_change == null ? string.Empty : " But " + _change + ".");

        /// <summary>
        /// Looks at a door in a plan made for its level, and when it is hidden there at others of its type on their levels. Returns why there is no
        /// swing, for the case that there is none.
        /// </summary>
        public string Look(DoorLeaf leaf)
        {
            var (doc, type) = (_run.Doc, leaf.Door.Symbol.Id);
            bool IsKnown() => _drawNone.Contains(type) || (_known.TryGetValue(type, out var swing) && swing.Leaves > 0);
            var refusal = IsKnown() ? null : TemporaryView.WhyNot(_run.Context, doc);
            if (!IsKnown() && refusal == null)
            {
                var levels = new[] { leaf.Level }.Concat(new FilteredElementCollector(doc).WherePasses(new FamilyInstanceFilter(doc, type)).Select(d => doc.GetElement(d.LevelId)).OfType<Level>())
                    .GroupBy(l => l.Id).Select(g => g.First()).Where(l => !_planned.ContainsKey(l.Id)).ToList();
                foreach (var level in levels.TakeWhile(_ => !IsKnown() && _planned.Count < MaxPlans && !_run.Clock.IsOver))
                {
                    Plan(leaf, level);
                }
            }

            return _drawNone.Contains(type) ? DoorSwing.DrawsNone
                : refusal != null ? DoorSwing.NoPlanMayBeMade(leaf.Level.Name, refusal)
                : !_planned.TryGetValue(leaf.Level.Id, out var failed) ? DoorSwing.NoPlanShowsIt(leaf.Level.Name)
                : failed == null ? DoorSwing.NotInOwnPlan(leaf.Level.Name)
                : DoorSwing.NoPlanShowsIt(leaf.Level.Name) + " (Revit made no temporary plan: " + failed + ")";
        }

        /// <summary>One plan tells every type on its level that is not known yet.</summary>
        private void Plan(DoorLeaf asked, Level level)
        {
            var doc = _run.Doc;
            var leaves = new FilteredElementCollector(doc).OfClass(typeof(FamilyInstance)).WherePasses(new ElementMulticategoryFilter(new[] { BuiltInCategory.OST_Doors, BuiltInCategory.OST_Windows })).Cast<FamilyInstance>()
                .Where(d => d.LevelId == level.Id && d.Id != asked.Door.Id && d.Location is LocationPoint && !_drawNone.Contains(d.Symbol.Id) && !(_known.TryGetValue(d.Symbol.Id, out var swing) && swing.Leaves > 0))
                .Select(d => asked.Like(d, level)).ToList();
            if (level.Id == asked.Level.Id)
            {
                leaves.Insert(0, asked.Like(asked.Door, level));
            }

            var before = TemporaryView.StateOf(doc);
            _planned[level.Id] = null;
            _levels.Add("'" + level.Name + "'");
            try
            {
                if (TemporaryView.Undone(doc, BridgeToolNames.ModelCheck, () => DoorLeaf.ReadInNewPlan(doc, level, leaves, MaxSame)) is { } drawNone)
                {
                    _drawNone.UnionWith(drawNone);
                }
                else
                {
                    _planned[level.Id] = "the model has no type of floor plan";
                }
            }
            catch (RevitException ex)
            {
                _planned[level.Id] = ModelEdit.Reason(ex);
            }
            finally
            {
                _change ??= TemporaryView.Change(before, TemporaryView.StateOf(doc));
            }

            foreach (var drawn in leaves.Where(l => l.Swing is { Leaves: > 0 }))
            {
                _known[drawn.Door.Symbol.Id] = drawn.Swing!;
            }
        }
    }
}
