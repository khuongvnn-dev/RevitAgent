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

        /// <param name="unit">The unit of the call; null when it has none: feet, as model_get_element tells coordinates.</param>
        public Comparison(string? unit)
        {
            _feet = EditVocabulary.FeetPer(unit) ?? 1;
            _unit = EditVocabulary.FeetPer(unit) == null ? "ft" : unit!.Trim().ToLowerInvariant();
            _digits = _unit switch { "mm" => 2, "cm" => 3, "in" => 3, _ => 5 }; // finer than the tolerance, without the noise of feet
        }

        /// <summary>How many things were compared.</summary>
        public int Count { get; private set; }

        public List<WireObject> Differs { get; } = new List<WireObject>();

        /// <summary>A length in feet; null for what Revit does not have.</summary>
        public bool Length(string what, double asked, double? got) => Judge(what, got.HasValue && Math.Abs(asked - got.Value) <= LengthTolerance, Show(asked), Show(got), _unit);

        /// <summary>
        /// A point in feet with 2 or 3 numbers. A number that is not known (NaN) or that only one of both points has is not compared.
        /// </summary>
        public bool Point(string what, double[] asked, double[]? got)
        {
            if (got == null)
            {
                return Judge(what, false, Show(asked), null, _unit);
            }

            var known = Enumerable.Range(0, Math.Min(asked.Length, got.Length)).Where(i => !double.IsNaN(asked[i]) && !double.IsNaN(got[i])).ToArray();
            var off = Math.Sqrt(known.Sum(i => (asked[i] - got[i]) * (asked[i] - got[i])));
            var same = Judge(what, off <= LengthTolerance, Show(known.Select(i => asked[i])), Show(known.Select(i => got[i])), _unit);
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
            return Judge(what, Math.Min(off, period - off) <= AngleTolerance, Turn(asked), Turn(got.Value), "degrees");
        }

        /// <summary>An area in square feet. All edges may be off by the tolerance of a length, so <paramref name="perimeter"/> (feet) decides how far.</summary>
        public bool Area(string what, double asked, double? got, double perimeter)
        {
            var metric = _unit is "mm" or "cm" or "m";
            double Shown(double value) => Math.Round(metric ? value / SquareMeter : value, 3);
            var same = got.HasValue && Math.Abs(asked - got.Value) <= Math.Max(perimeter * LengthTolerance, Math.Abs(asked) * PartTolerance);
            return Judge(what, same, Shown(asked), got.HasValue ? Shown(got.Value) : null, metric ? "m2" : "ft2");
        }

        /// <summary>A volume in cubic feet; <paramref name="part"/> is the share that may be missing.</summary>
        public bool Volume(string what, double asked, double? got, double part)
        {
            var metric = _unit is "mm" or "cm" or "m";
            double Shown(double value) => Math.Round(metric ? value / CubicMeter : value, 6);
            return Judge(what, got.HasValue && Math.Abs(asked - got.Value) <= Math.Abs(asked) * part, Shown(asked), got.HasValue ? Shown(got.Value) : null, metric ? "m3" : "ft3");
        }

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
            if (d["unit"] is { } unit)
            {
                change["unit"] = unit;
            }

            return change;
        }).ToList();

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
