namespace RevitAgent.Core;

using System.Reflection;
using System.Runtime.InteropServices;

/// <summary>Which RevitAgent this is and what it runs on, for the logs and a problem report.</summary>
public static class ProgramInfo
{
    /// <summary>The version with the commit it was built from, for example 2.1.0+c5a2441.</summary>
    public static string FullVersion { get; } =
        typeof(ProgramInfo).Assembly.GetCustomAttribute<AssemblyInformationalVersionAttribute>()?.InformationalVersion ?? "2.0.0";

    /// <summary>The version alone, for example 2.1.0 or 2.1.0-uat.7.</summary>
    public static string Version { get; } = FullVersion.Split('+')[0];

    /// <summary>This is an early-access release; the bar of the dashboard says so.</summary>
    public static bool IsEarlyAccess { get; } = IsEarly(Version);

    /// <summary>Installed by Setup, which leaves its updater next to the program folder; else a build folder.</summary>
    public static bool IsInstalled { get; } = File.Exists(Path.Combine(AppContext.BaseDirectory, "..", "Update.exe"));

    /// <summary>Whether .github/workflows/release.yml made this version from the branch uat. A build from the source ends in -dev and is none.</summary>
    public static bool IsEarly(string version) => version.Contains("-uat.", StringComparison.Ordinal);

    /// <summary>The first line a program writes to its log.</summary>
    public static string Describe() =>
        $"RevitAgent {FullVersion} ({(IsInstalled ? "installed" : "build folder")}) on {RuntimeInformation.OSDescription}, {RuntimeInformation.FrameworkDescription}, in {AppContext.BaseDirectory}";
}
