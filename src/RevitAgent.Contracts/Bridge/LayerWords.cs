namespace RevitAgent.Contracts.Bridge
{
    using System.Collections.Generic;
    using System.Linq;

    /// <summary>
    /// What to tell about the layers of a type that was copied. Who replaces them has to read which ones are gone: a wall with one invented layer
    /// looks right in every view.
    /// </summary>
    internal static class LayerWords
    {
        private const int Most = 8;

        /// <summary>An empty list is as good as none: the new type gets the layers of the copied one.</summary>
        public static bool AreGiven(object? layers) => layers != null && !(layers is List<object?> { Count: 0 });

        /// <summary>"Cedar 18 mm, Air 25 mm", outside or top first.</summary>
        public static string List(IReadOnlyCollection<string> layers, int most = Most) =>
            string.Join(", ", layers.Take(most)) + (layers.Count > most ? " and " + (layers.Count - most) + " more" : string.Empty);

        public static string Copied(string type, IReadOnlyCollection<string> layers) => "copied '" + type + "' with its " + Number(layers.Count) + ": " + List(layers) + ".";

        /// <summary>Null when the new type has all layers of the copied one.</summary>
        public static string? Replaced(string type, IReadOnlyCollection<string> before, IReadOnlyCollection<string> now)
        {
            var kept = now.ToList();
            var dropped = before.Where(b => !kept.Remove(b)).ToList();
            return dropped.Count == 0 ? null
                : (dropped.Count == before.Count
                    ? "the " + Number(before.Count) + " of '" + type + "' (" + List(before) + ") were replaced by " + now.Count
                    : dropped.Count + " of the " + Number(before.Count) + " of '" + type + "' are not in the new type: " + List(dropped)) + ". For an exact copy leave out 'layers'.";
        }

        private static string Number(int layers) => layers + (layers == 1 ? " layer" : " layers");
    }
}
