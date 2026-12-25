namespace RevitAgent.Tests.Host;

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
}
