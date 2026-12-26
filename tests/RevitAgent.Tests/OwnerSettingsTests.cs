using System.IO;
using RevitAgent.Core;
using RevitAgent.Core.Config;
using RevitAgent.Core.Policy;
using RevitAgent.Core.Tools;

namespace RevitAgent.Tests;

/// <summary>What a gateway without the dashboard (the Shim, headless) reads from the owner's settings.</summary>
public sealed class OwnerSettingsTests
{
    private readonly AgentPaths _paths = new(TestGateway.NewTempDir("revitagent_home_"));

    private EncryptedConfigManager File => new(_paths);

    [Fact]
    public void Read_WithoutAFile_GivesTheDefaults_WithTheGateOpen()
    {
        Assert.NotNull(OwnerSettings.Read(_paths, out var refusal));
        Assert.Null(refusal);
    }

    [Fact]
    public void Read_GivesTheOwnersLimits()
    {
        File.SaveConfig(new AppConfig { GatewayMaxPermission = "Read", GatewayAllowOnlineFamilies = true });
        var policy = new GatewayPolicy();

        GatewayPolicySettings.Apply(OwnerSettings.Read(_paths, out _)!, policy);

        Assert.Equal(ToolPermission.Read, policy.MaxPermission);
        Assert.True(policy.AllowOnlineFamilies);
        Assert.Equal(SafetyLevel.Safe, policy.Level);
    }

    [Fact]
    public void Read_WithAClosedGate_Refuses()
    {
        File.SaveConfig(new AppConfig { GateClosed = true });
        Assert.Null(OwnerSettings.Read(_paths, out var refusal));
        Assert.Equal(OwnerSettings.GateClosed, refusal);
    }

    [Fact]
    public void Read_OfADamagedFile_Refuses_InsteadOfUsingTheDefaults()
    {
        System.IO.File.WriteAllBytes(File.ConfigFilePath, [1, 2, 3, 4]);
        Assert.Null(OwnerSettings.Read(_paths, out var refusal));
        Assert.Equal(OwnerSettings.Unreadable, refusal);
        Assert.True(System.IO.File.Exists(File.ConfigFilePath)); // left for the dashboard to put aside
    }

    [Fact]
    public async Task Follow_TakesChangedLimits_AndEndsWhenTheOwnerClosesTheGate()
    {
        File.SaveConfig(new AppConfig());
        var policy = new GatewayPolicy();
        using var stop = new CancellationTokenSource(TimeSpan.FromSeconds(60));
        var follow = OwnerSettings.FollowAsync(_paths, policy, TimeSpan.FromMilliseconds(20), stop.Token);

        File.SaveConfig(new AppConfig { GatewayMaxPermission = "Interact" });
        while (policy.MaxPermission != ToolPermission.Interact)
        {
            await Task.Delay(20, stop.Token);
        }

        Assert.False(follow.IsCompleted);
        File.SaveConfig(new AppConfig { GateClosed = true });
        Assert.Equal(OwnerSettings.GateClosed, await follow);
    }
}
