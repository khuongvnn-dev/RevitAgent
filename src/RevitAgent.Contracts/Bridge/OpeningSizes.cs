namespace RevitAgent.Contracts.Bridge
{
    using System;
    using System.Collections.Generic;
    using System.Globalization;
    using System.Linq;
    using System.Text.RegularExpressions;
    using RevitAgent.Contracts.Bridge.Wire;

    /// <summary>A type of a family with the width and height it has, in feet; null where the type does not decide it.</summary>
    public sealed class SizedType
    {
        public SizedType(long id, string family, string name, double? width, double? height) => (Id, Family, Name, Width, Height) = (id, family, name, width, height);

        public long Id { get; }

        public string Family { get; }

        public string Name { get; }

        public double? Width { get; }

        public double? Height { get; }
    }

    /// <summary>
    /// A parameter that may hold the width or the height, of an instance or of its type. Some families keep the size on the instance while Revit's
    /// own width of the type is there with the value 0.
    /// </summary>
    public class SizeSlot
    {
        /// <param name="value">In feet; 0 for an empty one.</param>
        /// <param name="isBuiltIn">Revit's own width or height, else a parameter of the family with a name that means it.</param>
        public SizeSlot(string name, double value, bool onInstance, bool isBuiltIn, bool isReadOnly) => (Name, Value, OnInstance, IsBuiltIn, IsReadOnly) = (name, value, onInstance, isBuiltIn, isReadOnly);

        public string Name { get; }

        public double Value { get; }

        public bool OnInstance { get; }

        public bool IsBuiltIn { get; }

        public bool IsReadOnly { get; }

        /// <summary>"b" and "h" are sizes of a section, but on a door they can be anything: they count last.</summary>
        internal int Rank => !IsBuiltIn && Name.Trim() is { Length: 1 } letter && letter[0] < 128 ? (OnInstance ? 6 : 5)
            : !OnInstance ? (IsBuiltIn ? 2 : 3)
            : IsBuiltIn ? 0 : IsReadOnly ? 4 : 1; // one that is only shown does not come before what the type says
    }

    /// <summary>What to do for an asked size: take a type that has it, copy one, or nothing for a reason.</summary>
    public sealed class SizeChoice
    {
        /// <summary>It has the size, as far as its type decides it.</summary>
        public SizedType? Exact { get; internal set; }

        /// <summary>None has the size: the one to copy.</summary>
        public SizedType? CopyOf { get; internal set; }

        public string? Refusal { get; internal set; }
    }

    /// <summary>What the body of a door or window did when its size was changed.</summary>
    public enum SizeEffect
    {
        Follows,
        Ignores,

        /// <summary>It changed, but by less: something in the family holds it.</summary>
        Less,

        /// <summary>It changed by more, such as both leaves of a door by the width of one.</summary>
        More,
    }

    /// <summary>
    /// The width and height of a door, a window or another family, asked in 'sizes': which type has it, how a new one is called, and whether the
    /// body follows. An agent that has to choose the nearest type builds a 700 door for a 650 one; here it is either the asked size or an error.
    /// Lengths are feet. Plain C# for net48 and net8+.
    /// </summary>
    public static class OpeningSizes
    {
        public const string Shape = "sizes of a door, window or other family must be [[width, height]], two numbers above 0 in the units of the call";

        /// <summary>Less than what the check of a design allows, so that a type taken here is right there too.</summary>
        public const double Tolerance = 0.5 * Millimeter;

        private const double Millimeter = 1 / 304.8;
        private const double Moved = 1.5 * Millimeter; // of a measured body
        private const int MaxFamilies = 10;
        private const int MaxSizes = 8;

        private const string Digits = @"\d+(?:[.,]\d+)?";
        private const string SizeInName = Digits + @"(?:\s*(?:mm|cm|m|in|[""″”])?\s*[x×*]\s*" + Digits + @")+(?:\s*(?:(?:mm|cm|m|in)\b|[""″”]))?";

        private static readonly (string Unit, double PerFoot)[] Units = { ("mm", 304.8), ("cm", 30.48), ("m", 0.3048), ("in", 12) };

        /// <summary>Null when the JSON is [[width, height]] or [width, height].</summary>
        public static string? Problem(string json)
        {
            try
            {
                return Read(WireJson.Parse(json)) == null ? Shape : null;
            }
            catch (FormatException)
            {
                return Shape;
            }
        }

        /// <summary>Width and height as they were given; null for anything else.</summary>
        internal static (double Width, double Height)? Read(object? sizes)
        {
            var list = sizes as List<object?>;
            if (list?.Count == 1)
            {
                list = list[0] as List<object?>;
            }

            if (list?.Count != 2 || list.Any(n => n is List<object?> || n is WireObject || n is bool || n == null))
            {
                return null;
            }

            try
            {
                return WireValues.AsDouble(list[0]) is { } width && WireValues.AsDouble(list[1]) is { } height && width > 0 && height > 0 ? (width, height) : ((double, double)?)null;
            }
            catch (FormatException)
            {
                return null;
            }
        }

        /// <summary>Where the size really is; null when no parameter has a value. 0 means "not kept here", never a size.</summary>
        public static T? Holder<T>(IEnumerable<T> slots)
            where T : SizeSlot =>
            slots.Where(s => s.Value > Tolerance).OrderBy(s => s.Rank).ThenBy(s => s.IsReadOnly).ThenBy(s => s.Name, StringComparer.Ordinal).FirstOrDefault();

        /// <summary>Whether one of the measured lengths is the asked one, for a family whose parameters do not say its size.</summary>
        public static bool Shows(double asked, IEnumerable<double> measured) => measured.Any(m => Math.Abs(m - asked) <= Moved);

        public static bool Same(double? a, double? b) => a is { } x && b is { } y && Math.Abs(x - y) <= Tolerance;

        /// <param name="types">Those of the family that the caller named.</param>
        /// <param name="named">The type the caller named; null when it is only the family.</param>
        public static SizeChoice OfFamily(IReadOnlyList<SizedType> types, long? named, double width, double height)
        {
            bool Has(SizedType t) => (t.Width == null || Same(t.Width, width)) && (t.Height == null || Same(t.Height, height));
            double Off(SizedType t) => Math.Abs((t.Width ?? width) - width) + Math.Abs((t.Height ?? height) - height);
            var sorted = types.OrderBy(t => t.Id == named ? 0 : 1).ThenBy(t => Math.Round(Off(t), 6)).ThenBy(t => OtherSize(t.Name, width, height) == null ? 0 : 1).ThenBy(t => t.Name, StringComparer.Ordinal).ThenBy(t => t.Id).ToList();
            return sorted.Count == 0 ? new SizeChoice { Refusal = "the family has no type" }
                : sorted.FirstOrDefault(Has) is { } exact ? new SizeChoice { Exact = exact }
                : new SizeChoice { CopyOf = sorted[0] };
        }

        /// <summary>Only a category is known: a type is taken when it has the size, but which family to change is for the caller to say.</summary>
        /// <param name="category">As the caller wrote it.</param>
        public static SizeChoice OfCategory(IReadOnlyList<SizedType> types, string category, double width, double height, Func<double, string> number)
        {
            var exact = types.Where(t => Same(t.Width, width) && Same(t.Height, height)).OrderBy(t => OtherSize(t.Name, width, height) == null ? 0 : 1).ThenBy(t => t.Family, StringComparer.Ordinal).ThenBy(t => t.Name, StringComparer.Ordinal).ThenBy(t => t.Id).FirstOrDefault();
            if (exact != null)
            {
                return new SizeChoice { Exact = exact };
            }

            var families = types.GroupBy(t => t.Family, StringComparer.Ordinal).OrderBy(f => f.Key, StringComparer.Ordinal).ToList();
            return new SizeChoice
            {
                Refusal = families.Count == 0
                    ? "no family of category '" + category + "' is loaded: find one with family_search and load it with kind 'family'"
                    : "no type of category '" + category + "' is " + number(width) + " x " + number(height) + ". Pass one of these families as 'type', and the size is made: "
                        + string.Join("; ", families.Take(MaxFamilies).Select(f => f.Key + " (" + SizesOf(f, number) + ")")) + (families.Count > MaxFamilies ? "; and " + (families.Count - MaxFamilies) + " more" : string.Empty),
            };
        }

        /// <summary>
        /// The size that the name of a type says when its parameters have another one: "800 x 2100" on a type that is 700 x 2000. The parameters
        /// count, but who reads the name does not believe it. Null when the name says this size, none, or one that is not read here (feet, fractions).
        /// </summary>
        public static string? OtherSize(string name, double width, double height)
        {
            var said = Regex.Match(name, SizeInName, RegexOptions.IgnoreCase);
            if (!said.Success || Regex.IsMatch(name, @"\d\s*['’′]|\d/\d"))
            {
                return null;
            }

            var numbers = Regex.Matches(said.Value, Digits).Cast<Match>().ToList();
            var isSize = numbers.Any(n => n.Length > 1); // "2 x 4" counts panes
            return !isSize || Units.Any(u => numbers.Any(w => Shows(w, width, u.PerFoot) && numbers.Any(h => h != w && Shows(h, height, u.PerFoot)))) ? null : said.Value;
        }

        /// <summary>"; its name says 800 x 2100, its parameters 700 x 2000 mm", or nothing.</summary>
        public static string NameNote(string name, double width, double height, string unit, Func<double, string> number) =>
            OtherSize(name, width, height) is { } other ? "; its name says " + other + ", its parameters " + number(width) + " x " + number(height) + " " + unit : string.Empty;

        /// <summary>"700 x 2000, 800 x 2000 and 3 more"</summary>
        public static string SizesOf(IEnumerable<SizedType> types, Func<double, string> number)
        {
            string One(SizedType t) => t.Width is { } w ? t.Height is { } h ? number(w) + " x " + number(h) : "width " + number(w) + ", height on the instance"
                : t.Height is { } alone ? "height " + number(alone) + ", width on the instance" : "size on the instance";
            var sizes = types.OrderBy(t => t.Width).ThenBy(t => t.Height).Select(One).Distinct().ToList();
            return string.Join(", ", sizes.Take(MaxSizes)) + (sizes.Count > MaxSizes ? " and " + (sizes.Count - MaxSizes) + " more" : string.Empty);
        }

        /// <summary>
        /// The name of a new type: that of <paramref name="source"/> with the new numbers when it is made of its size ("0915 x 2134mm" gives
        /// "0650 x 2000mm"), else "650 x 2000". A name that is taken belongs to a type with another size, so it gets a number. What the type does not
        /// decide is not in the name: every instance can have another one.
        /// </summary>
        public static string NameFor(SizedType source, double width, double height, string unit, IEnumerable<string> taken)
        {
            var sizes = new[] { (source.Width, Asked: width), (source.Height, Asked: height) }.Where(s => s.Item1 != null || (source.Width ?? source.Height) == null).Select(s => InUnit(s.Asked, unit));
            var name = Renamed(source, width, height) ?? string.Join(" x ", sizes) + (unit == "mm" ? string.Empty : " " + unit);
            var used = new HashSet<string>(taken, StringComparer.OrdinalIgnoreCase);
            return used.Contains(name) ? Enumerable.Range(2, 10000).Select(i => name + " (" + i + ")").First(n => !used.Contains(n)) : name;
        }

        /// <param name="asked">By how much the size was changed.</param>
        /// <param name="bodies">How long the whole body and each of its solids is before and after, in the direction of the size.</param>
        /// <param name="got">By how much it really changed.</param>
        public static SizeEffect Effect(double asked, IReadOnlyList<(double Before, double After)> bodies, out double got)
        {
            var changes = bodies.Select(b => b.After - b.Before).ToList();
            got = changes.OrderBy(c => Math.Abs(c - asked)).FirstOrDefault();
            if (Math.Abs(got - asked) <= Moved)
            {
                return SizeEffect.Follows;
            }

            got = changes.Where(c => c * asked > 0).OrderByDescending(Math.Abs).FirstOrDefault();
            return Math.Abs(got) <= Moved ? SizeEffect.Ignores : Math.Abs(got) < Math.Abs(asked) ? SizeEffect.Less : SizeEffect.More;
        }

        private static string? Renamed(SizedType source, double width, double height)
        {
            var numbers = Regex.Matches(source.Name, Digits).Cast<Match>().ToList();
            var single = source.Width == null || source.Height == null;
            if (single && numbers.Count != 1)
            {
                return null; // another number could be the size that the type does not decide
            }

            foreach (var (_, perFoot) in Units)
            {
                var first = numbers.FirstOrDefault(m => Shows(m, source.Width, perFoot));
                var second = numbers.FirstOrDefault(m => m != first && Shows(m, source.Height, perFoot));
                if (single ? (first ?? second) == null : first == null || second == null)
                {
                    continue; // a name with the width alone would hide another height
                }

                var parts = new[] { (Match: first!, Size: width), (Match: second!, Size: height) }.Where(p => p.Match != null).OrderByDescending(p => p.Match.Index);
                return parts.Aggregate(source.Name, (name, p) => name.Substring(0, p.Match.Index) + Like(p.Match, p.Size * perFoot) + name.Substring(p.Match.Index + p.Match.Length));
            }

            return null;
        }

        private static bool Shows(Match number, double? size, double perFoot) =>
            size != null && Math.Abs(double.Parse(number.Value.Replace(',', '.'), CultureInfo.InvariantCulture) - (size.Value * perFoot)) <= Math.Max(Decimals(number) == 0 ? 0.5 : 0.06, Tolerance * perFoot);

        /// <summary>The number with the leading zeros, decimals and decimal sign of the one it replaces, and more decimals only when it needs them.</summary>
        private static string Like(Match old, double number)
        {
            var decimals = Decimals(old);
            var whole = old.Value.Split('.', ',')[0];
            var text = number.ToString((whole.Length > 1 && whole[0] == '0' ? new string('0', whole.Length) : "0") + "." + new string('0', decimals) + new string('#', 3), CultureInfo.InvariantCulture);
            return old.Value.Contains(",") ? text.Replace('.', ',') : text;
        }

        private static int Decimals(Match number) => number.Value.IndexOfAny(new[] { '.', ',' }) is var at && at < 0 ? 0 : number.Length - at - 1;

        private static string InUnit(double feet, string unit) => (feet * Units.Where(u => u.Unit == unit).Select(u => u.PerFoot).DefaultIfEmpty(1).First()).ToString("0.###", CultureInfo.InvariantCulture);
    }
}
