namespace RevitAgent.Contracts.Bridge.Checks
{
    using System;
    using System.Collections.Generic;
    using System.Linq;

    /// <summary>
    /// What one item of a design asks for and nothing was compared with. Such an item is right only as far as it was compared, and the summary
    /// must say so: whoever reads "right" believes all of it. Only properties that the caller has passed count; the rest nobody asked.
    /// </summary>
    internal sealed class DesignGaps
    {
        /// <summary>The height in a point [x, y, z]; a property of its own, because the place in plan can be compared without it.</summary>
        public const string Z = "z of points";

        private readonly HashSet<string> _asked;

        /// <param name="asked">The properties the item has a value for.</param>
        public DesignGaps(string kind, IEnumerable<string> asked)
        {
            Kind = kind;
            _asked = new HashSet<string>(asked, StringComparer.Ordinal);
            foreach (var name in DesignKinds.NotLookedAt(kind, _asked.Where(n => n != Z)))
            {
                Add("this check does not look at it for a " + kind.Replace('_', ' '), name);
            }
        }

        public string Kind { get; }

        public SortedSet<string> Properties { get; } = new SortedSet<string>(StringComparer.Ordinal);

        public List<string> Reasons { get; } = new List<string>();

        /// <param name="properties">What the reason is about; those that the item does not have are left out, and with none of them left nothing is told. None at all: only the reason is told.</param>
        public void Add(string why, params string[] properties)
        {
            var asked = properties.Where(_asked.Contains).ToList();
            if (asked.Count == 0 && properties.Length > 0)
            {
                return;
            }

            Properties.UnionWith(asked);
            Tell(asked.Count == 0 ? why : string.Join(" and ", asked.Select(a => "'" + a + "'")) + " not compared: " + why);
        }

        /// <summary>A value in 'set' that Revit does not give now. The parameter is named, because the others in 'set' were compared.</summary>
        public void AddSet(string parameter, string why)
        {
            var name = "set: " + parameter;
            Properties.Add(name);
            Tell("'" + name + "' not compared: " + why);
        }

        private void Tell(string reason)
        {
            if (!Reasons.Contains(reason))
            {
                Reasons.Add(reason);
            }
        }
    }
}
