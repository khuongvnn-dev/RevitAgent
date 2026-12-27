namespace RevitAgent.Contracts.Bridge
{
    using System;
    using System.Collections.Generic;
    using System.Linq;

    /// <summary>
    /// Which doors and windows to read in a plan made for them, and what the plan has proved. That a family draws no swing may be said only when one
    /// of its instances was in the plan, cut at its own height: one that is hidden there (workset, phase, option) says nothing about its family.
    /// Heights are feet. Compiled into the Bridge as linked source; plain C# for net48 and net8+.
    /// </summary>
    internal sealed class SwingSample
    {
        private readonly Dictionary<long, (long Type, double? Cut)> _doors = new Dictionary<long, (long Type, double? Cut)>();
        private readonly Dictionary<long, HashSet<long>> _read = new Dictionary<long, HashSet<long>>(); // by type
        private readonly HashSet<long> _drawn = new HashSet<long>();
        private readonly HashSet<long> _empty = new HashSet<long>();
        private readonly HashSet<double> _cuts = new HashSet<double>();
        private readonly int _perType;
        private readonly int _maxCuts;

        /// <param name="doors">Their ids and types, and the height that surely cuts them; null when only the usual height of a plan is known.</param>
        /// <param name="perType">So many instances of a type that are in the plan are enough to know how it is drawn.</param>
        /// <param name="maxCuts">Heights to cut at besides the usual one.</param>
        public SwingSample(IEnumerable<(long Door, long Type, double? Cut)> doors, int perType, int maxCuts)
        {
            (_perType, _maxCuts) = (perType, maxCuts);
            foreach (var (door, type, cut) in doors)
            {
                _doors[door] = (type, cut);
            }
        }

        /// <summary>The types that were in the plan and are drawn without a swing.</summary>
        public IEnumerable<long> WithoutSwing => _empty.Where(t => !_drawn.Contains(t));

        /// <summary>Whether to read this door in the plan as it is cut now.</summary>
        public bool Wants(long door, bool isInPlan) => isInPlan && IsOpen(door);

        /// <param name="cut">The height the plan is cut at; null for the usual one.</param>
        public void Read(long door, double? cut, bool hasSwing)
        {
            var (type, own) = _doors[door];
            if (!_read.TryGetValue(type, out var read))
            {
                _read[type] = read = new HashSet<long>();
            }

            read.Add(door);
            if (hasSwing)
            {
                _drawn.Add(type);
            }
            else if (own == cut)
            {
                _empty.Add(type);
            }
        }

        /// <summary>The next height to cut the plan at, for a door that can still tell something; null when there is none or there were enough.</summary>
        public double? NextCut()
        {
            var next = _cuts.Count >= _maxCuts ? null : _doors.Where(d => d.Value.Cut is { } cut && !_cuts.Contains(cut) && IsOpen(d.Key)).Select(d => d.Value.Cut).FirstOrDefault();
            if (next is { } height)
            {
                _cuts.Add(height);
            }

            return next;
        }

        private bool IsOpen(long door)
        {
            var type = _doors[door].Type;
            return !_drawn.Contains(type) && (!_read.TryGetValue(type, out var read) || read.Contains(door) || read.Count < _perType);
        }
    }
}
