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

    [Theory]
    [InlineData("2.1.0", "2.1.0 Stable")]
    [InlineData("2.1.0-pre.12", "2.1.0 Pre 12")]
    [InlineData("2.1.0-dev", "2.1.0-dev")] // built from the source
    [InlineData("2.0.0-uat.8", "2.0.0-uat.8")] // an older Bridge
    public void AVersion_SaysWhetherItIsStableOrPre(string version, string readable) => Assert.Equal(readable, ProgramInfo.Readable(version));

    /// <summary>The program tells a Pre version by its name, so the workflow must name it that way.</summary>
    [Fact]
    public void TheWorkflow_NamesAPreVersion_AsTheProgramReadsIt()
    {
        var workflow = File.ReadAllText(Path.Combine(CoreHintTests.FindRepoRoot(), ".github", "workflows", "release.yml"));
        var mark = Regex.Match(workflow, @"version=""\$version(-\w+\.)\$").Groups[1].Value;
        Assert.Equal("2.1.0 Pre 7", ProgramInfo.Readable("2.1.0" + mark + "7"));
    }
}
