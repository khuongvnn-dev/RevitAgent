namespace RevitAgent.Contracts.Bridge.Checks
{
    using System;
    using System.Collections.Generic;
    using System.Linq;
    using RevitAgent.Contracts.Bridge.Mep;

    /// <summary>An end of a pipe, duct, tray, conduit, fitting or equipment that nothing is connected to.</summary>
    public sealed class OpenEnd
    {
        /// <param name="kind">Pipes connect to pipes, ducts to ducts: only ends of one kind belong together.</param>
        public OpenEnd(long element, P3 at, string kind)
        {
            Element = element;
            At = at;
            Kind = kind;
        }

        public long Element { get; }

        public P3 At { get; }

        public string Kind { get; }
    }

    /// <summary>What an open end probably should have been connected to.</summary>
    public static class OpenEnds
    {
        /// <summary>Two ends closer than this were most likely meant to meet.</summary>
        public const double NearMiss = 50 / 304.8;

        /// <summary>For every end the nearest open end of another element of the same kind; Index is -1 when there is none.</summary>
        public static (int Index, double Distance)[] Nearest(IReadOnlyList<OpenEnd> ends)
        {
            var result = Enumerable.Repeat((Index: -1, Distance: double.MaxValue), ends.Count).ToArray();
            foreach (var kind in Enumerable.Range(0, ends.Count).GroupBy(i => ends[i].Kind))
            {
                // Sorted along x, the search goes outwards and ends where x alone is farther than the best so far.
                var order = kind.OrderBy(i => ends[i].At.X).ToArray();
                for (var k = 0; k < order.Length; k++)
                {
                    var i = order[k];
                    foreach (var step in new[] { -1, 1 })
                    {
                        for (var n = k + step; n >= 0 && n < order.Length && Math.Abs(ends[order[n]].At.X - ends[i].At.X) <= result[i].Distance; n += step)
                        {
                            // Of two at the same distance the one with the lower id, so that two calls give the same answer.
                            var distance = ends[i].At.DistanceTo(ends[order[n]].At);
                            if (ends[order[n]].Element != ends[i].Element && (distance < result[i].Distance
                                || (distance <= result[i].Distance && result[i].Index >= 0 && ends[order[n]].Element < ends[result[i].Index].Element)))
                            {
                                result[i] = (order[n], distance);
                            }
                        }
                    }
                }
            }

            return result;
        }

        /// <summary>
        /// The runs whose side an open end touches or nearly touches: a branch that was drawn up to a main without a tee or a tap. The gap is
        /// below 0 when the end lies inside the run.
        /// </summary>
        public static Dictionary<int, (int Run, double Gap)> AtSide(IReadOnlyList<OpenEnd> ends, IReadOnlyList<(long Element, string Kind, RunBody Body)> runs, Func<long, long, bool> connected)
        {
            var result = new Dictionary<int, (int Run, double Gap)>();
            BoxPairs.Between(ends.Select(e => new Box(e.At, e.At)).ToList(), runs.Select(r => r.Body.Box).ToList(), NearMiss, (e, r) =>
            {
                var (end, run) = (ends[e], runs[r]);
                var at = run.Body.At(end.At);
                var gap = run.Body.SideGap(end.At);
                if (end.Element != run.Element && end.Kind == run.Kind && at > 0 && at < run.Body.Length && gap <= NearMiss
                    && !connected(end.Element, run.Element) && (!result.TryGetValue(e, out var best) || gap < best.Gap))
                {
                    result[e] = (r, gap);
                }

                return true;
            });
            return result;
        }
    }

    /// <summary>One side of a joint: the shape, size, place and direction of a connector.</summary>
    public sealed class JointEnd
    {
        /// <param name="shape">round, rectangular or oval.</param>
        /// <param name="width">The diameter of a round one.</param>
        /// <param name="outwards">Out of the element.</param>
        /// <param name="across">The direction of the width.</param>
        /// <param name="isPipe">A pipe size has a name in inches and one in millimetres.</param>
        /// <param name="trade">The trade size of a conduit, whose connectors have its outer diameter; 0 for everything else.</param>
        public JointEnd(string shape, double width, double height, P3 at, P3 outwards, P3 across, bool isPipe = false, double trade = 0)
        {
            Shape = shape;
            Width = width;
            Height = height;
            At = at;
            Outwards = outwards;
            Across = across;
            IsPipe = isPipe;
            Trade = trade;
        }

        public string Shape { get; }

        public double Width { get; }

        public double Height { get; }

        public P3 At { get; }

        public P3 Outwards { get; }

        public P3 Across { get; }

        public bool IsPipe { get; }

        public double Trade { get; }
    }

    /// <summary>What does not agree at a joint, and by how much: feet, or degrees for angles.</summary>
    public readonly struct Difference
    {
        public Difference(string what, double by, bool isAngle)
        {
            What = what;
            By = by;
            IsAngle = isAngle;
        }

        /// <summary>shape, size, position, direction or twist.</summary>
        public string What { get; }

        public double By { get; }

        public bool IsAngle { get; }
    }

    /// <summary>Whether joints fit, sizes exist and elbows have an angle one can buy.</summary>
    public static class Joints
    {
        public const double SizeTolerance = 0.5 / 304.8;
        public const double PlaceTolerance = 1 / 304.8;
        public const double AngleTolerance = 1; // degree

        /// <summary>Drains fall by up to 6 %; with 1 : 16 and what rounding adds. What is steeper goes up or down on purpose.</summary>
        public const double SteepestDrain = 0.065;

        /// <summary>A size is in a table when it is this close to one of its rows.</summary>
        public const double TableTolerance = 0.1 / 304.8;

        /// <summary>The angles elbows are made in.</summary>
        public static readonly double[] UsualAngles = { 90, 60, 45, 30, 22.5, 15, 11.25 };

        /// <summary>Everything that does not agree between two connected ends.</summary>
        public static List<Difference> Differences(JointEnd a, JointEnd b)
        {
            var result = new List<Difference>();
            if (a.Shape != b.Shape)
            {
                result.Add(new Difference("shape", 0, false));
            }
            else
            {
                var round = a.Shape == "round";
                var quarter = !round && Math.Abs(a.Across.Dot(b.Across)) < 0.5; // the width of one is the height of the other
                var (width, height) = quarter ? (b.Height, b.Width) : (b.Width, b.Height);
                var by = Math.Max(Math.Abs(a.Width - width), round ? 0 : Math.Abs(a.Height - height));
                if (by > SizeTolerance && !(round && SameNominal(a, b)))
                {
                    result.Add(new Difference("size", by, false));
                }

                if (!round)
                {
                    var twist = a.Across.DegreesTo(b.Across) % 90;
                    twist = Math.Min(twist, 90 - twist);
                    if (twist > AngleTolerance)
                    {
                        result.Add(new Difference("twist", twist, true));
                    }
                }
            }

            if (a.At.DistanceTo(b.At) > PlaceTolerance)
            {
                result.Add(new Difference("position", a.At.DistanceTo(b.At), false));
            }

            var bend = a.Outwards.DegreesTo(b.Outwards * -1);
            if (bend > AngleTolerance)
            {
                result.Add(new Difference("direction", bend, true));
            }

            return result;
        }

        /// <summary>One size under two names: a part of 2" on a pipe of DN 50, a conduit and a fitting that has its trade size.</summary>
        private static bool SameNominal(JointEnd a, JointEnd b)
        {
            bool Fits(double trade, double width) => trade > 0 && Math.Abs(trade - width) <= SizeTolerance;
            return (a.IsPipe && b.IsPipe && MepNominal.IsPair(a.Width, b.Width)) || Fits(a.Trade, b.Width) || Fits(b.Trade, a.Width);
        }

        /// <summary>Whether the table has the size; <paramref name="nearest"/> is its closest row. Null when the table is empty.</summary>
        public static bool? InTable(double size, IEnumerable<double> table, out double nearest)
        {
            nearest = 0;
            var rows = table.OrderBy(s => Math.Abs(s - size)).Take(1).ToList();
            if (rows.Count == 0)
            {
                return null;
            }

            nearest = rows[0];
            return Math.Abs(rows[0] - size) <= TableTolerance;
        }

        /// <summary>By how many degrees an elbow turns the run: 0 would be straight on.</summary>
        public static double Turn(P3 outOfOneEnd, P3 outOfTheOther) => 180 - outOfOneEnd.DegreesTo(outOfTheOther);

        /// <summary>Where the axes of the two ends of an elbow meet: the same point whichever end is named first.</summary>
        public static P3 Corner(P3 oneEnd, P3 outOfOne, P3 otherEnd, P3 outOfOther)
        {
            var (u, v, between) = (outOfOne.Unit(), outOfOther.Unit(), oneEnd - otherEnd);
            var (b, d, e) = (u.Dot(v), u.Dot(between), v.Dot(between));
            var square = 1 - (b * b);
            return square < 1e-9
                ? (oneEnd + otherEnd) * 0.5 // straight on: no corner
                : ((oneEnd + (u * (((b * e) - d) / square))) + (otherEnd + (v * ((e - (b * d)) / square)))) * 0.5;
        }

        /// <summary>
        /// Like <see cref="OddBy(double)"/>, but the fall of a drain is no odd angle: between a stack and a pipe that falls 2 % an elbow of 90 degrees
        /// turns by 88.85 or 91.15. The turn counts as usual when it is one with the falling ends laid level.
        /// </summary>
        /// <param name="byFall">Only the fall made it look odd.</param>
        public static double? OddBy(P3 outOfOneEnd, P3 outOfTheOther, out bool byFall)
        {
            var by = OddBy(Turn(outOfOneEnd, outOfTheOther));
            byFall = by != null && OddBy(Turn(Laid(outOfOneEnd), Laid(outOfTheOther))) == null;
            return byFall ? null : by;

            P3 Laid(P3 d)
            {
                var level = new P3(d.X, d.Y, 0);
                return level.Length > 0 && Math.Abs(d.Z) <= SteepestDrain * level.Length ? level : d;
            }
        }

        /// <summary>How far a turn is from the nearest usual angle; null when it is one of them.</summary>
        public static double? OddBy(double turn)
        {
            var by = UsualAngles.Min(a => Math.Abs(a - turn));
            return by > AngleTolerance / 2 ? by : (double?)null;
        }
    }
}
