namespace RevitAgent.Contracts.Bridge.Checks
{
    using System;
    using System.Collections.Generic;
    using System.Globalization;
    using System.Linq;

    /// <summary>
    /// Whether a family lost a part of its body when a size was changed. Revit takes a frame of 0 mm without a word: the values are as asked and
    /// the frame is gone.
    /// </summary>
    internal static class BodyLoss
    {
        private const double CubicMetre = 0.3048 * 0.3048 * 0.3048;
        private const int MaxParts = 4;

        /// <param name="what">The type or element that was changed.</param>
        /// <param name="element">The one that was looked at.</param>
        /// <param name="types">Its type before and now: a body of another type has its own parts and has lost nothing.</param>
        /// <param name="before">Its solids: the name of their part, null for the family itself, and their volume in cubic feet.</param>
        /// <returns>Null when it has as many solids as before.</returns>
        public static string? Note(string what, long element, (long Before, long Now) types, IReadOnlyCollection<(string? Part, double Volume)> before, IReadOnlyCollection<(string? Part, double Volume)> after)
        {
            if (types.Before != types.Now || after.Count >= before.Count)
            {
                return null;
            }

            string Body(IReadOnlyCollection<(string? Part, double Volume)> solids) => solids.Count + (solids.Count == 1 ? " solid" : " solids") + " with " + Number(solids.Sum(s => s.Volume) * CubicMetre) + " m3";
            var fewer = before.GroupBy(s => s.Part).Where(p => p.Key != null).Select(p => (p.Key, Lost: p.Count() - after.Count(s => s.Part == p.Key))).Where(p => p.Lost > 0)
                .OrderBy(p => p.Key, StringComparer.Ordinal).Take(MaxParts).Select(p => p.Key + " -" + p.Lost).ToList();
            return "'" + what + "' lost " + (after.Count == 0 ? "its whole body" : "a part of its body") + " (seen at element " + element + "): " + Body(before) + " before, " + (after.Count == 0 ? "none" : Body(after)) + " now"
                + (fewer.Count == 0 || after.Count == 0 ? string.Empty : " (" + string.Join(", ", fewer) + ")")
                + ". The values are as asked, but a size of 0, or one that leaves no room, makes a part vanish. Look at it, and set the old value again when that was not meant.";
        }

        private static string Number(double volume) => volume.ToString("0.####", CultureInfo.InvariantCulture);
    }
}
