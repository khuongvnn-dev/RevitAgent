namespace RevitAgent.Contracts.Bridge
{
    using System;
    using System.Globalization;
    using RevitAgent.Contracts.Bridge.Wire;

    /// <summary>
    /// A value in the form Revit stores it (yes/no, whole number, id, text), beside the text Revit shows for it. A call remembers what it stored
    /// and compares that with what the element has at the end. It must not remember what Revit shows right after writing: a placed family
    /// instance gives its old value until the model is regenerated, so "false" was told as "asked Yes, got No".
    /// Compiled into the Bridge as linked source; plain C# for net48 and net8+.
    /// </summary>
    internal sealed class StoredValue
    {
        private readonly Kind _kind;
        private readonly object? _value;
        private readonly string? _shown;

        private StoredValue(Kind kind, object? value, string? shown) => (_kind, _value, _shown) = (kind, value, shown);

        private enum Kind
        {
            Text,
            YesNo,
            Whole,
            Number,
            Element,
        }

        /// <summary>The value of a measured number in Revit's internal unit, which the caller compares with a tolerance; null for everything else.</summary>
        public double? Real => _value as double?;

        /// <summary>The id of the parameter that a call wrote it to: that one is read again, not another one of its name. Null for what is no parameter, such as a type.</summary>
        public long? Parameter { get; set; }

        public static StoredValue Text(string? text) => new StoredValue(Kind.Text, null, text);

        public static StoredValue YesNo(bool yes) => new StoredValue(Kind.YesNo, yes, null);

        /// <param name="shown">The entry of a choice list that the number stands for, when it is known.</param>
        public static StoredValue Whole(long number, string? shown = null) => new StoredValue(Kind.Whole, number, shown);

        public static StoredValue Number(double number, string? shown = null) => new StoredValue(Kind.Number, number, shown);

        /// <param name="id">Null when it refers to nothing.</param>
        public static StoredValue Element(long? id, string? name) => new StoredValue(Kind.Element, id, name);

        /// <summary>Compares this value, which the call stored, with the one the element has <paramref name="now"/>; null when it has no such value any more.</summary>
        /// <param name="sent">The value as the caller wrote it: a difference is told in the same way, as text or as number.</param>
        public bool Compare(Comparison check, string what, object? sent, StoredValue? now)
        {
            var word = Word(sent);
            var asked = Told(word);
            var got = now?.Told(word);
            if (now == null || IsSame(word, now))
            {
                return check.Value(what, now != null, asked, got);
            }

            return _kind == Kind.Element && Equals(asked, got)
                ? check.Value(what, false, asked + " (" + (_value ?? "none") + ")", got + " (" + (now._value ?? "none") + ")") // two elements of one name
                : check.Value(what, false, asked, got);
        }

        /// <summary>The same value, or the text the caller asked for: Revit can keep one entry of a choice list under two numbers.</summary>
        private bool IsSame(string? word, StoredValue now) =>
            _kind == Kind.Text || _kind != now._kind
                ? Comparison.Same(_shown ?? word, now._shown)
                : Equals(_value, now._value) || (word != null && Comparison.Same(word, now._shown));

        private object? Told(string? word)
        {
            switch (_kind)
            {
                case Kind.Text:
                    return _shown;
                case Kind.Whole when word != null:
                    return string.IsNullOrEmpty(_shown) ? word : _shown;
                case Kind.Element:
                    return !string.IsNullOrEmpty(_shown) ? _shown : WireValues.AsString(_value) ?? "none";
                default:
                    return _value;
            }
        }

        /// <summary>The text the caller sent; null when it is empty or a number.</summary>
        private static string? Word(object? sent) =>
            sent is string text && text.Trim().Length > 0 && !double.TryParse(text, NumberStyles.Float, CultureInfo.InvariantCulture, out _) ? text.Trim() : null;
    }
}
