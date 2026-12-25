namespace RevitAgent.Contracts.Bridge
{
    using System;
    using System.Collections.Generic;
    using System.Linq;
    using RevitAgent.Contracts.Bridge.Wire;

    /// <summary>
    /// One part of a solid (kind "solid" of model_create_elements), read and checked without Revit: a shape around its own middle, and
    /// where this middle and its axes are. Lengths are feet, points are { x, y, z }, angles degrees. Shared (linked source) by the
    /// gateway, which names bad parts before anything reaches Revit, and the Bridge, which builds the shapes. Plain C# for net48 and net8+.
    /// </summary>
    public sealed class SolidPart
    {
        public const int MaxParts = 200;

        public const string Box = "box";
        public const string Cylinder = "cylinder";
        public const string Cone = "cone";
        public const string Sphere = "sphere";
        public const string Extrusion = "extrusion";

        private const double Equal = 1e-6; // feet; sizes closer than this count as the same

        private static readonly string[] Places = { "center", "base", "corner" };
        private static readonly int[] FaceCounts = { 24, 16, 12, 8 }; // around a sphere made of flat faces; multiples of 4 keep its exact size

        /// <summary>What each shape takes besides its place, rotation, tilt and material.</summary>
        private static readonly Dictionary<string, string[]> Sizes = new Dictionary<string, string[]>(StringComparer.Ordinal)
        {
            { Box, new[] { "size" } },
            { Cylinder, new[] { "size", "radius", "height", "axis" } },
            { Cone, new[] { "radius", "top_radius", "height", "axis" } },
            { Sphere, new[] { "size", "radius" } },
            { Extrusion, new[] { "points", "z", "height" } },
        };

        private readonly WireObject _raw;
        private readonly double _feet;
        private readonly double _shortest;

        private SolidPart(WireObject raw, string shape, double feet, double shortest)
        {
            (_raw, _feet, _shortest) = (raw, feet, shortest);
            Shape = shape;
            NeedKnownKeys();
            Rotation = Has("rotation") ? Number(raw["rotation"], "rotation") : 0;
            Tilt = Has("tilt") ? Number(raw["tilt"], "tilt") : 0;
            Material = raw["material"];
            Axis = Has("axis") ? AxisOf(raw["axis"]) : 2;
            if (shape == Extrusion)
            {
                (Outline, Size, Center) = ReadOutline();
                return;
            }

            Size = shape == Cone ? ReadCone() : Has("size") || shape == Box ? ReadSize() : ReadRadius();
            Center = ReadPlace();
            if (shape == Box)
            {
                var (x, y) = (Size[0] / 2, Size[1] / 2);
                Outline = new List<double[]> { new[] { -x, -y }, new[] { x, -y }, new[] { x, y }, new[] { -x, y } };
            }
        }

        public string Shape { get; }

        /// <summary>The bounding box along x, y and z, before the part is turned.</summary>
        public double[] Size { get; }

        /// <summary>The middle of that box, counted from the point of the item. The part is turned around it.</summary>
        public double[] Center { get; }

        /// <summary>
        /// The direction (0 = x, 1 = y, 2 = z) in which a cylinder or cone is long and around which a sphere is round; -1 for a sphere with
        /// three different sizes.
        /// </summary>
        public int Axis { get; private set; }

        /// <summary>True when the axis is not z only because the sizes of a cylinder say so.</summary>
        public bool AxisFromSize { get; private set; }

        /// <summary>The radius of a cone at its low end, 0 for a point.</summary>
        public double Radius { get; private set; }

        /// <summary>The radius of a cone at its high end, 0 for a point.</summary>
        public double TopRadius { get; private set; }

        /// <summary>The corners { x, y } of a box or an extrusion around the middle, in the order of the caller; null for round shapes.</summary>
        public List<double[]>? Outline { get; }

        /// <summary>Counter-clockwise seen from above, after <see cref="Tilt"/>.</summary>
        public double Rotation { get; }

        /// <summary>How far the end at +x is lifted.</summary>
        public double Tilt { get; }

        /// <summary>Name or id as the caller gave it, or null.</summary>
        public object? Material { get; }

        /// <summary>
        /// For the gateway: what is wrong with the parts in <paramref name="json"/>, one text per bad part. Without Revit's shortest edge it
        /// can only ask for sizes above 0.
        /// </summary>
        public static List<string> Problems(string json, string? unit)
        {
            var problems = new List<string>();
            Read(WireJson.Parse(json), EditVocabulary.FeetPer(unit) ?? 1, 0, problems);
            return problems;
        }

        /// <summary>The parts that can be built; each other one adds a text to <paramref name="problems"/>.</summary>
        internal static List<SolidPart> Read(object? value, double feet, double shortest, List<string> problems)
        {
            var parts = new List<SolidPart>();
            var list = value as List<object?> ?? (value is WireObject ? new List<object?> { value } : new List<object?>());
            if (list.Count == 0 || list.Count > MaxParts)
            {
                problems.Add("'parts' must list 1 to " + MaxParts + " shapes (got " + list.Count + "), e.g. [{\"shape\":\"box\",\"size\":[600,400,750]}]");
                return parts;
            }

            for (var i = 0; i < list.Count; i++)
            {
                var name = "parts[" + i + "]";
                try
                {
                    var raw = list[i] as WireObject ?? throw new FormatException("must be an object with 'shape'");
                    var shape = WireValues.AsString(raw["shape"])?.Trim().ToLowerInvariant() ?? string.Empty;
                    if (!Sizes.ContainsKey(shape))
                    {
                        throw new FormatException("shape must be one of " + string.Join(", ", Sizes.Keys) + (shape.Length == 0 ? string.Empty : " (got '" + shape + "')"));
                    }

                    name += " (" + shape + ")";
                    parts.Add(new SolidPart(raw, shape, feet, shortest));
                }
                catch (FormatException ex)
                {
                    problems.Add(name + ": " + ex.Message);
                }
            }

            return parts;
        }

        /// <summary>The middle of the part from the point of the item, when the item is turned by <paramref name="itemRotation"/>.</summary>
        public double[] Middle(double itemRotation) => Turned(Center, itemRotation);

        /// <summary>Where the x, y or z axis (0, 1, 2) of the part points to in the model, when the item is turned by <paramref name="itemRotation"/>.</summary>
        public double[] Direction(int axis, double itemRotation)
        {
            var tilt = Tilt * Math.PI / 180;
            var tilted = axis == 0 ? new[] { Math.Cos(tilt), 0, Math.Sin(tilt) }
                : axis == 1 ? new double[] { 0, 1, 0 }
                : new[] { -Math.Sin(tilt), 0, Math.Cos(tilt) };
            return Turned(tilted, Rotation + itemRotation);
        }

        /// <summary>
        /// The surface of a sphere of any three sizes as flat faces: the corners of each around the middle of the part, counter-clockwise
        /// seen from outside. A small sphere gets fewer faces, to keep their edges longer than <paramref name="shortest"/>.
        /// </summary>
        public List<double[][]> Faces(double shortest)
        {
            var faces = new List<double[][]>();
            foreach (var count in FaceCounts)
            {
                faces = Surface(count);
                if (faces.All(f => f.Select((p, i) => Distance(p, f[(i + 1) % f.Length])).Min() >= shortest))
                {
                    break;
                }
            }

            return faces;
        }

        private List<double[][]> Surface(int around)
        {
            var rings = around / 2;
            double[] At(int ring, int step)
            {
                // The poles are exact, so that all faces around one share the same corner.
                var (up, wide) = ring == 0 ? (-1.0, 0.0) : ring == rings ? (1.0, 0.0) : (-Math.Cos(ring * Math.PI / rings), Math.Sin(ring * Math.PI / rings));
                var turn = step % around * 2 * Math.PI / around;
                return new[] { Size[0] / 2 * wide * Math.Cos(turn), Size[1] / 2 * wide * Math.Sin(turn), Size[2] / 2 * up };
            }

            var faces = new List<double[][]>();
            for (var ring = 0; ring < rings; ring++)
            {
                for (var step = 0; step < around; step++)
                {
                    var (a, b, c, d) = (At(ring, step), At(ring, step + 1), At(ring + 1, step + 1), At(ring + 1, step));
                    faces.Add(ring == 0 ? new[] { a, c, d } : ring == rings - 1 ? new[] { a, b, c } : new[] { a, b, c, d });
                }
            }

            return faces;
        }

        // ---- reading ----

        private bool Has(string key) => _raw[key] != null;

        private void NeedKnownKeys()
        {
            var allowed = new[] { "shape" }.Concat(Sizes[Shape]).Concat(Shape == Extrusion ? new string[0] : Places).Concat(new[] { "rotation", "tilt", "material" }).ToList();
            var unknown = _raw.Keys.Where(k => Has(k) && !allowed.Contains(k)).ToList();
            if (unknown.Count > 0)
            {
                throw new FormatException("unknown " + string.Join(", ", unknown) + "; allowed: " + string.Join(", ", allowed));
            }
        }

        private double[] ReadSize()
        {
            if (Has("radius") || Has("height"))
            {
                throw new FormatException("pass size or radius" + (Shape == Cylinder ? " and height" : string.Empty) + ", not both");
            }

            var size = Lengths("size");
            for (var i = 0; i < 3; i++)
            {
                NeedLength(size[i], "size[" + i + "]");
            }

            var round = new[] { 2, 1, 0 }.Where(a => Math.Abs(size[(a + 1) % 3] - size[(a + 2) % 3]) < Equal).DefaultIfEmpty(-1).First();
            if (Shape == Sphere)
            {
                Axis = round;
            }
            else if (Shape == Cylinder && !Has("axis") && round >= 0)
            {
                Axis = round; // a wheel given as [660, 45, 660] lies along y
                AxisFromSize = round != 2;
            }

            return size;
        }

        /// <summary>A cylinder or sphere given by its radius.</summary>
        private double[] ReadRadius()
        {
            Need(Shape == Cylinder ? new[] { "radius", "height" } : new[] { "radius" }, " (or size)");
            var across = 2 * NeedLength(Length("radius"), "radius");
            return SizeAlongAxis(Shape == Cylinder ? NeedLength(Length("height"), "height") : across, across);
        }

        private double[] ReadCone()
        {
            Need(new[] { "radius", "height" });
            Radius = Length("radius");
            TopRadius = Has("top_radius") ? Length("top_radius") : 0;
            if (Radius == 0 && TopRadius == 0)
            {
                throw new FormatException("radius and top_radius cannot both be 0");
            }

            foreach (var name in new[] { "radius", "top_radius" }.Where(n => Has(n) && Length(n) != 0))
            {
                NeedLength(Length(name), name);
            }

            return SizeAlongAxis(NeedLength(Length("height"), "height"), 2 * Math.Max(Radius, TopRadius));
        }

        private double[] SizeAlongAxis(double along, double across) => Enumerable.Range(0, 3).Select(i => i == Axis ? along : across).ToArray();

        private double[] ReadPlace()
        {
            var given = Places.Where(Has).ToList();
            if (given.Count > 1)
            {
                throw new FormatException("pass only one of " + string.Join(", ", Places) + " (got " + string.Join(" and ", given) + ")");
            }

            var at = given.Count == 0 ? new double[3] : Lengths(given[0]);
            var up = Size[2] / 2;
            switch (given.FirstOrDefault())
            {
                case "center": return at;
                case "corner": return new[] { at[0] + (Size[0] / 2), at[1] + (Size[1] / 2), at[2] + up };
                default: return new[] { at[0], at[1], at[2] + up };
            }
        }

        private (List<double[]> Outline, double[] Size, double[] Center) ReadOutline()
        {
            Need(new[] { "points", "height" });
            var height = NeedLength(Length("height"), "height");
            var z = Has("z") ? Length("z") : 0;
            var corners = (_raw["points"] as List<object?> ?? new List<object?>()).Select((p, i) => Lengths(p, 2, "points[" + i + "]")).ToList();
            if (corners.Count > 1 && Distance(corners[0], corners[corners.Count - 1]) < Equal)
            {
                corners.RemoveAt(corners.Count - 1); // the outline closes by itself
            }

            if (corners.Count < 3)
            {
                throw new FormatException("points must list 3 or more different corners [x, y] (got " + corners.Count + ")");
            }

            var (left, right, front, back) = (corners.Min(p => p[0]), corners.Max(p => p[0]), corners.Min(p => p[1]), corners.Max(p => p[1]));
            var middle = new[] { (left + right) / 2, (front + back) / 2, z + (height / 2) };
            return (corners.Select(p => new[] { p[0] - middle[0], p[1] - middle[1] }).ToList(), new[] { right - left, back - front, height }, middle);
        }

        private void Need(string[] keys, string hint = "")
        {
            var missing = keys.Where(k => !Has(k)).ToList();
            if (missing.Count > 0)
            {
                throw new FormatException("needs " + string.Join(", ", missing) + hint);
            }
        }

        private double NeedLength(double feet, string what) =>
            feet > 0 && feet >= _shortest
                ? feet
                : throw new FormatException(what + " must be " + (_shortest > 0
                    ? "at least " + WireValues.AsString(Math.Ceiling(_shortest * 30480) / 100) + " mm, the shortest edge Revit can make"
                    : "greater than 0"));

        private double Length(string key) => Number(_raw[key], key) * _feet;

        private double[] Lengths(string key) => Lengths(_raw[key], 3, key);

        private double[] Lengths(object? value, int count, string what)
        {
            var list = value is WireObject o && o.Count == count ? new[] { "x", "y", "z" }.Take(count).Select(k => o[k]).ToList() : value as List<object?>;
            return list?.Count == count
                ? list.Select((v, i) => Number(v, what + "[" + i + "]") * _feet).ToArray()
                : throw new FormatException(value == null ? "needs " + what : what + " must be " + (count == 3 ? "[x, y, z]" : "[x, y]") + ", " + count + " numbers");
        }

        private static double Number(object? value, string what)
        {
            double? number = null;
            try
            {
                number = WireValues.AsDouble(value);
            }
            catch (FormatException)
            {
                // answered below, like a missing number
            }

            return number is { } n && !double.IsNaN(n) && !double.IsInfinity(n) ? n : throw new FormatException(what + " must be a number");
        }

        private static int AxisOf(object? value)
        {
            var axis = Array.IndexOf(new[] { "x", "y", "z" }, WireValues.AsString(value)?.Trim().ToLowerInvariant());
            return axis >= 0 ? axis : throw new FormatException("axis must be x, y or z");
        }

        private static double[] Turned(double[] v, double degrees)
        {
            var (cos, sin) = (Math.Cos(degrees * Math.PI / 180), Math.Sin(degrees * Math.PI / 180));
            return new[] { (v[0] * cos) - (v[1] * sin), (v[0] * sin) + (v[1] * cos), v[2] };
        }

        private static double Distance(double[] a, double[] b) => Math.Sqrt(a.Zip(b, (p, q) => (p - q) * (p - q)).Sum());
    }
}
