namespace RevitAgent.Contracts.Bridge
{
    using System;
    using System.Collections.Generic;
    using System.IO;
    using System.Linq;
    using RevitAgent.Contracts.Bridge.Wire;

    /// <summary>
    /// Decisions about tool arguments that need no Revit type. Shared (linked source) by the Bridge and the tests.
    /// Plain C# for net48 and net8+.
    /// </summary>
    public static class ToolInput
    {
        public static readonly string[] CategoryTypes = { "model", "annotation", "analyticalmodel", "internal" };

        /// <summary>
        /// Indexes of the open documents <paramref name="key"/> names. A full path matches that file only, never a title: two
        /// documents can share a title (a sandbox copy keeps the original's file name). Anything else is a title; more than
        /// one index means it is not unique.
        /// </summary>
        public static List<int> MatchDocuments(string key, IReadOnlyList<(string Title, string? File)> open)
        {
            var all = Enumerable.Range(0, open.Count);
            var full = FullPath(key);
            return full != null
                ? all.Where(i => string.Equals(FullPath(open[i].File), full, StringComparison.OrdinalIgnoreCase)).Take(1).ToList()
                : all.Where(i => TitleMatches(open[i].Title, key)).ToList();
        }

        /// <summary>The ids of an id list; null when any item is not an integer (a JSON null is not an id).</summary>
        public static List<long>? ElementIds(IEnumerable<object?> items)
        {
            var result = new List<long>();
            foreach (var item in items)
            {
                if (item == null)
                {
                    return null;
                }

                try
                {
                    result.Add(WireValues.AsLong(item)!.Value);
                }
                catch (FormatException)
                {
                    return null;
                }
            }

            return result;
        }

        /// <summary>The category type filter of model_list_categories as CategoryType writes it, lower case; null when unknown.</summary>
        public static string? CategoryType(string value)
        {
            var type = value.Replace("_", string.Empty).ToLowerInvariant();
            return Array.IndexOf(CategoryTypes, type) >= 0 ? type : null;
        }

        /// <summary>Revit's Title may or may not include the extension (Windows "hide extensions" setting).</summary>
        private static bool TitleMatches(string title, string key)
        {
            if (string.Equals(title, key, StringComparison.OrdinalIgnoreCase))
            {
                return true;
            }

            return string.Equals(Path.GetFileNameWithoutExtension(title), Path.GetFileNameWithoutExtension(key), StringComparison.OrdinalIgnoreCase)
                && (Path.GetExtension(title).Length == 0 || Path.GetExtension(key).Length == 0);
        }

        private static string? FullPath(string? path)
        {
            try
            {
                return path != null && Path.IsPathRooted(path) ? Path.GetFullPath(path) : null;
            }
            catch (Exception)
            {
                return null;
            }
        }
    }
}
