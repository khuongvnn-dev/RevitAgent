namespace RevitAgent.Contracts.Bridge.Mep
{
    using System;
    using System.Collections.Generic;
    using System.Linq;

    /// <summary>A system type (Supply Air, Domestic Cold Water) with what Revit calculates for its networks: All, Flow, None...</summary>
    internal sealed class SystemLevel
    {
        public SystemLevel(long id, string name, string level) => (Id, Name, Level) = (id, name, level);

        public long Id { get; }

        public string Name { get; }

        public string Level { get; }
    }

    /// <summary>The system types of a model, as <see cref="CalculationPause"/> needs them.</summary>
    internal interface ISystemLevels
    {
        IReadOnlyList<SystemLevel> All();

        /// <summary>Why the level of a type must not be written; null when it may.</summary>
        string? WhyNot(long id);

        /// <summary>The level now; null when the type is gone.</summary>
        string? Level(long id);

        /// <summary>Writes a level. Null when Revit took it, else why not: an edit never fails because of it.</summary>
        string? Set(long id, string level);
    }

    /// <summary>
    /// Turns off what Revit calculates for pipe and duct networks while a call changes them, and back on. Seen live on 2026-12-27: after some
    /// batches of new fittings the calculation in the background never ended, and whoever asked for a flow then hung Revit for good. With the
    /// levels at None during the change it ended every time, and the batches took a third of the time.
    /// </summary>
    internal sealed class CalculationPause
    {
        public const string None = "None";

        private readonly ISystemLevels _levels;
        private readonly List<SystemLevel> _types = new List<SystemLevel>();
        private readonly Dictionary<long, SystemLevel> _touched = new Dictionary<long, SystemLevel>();
        private readonly List<(string Name, string Why)> _refused = new List<(string Name, string Why)>();
        private bool _on;

        /// <summary>Decides which types to pause. Before the transaction: in one, Revit does not say reliably who owns an element.</summary>
        /// <param name="leave">Types that the call changes itself: what it writes must stay.</param>
        public CalculationPause(ISystemLevels levels, IEnumerable<long> leave)
        {
            _levels = levels;
            var own = new HashSet<long>(leave);
            foreach (var type in levels.All().Where(t => t.Level != None && !own.Contains(t.Id)))
            {
                if (levels.WhyNot(type.Id) is { } why)
                {
                    _refused.Add((type.Name, why));
                }
                else
                {
                    _types.Add(type);
                }
            }
        }

        /// <summary>The first action of a transaction.</summary>
        public void Begin()
        {
            _on = true;
            foreach (var type in _types.Where(t => _levels.Level(t.Id) != null).ToList())
            {
                if (_levels.Set(type.Id, None) is { } why)
                {
                    _types.Remove(type);
                    _refused.Add((type.Name, why));
                }
                else
                {
                    _touched[type.Id] = type;
                }
            }
        }

        /// <summary>When Revit took back what <see cref="Begin"/> wrote: nothing is paused.</summary>
        public void Refused(string why)
        {
            _refused.AddRange(_touched.Values.Select(t => (t.Name, why)));
            _touched.Clear();
            _types.Clear();
        }

        /// <summary>The last action: every type gets exactly what it had.</summary>
        public void End()
        {
            _on = false;
            foreach (var type in _touched.Values.Where(t => _levels.Level(t.Id) != null))
            {
                _levels.Set(type.Id, type.Level); // whether it took is read in Notes
            }
        }

        /// <summary>A type that the call copied from another one in between: it gets the level of the original, not the pause.</summary>
        public void Copied(long source, long copy)
        {
            if (_on && _touched.TryGetValue(source, out var type))
            {
                _levels.Set(copy, type.Level);
            }
        }

        /// <summary>What the caller has to know, read from the model after the commit.</summary>
        public IEnumerable<string> Notes()
        {
            foreach (var group in _refused.GroupBy(r => r.Why))
            {
                yield return "calculation of system type '" + string.Join("', '", group.Select(r => r.Name).Distinct()) + "' could not be paused (" + group.Key + "): Revit may still be calculating it, so save before anybody asks for a flow.";
            }

            foreach (var type in _touched.Values)
            {
                if (_levels.Level(type.Id) is { } now && now != type.Level)
                {
                    yield return "SERIOUS: the calculation level of system type '" + type.Name + "' (id " + type.Id + ") was '" + type.Level + "' before this call and is '" + now
                        + "' now. Put it back in the properties of that type, or its flows stay wrong.";
                }
            }
        }

        /// <summary>Why a type of a workshared model is left alone; null when it can be written without asking a central model for it.</summary>
        /// <param name="alone">A detached copy, or the central file itself: no other file has a say.</param>
        /// <param name="checkout">CheckoutStatus of the Revit API.</param>
        /// <param name="updates">ModelUpdatesStatus of the Revit API.</param>
        public static string? Owned(bool alone, string checkout, string updates) =>
            checkout == "OwnedByOtherUser" ? "somebody else has it"
            : alone ? null
            : updates is "DeletedInCentral" or "UpdatedInCentral" ? "the central model has a newer one"
            : checkout == "OwnedByCurrentUser" || updates == "NotYetInCentral" ? null
            : "nobody has it checked out, and the central model is not asked for it";
    }
}
