namespace RevitAgent.Host.Services;

using System;
using System.IO;
using System.Net;
using System.Net.Http;
using System.Threading;
using System.Threading.Tasks;
using RevitAgent.Core.Audit;
using RevitAgent.Core.Mcp;
using Velopack;
using Velopack.Locators;
using Velopack.Sources;

public enum UpdateState
{
    /// <summary>The program was not installed by Setup (a build folder), so nothing can update it.</summary>
    NotInstalled,
    Checking,
    Downloading,
    UpToDate,

    /// <summary>Downloaded, waiting for the dashboard to close.</summary>
    Ready,
    Failed,
}

/// <param name="Version">The newer release while it is downloading or ready.</param>
/// <param name="At">When the check ended.</param>
public sealed record UpdateStatus(UpdateState State, string? Version = null, DateTimeOffset? At = null);

/// <summary>
/// Looks for a newer release at every start and once a day, and downloads it. It is applied when the dashboard closes
/// (<see cref="ApplyOnExit"/>), so an update never interrupts a running session. Nobody is taken back to an older version.
/// How releases are made: docs/contributing/releasing.md.
/// </summary>
public sealed class AppUpdateService
{
    /// <summary>Public repository that publishes the releases.</summary>
    public const string RepoUrl = "https://github.com/khuongvnn-dev/RevitAgent";

    private static readonly TimeSpan Interval = TimeSpan.FromHours(24);

    /// <summary>After a check that failed: the network is often up a little later than the program.</summary>
    private static readonly TimeSpan IntervalAfterFailure = TimeSpan.FromMinutes(30);

    /// <summary>For the list of releases; Velopack alone would wait for half an hour.</summary>
    private static readonly TimeSpan AnswerTime = TimeSpan.FromMinutes(1);

    /// <summary>REVITAGENT_UPDATE_FEED names another web server with the same two folders (a closed network, a trial).</summary>
    private static readonly string Releases =
        Environment.GetEnvironmentVariable("REVITAGENT_UPDATE_FEED") is { Length: > 0 } other ? other.TrimEnd('/') : RepoUrl + "/releases";

    /// <summary>The newest Stable release (branch main).</summary>
    internal static readonly string OfficialFeed = Releases + "/latest/download";

    /// <summary>The newest Pre release (branch uat). Its tag keeps the name from before they were called Pre: installed programs look there.</summary>
    internal static readonly string EarlyFeed = Releases + "/download/early-access";

    private readonly AuditLog _audit;
    private readonly Func<string, UpdateManager> _manager;
    private readonly IVelopackLocator? _locator;
    private readonly SemaphoreSlim _oneAtATime = new(1, 1);
    private volatile UpdateStatus _status = new(UpdateState.NotInstalled);
    private volatile bool _officialOnly;

    /// <param name="sources">Replaces the web server behind a feed address (tests).</param>
    /// <param name="locator">Replaces the install folder of this program (tests).</param>
    public AppUpdateService(AuditLog audit, Func<string, IUpdateSource>? sources = null, IVelopackLocator? locator = null)
    {
        _audit = audit;
        _locator = locator;

        // Full packages only. A delta changes nothing in the files that its own two releases have in common, and Velopack 1.2.161
        // does not check that the installed release is the one it was made from: after a skipped release, old and new files mix.
        var options = new UpdateOptions { MaximumDeltasBeforeFallback = -1 };
        _manager = feed => new UpdateManager(sources?.Invoke(feed) ?? new SimpleWebSource(feed), options, locator);
    }

    public UpdateStatus Status => _status;

    /// <summary>The running version is a Pre release.</summary>
    public bool IsEarlyRelease { get; private set; }

    public event Action? StatusChanged;

    /// <summary>Open the dashboard again after the update; else it stays closed, as the owner left it.</summary>
    public bool RestartAfterUpdate { get; set; }

    /// <summary>Looks now and once a day, as long as the program runs.</summary>
    public async Task KeepUpToDateAsync(Func<bool> earlyAccess)
    {
        while (true)
        {
            await CheckAsync(earlyAccess());
            if (Status.State == UpdateState.NotInstalled)
            {
                return;
            }

            await Task.Delay(UntilNextCheck);
        }
    }

    internal TimeSpan UntilNextCheck => Status.State == UpdateState.Failed ? IntervalAfterFailure : Interval;

    /// <param name="earlyAccess">Take Pre releases too; null: only when the running version is one.</param>
    public async Task CheckAsync(bool? earlyAccess = null)
    {
        _officialOnly = earlyAccess == false; // counts at once, also while another check is still waiting for an answer
        await _oneAtATime.WaitAsync();
        UpdateManager? official = null;
        try
        {
            official = _manager(OfficialFeed);
            if (!official.IsInstalled)
            {
                Set(new UpdateStatus(UpdateState.NotInstalled));
                return;
            }

            IsEarlyRelease = official.CurrentVersion!.IsPrerelease;
            if (earlyAccess == false && official.UpdatePendingRestart is { Version.IsPrerelease: true } early)
            {
                Withdraw(early);
            }

            Show(official, UpdateState.Checking);
            UpdateManager[] feeds = earlyAccess ?? IsEarlyRelease ? [official, _manager(EarlyFeed)] : [official];
            (UpdateManager Feed, UpdateInfo Update)? newest = null;
            var answers = 0;
            var failed = false;
            foreach (var feed in feeds)
            {
                try
                {
                    var update = await feed.CheckForUpdatesAsync().WaitAsync(AnswerTime);
                    answers++;
                    if (update is not null && (newest is null || update.TargetFullRelease.Version > newest.Value.Update.TargetFullRelease.Version))
                    {
                        newest = (feed, update);
                    }
                }
                catch (HttpRequestException ex) when (ex.StatusCode == HttpStatusCode.NotFound)
                {
                    // Nothing has been released there yet, or the list is being replaced right now.
                }
                catch (Exception ex)
                {
                    failed = true; // the other feed may have a newer release all the same
                    _audit.Diagnostic("Update check failed", ex);
                }
            }

            if (newest is not { } found)
            {
                if (answers == feeds.Length && official.UpdatePendingRestart is { } takenBack)
                {
                    Withdraw(takenBack);
                }

                Show(official, failed ? UpdateState.Failed : UpdateState.UpToDate);
                return;
            }

            var release = found.Update.TargetFullRelease;
            Set(new UpdateStatus(UpdateState.Downloading, release.Version.ToString()));
            await found.Feed.DownloadUpdatesAsync(found.Update);
            _audit.Diagnostic($"Update {release.Version} downloaded; it will be applied when the dashboard exits.");
            Show(official, UpdateState.Ready);
        }
        catch (Exception ex)
        {
            // Offline, a proxy, a full disk: the dashboard works without an update.
            _audit.Diagnostic("Update check failed", ex);
            Show(official, UpdateState.Failed);
        }
        finally
        {
            _oneAtATime.Release();
        }
    }

    /// <summary>
    /// A downloaded release that is no longer offered (Pre versions were switched off, a bad release was taken back): without its
    /// file, neither closing nor the next start applies it.
    /// </summary>
    private void Withdraw(VelopackAsset downloaded)
    {
        if ((_locator ?? VelopackLocator.Current).PackagesDir is { } packages)
        {
            File.Delete(Path.Combine(packages, Path.GetFileName(downloaded.FileName)));
        }
    }

    /// <summary>
    /// A release that waits on the disk can be installed whatever this check brings. An earlier start can have downloaded it too,
    /// and did not install it because others were at work.
    /// </summary>
    private void Show(UpdateManager? manager, UpdateState state) => Set(manager?.UpdatePendingRestart is { } waiting
        ? new UpdateStatus(UpdateState.Ready, waiting.Version.ToString(), DateTimeOffset.Now)
        : new UpdateStatus(state, At: DateTimeOffset.Now));

    private void Set(UpdateStatus status)
    {
        _status = status;
        StatusChanged?.Invoke();
    }

    /// <summary>
    /// Starts the updater for a downloaded release. Call it only while the dashboard is exiting: the updater waits at most
    /// 60 seconds for this process, then stops every process in the install folder and replaces the files. When others are at
    /// work there, it is left for a later start or exit, except when somebody asked for the update.
    /// </summary>
    public void ApplyOnExit()
    {
        try
        {
            var manager = _manager(OfficialFeed);
            if (manager.UpdatePendingRestart is not { } release)
            {
                return;
            }

            if (_officialOnly && release.Version.IsPrerelease)
            {
                Withdraw(release);
            }
            else if (RestartAfterUpdate || !HostInstance.IsRunning(HostInstance.WorkName))
            {
                // Whoever waits for the dashboard to come back sees the updater's progress window.
                manager.WaitExitThenApplyUpdates(release, silent: !RestartAfterUpdate, restart: RestartAfterUpdate);
            }
        }
        catch (Exception ex)
        {
            // The release stays downloaded, so the next start or exit tries again.
            _audit.Diagnostic("Update could not be applied", ex);
        }
    }

    /// <summary>
    /// For a start that follows one which never got to its window. A release that breaks at the start never reaches the daily
    /// check either, so a newer one is looked for before anything else. True: the updater waits for this process to end.
    /// </summary>
    /// <param name="tellAboutDownload">Gets the version when the download takes longer than a few seconds.</param>
    public bool Rescue(Action<string> tellAboutDownload)
    {
        var check = Task.Run(() => CheckAsync());
        if (!check.Wait(TimeSpan.FromSeconds(10)) && Status is { State: UpdateState.Downloading, Version: { } version })
        {
            tellAboutDownload(version);
            check.Wait();
        }

        if (Status.State != UpdateState.Ready)
        {
            return false;
        }

        RestartAfterUpdate = true;
        ApplyOnExit();
        return true;
    }
}
