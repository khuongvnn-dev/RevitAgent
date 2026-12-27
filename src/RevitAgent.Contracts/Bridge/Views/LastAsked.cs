namespace RevitAgent.Contracts.Bridge.Views
{
    using System;
    using System.Collections.Generic;
    using System.Linq;

    /// <summary>
    /// Several entries of view_change for one view: all views get something, one of them something else. They are applied in their order, so of
    /// what two of them ask for only the last one can be found in the view afterwards. Compiled into the Bridge as linked source; plain C# for
    /// net48 and net8+.
    /// </summary>
    internal static class LastAsked
    {
        /// <summary>What entry <paramref name="index"/> asks for and a later one asks again for the same view: that one counts.</summary>
        public static List<string> Overruled(IReadOnlyList<(long View, IReadOnlyCollection<string> Keys)> entries, int index)
        {
            var later = new HashSet<string>(entries.Skip(index + 1).Where(e => e.View == entries[index].View).SelectMany(e => e.Keys), StringComparer.Ordinal);
            return entries[index].Keys.Where(later.Contains).Distinct().ToList();
        }

        /// <summary>One name for a setting, whatever word the caller used. Revit has the scale of a view as several parameters.</summary>
        /// <param name="builtIn">The API name of the parameter; null when it is not built in.</param>
        public static string Setting(string? builtIn, string name) =>
            builtIn == null ? name.Trim() : builtIn.StartsWith("VIEW_SCALE", StringComparison.Ordinal) ? "VIEW_SCALE" : builtIn;

        public static string Note(IEnumerable<string> keys) => "several entries ask for " + string.Join(", ", keys) + ": the last one counts, and only that one is compared";
    }
}
