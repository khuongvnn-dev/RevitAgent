namespace RevitAgent.Contracts.Bridge.Mep
{
    using System.Collections.Generic;
    using System.Linq;
    using RevitAgent.Contracts.Bridge.Wire;

    /// <summary>One fitting that an item made.</summary>
    internal sealed class MepMade
    {
        public MepMade(long id, string type, string? part)
        {
            Id = id;
            Type = type;
            Part = part;
        }

        public long Id { get; }

        public string Type { get; }

        public string? Part { get; }

        /// <summary>The elements that it is connected to.</summary>
        public List<long> Joins { get; } = new List<long>();
    }

    /// <summary>
    /// What is connected and what is still open around the elements of one item, read back from the model after the call. An answer has a
    /// row per item; long lists are cut and say so, because the gateway cuts an answer of more than 120,000 characters in the middle.
    /// </summary>
    internal sealed class MepReport
    {
        public const string Name = "connections";
        public const int MaxRows = 300; // fittings and open ends of one answer

        public List<MepMade> Fittings { get; } = new List<MepMade>();

        /// <summary>Pairs of elements that the item connected without a fitting between them: a pipe and a pump.</summary>
        public List<(long A, long B)> Direct { get; } = new List<(long A, long B)>();

        public List<MepEnd> Open { get; } = new List<MepEnd>();

        public bool Empty => Fittings.Count + Direct.Count + Open.Count == 0;

        /// <summary>The rows for the answer; items without pipes, ducts or connectors have none.</summary>
        public static List<object?> Wire(IEnumerable<(int Item, MepReport Report)> reports, MepUnits units)
        {
            var left = MaxRows;
            var rows = new List<object?>();
            foreach (var (item, report) in reports.Where(r => !r.Report.Empty))
            {
                var fittings = report.Fittings.Take(left).ToList();
                left -= fittings.Count;
                var direct = report.Direct.Take(left).ToList();
                left -= direct.Count;
                var open = report.Open.Take(left).ToList();
                left -= open.Count;
                var row = new WireObject
                {
                    { "item", item },
                    { "fittings", fittings.Select(f => (object?)new WireObject { { "id", f.Id }, { "type", f.Type }, { "part", f.Part }, { "joins", f.Joins.Select(j => (object?)j).ToList() } }).ToList() },
                    { "joined_without_fitting", direct.Select(d => (object?)new List<object?> { d.A, d.B }).ToList() },
                    { "open_ends", open.Select(e => (object?)new WireObject { { "element", e.Element }, { "at", units.Wire(e.At) }, { "direction", MepJoints.Numbers(e.Out) }, { "size", e.Profile.Text(units) } }).ToList() },
                };
                if (fittings.Count < report.Fittings.Count || direct.Count < report.Direct.Count || open.Count < report.Open.Count)
                {
                    row["fittings_in_all"] = report.Fittings.Count;
                    row["joined_without_fitting_in_all"] = report.Direct.Count;
                    row["open_ends_in_all"] = report.Open.Count;
                }

                rows.Add(row);
            }

            return rows;
        }
    }
}
