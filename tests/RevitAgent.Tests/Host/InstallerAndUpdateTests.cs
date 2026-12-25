using System.IO;
using System.Text.RegularExpressions;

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
}
