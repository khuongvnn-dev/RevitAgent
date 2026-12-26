namespace RevitAgent.Contracts.Bridge.Checks
{
    using System;
    using System.Collections.Generic;
    using System.Linq;
    using System.Text.RegularExpressions;

    /// <summary>
    /// The space that has to stay free around a thing (to open a door, to work at it). Many families draw it as a solid, so that it looks to a
    /// clash check like a part of the thing. It is known by the name of its sub-category, or by a parameter for clearance that fits its place
    /// and thickness.
    /// </summary>
    public static class FreeZones
    {
        /// <summary>A thing stands in the free zone of another one.</summary>
        public const string Blocked = "blocked";

        /// <summary>Only the free zones of the two share space, which is allowed in most cases.</summary>
        public const string Overlap = "overlap";

        private const double Same = 0.5 / 304.8;

        private static readonly Regex Name = new Regex(
            @"clearance|clear ?(space|zone|area)|free ?(space|zone)|keep.?out|maintenance|(access|service|working|work) ?(space|zone|area)|クリアランス|メンテ|点検|保守|離隔|作業(スペース|空間)|bảo trì|khoảng hở|wartung|freiraum|dégagement|维护|維護|检修|檢修",
            RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);

        /// <summary>The name of a sub-category or a parameter is one for space to keep free.</summary>
        public static bool IsName(string? name) => name != null && Name.IsMatch(name.Replace('_', ' '));

        /// <summary>
        /// The parameter that makes a solid a free zone, for each solid of a family; null for a part of the thing itself. A solid is a zone when it
        /// is as thick as the clearance and lies at the outside with the rest of the family wholly beside it, or when it goes round all the rest
        /// and is larger by clearances only. That a solid just has the size of a clearance is not enough: a board 700 wide may ask for 700 in
        /// front of it.
        /// </summary>
        /// <param name="solids">In the axes of the family.</param>
        /// <param name="clearances">The parameters for clearance with their length.</param>
        public static string?[] Find(IReadOnlyList<Box> solids, IReadOnlyList<(string Name, double Length)> clearances)
        {
            var result = new string?[solids.Count];
            var wanted = clearances.Where(c => c.Length > Same).ToList();
            for (var i = 0; i < solids.Count && wanted.Count > 0 && solids.Count > 1; i++)
            {
                var rest = solids.Where((_, k) => k != i).ToList();
                var all = Box.Around(rest.SelectMany(b => new[] { b.Min, b.Max }))!.Value;
                result[i] = AtTheSide(solids[i], rest, all, wanted) ?? Around(solids[i], all, wanted);
            }

            return result;
        }

        private static string? AtTheSide(Box solid, List<Box> rest, Box all, List<(string Name, double Length)> clearances)
        {
            for (var axis = 0; axis < 3; axis++)
            {
                var (from, to) = (At(solid.Min, axis), At(solid.Max, axis));
                var outside = from <= At(all.Min, axis) + Same || to >= At(all.Max, axis) - Same;
                var beside = rest.Any(b => At(b.Min, axis) >= to - Same || At(b.Max, axis) <= from + Same);
                if (outside && beside && clearances.FirstOrDefault(c => Math.Abs(c.Length - (to - from)) <= Same).Name is { } name)
                {
                    return name;
                }
            }

            return null;
        }

        private static string? Around(Box solid, Box all, List<(string Name, double Length)> clearances)
        {
            string? first = null;
            for (var axis = 0; axis < 3; axis++)
            {
                foreach (var more in new[] { At(all.Min, axis) - At(solid.Min, axis), At(solid.Max, axis) - At(all.Max, axis) })
                {
                    if (Math.Abs(more) <= Same)
                    {
                        continue;
                    }

                    if (!(clearances.FirstOrDefault(c => Math.Abs(c.Length - more) <= Same).Name is { } name))
                    {
                        return null;
                    }

                    first ??= name;
                }
            }

            return first;
        }

        private static double At(P3 p, int axis) => axis == 0 ? p.X : axis == 1 ? p.Y : p.Z;
    }
}
