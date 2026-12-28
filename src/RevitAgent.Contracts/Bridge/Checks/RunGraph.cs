namespace RevitAgent.Contracts.Bridge.Checks
{
    using System.Collections.Generic;
    using System.Linq;

    /// <summary>
    /// Which connected elements are one run. A run goes on through couplings, elbows, reducers and valves, and straight on through a tee; it
    /// ends at the branch of a tee and at equipment. Findings are grouped by it, and what is connected does not clash.
    /// </summary>
    public sealed class RunGraph
    {
        private const double Straight = 170; // degrees between two ends that make them one line

        private readonly Dictionary<long, Node> _nodes = new Dictionary<long, Node>();
        private Dictionary<long, long>? _runs;
        private ILookup<long, long>? _members;

        /// <param name="ends">Equipment, terminals and fixtures end a run.</param>
        public void Add(long id, bool ends = false)
        {
            if (!_nodes.TryGetValue(id, out var node))
            {
                _nodes[id] = node = new Node();
            }

            node.Ends |= ends;
            (_runs, _members) = (null, null);
        }

        /// <summary>The two elements are connected; the directions point out of each one at the joint. Naming a joint twice does no harm.</summary>
        public void Connect(long a, long b, P3 outOfA, P3 outOfB)
        {
            if (a == b)
            {
                return;
            }

            Add(a);
            Add(b);
            if (!_nodes[a].Links.Any(l => l.To == b))
            {
                _nodes[a].Links.Add((b, outOfA));
                _nodes[b].Links.Add((a, outOfB));
            }
        }

        /// <summary>The number of the run: the lowest id in it. An element that is not in the graph is its own run.</summary>
        public long RunOf(long id) => (_runs ??= Build()).TryGetValue(id, out var run) ? run : id;

        /// <summary>The other elements of the same run.</summary>
        public IEnumerable<long> Others(long id)
        {
            var run = RunOf(id);
            return (_members ??= _runs!.ToLookup(r => r.Value, r => r.Key))[run].Where(other => other != id);
        }

        /// <summary>Connected directly, or both to the same third element (the two pipes at an elbow).</summary>
        public bool AreNeighbours(long a, long b) =>
            a == b || (_nodes.TryGetValue(a, out var first) && _nodes.TryGetValue(b, out var second)
                && (first.Links.Any(l => l.To == b) || first.Links.Any(l => second.Links.Any(m => m.To == l.To))));

        /// <summary>Like <see cref="AreNeighbours"/>, but not through equipment, where a run ends.</summary>
        public bool AreJoined(long a, long b) =>
            a == b || (_nodes.TryGetValue(a, out var first) && _nodes.TryGetValue(b, out var second)
                && (first.Links.Any(l => l.To == b) || first.Links.Any(l => !_nodes[l.To].Ends && second.Links.Any(m => m.To == l.To))));

        /// <summary>The equipment that both are connected to when nothing else joins them: two runs that can meet anywhere, not only there. Empty for all others.</summary>
        public List<long> SharedEnds(long a, long b) =>
            AreJoined(a, b) || !_nodes.TryGetValue(a, out var first) || !_nodes.TryGetValue(b, out var second)
                ? new List<long>()
                : first.Links.Select(l => l.To).Where(to => second.Links.Any(m => m.To == to)).OrderBy(id => id).ToList();

        private Dictionary<long, long> Build()
        {
            var parent = _nodes.Keys.ToDictionary(id => id, id => id);
            var goesOn = _nodes.ToDictionary(n => n.Key, n => LinksOfTheRun(n.Value, out _));
            foreach (var entry in _nodes)
            {
                foreach (var to in goesOn[entry.Key])
                {
                    if (goesOn[to].Contains(entry.Key))
                    {
                        Join(entry.Key, to);
                    }
                }

                // The second line through a cross is a run of its own: its two arms belong together, the cross belongs to the first line.
                LinksOfTheRun(entry.Value, out var second);
                if (second is { } pair && goesOn[pair.A].Contains(entry.Key) && goesOn[pair.B].Contains(entry.Key))
                {
                    Join(pair.A, pair.B);
                }
            }

            return _nodes.Keys.ToDictionary(id => id, Root);

            long Root(long id)
            {
                while (parent[id] != id)
                {
                    id = parent[id] = parent[parent[id]];
                }

                return id;
            }

            void Join(long a, long b)
            {
                var (x, y) = (Root(a), Root(b));
                if (x != y)
                {
                    parent[x > y ? x : y] = x > y ? y : x;
                }
            }
        }

        private static HashSet<long> LinksOfTheRun(Node node, out (long A, long B)? second)
        {
            second = null;
            if (node.Ends)
            {
                return new HashSet<long>();
            }

            if (node.Links.Count <= 2)
            {
                return new HashSet<long>(node.Links.Select(l => l.To));
            }

            var pairs = new List<(long A, long B)>();
            for (var i = 0; i < node.Links.Count; i++)
            {
                for (var j = i + 1; j < node.Links.Count; j++)
                {
                    if (node.Links[i].Out.DegreesTo(node.Links[j].Out) > Straight && !pairs.Any(p => p.A == node.Links[i].To || p.B == node.Links[i].To || p.A == node.Links[j].To || p.B == node.Links[j].To))
                    {
                        pairs.Add((node.Links[i].To, node.Links[j].To));
                    }
                }
            }

            second = pairs.Count > 1 ? pairs[1] : ((long A, long B)?)null;
            return pairs.Count > 0 ? new HashSet<long> { pairs[0].A, pairs[0].B } : new HashSet<long>();
        }

        private sealed class Node
        {
            public bool Ends { get; set; }

            public List<(long To, P3 Out)> Links { get; } = new List<(long To, P3 Out)>();
        }
    }
}
