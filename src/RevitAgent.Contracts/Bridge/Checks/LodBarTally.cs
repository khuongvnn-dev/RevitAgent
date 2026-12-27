namespace RevitAgent.Contracts.Bridge.Checks
{
    using System.Collections.Generic;
    using System.Linq;
    using RevitAgent.Contracts.Bridge.Wire;

    /// <summary>
    /// The sets of bars of a model for model_check lod. Revit counts no material for their category, so they are no bodies and have no grade; whether
    /// each lies in its concrete (the rule bar_in_host) is told beside the grades.
    /// </summary>
    internal sealed class LodBarTally
    {
        public const string Note = "bars: sets of reinforcement are not among the graded elements. in_host counts those of which every bar lies in its host or in the concrete that touches it, such as the crossing wall of a corner (corner_bars: how many sets need that); ids and where name the others.";

        private const int ShownIds = 20;
        private const int ShownPlaces = 10;

        private readonly List<long> _in = new List<long>();
        private readonly List<long> _out = new List<long>();
        private readonly List<string> _where = new List<string>();
        private readonly Dictionary<string, List<long>> _unknown = new Dictionary<string, List<long>>();

        /// <summary>Sets with a bar that lies only in the concrete beside its host.</summary>
        public ICollection<long> CornerBars { get; } = new List<long>();

        public int Sets => _in.Count + _out.Count + _unknown.Sum(u => u.Value.Count);

        /// <param name="where">Rule and place, when the answer is no.</param>
        /// <param name="reason">When there is no answer.</param>
        public void Add(long id, LodAnswer answer, IEnumerable<string> where, string? reason)
        {
            switch (answer)
            {
                case LodAnswer.Yes:
                    _in.Add(id);
                    break;
                case LodAnswer.No:
                    _out.Add(id);
                    _where.AddRange(where);
                    break;
                default:
                    var why = reason ?? "not measured";
                    if (!_unknown.TryGetValue(why, out var ids))
                    {
                        _unknown[why] = ids = new List<long>();
                    }

                    ids.Add(id);
                    break;
            }
        }

        public WireObject ToWire() => new WireObject
        {
            { "sets", Sets },
            { "in_host", _in.Count },
            { "not_in_host", _out.Count },
            { "corner_bars", CornerBars.Count },
            { "corner_ids", CornerBars.Count > 0 ? CornerBars.Take(ShownIds).ToList() : null },
            { "not_measured", _unknown.Sum(u => u.Value.Count) },
            { "ids", _out.Count > 0 ? _out.Take(ShownIds).ToList() : null },
            { "where", _where.Count > 0 ? _where.Take(ShownPlaces).ToList() : null },
            { "not_measured_because", _unknown.Count > 0 ? _unknown.Select(u => new WireObject { { "reason", u.Key }, { "sets", u.Value.Count }, { "ids", u.Value.Take(ShownIds).ToList() } }).ToList() : null },
        };
    }
}
