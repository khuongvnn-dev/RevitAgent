namespace RevitAgent.Contracts.Bridge
{
    using System;
    using System.Collections.Generic;
    using System.IO;
    using System.Linq;

    /// <summary>
    /// Which template file doc_new starts from: the one that is asked for by path or file name, else the default template of that Revit.
    /// A refusal names the templates that are there. Compiled into the Bridge as linked source; plain C# for net48 and net8+.
    /// </summary>
    public static class ProjectTemplates
    {
        public const string Extension = ".rte";

        /// <summary>So many are named in the text of a refusal; the details hold more.</summary>
        private const int Named = 12;

        /// <summary>So many are named in the details of a refusal.</summary>
        public const int MostTold = 40;

        /// <summary>The folders that hold templates: the tree of the default template first, then the one where Revit installs its own.</summary>
        /// <param name="defaultTemplate">May be empty, or name a file that is gone.</param>
        /// <param name="programData">C:\ProgramData</param>
        public static IReadOnlyList<string> Folders(string? defaultTemplate, string programData, string year)
        {
            var folders = new List<string>();
            var own = IsFullPath(defaultTemplate) ? Path.GetDirectoryName(defaultTemplate) : null;
            if (!string.IsNullOrEmpty(own))
            {
                // Revit keeps them by language and content below one folder "Templates"; an office keeps its own anywhere.
                var root = own;
                for (var up = own; !string.IsNullOrEmpty(up); up = Path.GetDirectoryName(up))
                {
                    if (string.Equals(Path.GetFileName(up), "Templates", StringComparison.OrdinalIgnoreCase))
                    {
                        root = up;
                        break;
                    }
                }

                folders.Add(root!);
            }

            var installed = Path.Combine(programData, "Autodesk", "RVT " + year, "Templates");
            if (!folders.Contains(installed, StringComparer.OrdinalIgnoreCase))
            {
                folders.Add(installed);
            }

            return folders;
        }

        /// <summary>
        /// True when the folders below <paramref name="folder"/> are searched too. Only a folder of templates is: an office that keeps its default
        /// template beside its projects would have all its projects searched.
        /// </summary>
        public static bool SearchesBelow(string folder) =>
            folder.Split('\\', '/').Any(part => string.Equals(part, "Templates", StringComparison.OrdinalIgnoreCase));

        /// <summary>True when <paramref name="wanted"/> is the path of one file, so that no folder has to be searched to choose it.</summary>
        public static bool IsOneFile(string? wanted, string? defaultTemplate, Func<string, bool> exists)
        {
            var name = Clean(wanted);
            var path = name.Length == 0 ? defaultTemplate : name;
            return IsFullPath(path) && string.Equals(Path.GetExtension(path), Extension, StringComparison.OrdinalIgnoreCase) && exists(path!);
        }

        /// <summary>
        /// What a refusal tells of the templates: file names, which 'template' takes. The folder is told only where two have one name.
        /// </summary>
        public static IReadOnlyList<string> Told(IReadOnlyList<string> found, string? like = null, int most = MostTold)
        {
            bool Alike(string file) => !string.IsNullOrEmpty(like) && Path.GetFileNameWithoutExtension(file).IndexOf(like!, StringComparison.OrdinalIgnoreCase) >= 0;
            var twice = new HashSet<string>(
                found.GroupBy(f => Path.GetFileName(f), StringComparer.OrdinalIgnoreCase).Where(g => g.Count() > 1).Select(g => g.Key),
                StringComparer.OrdinalIgnoreCase);
            return found.OrderBy(f => Alike(f) ? 0 : 1).Take(most).Select(f => twice.Contains(Path.GetFileName(f)) ? f : Path.GetFileName(f)).ToList();
        }

        /// <summary>The template file to use, or null with the reason in <paramref name="refusal"/>.</summary>
        /// <param name="wanted">A full path or the name of a file, with or without .rte; null or empty = the default.</param>
        /// <param name="found">The template files in <see cref="Folders"/>.</param>
        public static string? Choose(string? wanted, string? defaultTemplate, IReadOnlyList<string> found, Func<string, bool> exists, out string? refusal)
        {
            refusal = null;
            var name = Clean(wanted);
            if (name.Length == 0)
            {
                if (IsFullPath(defaultTemplate) && exists(defaultTemplate!))
                {
                    return CheckExtension(defaultTemplate!, "The default template of this Revit", found, out refusal);
                }

                refusal = (string.IsNullOrWhiteSpace(defaultTemplate)
                    ? "This Revit has no default template for projects."
                    : "The default template of this Revit, '" + defaultTemplate + "', is not there.") + " Pass 'template'." + List(found, null);
                return null;
            }

            if (IsFullPath(name))
            {
                if (CheckExtension(name, "'template'", found, out refusal) == null)
                {
                    return null;
                }

                if (exists(name))
                {
                    return name;
                }

                refusal = "There is no template '" + name + "'." + List(found, Path.GetFileNameWithoutExtension(name));
                return null;
            }

            if (name.IndexOfAny(new[] { '\\', '/', ':' }) >= 0)
            {
                refusal = "'template' must be a full path or the name of a file (got '" + name + "')." + List(found, null);
                return null;
            }

            var named = found.Where(f => IsNamed(f, name)).ToList();
            if (named.Count == 1)
            {
                return named[0];
            }

            refusal = named.Count == 0
                ? "There is no template named '" + name + "'." + List(found, Path.GetFileNameWithoutExtension(name))
                : named.Count + " templates are named '" + name + "'; pass the full path of one: " + string.Join(", ", named.Take(Named)) + ".";
            return null;
        }

        /// <summary>The refusal for a file whose header tells more than its name, or null.</summary>
        public static string? HeaderRefusal(string template, bool isWorkshared, bool savedInLaterVersion, string? savedIn, string year)
        {
            if (savedInLaterVersion)
            {
                return "The template '" + template + "' was saved by Revit " + savedIn + ", newer than this Revit " + year + ". Pass one of this version or older.";
            }

            return isWorkshared
                ? "'" + template + "' is workshared, so it is a project that was given the name of a template, or a template that belongs to a central model. " +
                  "A new project is not made from it. Copy it with sandbox_copy_model as .rvt and open the copy with doc_open (detached), or pass another template."
                : null;
        }

        private static string? CheckExtension(string path, string what, IReadOnlyList<string> found, out string? refusal)
        {
            var extension = Path.GetExtension(path);
            if (string.Equals(extension, Extension, StringComparison.OrdinalIgnoreCase))
            {
                refusal = null;
                return path;
            }

            refusal = string.Equals(extension, ".rvt", StringComparison.OrdinalIgnoreCase)
                ? what + " must be an .rte file; '" + path + "' is a project (also when it once was a template). To start from a project, copy it with sandbox_copy_model and open the copy."
                : what + " must be an .rte file (got '" + path + "')." + List(found, null);
            return null;
        }

        private static bool IsNamed(string file, string name) =>
            string.Equals(Path.GetFileName(file), name, StringComparison.OrdinalIgnoreCase) ||
            string.Equals(Path.GetFileNameWithoutExtension(file), name, StringComparison.OrdinalIgnoreCase);

        /// <param name="like">Templates with this in their name come first.</param>
        private static string List(IReadOnlyList<string> found, string? like)
        {
            if (found.Count == 0)
            {
                return " No template was found in the folders of this Revit; pass the full path of an .rte file.";
            }

            var first = Told(found, like, Named);
            return " Templates of this Revit: " + string.Join(", ", first) + (found.Count > first.Count ? ", and " + (found.Count - first.Count) + " more (details)." : ".");
        }

        private static string Clean(string? wanted) => wanted?.Trim().Trim('"') ?? string.Empty;

        private static bool IsFullPath(string? path)
        {
            try
            {
                // "C:x" and "\\x" are rooted, but not full.
                return !string.IsNullOrWhiteSpace(path) && Path.IsPathRooted(path) &&
                       (path!.StartsWith(@"\\", StringComparison.Ordinal) || (path.Length > 2 && path[1] == ':' && (path[2] == '\\' || path[2] == '/')));
            }
            catch (ArgumentException)
            {
                return false; // characters that a path cannot have (net48)
            }
        }
    }
}
