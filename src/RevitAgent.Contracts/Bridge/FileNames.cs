namespace RevitAgent.Contracts.Bridge
{
    using System.IO;
    using System.Linq;
    using System.Text.RegularExpressions;

    /// <summary>
    /// Names of files and folders that are made of somebody's text. Windows keeps some names for devices, in every folder and with every
    /// extension: "con.ifc" is the console, and "nul.png" swallows what is written to it. Compiled into the Bridge as linked source;
    /// plain C# for net48 and net8+.
    /// </summary>
    public static class FileNames
    {
        // Windows looks at the part before the first dot, without the blanks at its end; a superscript 1, 2 or 3 counts as the digit.
        private static readonly Regex Device = new Regex(@"^(con|prn|aux|nul|conin\$|conout\$|(com|lpt)[1-9¹²³]) *([.:]|\z)", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);

        /// <summary>True when Windows takes <paramref name="name"/>, one part of a path, for a device.</summary>
        public static bool IsDevice(string name) => Device.IsMatch(name);

        /// <summary>The first part of <paramref name="path"/> that Windows takes for a device, or null.</summary>
        public static string? DeviceIn(string path) => path.Split('\\', '/').FirstOrDefault(IsDevice);

        /// <summary><paramref name="name"/>, with "_" in front when Windows takes it for a device.</summary>
        public static string NoDevice(string name) => IsDevice(name) ? "_" + name : name;

        /// <summary><paramref name="text"/> as the name of a file: "_" for each character that a name cannot have, and no device.</summary>
        public static string Valid(string text) => NoDevice(string.Join("_", text.Split(Path.GetInvalidFileNameChars())));
    }
}
