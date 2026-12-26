namespace RevitAgent.Contracts.Bridge.Checks
{
    using System;
    using System.Collections.Generic;
    using System.Linq;

    /// <summary>What sort of thing a run goes through, in the order in which a missing opening matters.</summary>
    public static class HostKinds
    {
        public const string Beam = "beam";
        public const string Column = "column";
        public const string Foundation = "foundation";
        public const string StructuralWall = "structural_wall";
        public const string StructuralFloor = "structural_floor";
        public const string Roof = "roof";
        public const string Floor = "floor";
        public const string Other = "other";
        public const string Wall = "wall";

        private static readonly string[] Order = { Beam, Column, Foundation, StructuralWall, StructuralFloor, Roof, Floor, Other, Wall };

        /// <param name="category">OST_ name.</param>
        /// <param name="structural">What the wall or floor says about itself.</param>
        public static string Of(string? category, bool structural)
        {
            switch (category)
            {
                case "OST_StructuralFraming":
                    return Beam;
                case "OST_StructuralColumns":
                case "OST_Columns":
                    return Column;
                case "OST_StructuralFoundation":
                    return Foundation;
                case "OST_Walls":
                    return structural ? StructuralWall : Wall;
                case "OST_Floors":
                    return structural ? StructuralFloor : Floor;
                case "OST_Roofs":
                    return Roof;
                default:
                    return Other;
            }
        }

        /// <summary>0 for a beam: nobody may drill it on site. Partitions come last.</summary>
        public static int Rank(string kind) => Math.Max(0, Array.IndexOf(Order, kind));
    }

    /// <summary>Counts crossings by the sort of host and the link it is in.</summary>
    public sealed class HostTally
    {
        private readonly Dictionary<(string Kind, string Link), Dictionary<string, int>> _rows = new Dictionary<(string Kind, string Link), Dictionary<string, int>>();

        /// <param name="link">The title of the link; empty for the model itself.</param>
        public void Add(string kind, string? link, string opening)
        {
            var key = (kind, link ?? string.Empty);
            if (!_rows.TryGetValue(key, out var row))
            {
                _rows[key] = row = new Dictionary<string, int>();
            }

            row[opening] = row.TryGetValue(opening, out var n) ? n + 1 : 1;
        }

        /// <summary>One row per sort and link, what matters most first.</summary>
        public IEnumerable<(string Kind, string Link, int Crossings, IReadOnlyDictionary<string, int> Openings)> Rows() =>
            _rows.OrderBy(r => HostKinds.Rank(r.Key.Kind)).ThenBy(r => r.Key.Link, StringComparer.Ordinal)
                .Select(r => (r.Key.Kind, r.Key.Link, r.Value.Values.Sum(), (IReadOnlyDictionary<string, int>)r.Value));
    }
}
