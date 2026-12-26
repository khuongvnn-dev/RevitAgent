using System.IO;
using RevitAgent.Core.Config;
using RevitAgent.Core.Policy;
using RevitAgent.Host;
using RevitAgent.Host.Services;
using RevitAgent.Host.ViewModels;

namespace RevitAgent.Tests.Host;

/// <summary>The gate stays as the owner left it, and level Auto is switched on by the owner only.</summary>
public class GateAndLevelTests
{
    [Fact]
    public Task AClosedGate_StaysClosedAtTheNextStart_AndOpensOnlyWithTheButton() => UiThread.RunAsync(async () =>
    {
        using var rig = new HostRig();
        await rig.NewMain().InitializeAsync();
        Assert.True(rig.Ipc.IsRunning); // nobody closed it

        await rig.Dashboard.ToggleServerCommand.ExecuteAsync(null);
        Assert.False(rig.Ipc.IsRunning);
        Assert.True(rig.Config.LoadConfig().GateClosed);

        rig.Rebuild();
        await rig.NewMain().InitializeAsync(); // the next start
        Assert.False(rig.Ipc.IsRunning);

        await rig.Dashboard.ToggleServerCommand.ExecuteAsync(null);
        Assert.True(rig.Ipc.IsRunning);
        Assert.False(rig.Config.LoadConfig().GateClosed);
        await rig.Ipc.StopServerAsync(); // the program ends: that is not the owner's button
        Assert.False(rig.Config.LoadConfig().GateClosed);
    });

    [Fact]
    public void SavingTheSettings_KeepsTheClosedGate()
    {
        using var rig = new HostRig();
        rig.Config.CurrentConfig.GateClosed = true;
        rig.Config.SaveConfig(rig.Config.CurrentConfig);
        var settings = rig.NewSettings();

        settings.EnforceSandbox = false;
        settings.SaveConfigCommand.Execute(null);

        Assert.False(rig.Config.LoadConfig().GatewayEnforceSandbox);
        Assert.True(rig.Config.LoadConfig().GateClosed);
    }

    [Fact]
    public void UnreadableSettings_KeepTheGateClosed_AlsoAtTheStartAfterThat()
    {
        var file = Path.Combine(TestGateway.NewTempDir("revitagent_cfg_"), "appsettings.enc");
        File.WriteAllBytes(file, [1, 2, 3, 4]);

        var first = App.LoadConfig(new EncryptedConfigService(new EncryptedConfigManager(file)), null, null);
        var next = App.LoadConfig(new EncryptedConfigService(new EncryptedConfigManager(file)), null, null);

        Assert.True(first.GateClosed);
        Assert.True(next.GateClosed);
        Assert.Single(Directory.GetFiles(Path.GetDirectoryName(file)!, "*.bad-*"));
    }

    [Fact]
    public Task Auto_IsSwitchedOnInItsBox_ForTheChosenTime_AndEndsWithAMessage() => UiThread.RunAsync(() =>
    {
        using var rig = new HostRig();
        var main = rig.NewMain();
        rig.Localization.SetLanguage("en-US"); // the settings bring the language of the file
        Assert.False(main.Level.IsAuto);
        Assert.Equal("Level Safe", main.Level.Title);

        main.OpenOverlayCommand.Execute(OverlayKind.AutoLevel);
        Assert.Equal(SafetyLevel.Safe, rig.Policy.Level); // reading the box switches nothing on
        Assert.Equal(TimeSpan.FromHours(1), main.Level.SelectedDuration!.Duration);
        main.Level.SelectedDuration = main.Level.Options[1];
        main.Level.SwitchOnCommand.Execute(null);

        Assert.False(main.HasOverlay);
        Assert.Equal(SafetyLevel.Auto, rig.Policy.Level);
        Assert.InRange(rig.Policy.AutoUntil!.Value - DateTimeOffset.UtcNow, TimeSpan.FromMinutes(239), TimeSpan.FromHours(4));
        Assert.StartsWith("Level Auto, ", main.Level.Title);

        rig.Policy.BackToSafe(); // as when its time is over
        main.Level.OnTick();
        Assert.False(main.Level.IsAuto);
        Assert.Contains(rig.Notifications.History, n => n.Message == rig.Localization.GetString("Str_LogAutoEnded"));
        Assert.Contains(rig.Log.EventLogs, l => l is { Category: "LEVEL", Action: "Auto Ended" });
        return Task.CompletedTask;
    });

    [Fact]
    public void BackToSafe_CountsAtOnce_AndTheTextsFollowTheLanguageAndTheSettings()
    {
        using var rig = new HostRig();
        rig.Localization.SetLanguage("en-US");
        var level = rig.NewLevel();
        level.SelectedDuration = level.Options[2];
        rig.Localization.SetLanguage("vi-VN");
        Assert.Equal("12 giờ", level.SelectedDuration!.Label); // the choice stays

        rig.Policy.EnforceSandbox = false;
        level.SwitchOnCommand.Execute(null);
        Assert.StartsWith("Mức Tự động, còn ", level.Title);
        Assert.Equal(rig.Localization.GetString("Str_AutoOriginals"), level.CopiesText);

        level.BackToSafeCommand.Execute(null);
        Assert.Equal(SafetyLevel.Safe, rig.Policy.Level);
        Assert.Equal("Mức An toàn", level.Title);
    }
}
