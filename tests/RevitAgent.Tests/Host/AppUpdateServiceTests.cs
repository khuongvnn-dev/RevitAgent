using System.IO;
using System.Net;
using System.Net.Http;
using RevitAgent.Core;
using RevitAgent.Core.Audit;
using RevitAgent.Core.Mcp;
using RevitAgent.Host.Services;

namespace RevitAgent.Tests.Host;

/// <summary>Which release the program takes, and when it installs it.</summary>
public class AppUpdateServiceTests
{
    private readonly AgentPaths _paths = new(TestGateway.NewTempDir("revitagent_home_"));
    private FakeFeed _official = FakeFeed.Empty();
    private FakeFeed _early = FakeFeed.Empty();

    private AppUpdateService Service(FakeInstall install) =>
        new(new AuditLog(_paths), feed => feed == AppUpdateService.OfficialFeed ? _official : feed == AppUpdateService.EarlyFeed ? _early : throw new ArgumentException(feed), install);

    private static string ValueOf(string[] args, string option) => args[Array.IndexOf(args, option) + 1];

    /// <summary>
    /// The updater waits 60 seconds for the dashboard, then stops it and every other process in the install folder. Started
    /// right after the download it would end a running session, so it may only start while the dashboard exits.
    /// </summary>
    [Fact]
    public async Task ADownloadedRelease_StartsTheUpdater_OnlyWhenTheDashboardExits()
    {
        _official = new FakeFeed("2.0.1");
        var install = new FakeInstall();
        var service = Service(install);

        await service.CheckAsync(false);
        Assert.Empty(install.Started);

        service.ApplyOnExit();
        var args = Assert.Single(install.Started);
        Assert.Contains("apply", args);
        Assert.EndsWith("RevitAgentApp-2.0.1-full.nupkg", ValueOf(args, "--package"));
        Assert.Equal(FakeInstall.DashboardPid.ToString(), ValueOf(args, "--waitPid"));
        Assert.Contains("--norestart", args); // the user closed the dashboard: it stays closed
        Assert.Contains("--silent", args);
    }

    /// <summary>An AI session on a Shim without the dashboard, or a second dashboard: the updater would stop them.</summary>
    [Fact]
    public async Task WhileOthersWorkInTheInstallFolder_ItWaits_UnlessSomebodyAskedForIt()
    {
        _official = new FakeFeed("2.0.1");
        var install = new FakeInstall();
        var service = Service(install);
        using var other = new Mutex(false, HostInstance.WorkName);

        await service.CheckAsync(false);
        service.ApplyOnExit();
        Assert.Empty(install.Started);
        Assert.Single(install.Packages); // the next start or exit takes it

        await service.CheckAsync(false);
        service.RestartAfterUpdate = true;
        service.ApplyOnExit();
        Assert.Single(install.Started);
    }

    [Fact]
    public async Task InstallNow_OpensTheDashboardAgain()
    {
        _official = new FakeFeed("2.0.1");
        var install = new FakeInstall();
        var service = Service(install);
        await service.CheckAsync(false);

        service.RestartAfterUpdate = true;
        service.ApplyOnExit();

        var args = Assert.Single(install.Started);
        Assert.DoesNotContain("--norestart", args);
        Assert.DoesNotContain("--silent", args); // a progress window until it is back
    }

    /// <summary>Velopack would put the changes since 2.0.1 on top of 2.0.0 and call that 2.0.2.</summary>
    [Fact]
    public async Task ASmallPackage_IsNeverUsed()
    {
        var feed = _official = new FakeFeed("2.0.2") { WithDeltas = true };
        var install = new FakeInstall("2.0.0");
        File.WriteAllBytes(Path.Combine(install.PackagesDir!, "RevitAgentApp-2.0.0-full.nupkg"), FakeFeed.Package("RevitAgentApp", "2.0.0"));

        var service = Service(install);
        await service.CheckAsync(false);

        Assert.Equal(UpdateState.Ready, service.Status.State);
        Assert.Equal(["RevitAgentApp-2.0.2-full.nupkg"], feed.Downloaded);
    }

    [Fact]
    public async Task TheSteps_AreShown_AndNothingStartsWithoutANewerRelease()
    {
        _official = new FakeFeed("2.0.1");
        var install = new FakeInstall();
        var service = Service(install);
        var seen = new List<UpdateState>();
        service.StatusChanged += () => seen.Add(service.Status.State);

        await service.CheckAsync(false);
        Assert.Equal([UpdateState.Checking, UpdateState.Downloading, UpdateState.Ready], seen);
        Assert.Equal("2.0.1", service.Status.Version);

        await service.CheckAsync(false); // the daily check finds the same one
        Assert.Equal(UpdateState.Ready, service.Status.State);
        Assert.Single(install.Packages);

        _official = new FakeFeed("2.0.0");
        var same = Service(install = new FakeInstall());
        await same.CheckAsync(false);
        same.ApplyOnExit();
        Assert.Equal(UpdateState.UpToDate, same.Status.State);
        Assert.NotNull(same.Status.At);
        Assert.Empty(install.Started);
    }

    [Theory]
    [InlineData("2.0.0", false, "2.1.0", "2.2.0-pre.3", "2.1.0")] // Stable only
    [InlineData("2.0.0", true, "2.1.0", "2.2.0-pre.3", "2.2.0-pre.3")]
    [InlineData("2.0.0", true, "2.1.0", "2.1.0-pre.9", "2.1.0")] // Stable comes after its own Pre versions
    [InlineData("2.0.0", true, null, "2.1.0-pre.9", "2.1.0-pre.9")] // no Stable release yet
    [InlineData("2.0.0", true, "2.1.0", null, "2.1.0")] // no Pre release yet
    [InlineData("2.0.0", true, null, null, null)]
    [InlineData("2.1.0-pre.9", false, "2.0.5", "2.2.0-pre.1", null)] // Pre versions switched off: stays until the Stable one is newer
    [InlineData("2.1.0-pre.9", false, "2.1.0", null, "2.1.0")]
    [InlineData("2.1.0-pre.9", true, "2.0.5", "2.1.0-pre.8", null)] // never back to an older one
    [InlineData("2.1.0-pre.9", null, null, "2.1.0-pre.10", "2.1.0-pre.10")] // a start that failed: the version itself tells the channel
    [InlineData("2.1.0", null, null, "2.2.0-pre.1", null)]
    [InlineData("2.0.0-dev.2", false, "2.0.0", null, "2.0.0")] // the first pre-releases of this program
    [InlineData("2.0.0-dev.2", true, null, "2.0.0-pre.1", "2.0.0-pre.1")]
    [InlineData("2.0.0-uat.8", true, null, "2.1.0-pre.1", "2.1.0-pre.1")] // what the Pre versions were called before
    [InlineData("2.0.0-uat.8", true, null, "2.0.0-pre.9", null)] // p comes before u: another word needs a higher number
    public async Task TheHigherOfTheTwoFeeds_IsTaken(string running, bool? earlyAccess, string? official, string? early, string? expected)
    {
        _official = official is null ? FakeFeed.Empty() : new FakeFeed(official);
        _early = early is null ? FakeFeed.Empty() : new FakeFeed(early);
        var install = new FakeInstall(running);
        var service = Service(install);

        await service.CheckAsync(earlyAccess);

        Assert.Equal(expected is null ? UpdateState.UpToDate : UpdateState.Ready, service.Status.State);
        Assert.Equal(expected, service.Status.Version);
        Assert.Equal(expected is null ? [] : [$"RevitAgentApp-{expected}-full.nupkg"], install.Packages);
        Assert.Equal(earlyAccess ?? running.Contains('-'), _early.Asked > 0);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task WithoutANetwork_ItSaysSo_AndNothingElseHappens(bool officialIsGone)
    {
        _official = officialIsGone ? FakeFeed.Offline() : new FakeFeed("2.0.0");
        _early = FakeFeed.Offline();
        var install = new FakeInstall();
        var service = Service(install);

        await service.CheckAsync(true);
        service.ApplyOnExit();

        Assert.Equal(UpdateState.Failed, service.Status.State);
        Assert.Equal(TimeSpan.FromMinutes(30), service.UntilNextCheck);
        Assert.Empty(install.Started);
        Assert.Contains("Update check failed", File.ReadAllText(Assert.Single(Directory.GetFiles(_paths.LogDir, "gateway-*.log"))));

        _official = new FakeFeed("2.0.1"); // the network is back
        await service.CheckAsync(false);
        Assert.Equal(UpdateState.Ready, service.Status.State);
        Assert.Equal(TimeSpan.FromHours(24), service.UntilNextCheck);
    }

    /// <summary>GitHub is busy, a proxy asks for a login: the other list still counts.</summary>
    [Theory]
    [InlineData(null, "2.1.0-pre.1")]
    [InlineData("2.0.1", null)]
    public async Task OneFeedThatFails_DoesNotHideTheOther(string? official, string? early)
    {
        var refused = new HttpRequestException("Forbidden", null, HttpStatusCode.Forbidden);
        _official = official is null ? new FakeFeed { Refuses = refused } : new FakeFeed(official);
        _early = early is null ? new FakeFeed { Refuses = refused } : new FakeFeed(early);
        var service = Service(new FakeInstall());

        await service.CheckAsync(true);

        Assert.Equal(UpdateState.Ready, service.Status.State);
        Assert.Equal(official ?? early, service.Status.Version);
    }

    /// <summary>Closing the dashboard, or its next start, would install it all the same.</summary>
    [Theory]
    [InlineData(false, false)] // Pre versions were switched off
    [InlineData(false, true)] // ... without a network
    [InlineData(true, false)] // a bad release was taken back
    public async Task ADownloadedReleaseThatIsNoLongerOffered_IsDropped(bool earlyAccess, bool offline)
    {
        _official = new FakeFeed("2.0.0");
        _early = new FakeFeed("2.1.0-pre.1");
        var install = new FakeInstall();
        var service = Service(install);
        await service.CheckAsync(true);
        Assert.Single(install.Packages);

        _official = offline ? FakeFeed.Offline() : _official;
        _early = new FakeFeed("2.0.0-pre.7");
        await service.CheckAsync(earlyAccess);
        service.ApplyOnExit();

        Assert.Equal(offline ? UpdateState.Failed : UpdateState.UpToDate, service.Status.State);
        Assert.Empty(install.Packages);
        Assert.Empty(install.Started);
    }

    /// <summary>A bad network: the daily check still waits for its answer while the owner switches Pre versions off and closes the dashboard.</summary>
    [Fact]
    public async Task EarlyAccessSwitchedOff_CountsAtOnce()
    {
        _official = new FakeFeed("2.0.0");
        _early = new FakeFeed("2.1.0-pre.1");
        var install = new FakeInstall();
        var service = Service(install);
        await service.CheckAsync(true);
        var answer = new TaskCompletionSource();
        _official.AnswersAfter = answer.Task;

        var daily = service.CheckAsync(true);
        var switchedOff = service.CheckAsync(false);
        service.ApplyOnExit();

        Assert.Empty(install.Started);
        Assert.Empty(install.Packages); // or the next start would install it
        answer.SetResult();
        await Task.WhenAll(daily, switchedOff);
    }

    /// <summary>While the files of the Pre release are replaced, its list is missing for a moment.</summary>
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task ADownloadedRelease_StaysReady_WhileTheListIsMissing(bool offline)
    {
        _official = new FakeFeed("2.0.0");
        _early = new FakeFeed("2.1.0-pre.1");
        var install = new FakeInstall();
        var service = Service(install);
        await service.CheckAsync(true);

        _early = offline ? FakeFeed.Offline() : FakeFeed.Empty();
        await service.CheckAsync(true);
        Assert.Equal((UpdateState.Ready, "2.1.0-pre.1"), (service.Status.State, service.Status.Version));
        service.ApplyOnExit();

        Assert.Single(install.Started);
    }

    /// <summary>The box must say what closing the dashboard will do.</summary>
    [Fact]
    public async Task WhenANewerDownloadBreaksOff_TheStateFollowsWhatIsOnTheDisk()
    {
        _official = new FakeFeed("2.0.1");
        var install = new FakeInstall();
        var service = Service(install);
        await service.CheckAsync(false);

        _official = new FakeFeed("2.0.2") { BreaksOff = true };
        await service.CheckAsync(false);
        service.ApplyOnExit();

        Assert.Empty(install.Packages); // Velopack deletes the older package first
        Assert.Equal(UpdateState.Failed, service.Status.State);
        Assert.Empty(install.Started);
    }

    /// <summary>Others were at work in the install folder when the dashboard closed and when it opened again.</summary>
    [Fact]
    public async Task ARelease_DownloadedByAnEarlierStart_IsReady_WithoutANetwork()
    {
        _official = new FakeFeed("2.0.1");
        var install = new FakeInstall();
        await Service(install).CheckAsync(false);

        _official = FakeFeed.Offline();
        var service = Service(install);
        await service.CheckAsync(false);
        Assert.Equal((UpdateState.Ready, "2.0.1"), (service.Status.State, service.Status.Version));
        service.ApplyOnExit();

        Assert.EndsWith("RevitAgentApp-2.0.1-full.nupkg", ValueOf(Assert.Single(install.Started), "--package"));
    }

    [Fact]
    public void AStartAfterAFailedOne_InstallsANewerRelease_AndOpensTheDashboardAgain()
    {
        _official = new FakeFeed("2.0.1");
        var install = new FakeInstall();

        Assert.True(Service(install).Rescue(_ => { }));

        var args = Assert.Single(install.Started);
        Assert.EndsWith("RevitAgentApp-2.0.1-full.nupkg", ValueOf(args, "--package"));
        Assert.DoesNotContain("--norestart", args);
    }

    [Fact]
    public void AStartAfterAFailedOne_GoesOn_WhenThereIsNothingNewerOrNoNetwork()
    {
        var install = new FakeInstall();
        _official = new FakeFeed("2.0.0");
        Assert.False(Service(install).Rescue(_ => { }));
        _official = FakeFeed.Offline();
        Assert.False(Service(install).Rescue(_ => { }));
        Assert.Empty(install.Started);
    }

    [Fact]
    public void TheFeeds_AreTheReleasesOfThePublicRepository()
    {
        Assert.Equal("https://github.com/khuongvnn-dev/RevitAgent/releases/latest/download", AppUpdateService.OfficialFeed);
        Assert.Equal("https://github.com/khuongvnn-dev/RevitAgent/releases/download/early-access", AppUpdateService.EarlyFeed);
    }
}
