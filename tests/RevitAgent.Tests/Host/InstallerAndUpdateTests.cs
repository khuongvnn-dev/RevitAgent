using System.IO;
using System.Text.RegularExpressions;
using RevitAgent.Core;

namespace RevitAgent.Tests.Host;

public class InstallerAndUpdateTests
{
    /// <summary>
    /// Velopack installs into %LOCALAPPDATA%\&lt;pack id&gt;: Setup replaces that folder and uninstall empties it. The gateway
    /// keeps runs, audit and settings in %LOCALAPPDATA%\RevitAgent (<see cref="RevitAgent.Core.AgentPaths"/>).
    /// </summary>
    [Fact]
    public void PackId_IsNotTheNameOfTheGatewayDataFolder()
    {
        var script = File.ReadAllText(Path.Combine(CoreHintTests.FindRepoRoot(), "scripts", "package-release.ps1"));
        var packId = Regex.Match(script, @"--packId\s+(\S+)").Groups[1].Value;
        Assert.NotEmpty(packId);
        Assert.NotEqual("RevitAgent", packId, StringComparer.OrdinalIgnoreCase);
    }

    /// <summary>The label in the bar goes by the version, so the workflow and the program must agree on how an early one is named.</summary>
    [Fact]
    public void OnlyAReleaseFromUat_IsLabelledEarlyAccess()
    {
        var workflow = File.ReadAllText(Path.Combine(CoreHintTests.FindRepoRoot(), ".github", "workflows", "release.yml"));
        var early = Regex.Match(workflow, @"version=""\$version(-\S+)""").Groups[1].Value;
        Assert.NotEmpty(early);
        Assert.True(ProgramInfo.IsEarly("2.1.0" + early.Replace("$GITHUB_RUN_NUMBER", "7")));
        Assert.False(ProgramInfo.IsEarly("2.1.0")); // official
        Assert.False(ProgramInfo.IsEarly("2.1.0-dev")); // built from the source
    }
}
