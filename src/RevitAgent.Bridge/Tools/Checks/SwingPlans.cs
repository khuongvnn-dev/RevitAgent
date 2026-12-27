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
        private const int MaxSame = 3; // instances of one type: one of them can be hidden by its phase or its option

        private readonly CheckRun _run;
        private readonly Dictionary<ElementId, DoorSwing> _known;
        private readonly HashSet<ElementId> _seen = new HashSet<ElementId>(); // types that a plan of ours had in it
        private readonly List<string> _levels = new List<string>();
        private string? _change;

        /// <param name="known">The swings found so far, by type.</param>
        public SwingPlans(CheckRun run, Dictionary<ElementId, DoorSwing> known) => (_run, _known) = (run, known);

        /// <summary>What was done, for the notes of the check; null when nothing was.</summary>
        public string? Note => _levels.Count == 0 ? null
            : "No plan of the project shows how some families open, so a temporary one (detail level Fine) was made and undone for: " + string.Join(", ", _levels) + "." + (_change == null ? string.Empty : " But " + _change + ".");

        /// <summary>Looks at a door in a plan made for it. Returns why there is no swing, for the case that there is none.</summary>
        public string Look(DoorLeaf leaf)
        {
            var (doc, type, level) = (_run.Doc, leaf.Door.Symbol.Id, leaf.Level);
            if (_seen.Contains(type))
            {
                return DoorSwing.DrawsNone;
            }

            if (!TemporaryView.IsAllowed(_run.Context, doc))
            {
                return DoorSwing.NoPlanMayBeMade(level.Name);
            }

            var none = DoorSwing.NoPlanShowsIt(level.Name);
            if (_levels.Count >= MaxPlans || _run.Clock.IsOver)
            {
                return none;
            }

            var others = new FilteredElementCollector(doc).OfClass(typeof(FamilyInstance)).WherePasses(new ElementMulticategoryFilter(new[] { BuiltInCategory.OST_Doors, BuiltInCategory.OST_Windows })).Cast<FamilyInstance>()
                .Where(d => d.LevelId == level.Id && d.Id != leaf.Door.Id && d.Location is LocationPoint && !_seen.Contains(d.Symbol.Id) && !(_known.TryGetValue(d.Symbol.Id, out var swing) && swing.Leaves > 0))
                .GroupBy(d => d.Symbol.Id).SelectMany(g => g.Take(MaxSame));
            var leaves = new[] { leaf.Door }.Concat(others).Select(leaf.Like).ToList();
            var before = TemporaryView.StateOf(doc);
            _levels.Add("'" + level.Name + "'");
            try
            {
                TemporaryView.Undone(doc, BridgeToolNames.ModelCheck, () => DoorLeaf.ReadInNewPlan(doc, level, leaves));
            }
            catch (RevitException ex)
            {
                return none + " (Revit made no temporary plan: " + ModelEdit.Reason(ex) + ")";
            }
            finally
            {
                _change ??= TemporaryView.Change(before, TemporaryView.StateOf(doc));
            }

            foreach (var read in leaves.Where(l => l.Swing != null).GroupBy(l => l.Door.Symbol.Id))
            {
                _seen.Add(read.Key);
                if (read.FirstOrDefault(l => l.Swing!.Leaves > 0) is { } drawn)
                {
                    _known[read.Key] = drawn.Swing!;
                }
            }

            return _seen.Contains(type) ? DoorSwing.DrawsNone : none;
        }
    }
}
