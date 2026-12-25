using System.Diagnostics;
using System.IO;
using System.Text.RegularExpressions;
using Microsoft.Extensions.DependencyInjection;
using RevitAgent.Core.Revit;
using RevitAgent.Core.Tools;

namespace RevitAgent.Tests;

/// <summary>The net under all other tests: whatever a unit test does, it does not start the Revit of this machine.</summary>
public class TestHomeTests
{
    [Fact]
    public async Task ATestHome_RefusesToStartRevit_AndFailsTheTestThatTried()
    {
        var sp = TestGateway.BuildProvider(out _);
        var start = sp.GetRequiredService<RevitStarter>();

        var refused = Assert.Throws<GatewayException>(() => start(new ProcessStartInfo(@"C:\nowhere\Revit.exe"), new Dictionary<string, string?>()));

        Assert.StartsWith("A unit test tried to start Revit", refused.Message);
        var disposed = await Assert.ThrowsAnyAsync<Exception>(async () => await sp.DisposeAsync()); // for a test that never looks at the result
        Assert.Contains("A unit test tried to start Revit", disposed.ToString());
    }

    [Fact]
    public void EveryTestHome_HasThatLauncher()
    {
        // Built by hand, a gateway has the real launcher. The two live classes attach to a Revit named by the developer and skip without one.
        var tests = Path.Combine(CoreHintTests.FindRepoRoot(), "tests", "RevitAgent.Tests");
        var byHand = Directory.EnumerateFiles(tests, "*.cs", SearchOption.AllDirectories)
            .Where(f => Regex.IsMatch(File.ReadAllText(f), @"AddRevitAgentGateway\(|GatewayServices\.BuildGateway\(|new RevitProcessService\("))
            .Select(f => Path.GetFileName(f)).Order(StringComparer.Ordinal);

        Assert.Equal(["LiveRevitBridgeTests.cs", "LiveRevitHelpersTests.cs", "TestGateway.cs"], byHand);
    }
}
