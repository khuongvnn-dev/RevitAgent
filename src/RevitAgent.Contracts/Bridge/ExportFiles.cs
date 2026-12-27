namespace RevitAgent.Contracts.Bridge
{
    using System;
    using System.ComponentModel;
    using System.IO;
    using System.Linq;
    using System.Runtime.InteropServices;

    /// <summary>
    /// Files that Revit writes for an export: their names, and the pictures next to an exported DWG. Revit gives the picture
    /// of a title block the same name in every DWG of a model, whatever the DWG is called, and the DWG refers to it by that name: a second
    /// export into the same folder meets the picture of the first one. Compiled into the Bridge as linked source; plain C# for net48 and net8+.
    /// </summary>
    public static class ExportFiles
    {
        /// <summary>The longest path .NET Framework and most Windows programs open.</summary>
        public const int LongestPath = 259;

        /// <summary>What a path still gets besides folder and name: the temporary folder of an export, "_12", the extension, "-1" of a picture.</summary>
        private const int Extra = 40;

        private const int CopyAllowed = 2; // to another drive

        private const string Separator = " - ";

        /// <summary>What Windows refuses in a file name, plus what Revit refuses in its own names: exports reject "invalid characters" without naming them.</summary>
        private static readonly char[] InvalidChars = Path.GetInvalidFileNameChars().Concat("{}[];`~").ToArray();

        /// <summary>How long a file name may be in <paramref name="folder"/>, without the extension: <paramref name="wished"/>, or less in a deep folder. Below 1: no file fits.</summary>
        public static int NameLength(string folder, int wished) => Math.Min(wished, LongestPath - folder.Length - Extra);

        /// <summary>
        /// <paramref name="text"/> as a valid file name of at most <paramref name="length"/> characters, because Revit fails on long paths;
        /// one more when Windows takes it for a device (<see cref="FileNames"/>).
        /// </summary>
        public static string FileName(string text, int length)
        {
            var valid = string.Join("_", text.Split(InvalidChars)).Trim();
            return FileNames.NoDevice(valid.Length > length ? valid.Substring(0, Math.Max(length, 0)).Trim() : valid);
        }

        /// <summary>
        /// The name of one file of several: "name - title". When that is too long, <paramref name="name"/> is cut first, because the title
        /// (number and name of the sheet) tells the files apart.
        /// </summary>
        public static string FileName(string? name, string title, int length)
        {
            title = FileName(title, length);
            name = FileName(name ?? string.Empty, length - title.Length - Separator.Length);
            return name.Length == 0 ? title : name + Separator + title;
        }

        /// <summary>
        /// Moves a file whose path may be longer than <see cref="LongestPath"/>, which File.Move of .NET Framework refuses: Revit names the
        /// picture of a sheet after its number and its whole name. Never replaces a file. Both paths are full paths.
        /// </summary>
        public static void Move(string from, string to)
        {
            if (!MoveFileEx(Extended(from), Extended(to), CopyAllowed))
            {
                throw new IOException("'" + to + "' could not be written: " + new Win32Exception(Marshal.GetLastWin32Error()).Message);
            }
        }

        private static string Extended(string path) =>
            path.StartsWith(@"\\", StringComparison.Ordinal) ? @"\\?\UNC\" + path.Substring(2) : @"\\?\" + path;

        [DllImport("kernel32.dll", EntryPoint = "MoveFileExW", CharSet = CharSet.Unicode, SetLastError = true)]
        [return: MarshalAs(UnmanagedType.Bool)]
        private static extern bool MoveFileEx(string from, string to, int flags);

        /// <summary>True when <paramref name="target"/> has the same bytes as <paramref name="made"/>: it can stay and serve both. False when it is missing, different or not readable.</summary>
        public static bool IsSame(string made, string target)
        {
            if (!File.Exists(target))
            {
                return false;
            }

            try
            {
                using (var one = File.OpenRead(made))
                using (var other = File.OpenRead(target))
                {
                    var next = one.Length == other.Length ? 0 : -1;
                    while (next >= 0 && (next = one.ReadByte()) >= 0)
                    {
                        if (next != other.ReadByte())
                        {
                            return false;
                        }
                    }

                    return one.Length == other.Length;
                }
            }
            catch (Exception ex) when (ex is IOException || ex is UnauthorizedAccessException)
            {
                return false;
            }
        }
    }
}
