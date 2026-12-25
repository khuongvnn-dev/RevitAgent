namespace RevitAgent.Core;

using System.Reflection;
using System.Runtime.InteropServices;

/// <summary>Which RevitAgent this is and what it runs on, for the logs and a problem report.</summary>
public static class ProgramInfo
{
    /// <summary>What .github/workflows/release.yml puts between the version and the count in a release of the branch uat.</summary>
    private const string PreMark = "-pre.";

    /// <summary>The version with the commit it was built from, for example 2.1.0+c5a2441.</summary>
    public static string FullVersion { get; } =
        typeof(ProgramInfo).Assembly.GetCustomAttribute<AssemblyInformationalVersionAttribute>()?.InformationalVersion ?? "2.0.0";

    /// <summary>The version alone, for example 2.1.0 or 2.1.0-pre.3.</summary>
    public static string Version { get; } = FullVersion.Split('+')[0];

    /// <summary>This is a Pre release; the bar of the dashboard says so.</summary>
    public static bool IsPre { get; } = Version.Contains(PreMark, StringComparison.Ordinal);

    /// <summary>Installed by Setup, which leaves its updater next to the program folder; else a build folder.</summary>
    public static bool IsInstalled { get; } = File.Exists(Path.Combine(AppContext.BaseDirectory, "..", "Update.exe"));

    /// <summary>
    /// A version as people read it: "2.1.0 Stable" (branch main), or "2.1.0 Pre 3" (branch uat, the third trial on the way to 2.1.0).
    /// Any other stays as it is, for example 2.1.0-dev, a build from the source.
    /// </summary>
    public static string Readable(string version) =>
        version.Contains(PreMark, StringComparison.Ordinal) ? version.Replace(PreMark, " Pre ", StringComparison.Ordinal)
        : version.Contains('-') ? version
        : version + " Stable";

    /// <summary>The first line a program writes to its log.</summary>
    public static string Describe() =>
        $"RevitAgent {FullVersion} ({(IsInstalled ? "installed" : "build folder")}) on {RuntimeInformation.OSDescription}, {RuntimeInformation.FrameworkDescription}, in {AppContext.BaseDirectory}";
}
