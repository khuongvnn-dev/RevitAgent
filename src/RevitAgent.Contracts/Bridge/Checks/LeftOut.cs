namespace RevitAgent.Contracts.Bridge.Checks
{
    using System;
    using System.Collections.Generic;
    using System.Linq;
    using RevitAgent.Contracts.Bridge.Wire;

    /// <summary>
    /// A property that an item of model_create_elements gave and that did nothing: misspelled, without a meaning for its kind, or of no use for
    /// this family. The element is not as asked then, so the read-back counts it as a difference and not only as a note.
    /// </summary>
    internal sealed class LeftOut
    {
        private const int MaxText = 60;

        public LeftOut(string name, object? asked, string why, object? got = null) => (Name, Asked, Why, Got) = (name, asked, why, got);

        public string Name { get; }

        public object? Asked { get; }

        public string Why { get; }

        /// <summary>What the element has instead; null when nothing tells it.</summary>
        public object? Got { get; }

        /// <summary>
        /// Whether something is missing when nobody used this value. A permission or a limit that was not needed is no wish, and neither is
        /// "false" or a turn by 0: without them the element would be the same. Where a size comes from and its unit say nothing about the element.
        /// </summary>
        public static bool Asks(string name, object? value)
        {
            if (value == null || value is false || name is "tolerance" or "any_size" or "source" or "units" or "kind")
            {
                return false;
            }

            try
            {
                return name != "rotation" || WireValues.AsDouble(value) != 0;
            }
            catch (FormatException)
            {
                return true;
            }
        }

        public static void Compare(Comparison check, IEnumerable<LeftOut> items)
        {
            foreach (var left in items)
            {
                check.Value(left.Name, false, Shown(left.Asked), left.Got);
                check.Because(left.Why);
            }
        }

        /// <summary>
        /// The line of the read-back with the items that gave something for nothing and have no element of their own whose row could tell it.
        /// </summary>
        public static string? Line(string? line, IEnumerable<(int Item, IReadOnlyCollection<LeftOut> Left)> items)
        {
            var told = items.Where(i => i.Left.Count > 0).Select(i => "items[" + i.Item + "] (" + string.Join(", ", i.Left.Select(l => "'" + l.Name + "'").Distinct()) + ")").ToList();
            return told.Count == 0 ? line : (line == null ? string.Empty : line + "; ") + "given but not used, so not as asked: " + string.Join(", ", told);
        }

        /// <summary>A value for the row: a number or a short text as it is, a list or an object as JSON, cut.</summary>
        internal static object? Shown(object? value)
        {
            if (!(value is System.Collections.IEnumerable)) // a text is one too
            {
                return value;
            }

            var text = value as string ?? WireJson.Serialize(value);
            return text.Length > MaxText ? text.Substring(0, MaxText) + "..." : text;
        }
    }
}
