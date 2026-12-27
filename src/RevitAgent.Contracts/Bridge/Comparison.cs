namespace RevitAgent.Contracts.Bridge
{
    using System;
    using System.Collections.Generic;
    using System.Linq;
    using RevitAgent.Contracts.Bridge.Wire;

    /// <summary>
    /// What a call asked of one element beside what Revit has when the call is done. Only differences above a tolerance are kept, each as
    /// {what, asked, got, unit}. Lengths come in as feet, areas as square feet, angles as degrees; a length is told in the unit of the call.
    /// Compiled into the Bridge as linked source; plain C# for net48 and net8+.
    /// </summary>
    internal sealed class Comparison
    {
        public const double LengthTolerance = 0.5 / 304.8; // feet: half a millimetre
        public const double AngleTolerance = 0.01; // degrees
        public const double PartTolerance = 1e-4; // of a number that is neither a length nor an angle

        private const double SquareMeter = 1 / (0.3048 * 0.3048);
        private const double CubicMeter = SquareMeter / 0.3048;

        private readonly string _unit;
        private readonly double _feet;
        private readonly int _digits;
        private readonly List<double[]> _moves = new List<double[]>();

        /// <param name="unit">The unit of the call; null when it has none: feet, as model_get_element tells coordinates.</param>
        public Comparison(string? unit)
        {
            _feet = EditVocabulary.FeetPer(unit) ?? 1;
            _unit = EditVocabulary.FeetPer(unit) == null ? "ft" : unit!.Trim().ToLowerInvariant();
            _digits = _unit switch { "mm" => 2, "cm" => 3, "in" => 3, _ => 5 }; // finer than the tolerance, without the noise of feet
        }

        /// <summary>How far a length, a place (both feet) and an angle (degrees) may be off: a model made by somebody else is not as exact as what Revit just made.</summary>
        public double Lengths { get; set; } = LengthTolerance;

        public double Places { get; set; } = LengthTolerance;

        public double Angles { get; set; } = AngleTolerance;

        /// <summary>How many things were compared.</summary>
        public int Count { get; private set; }

        public List<WireObject> Differs { get; } = new List<WireObject>();

        /// <summary>What was asked and could not be compared, with the reason.</summary>
        public List<(string What, string Why)> Skipped { get; } = new List<(string What, string Why)>();

        public void Skip(string what, string why) => Skipped.Add((what, why));

        /// <summary>A length in feet; null for what Revit does not have.</summary>
        public bool Length(string what, double asked, double? got)
        {
            var same = Judge(what, got.HasValue && Math.Abs(asked - got.Value) <= Lengths, Show(asked), Show(got), _unit);
            if (what.EndsWith("(z)", StringComparison.Ordinal))
            {
                Height(what, same);
            }

            return same;
        }

        /// <summary>
        /// A point in feet with 2 or 3 numbers. A number that is not known (NaN) or that only one of both points has is not compared.
        /// </summary>
        /// <param name="ways">Unit vectors along which another value of the call moved the element on purpose (<see cref="WaysOf"/>): how far it went there does not count, the rest does.</param>
        public bool Point(string what, double[] asked, double[]? got, IReadOnlyList<double[]>? ways = null)
        {
            if (got == null)
            {
                return Judge(what, false, Show(asked), null, _unit);
            }

            if (ways?.Count > 0)
            {
                (asked, got) = Without(ways, asked, got);
            }

            var known = Enumerable.Range(0, Math.Min(asked.Length, got.Length)).Where(i => !double.IsNaN(asked[i]) && !double.IsNaN(got[i])).ToArray();
            var off = Math.Sqrt(known.Sum(i => (asked[i] - got[i]) * (asked[i] - got[i])));
            _moves.Add(Enumerable.Range(0, Math.Min(asked.Length, got.Length)).Select(i => known.Contains(i) ? got[i] - asked[i] : 0).ToArray());
            var same = Judge(what, off <= Places, Show(known.Select(i => asked[i])), Show(known.Select(i => got[i])), _unit);
            if (known.Contains(2))
            {
                Height(what, Math.Abs(asked[2] - got[2]) <= Places);
            }

            if (!same)
            {
                Differs[Differs.Count - 1]["off_by"] = Show(off);
            }

            return same;
        }

        /// <summary>A direction or a turn in degrees: 359.995 and 0 are the same, with a <paramref name="period"/> of 180 also 180 and 0.</summary>
        public bool Angle(string what, double asked, double? got, double period = 360)
        {
            if (got == null)
            {
                return Judge(what, false, Turn(asked), null, "degrees");
            }

            var off = Math.Abs(asked - got.Value) % period;
            return Judge(what, Math.Min(off, period - off) <= Angles, Turn(asked), Turn(got.Value), "degrees");
        }

        /// <summary>An area in square feet. All edges may be off by the tolerance of a length, so <paramref name="perimeter"/> (feet) decides how far.</summary>
        public bool Area(string what, double asked, double? got, double perimeter)
        {
            var metric = _unit is "mm" or "cm" or "m";
            double Shown(double value) => Math.Round(metric ? value / SquareMeter : value, 3);
            var same = got.HasValue && Math.Abs(asked - got.Value) <= Math.Max(perimeter * Places, Math.Abs(asked) * PartTolerance);
            return Judge(what, same, Shown(asked), got.HasValue ? Shown(got.Value) : null, metric ? "m2" : "ft2");
        }

        /// <summary>A volume in cubic feet; <paramref name="part"/> is the share that may be missing.</summary>
        public bool Volume(string what, double asked, double? got, double part)
        {
            var metric = IsMetric(_unit);
            double Shown(double value) => Math.Round(metric ? value / CubicMeter : value, 6);
            return Judge(what, got.HasValue && Math.Abs(asked - got.Value) <= Math.Abs(asked) * part, Shown(asked), got.HasValue ? Shown(got.Value) : null, metric ? "m3" : "ft3");
        }

        /// <summary>A volume in cubic feet for a sentence: "0.0139 m3" in a metric call, else in ft3.</summary>
        public static string VolumeText(string? unit, double value) =>
            Math.Round(IsMetric(unit?.Trim().ToLowerInvariant()) ? value / CubicMeter : value, 4).ToString(System.Globalization.CultureInfo.InvariantCulture) + (IsMetric(unit?.Trim().ToLowerInvariant()) ? " m3" : " ft3");

        private static bool IsMetric(string? unit) => unit is "mm" or "cm" or "m";

        /// <summary>A number in a unit of its own, as Revit shows it.</summary>
        public bool Quantity(string what, double asked, double? got, double tolerance, string? unit) =>
            Judge(what, got.HasValue && Math.Abs(asked - got.Value) <= tolerance, Math.Round(asked, 6), got.HasValue ? Math.Round(got.Value, 6) : null, unit);

        /// <summary>A side of something, as unit vectors { x, y }: the same when both point to one half of the plane.</summary>
        public bool Side(string what, double[] asked, double[]? got) =>
            Judge(what, got != null && (asked[0] * got[0]) + (asked[1] * got[1]) > 0, Direction(asked), got == null ? null : Direction(got), null);

        /// <summary>A place that only says which end is meant, so the caller of this method decides whether it is the <paramref name="same"/>.</summary>
        public bool End(string what, bool same, double[] asked, double[]? got) => Judge(what, same, Show(asked), got == null ? null : Show(got), _unit);

        /// <summary>A name or a word. Case and outer spaces do not count, and a scale is the same with and without "1:".</summary>
        public bool Text(string what, string? asked, string? got) => Judge(what, Same(asked, got), asked, got, null);

        /// <summary>Something the caller of this method has compared itself.</summary>
        public bool Value(string what, bool same, object? asked, object? got) => Judge(what, same, asked, got, null);

        /// <summary>Says why the last difference is there, when somebody knows.</summary>
        public void Because(string? reason)
        {
            if (reason != null && Differs.Count > 0)
            {
                Differs[Differs.Count - 1]["because"] = reason;
            }
        }

        /// <summary>The differences of an element nobody asked to change: what it was before the call and what it is now.</summary>
        public List<WireObject> AsChanges() => Differs.Select(d =>
        {
            var change = new WireObject { { "what", d["what"] }, { "was", d["asked"] }, { "now", d["got"] } };
            foreach (var name in new[] { "unit", "because" })
            {
                if (d[name] is { } value)
                {
                    change[name] = value;
                }
            }

            return change;
        }).ToList();

        /// <summary>The differences of an element of the model from its item in a design, with how much more it has: {what, design, model, by, unit}.</summary>
        public List<WireObject> AsDesign() => Differs.Select(d =>
        {
            var difference = new WireObject { { "what", d["what"] }, { "design", d["asked"] }, { "model", d["got"] } };
            if (d["off_by"] is { } off)
            {
                difference["by"] = off;
            }
            else if (d["asked"] is double || d["asked"] is int)
            {
                difference["by"] = d["got"] == null ? null : (object)Math.Round(Convert.ToDouble(d["got"]) - Convert.ToDouble(d["asked"]), 6);
            }

            foreach (var name in new[] { "unit", "because" })
            {
                if (d[name] is { } value)
                {
                    difference[name] = value;
                }
            }

            if (IsSameHeight(d["what"] as string))
            {
                difference[SameHeight] = true;
            }

            return difference;
        }).ToList();

        /// <summary>
        /// True for a level or top level with another name though the element stands or ends at the asked height: only the constraint differs, not
        /// the building.
        /// </summary>
        private bool IsSameHeight(string? what)
        {
            var top = _heights.TryGetValue(TopHeight, out var ends) ? ends : (bool?)null;
            var others = _heights.Where(h => h.Key != TopHeight).ToList();
            return what == "top_level" ? top == true
                : what == "level" && (others.Count > 0 ? others.All(h => h.Value) : top == true);
        }

        private void Height(string what, bool same) => _heights[what] = same && !(_heights.TryGetValue(what, out var before) && !before);

        /// <summary>How far the whole element is from its place, in the unit of the call: all its points are off by the same way. Null when they are not.</summary>
        public object? MovedBy()
        {
            double Length(double[] v) => Math.Sqrt(v.Sum(n => n * n));
            return _moves.Count > 0 && Length(_moves[0]) > Places && _moves.All(m => m.Length == _moves[0].Length && Length(m.Zip(_moves[0], (a, b) => a - b).ToArray()) <= Places)
                ? Show(Length(_moves[0]))
                : null;
        }

        internal static bool Same(string? a, string? b)
        {
            string Plain(string? s)
            {
                var text = (s ?? string.Empty).Replace("\r\n", "\n").Replace('\r', '\n').Trim();
                return text.StartsWith("1:", StringComparison.Ordinal) ? text.Substring(2).Trim() : text;
            }

            return string.Equals(Plain(a), Plain(b), StringComparison.OrdinalIgnoreCase);
        }

        /// <summary>
        /// True for a parameter that moves an element or changes how high it reaches: when a caller sets it, the height given with the points
        /// no longer holds. <paramref name="parameter"/> is the name in the API, the only one that is the same in every language.
        /// </summary>
        internal static bool MovesUpOrDown(string? parameter) =>
            parameter != null && HeightWords.Any(w => parameter.IndexOf(w, StringComparison.Ordinal) >= 0);

        /// <summary>
        /// The ways in which these parameters move an element: an offset square to what it stands on, such as the face of a wall, everything
        /// else up or down. <paramref name="normal"/> is that direction; for an element on a level it is up as well.
        /// </summary>
        internal static List<double[]> WaysOf(IEnumerable<string?> parameters, double[] normal) =>
            parameters.Where(MovesUpOrDown).Select(p => p!.IndexOf("OFFSET", StringComparison.Ordinal) >= 0 ? normal : new[] { 0.0, 0, 1 }).ToList();

        /// <summary>How far apart two points are when the way along <paramref name="ways"/> does not count.</summary>
        internal static double Distance(double[] asked, double[] got, IReadOnlyList<double[]> ways)
        {
            var (a, b) = Without(ways, asked, got);
            return Math.Sqrt(a.Zip(b, (p, q) => double.IsNaN(p - q) ? 0 : (p - q) * (p - q)).Sum());
        }

        /// <summary>Both points, the second one moved back along the ways. A number that only depends on the ways is NaN in both: nobody asked for it.</summary>
        private static (double[] Asked, double[] Got) Without(IReadOnlyList<double[]> ways, double[] asked, double[] got)
        {
            var size = Math.Min(asked.Length, got.Length);
            double Dot(double[] a, double[] b) => Enumerable.Range(0, size).Sum(i => a[i] * b[i]);
            double[] Less(double[] a, double[] way) => Enumerable.Range(0, size).Select(i => a[i] - (way[i] * Dot(a, way))).ToArray();
            var rest = Enumerable.Range(0, size).Select(i => double.IsNaN(got[i] - asked[i]) ? 0 : got[i] - asked[i]).ToArray();
            var square = new List<double[]>(); // the ways, each without its share in those before it
            foreach (var way in ways)
            {
                var own = square.Aggregate(way, Less);
                var length = Math.Sqrt(Dot(own, own));
                if (length > 1e-6)
                {
                    square.Add(own.Take(size).Select(v => v / length).ToArray());
                    rest = Less(rest, square[square.Count - 1]);
                }
            }

            var kept = Enumerable.Range(0, size).Select(i => square.Sum(w => w[i] * w[i]) > 1 - 1e-9 ? double.NaN : asked[i]).ToArray();
            return (kept, kept.Zip(rest, (a, r) => a + r).ToArray());
        }

        /// <summary>Marks a difference that is only one of the constraint.</summary>
        internal const string SameHeight = "same_height";

        private const string TopHeight = "top (z)";

        private readonly Dictionary<string, bool> _heights = new Dictionary<string, bool>(StringComparer.Ordinal);

        private static readonly string[] HeightWords =
        {
            "OFFSET", "ELEV", "LEVEL", "CONSTRAINT", "SLOPE", "SILL", "HEAD_HEIGHT", "HEIGHT_TYPE", "WALL_USER_HEIGHT", "JUSTIFICATION",
        };

        private bool Judge(string what, bool same, object? asked, object? got, string? unit)
        {
            Count++;
            if (!same)
            {
                var difference = new WireObject { { "what", what }, { "asked", asked }, { "got", got } };
                if (unit != null)
                {
                    difference["unit"] = unit;
                }

                Differs.Add(difference);
            }

            return same;
        }

        private object? Show(double? feet) => feet.HasValue ? Math.Round(feet.Value / _feet, _digits) : null;

        private List<object?> Show(IEnumerable<double> point) => point.Select(v => Show(v)).ToList();

        /// <summary>A direction for an answer: [0, -1].</summary>
        internal static List<object?> Direction(double[] v) => v.Take(2).Select(n => (object?)(Math.Round(n, 3) + 0.0)).ToList();

        private static double Turn(double degrees) => Math.Round(((degrees % 360) + 360) % 360, 3);
    }
}
