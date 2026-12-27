namespace RevitAgent.Tests.Host;

using System.IO;
using RevitAgent.Core;
using RevitAgent.Core.Mcp;
using Xunit;

public class HostInstanceTests
{
    [Fact]
    public void IsRunning_FollowsTheMutexOfTheDashboard()
    {
        var name = @"Local\RevitAgent.Tests." + Guid.NewGuid().ToString("N");
        Assert.False(HostInstance.IsRunning(name));
        using (new Mutex(true, name))
        {
            Assert.True(HostInstance.IsRunning(name));
        }

        Assert.False(HostInstance.IsRunning(name));
    }

    [Fact]
    public void ADataFolderOfItsOwn_IsNamedToTheDashboardThatTheShimStarts()
    {
        Assert.Equal("--minimized", HostInstance.ArgumentsFor(null));
        Assert.Equal("--minimized --home \"D:\\my trial\"", HostInstance.ArgumentsFor(@"D:\my trial"));
        Assert.Equal("--minimized --home \"D:\\\\\"", HostInstance.ArgumentsFor(@"D:\")); // or the backslash would take the quote with it

        Assert.Equal(@"D:\my trial", AgentPaths.HomeIn(["RevitAgent.Host.exe", "--minimized", "--home", @"D:\my trial"]));
        Assert.Null(AgentPaths.HomeIn(["RevitAgent.Host.exe", "--minimized"]));
        Assert.Null(AgentPaths.HomeIn(["RevitAgent.Host.exe", "--home"]));
    }

    [Ui.DesktopFact]
    public async Task TheDesktop_StartsAProgramForUs()
    {
        var file = Path.Combine(TestGateway.NewTempDir("revitagent_desktop_"), "started by.txt");
        Assert.True(DesktopShell.TryStart(Path.Combine(Environment.SystemDirectory, "cmd.exe"), $"/c echo x> \"{file}\"", _ => { }));
        for (var i = 0; i < 50 && !File.Exists(file); i++)
        {
            await Task.Delay(100);
        }

        Assert.True(File.Exists(file));
    }

    /// <summary>A dashboard with a data folder of its own (a trial) runs beside the usual one, and gets no AI client meant for that.</summary>
    [Fact]
    public void EveryDataFolder_HasADashboardAndAPipeOfItsOwn()
    {
        static string Pipe(string? home) => HostInstance.NameFor("revitagent-mcp", home);

        Assert.Equal("revitagent-mcp", Pipe(null));
        Assert.Equal("revitagent-mcp", Pipe(string.Empty));
        Assert.StartsWith("revitagent-mcp.", Pipe(@"D:\trial"));
        Assert.NotEqual(Pipe(@"D:\other"), Pipe(@"D:\trial"));
        Assert.Equal(Pipe(@"D:\trial"), Pipe(@"d:\Trial\sub\..\"));
        Assert.DoesNotContain('\\', Pipe(@"D:\trial"));
    }

    /// <summary>
    /// Else the Shim of a client that writes the usual folder out sees no dashboard, and runs a second gateway that the dashboard does not show.
    /// </summary>
    [Fact]
    public void TheUsualDataFolder_WrittenOut_IsTheSameDashboard()
    {
        var usual = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "RevitAgent");
        foreach (var written in new[] { usual, usual + @"\", usual.Replace('\\', '/'), usual.ToUpperInvariant(), usual + @"\config\.." })
        {
            Assert.Equal("revitagent-mcp", HostInstance.NameFor("revitagent-mcp", written));
            Assert.Equal("--minimized", HostInstance.ArgumentsFor(written));
        }

        Assert.StartsWith("revitagent-mcp.", HostInstance.NameFor("revitagent-mcp", usual + "2"));
    }
}
