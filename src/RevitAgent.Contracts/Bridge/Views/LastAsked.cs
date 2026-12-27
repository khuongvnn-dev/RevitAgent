namespace RevitAgent.Contracts.Bridge.Views
{
    using System;
    using System.Collections.Generic;
    using System.Linq;

    /// <summary>One thing an entry of view_change asked for, and what wider things decide it too: a category can be hidden by its class.</summary>
    internal sealed class AskedKey
    {
        public AskedKey(string key, params string[] under) => (Key, Under) = (key, under);

        public string Key { get; }

        public IReadOnlyList<string> Under { get; }
    }

    /// <summary>
    /// Several entries of view_change for one view: all views get something, one of them something else. They are applied in their order, so of
    /// what two of them ask for only the last one can be found in the view afterwards. Compiled into the Bridge as linked source; plain C# for
    /// net48 and net8+.
    /// </summary>
    internal static class LastAsked
    {
        /// <summary>The key of a template whose settings are copied once.</summary>
        public const string AppliedTemplate = "apply_template";

        /// <summary>
        /// What entry <paramref name="index"/> asks for and a later one for the same view asks again, itself or with something wider that
        /// decides it: the later one counts. A later narrower thing changes nothing for the wider one.
        /// </summary>
        public static List<string> Overruled(IReadOnlyList<(long View, IReadOnlyCollection<AskedKey> Keys)> entries, int index)
        {
            var later = new HashSet<string>(entries.Skip(index + 1).Where(e => e.View == entries[index].View).SelectMany(e => e.Keys).Select(k => k.Key), StringComparer.Ordinal);
            return entries[index].Keys.Where(k => later.Contains(k.Key) || k.Under.Any(later.Contains)).Select(k => k.Key).Distinct().ToList();
        }

        /// <summary>One name for a setting, whatever word the caller used. Revit has the scale of a view as several parameters.</summary>
        /// <param name="builtIn">The API name of the parameter; null when it is not built in.</param>
        public static string Setting(string? builtIn, string name) =>
            builtIn == null ? name.Trim() : builtIn.StartsWith("VIEW_SCALE", StringComparison.Ordinal) ? "VIEW_SCALE" : builtIn;

        public static string Note(IEnumerable<string> keys) => "a later entry also decides " + string.Join(", ", keys) + ": the last one counts, and only that one is compared";
    }
}
