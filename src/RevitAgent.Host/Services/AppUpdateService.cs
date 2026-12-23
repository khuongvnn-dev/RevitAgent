namespace RevitAgent.Host.Services
{
    using System;
    using System.Threading;
    using System.Threading.Tasks;
    using RevitAgent.Core.Audit;
    using Velopack;
    using Velopack.Sources;

    /// <summary>
    /// Checks GitHub Releases for a newer stable build and downloads it. The update is applied when the dashboard
    /// exits (<see cref="ApplyStagedOnExit"/>), so an update never interrupts a running session. Does nothing when the
    /// app was not installed by the Velopack installer (for example when run from a build folder).
    /// </summary>
    public static class AppUpdateService
    {
        /// <summary>Public repository that publishes the release assets.</summary>
        public const string RepoUrl = "https://github.com/khuongvnn-dev/RevitAgent";

        private static Action? _applyStaged;

        /// <param name="createManager">Replaces the GitHub update manager (tests).</param>
        public static async Task CheckAndStageAsync(AuditLog? audit, Func<UpdateManager>? createManager = null)
        {
            try
            {
                // Stable channel only: pre-releases (main-branch builds) are not offered to installed users.
                var manager = createManager?.Invoke()
                    ?? new UpdateManager(new GithubSource(RepoUrl, accessToken: null, prerelease: false));
                if (!manager.IsInstalled)
                {
                    return;
                }

                var update = await manager.CheckForUpdatesAsync();
                if (update is null)
                {
                    return;
                }

                await manager.DownloadUpdatesAsync(update);
                _applyStaged = () => manager.WaitExitThenApplyUpdates(update.TargetFullRelease, silent: true, restart: false);
                audit?.Diagnostic($"Update {update.TargetFullRelease.Version} downloaded; it will be applied when the dashboard exits.", null);
            }
            catch (Exception ex)
            {
                // An update check must never stop the dashboard from starting (offline, rate-limited, or no release yet).
                audit?.Diagnostic("Update check failed", ex);
            }
        }

        /// <summary>
        /// Starts the updater for a downloaded release. Call it only while the dashboard is exiting: the updater waits at most
        /// 60 seconds for this process, then stops every process in the install folder and replaces the files.
        /// </summary>
        public static void ApplyStagedOnExit(AuditLog? audit)
        {
            try
            {
                Interlocked.Exchange(ref _applyStaged, null)?.Invoke();
            }
            catch (Exception ex)
            {
                // The release stays downloaded, so the next start or exit tries again.
                audit?.Diagnostic("Update could not be applied", ex);
            }
        }
    }
}
