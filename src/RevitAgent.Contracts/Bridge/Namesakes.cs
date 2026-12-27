namespace RevitAgent.Contracts.Bridge
{
    using System;
    using System.Collections.Generic;
    using System.Linq;

    /// <summary>
    /// Which of several parameters of one element that share a name is meant. A sheet has two with the name "Sheet Number": its own, and the one that
    /// a view on a sheet shows, which is empty there; Revit gives any of them.
    /// </summary>
    internal static class Namesakes
    {
        /// <summary>The place of the best one: one that is filled, then a built-in one (its id is below 0), then the lowest id. -1 when there is none.</summary>
        /// <param name="found">The id, and the value; null for a parameter without one.</param>
        public static int Best(IReadOnlyList<(long Id, object? Value)> found) => Enumerable.Range(0, found.Count)
            .OrderBy(i => IsEmpty(found[i].Value)).ThenBy(i => found[i].Id >= 0).ThenBy(i => Math.Abs(found[i].Id)).DefaultIfEmpty(-1).First();

        /// <summary>At least two are filled, and not with the same: the caller has to know that there is a choice.</summary>
        public static bool Differ(IEnumerable<object?> values) => values.Where(v => !IsEmpty(v)).Distinct().Skip(1).Any();

        /// <summary>Revit says that a text parameter with "" has a value.</summary>
        private static bool IsEmpty(object? value) => value == null || (value is string text && string.IsNullOrWhiteSpace(text));
    }
}
