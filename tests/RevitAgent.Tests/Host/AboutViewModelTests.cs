using System.IO;
using Microsoft.Extensions.DependencyInjection;
using RevitAgent.Contracts.Bridge;
using RevitAgent.Core;
using RevitAgent.Core.Install;
using RevitAgent.Core.Revit;
using RevitAgent.Core.Scenario;
using RevitAgent.Core.Tools;
using RevitAgent.Host.Services;
using RevitAgent.Host.ViewModels;

namespace RevitAgent.Tests.Host;

/// <summary>The About box, and the Bridge that follows an update of the program.</summary>
public class AboutViewModelTests
{
    private static AppUpdateService Updates(HostRig rig, FakeInstall install, FakeFeed? official = null, FakeFeed? early = null) =>
        new(rig.Audit, feed => (feed == AppUpdateService.OfficialFeed ? official : early) ?? FakeFeed.Empty(), install);

    [Fact]
    public async Task ANewVersion_IsShown_AndInstalledByTheButton()
    {
        using var rig = new HostRig();
        var install = new FakeInstall();
        var updates = Updates(rig, install, new FakeFeed("2.1.0"));
        var about = rig.NewAbout(updates);
        Assert.False(about.HasUpdate);
        Assert.False(about.InstallCommand.CanExecute(null));

        await updates.CheckAsync(false);

        Assert.True(about.HasUpdate);
        Assert.False(about.CanCheck);
        Assert.Contains("2.1.0 Stable", about.UpdateText);
        Assert.True(about.InstallCommand.CanExecute(null));
        about.InstallCommand.Execute(null);
        Assert.Equal(1, rig.Shutdowns);
        updates.ApplyOnExit(); // what the program does on its way out
        Assert.DoesNotContain("--norestart", Assert.Single(install.Started));
    }

    [Fact]
    public async Task EveryStateOfTheUpdate_HasItsText_InBothLanguages()
    {
        using var rig = new HostRig();
        var feed = new FakeFeed("2.1.0");
        var updates = Updates(rig, new FakeInstall(), feed);
        var about = rig.NewAbout(updates);
        var said = new Dictionary<UpdateState, string>();
        updates.StatusChanged += () => said[updates.Status.State] = about.UpdateText;

        feed.Refuses = FakeFeed.Offline().Refuses;
        await updates.CheckAsync(false);
        Assert.True(about.CanCheck);
        feed.Refuses = FakeFeed.Empty().Refuses;
        await updates.CheckAsync(false);
        Assert.True(about.CanCheck);
        feed.Refuses = null;
        await updates.CheckAsync(false);

        Assert.Equal(5, said.Values.Distinct().Count());
        Assert.Matches(@"\d\d:\d\d", said[UpdateState.UpToDate]);
        var vietnamese = about.UpdateText;
        rig.Localization.SetLanguage(LocalizationService.CultureEnglish);
        Assert.NotEqual(vietnamese, about.UpdateText);
    }

    /// <summary>Installing stops the program, and with it a scenario; an AI can have started one too.</summary>
    [Fact]
    public async Task WhileAScenarioRuns_TheButtonWaits()
    {
        using var rig = new HostRig();
        var updates = Updates(rig, new FakeInstall(), new FakeFeed("2.1.0"));
        var about = rig.NewAbout(updates);
        await updates.CheckAsync(false);
        var told = 0;
        about.InstallCommand.CanExecuteChanged += (_, _) => told++;
        var gate = rig.Provider.GetRequiredService<ScenarioBatchRunner>().ConcurrencyGate;

        await gate.WaitAsync();
        about.OnTick();
        about.OnTick();
        Assert.False(about.InstallCommand.CanExecute(null));
        Assert.Equal(1, told);

        gate.Release();
        about.OnTick();
        Assert.True(about.InstallCommand.CanExecute(null));
        Assert.Equal(2, told);
    }

    /// <summary>Nobody is taken back to an older version, so the box must not call a Pre one "the newest".</summary>
    [Fact]
    public async Task APreVersion_WithPreVersionsOff_SaysHowLongItStays()
    {
        using var rig = new HostRig();
        var updates = Updates(rig, new FakeInstall("2.1.0-pre.9"), new FakeFeed("2.0.5"));
        var about = rig.NewAbout(updates);

        await updates.CheckAsync(false);
        var stays = about.UpdateText;
        Assert.DoesNotMatch(@"\d\d:\d\d", stays);

        about.EarlyAccess = true;
        await WaitFor(() => updates.Status.State == UpdateState.UpToDate);
        Assert.Matches(@"\d\d:\d\d", about.UpdateText);
    }

    [Fact]
    public async Task EarlyAccess_IsSavedAtOnce_AndLooksForItsReleases()
    {
        using var rig = new HostRig();
        var early = new FakeFeed("2.1.0-pre.1");
        var updates = Updates(rig, new FakeInstall(), new FakeFeed("2.0.0"), early);
        var about = rig.NewAbout(updates);
        Assert.False(about.EarlyAccess);

        about.EarlyAccess = true;
        await WaitFor(() => updates.Status.State == UpdateState.Ready);
        Assert.Equal("2.1.0-pre.1", updates.Status.Version);
        Assert.Contains("2.1.0 Pre 1", about.UpdateText);
        Assert.True(new EncryptedConfigService(new RevitAgent.Host.Config.EncryptedConfigManager(rig.Config.ConfigFilePath)).LoadConfig().EarlyAccess);
        Assert.True(rig.NewAbout().EarlyAccess);

        rig.NewSettings().SaveConfig(); // the Settings page writes the same file
        Assert.True(rig.Config.CurrentConfig.EarlyAccess);

        about.EarlyAccess = false;
        await WaitFor(() => updates.Status.State == UpdateState.UpToDate);
        Assert.False(about.HasUpdate);
    }

    private static async Task WaitFor(Func<bool> done)
    {
        for (var i = 0; i < 200 && !done(); i++)
        {
            await Task.Delay(25);
        }

        Assert.True(done());
    }

    [Fact]
    public void Links_LeadToThePublicRepository()
    {
        using var rig = new HostRig();
        var about = rig.NewAbout();

        foreach (var url in new[] { AboutViewModel.AuthorUrl, AppUpdateService.RepoUrl, AboutViewModel.IssuesUrl, AboutViewModel.LicenseUrl, AboutViewModel.ThirdPartyUrl })
        {
            about.OpenLinkCommand.Execute(url);
        }

        Assert.All(rig.OpenedLinks, l => Assert.StartsWith("https://github.com/khuongvnn-dev", l));
        Assert.Equal(5, rig.OpenedLinks.Distinct().Count());
        Assert.Equal("github.com/khuongvnn-dev/RevitAgent", AboutViewModel.RepoText);
        Assert.Equal(ProgramInfo.Readable(ProgramInfo.Version), AboutViewModel.Version);
        Assert.DoesNotContain("+", AboutViewModel.Version);
        var root = CoreHintTests.FindRepoRoot();
        Assert.True(File.Exists(Path.Combine(root, "LICENSE")));
        Assert.True(File.Exists(Path.Combine(root, "THIRD-PARTY-NOTICES.md")));
    }

    [Fact]
    public void WithoutABrowser_ALinkDoesNothing()
    {
        using var rig = new HostRig();
        var about = new AboutViewModel(new AppUpdateService(rig.Audit, _ => FakeFeed.Empty(), new FakeInstall()), rig.Config, rig.Log, rig.Localization, rig.Dashboard, rig.NewScenarios(), _ => throw new System.ComponentModel.Win32Exception("No application is associated"), () => { });

        about.OpenLinkCommand.Execute(AboutViewModel.IssuesUrl);

        Assert.Contains(rig.Log.EventLogs, e => e.Details.Contains("No application", StringComparison.Ordinal));
    }

    // ---------------------------------------------------------------- Bridge

    /// <summary>Revit 2024 and 2025 on a temp "machine"; the builds of this program lie in &lt;base&gt;\bridge.</summary>
    private static HostRig RigWithRevits()
    {
        var rig = new HostRig(["revit_list_installed", "bridge_install", "bridge_uninstall"]);
        string Addins(int year) => Path.Combine(rig.Paths.Root, "addins", year.ToString());
        rig.Bridges = new BridgeInstaller(new BridgeInstallEnvironment
        {
            InstallRoot = Path.Combine(rig.Paths.Root, "bridge"),
            UserAddinsDir = Addins,
            Trust = new InMemoryBridgeTrustStore(),
            Installations = () => new[] { 2024, 2025 }.Select(y => new RevitInstallation(y, @"C:\Revit " + y, $@"C:\Revit {y}\Revit.exe", y + ".0", null, Addins(y), Addins(y))).ToArray(),
            PayloadRoots = () => [Path.Combine(rig.BaseDirectory, "bridge")],
        });
        rig.Tools["revit_list_installed"].Handler = _ => ToolResult.Json(new
        {
            installs = new[] { 2024, 2025 }.Select(year => new { year, exe_path = "x", user_addins_dir = Addins(year), bridge_manifest_installed = File.Exists(Path.Combine(Addins(year), BridgeWire.ManifestFileName)) }),
        });
        Ship(rig, "first");
        rig.Rebuild();
        return rig;
    }

    private static void Ship(HostRig rig, string build)
    {
        foreach (var year in new[] { "R24", "R25" })
        {
            var folder = Directory.CreateDirectory(Path.Combine(rig.BaseDirectory, "bridge", year)).FullName;
            File.WriteAllText(Path.Combine(folder, BridgeWire.AssemblyFileName), build + year);
        }
    }

    [Fact]
    public async Task AfterAnUpdate_TheInstalledBridgeIsRenewed_AndTheOwnerIsTold()
    {
        using var rig = RigWithRevits();
        rig.Bridges!.Install([2024]);
        await rig.Dashboard.InitializeAsync();
        Assert.Empty(rig.Notifications.History); // nothing to renew, nothing to say

        Ship(rig, "second");
        await rig.Dashboard.InitializeAsync();

        Assert.Contains("2024", Assert.Single(rig.Notifications.History).Message);
        Assert.True(rig.Bridges.States().Single(s => s.Year == 2024).UpToDate);
        Assert.False(rig.Bridges.States().Single(s => s.Year == 2025).Installed);
        var audited = Assert.Single(rig.Audit.Recent(), e => e.Tool == "bridge_install");
        Assert.True(audited.Ok);
        Assert.Equal("RevitAgent cài Bridge cho Revit 2024", new ActivityText(rig.Localization).Sentence(audited)); // not "Bạn"
        var about = rig.NewAbout();
        Assert.StartsWith("Revit 2024: ", about.BridgeText);
        Assert.DoesNotContain("2025", about.BridgeText);
        Assert.Equal(rig.Localization.GetString("Str_AboutBridgeNote"), about.BridgeNote);
    }

    [Fact]
    public async Task ABridgeThatCouldNotBeRenewed_IsSaid_WithTheReason()
    {
        using var rig = RigWithRevits();
        rig.Bridges!.Install([2024]);
        Ship(rig, "second");
        using (new FileStream(rig.Bridges.ManifestPath(2024), FileMode.Open, FileAccess.Read, FileShare.Read))
        {
            await rig.Dashboard.InitializeAsync();
        }

        var said = Assert.Single(rig.Notifications.History);
        Assert.Contains("2024", said.Message);
        var audited = Assert.Single(rig.Audit.Recent(), e => e.Tool == "bridge_install");
        Assert.False(audited.Ok);
        Assert.Contains("renewed after an update", audited.Note);
    }

    [Fact]
    public async Task ABridgeFromElsewhere_IsNotReplaced_ButOfferedToBeUpdated()
    {
        using var rig = RigWithRevits();
        var ownBuild = Path.Combine(rig.Paths.Root, "source");
        Directory.CreateDirectory(Path.Combine(ownBuild, "R24"));
        File.WriteAllText(Path.Combine(ownBuild, "R24", BridgeWire.AssemblyFileName), "my own build");
        rig.Bridges!.Install([2024], ownBuild);

        await rig.Dashboard.InitializeAsync();

        var row = rig.Dashboard.InstalledVersions.Single(v => v.Year == 2024);
        Assert.True(row is { BridgeInstalled: true, BridgeOutdated: true, CanInstallBridge: true });
        Assert.Equal(rig.Localization.GetString("Str_AboutBridgeOutdated"), rig.NewAbout().BridgeNote);

        await rig.Dashboard.InstallBridgeCommand.ExecuteAsync(row);

        row = rig.Dashboard.InstalledVersions.Single(v => v.Year == 2024);
        Assert.True(row is { BridgeInstalled: true, BridgeOutdated: false, CanInstallBridge: false });
    }

    /// <summary>The installer puts its reason below "error"; the dashboard looked beside it and only said "failed".</summary>
    [Fact]
    public async Task AnInstallThatFails_SaysWhy()
    {
        using var rig = RigWithRevits();
        Directory.Delete(Path.Combine(rig.BaseDirectory, "bridge"), recursive: true);
        await rig.Dashboard.RefreshInstalledAsync();

        await rig.Dashboard.InstallBridgeCommand.ExecuteAsync(rig.Dashboard.InstalledVersions[0]);

        Assert.Contains("No Bridge build for Revit 2025", Assert.Single(rig.Notifications.History).Message);
        Assert.Contains("No Bridge build for Revit 2025", Assert.Single(rig.Audit.Recent(), e => e.Tool == "bridge_install").Note);
    }
}
