namespace RevitAgent.Contracts.Bridge.Mep
{
    using System;
    using System.Collections.Generic;
    using System.Globalization;
    using System.Linq;
    using RevitAgent.Contracts.Bridge.Wire;

    /// <summary>
    /// What the points of a pipe, duct, tray or conduit route become before Revit draws it: a slope, a size per segment, and which points are
    /// corners. A wrong argument is a FormatException whose message says what to pass. Lengths are feet.
    /// </summary>
    internal static class MepRoute
    {
        private const double Millimeter = 1 / 304.8;
        private const double SmallestPercent = 0.1; // a plain 0.01 was meant as a ratio, not as a hundredth of a percent

        /// <summary>The fall in percent from the first point to the last: 1, "1%" or "1:100". Negative: the last point is the high one. Null when absent.</summary>
        public static double? Percent(object? slope)
        {
            var text = WireValues.AsString(slope)?.Replace(" ", string.Empty);
            if (string.IsNullOrEmpty(text))
            {
                return null;
            }

            double Number(string s) => double.TryParse(s, NumberStyles.Float, CultureInfo.InvariantCulture, out var d)
                ? d
                : throw new FormatException("'slope' of a route is its fall in percent (1), or a text \"1%\" or \"1:100\"; got '" + text + "'.");
            var ratio = text!.Split(':', '/');
            var percent = ratio.Length == 2 ? Number(ratio[0]) / Number(ratio[1]) * 100 : Number(text.TrimEnd('%'));
            if (double.IsNaN(percent) || Math.Abs(percent) > 100)
            {
                throw new FormatException("'slope' " + text + " is steeper than 100 %. It is the fall of a route in percent, from points[0] to the last point.");
            }

            return percent == 0 || Math.Abs(percent) >= SmallestPercent || ratio.Length == 2 || text.EndsWith("%", StringComparison.Ordinal)
                ? percent
                : throw new FormatException("'slope' " + text + " would be " + text + " %. For a fall of 1 in 100 pass 1.");
        }

        /// <summary>
        /// The points with a fall of <paramref name="percent"/> over the length in plan. The first point stays where it is. Risers keep their
        /// height; every other segment must be level in the points, or two slopes would add up.
        /// </summary>
        public static List<Vec> Fall(IReadOnlyList<Vec> points, double percent)
        {
            var result = new List<Vec> { points[0] };
            var fall = 0.0;
            for (var i = 1; i < points.Count; i++)
            {
                var way = points[i] - points[i - 1];
                var plan = new Vec(way.X, way.Y, 0).Length;
                if (plan > Millimeter && Math.Abs(way.Z) > Millimeter)
                {
                    throw new FormatException("'slope' needs level or vertical segments, but points[" + (i - 1) + "] and points[" + i + "] have different z. Give them one z, or leave out 'slope'.");
                }

                fall += plan > Millimeter ? plan * percent / 100 : 0;
                result.Add(points[i] - new Vec(0, 0, fall));
            }

            return result;
        }

        /// <summary>One size per segment, from [100, 80] or [[400, 200], [300, 200]]: a diameter, or width and height.</summary>
        public static List<MepProfile> Sizes(object? sizes, int segments, double feetPerUnit)
        {
            if (sizes is not List<object?> list || list.Count != segments)
            {
                throw new FormatException("'sizes' needs one entry per segment, a diameter or [width, height]: " + (segments + 1) + " points make " + segments + " segment(s), got "
                    + ((sizes as List<object?>)?.Count ?? 1) + " entries.");
            }

            var result = list.Select((entry, i) =>
            {
                var numbers = (entry as List<object?> ?? new List<object?> { entry }).Select(n => Positive(n, i) * feetPerUnit).ToList();
                return numbers.Count switch
                {
                    1 => MepProfile.Round(numbers[0]),
                    2 => MepProfile.Rectangular(numbers[0], numbers[1]),
                    _ => throw new FormatException("sizes[" + i + "] must be a diameter or [width, height]."),
                };
            }).ToList();
            return result.Select(s => s.Shape).Distinct().Count() == 1
                ? result
                : throw new FormatException("'sizes' mixes diameters and [width, height]: one route has one shape. Make two routes and join them with kind fitting.");
        }

        /// <summary>
        /// The indexes of the points where a segment starts or ends: not those in the middle of a straight run, where Revit has no fitting to
        /// put, unless the size changes there.
        /// </summary>
        public static List<int> Corners(IReadOnlyList<Vec> points, IReadOnlyList<MepProfile>? sizes)
        {
            var corners = new List<int> { 0 };
            var run = new List<int>();
            for (var i = 1; i < points.Count - 1; i++)
            {
                run.Add(i);
                var last = points[corners[corners.Count - 1]];
                if ((sizes != null && !sizes[i - 1].Fits(sizes[i])) || !run.All(p => IsBetween(last, points[i + 1], points[p])))
                {
                    corners.Add(i);
                    run.Clear();
                }
            }

            corners.Add(points.Count - 1);
            return corners;
        }

        /// <summary>
        /// The segment whose bend gives a riser its orientation: the nearest one before it that is no riser, else the nearest one after it. The
        /// pieces of a riser that changes its size on the way all turn by the same bend. -1 when the whole route is a riser.
        /// </summary>
        /// <param name="risers">For every segment of the route whether it is vertical.</param>
        public static int BendOf(IReadOnlyList<bool> risers, int riser)
        {
            var before = Enumerable.Range(0, riser).Where(i => !risers[i]).DefaultIfEmpty(-1).Last();
            return before >= 0 ? before : Enumerable.Range(riser + 1, risers.Count - riser - 1).Where(i => !risers[i]).DefaultIfEmpty(-1).First();
        }

        /// <summary>True when a point lies on the straight way from one point to the other, up to a millimetre beside it.</summary>
        public static bool IsBetween(Vec from, Vec to, Vec point)
        {
            var way = to - from;
            var t = (point - from).Dot(way) / way.Dot(way);
            return t > 0 && t < 1 && point.To(from + (way * t)) < Millimeter;
        }

        private static double Positive(object? value, int index)
        {
            double? number;
            try
            {
                number = WireValues.AsDouble(value);
            }
            catch (FormatException)
            {
                number = null;
            }

            return number > 0 ? number.Value : throw new FormatException("sizes[" + index + "] must be a diameter or [width, height], numbers above 0.");
        }
    }
}
