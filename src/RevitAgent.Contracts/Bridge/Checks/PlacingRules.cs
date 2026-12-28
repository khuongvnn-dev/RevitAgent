namespace RevitAgent.Contracts.Bridge.Checks
{
    using System;
    using System.Collections.Generic;
    using System.Linq;

    /// <summary>Whether two elements are the same thing twice.</summary>
    public static class Duplicates
    {
        /// <summary>Boxes whose corners are this close are at the same place.</summary>
        public const double SamePlace = 10 / 304.8;

        /// <summary>Two axes this close beside each other are one line; they overlap from the same length on.</summary>
        public const double SameLine = 10 / 304.8;

        /// <summary>No shorter piece of a pipe, duct, tray or conduit can be cut and joined.</summary>
        public const double ShortRun = 50 / 304.8;

        private const double Parallel = 0.5; // degrees

        /// <summary>The largest distance between the corners of the boxes, when they are at the same place; else null.</summary>
        public static double? Apart(Box a, Box b)
        {
            var apart = Math.Max(a.Min.DistanceTo(b.Min), a.Max.DistanceTo(b.Max));
            return apart <= SamePlace ? apart : (double?)null;
        }

        /// <summary>How long the straight pieces a-b and c-d run on the same line; null when they do not.</summary>
        public static (double Length, double Beside)? Overlap(P3 a, P3 b, P3 c, P3 d)
        {
            var along = (b - a).Unit();
            var angle = along.DegreesTo(d - c);
            if (along.Length < 0.5 || Math.Min(angle, 180 - angle) > Parallel)
            {
                return null;
            }

            double At(P3 p) => (p - a).Dot(along);
            P3 Beside(P3 p) => (p - a) - (along * At(p));
            var (from, to) = (Math.Max(0, Math.Min(At(c), At(d))), Math.Min((b - a).Length, Math.Max(At(c), At(d))));
            var beside = Math.Max(Beside(c).Length, Beside(d).Length);
            return to - from > SameLine && beside <= SameLine ? (to - from, beside) : ((double Length, double Beside)?)null;
        }
    }

    /// <summary>Whether elements stand at the level, in the wall and up to the height that they name.</summary>
    public static class Placing
    {
        /// <summary>Levels closer than this belong to one storey (structural and finished floor).</summary>
        public const double SameStorey = 2 / 0.3048;

        /// <summary>Nothing is made lower than this only because a level lies there: it is the level of a finished floor.</summary>
        public const double LeastHeight = 500 / 304.8;

        /// <summary>The height of a storey above the highest and below the lowest level.</summary>
        public const double UsualStorey = 4 / 0.3048;

        /// <summary>What an element may stick into the next storey.</summary>
        public const double IntoNextStorey = 0.5 / 0.3048;

        /// <summary>A wall is as high as it says within this.</summary>
        public const double HeightTolerance = 10 / 304.8;

        /// <summary>Frames and thresholds may stick out of the wall by this.</summary>
        public const double FrameTolerance = 100 / 304.8;

        /// <summary>
        /// The index of the level that something standing at <paramref name="z"/> on the level <paramref name="own"/> reaches up to: the next one
        /// that is a storey higher than its own. A slab level or a mezzanine less than <see cref="SameStorey"/> above it is no storey: a wall up
        /// to it would be lower than a door. -1 when there is none; <paramref name="skipped"/> are the levels that were passed over.
        /// </summary>
        /// <param name="levels">Elevations in feet, ascending.</param>
        public static int NextStorey(IReadOnlyList<double> levels, double own, double z, out List<int> skipped)
        {
            skipped = new List<int>();
            for (var i = 0; i < levels.Count; i++)
            {
                if (levels[i] <= z + LeastHeight)
                {
                    continue;
                }

                if (levels[i] >= own + SameStorey - Penetrations.Touch)
                {
                    return i;
                }

                skipped.Add(i);
            }

            return -1;
        }

        /// <summary>
        /// How far an element lies from the level it names when it is in another storey altogether: above 0 when it is higher, below 0 when it is
        /// lower; null when it belongs there. Heights are elevations in feet.
        /// </summary>
        public static double? FarFromLevel(double bottom, double top, double level, IEnumerable<double> levels)
        {
            var (low, high) = Reach(level, levels);
            return bottom > high ? bottom - level : top < low ? top - level : (double?)null;
        }

        /// <summary>
        /// Whether a part of what lies between these heights may be far from the level. The bounding box of a family also holds its invisible lines, so
        /// only the body tells; it is slow to read, and needed only where this is true.
        /// </summary>
        public static bool MayBeFar(double bottom, double top, double level, IEnumerable<double> levels)
        {
            var (low, high) = Reach(level, levels);
            return top > high || bottom < low;
        }

        /// <summary>From where to where something may stand that belongs to the level.</summary>
        private static (double Low, double High) Reach(double level, IEnumerable<double> levels)
        {
            var all = levels.ToList();
            return (all.Where(l => l < level - SameStorey).DefaultIfEmpty(level - UsualStorey).Max() - IntoNextStorey, all.Where(l => l > level + SameStorey).DefaultIfEmpty(level + UsualStorey).Min() + IntoNextStorey);
        }

        /// <summary>How much a wall is missing up (or down) to the height it names; null when it reaches it. Both differences are above 0 when something is missing.</summary>
        public static double? Missing(double difference) => difference > HeightTolerance ? difference : (double?)null;

        /// <summary>Why a door or window is not in its straight wall, and by how much; empty when it is.</summary>
        /// <param name="at">Its place; <paramref name="width"/>, <paramref name="bottom"/> and <paramref name="top"/> are its size and height, 0 width when unknown.</param>
        public static List<(string What, double By)> OutsideWall(P3 at, double width, double bottom, double top, P3 wallFrom, P3 wallTo, double wallWidth, double wallBottom, double wallTop)
        {
            var result = new List<(string What, double By)>();
            var (from, to, p) = (Flat(wallFrom), Flat(wallTo), Flat(at));
            var along = (to - from).Unit();
            var position = (p - from).Dot(along);
            var beside = ((p - from) - (along * position)).Length;
            void Add(string what, double by, double tolerance)
            {
                if (by > tolerance)
                {
                    result.Add((what, by));
                }
            }

            Add("beside the wall", beside - (wallWidth / 2), FrameTolerance);
            Add("past the end of the wall", Math.Max((width / 2) - position, position + (width / 2) - (to - from).Length), HeightTolerance);
            Add("above the top of the wall", top - wallTop, FrameTolerance);
            Add("below the base of the wall", wallBottom - bottom, FrameTolerance);
            return result;

            P3 Flat(P3 q) => new P3(q.X, q.Y, 0);
        }

        /// <summary>What to do about one finding of <see cref="OutsideWall"/>: on which side the family is too large, or only stands wrong.</summary>
        /// <param name="by">How far, with its unit.</param>
        /// <param name="all">All that was found of this door or window.</param>
        public static string HowToGetInside(string what, string by, long wall, IEnumerable<string> all)
        {
            var found = all.ToList();
            var where = "it reaches " + by + " " + what.Replace("the wall", "wall " + wall) + ": ";
            return what.StartsWith("below", StringComparison.Ordinal) && found.Any(f => f.StartsWith("above", StringComparison.Ordinal)) ? where + "it is higher than the wall. Make the wall higher (top level or height) or take a lower type"
                : what.StartsWith("below", StringComparison.Ordinal) ? where + "it stands too low, or its sill or threshold is drawn lower than its base; the wall is high enough. Raise it, lower the base of the wall, or take another type"
                : what.StartsWith("above", StringComparison.Ordinal) ? where + "make the wall higher (top level or height), lower the family or take a lower type"
                : what.StartsWith("past", StringComparison.Ordinal) ? where + "move it along the wall, make the wall longer or take a narrower type"
                : "it stands " + by + " beside wall " + wall + ": check its point and its host";
        }

        /// <summary>
        /// Whether a family instance without level and host is not built at all but kept by Revit for a railing type. A baluster with a body that
        /// one can see is a loose element, whatever its category.
        /// </summary>
        /// <param name="ofRailing">A railing type uses its type, or it can only be part of a railing.</param>
        /// <param name="child">It goes when a railing type is deleted.</param>
        /// <param name="invisible">Revit says so.</param>
        /// <param name="hasBody">Asked last, because it is slow.</param>
        public static bool IsKeptForARailing(bool ofRailing, bool child, bool invisible, Func<bool> hasBody) => child || (ofRailing && (invisible || !hasBody()));
    }
}
