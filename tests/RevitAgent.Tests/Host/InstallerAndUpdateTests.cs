using System.IO;
using System.Security.Cryptography;
using System.Text.RegularExpressions;
using RevitAgent.Host.Services;
using Velopack;
using Velopack.Locators;
using Velopack.Logging;
using Velopack.Sources;

namespace RevitAgent.Tests.Host;

public class InstallerAndUpdateTests
{
    /// <summary>
    /// The updater waits 60 seconds for the dashboard, then stops it and every other process in the install folder. Started
    /// right after the download it would end a running session, so it may only start while the dashboard exits.
    /// </summary>
    [Fact]
    public async Task DownloadedUpdate_StartsTheUpdater_OnlyWhenTheDashboardExits()
    {
        var install = new FakeInstall(TestGateway.NewTempDir("revitagent_update_"));

        await AppUpdateService.CheckAndStageAsync(null, () => new UpdateManager(new OneRelease("2.0.1"), options: null, locator: install));
        Assert.Empty(install.Started);

        AppUpdateService.ApplyStagedOnExit(null);
        var args = Assert.Single(install.Started);
        Assert.Contains("apply", args);
        Assert.EndsWith("RevitAgentApp-2.0.1-full.nupkg", ValueOf(args, "--package"));
        Assert.Equal(FakeInstall.DashboardPid.ToString(), ValueOf(args, "--waitPid"));
        Assert.Contains("--norestart", args); // the user closed the dashboard: it stays closed

        AppUpdateService.ApplyStagedOnExit(null);
        Assert.Single(install.Started);
    }

    /// <summary>
    /// Velopack installs into %LOCALAPPDATA%\&lt;pack id&gt;: Setup replaces that folder and uninstall empties it. The gateway
    /// keeps runs, audit and settings in %LOCALAPPDATA%\RevitAgent (<see cref="RevitAgent.Core.AgentPaths"/>).
    /// </summary>
    [Fact]
    public void PackId_IsNotTheNameOfTheGatewayDataFolder()
    {
        var root = new DirectoryInfo(AppContext.BaseDirectory);
        while (root is not null && !File.Exists(Path.Combine(root.FullName, "RevitAgent.slnx")))
        {
            root = root.Parent;
        }

        Assert.NotNull(root);
        var script = File.ReadAllText(Path.Combine(root.FullName, "scripts", "package-release.ps1"));
        var packId = Regex.Match(script, @"--packId\s+(\S+)").Groups[1].Value;
        Assert.NotEmpty(packId);
        Assert.NotEqual("RevitAgent", packId, StringComparer.OrdinalIgnoreCase);
    }

    private static string ValueOf(string[] args, string option) => args[Array.IndexOf(args, option) + 1];

    /// <summary>Version 2.0.0 "installed" in a temp folder; records the processes Velopack starts instead of starting them.</summary>
    private sealed class FakeInstall : TestVelopackLocator, IProcessImpl
    {
        public const uint DashboardPid = 4242;

        public FakeInstall(string root)
            : base("RevitAgentApp", "2.0.0", Path.Combine(root, "packages"), Path.Combine(root, "current"), root, Path.Combine(root, "Update.exe"))
        {
            Directory.CreateDirectory(PackagesDir!);
            File.WriteAllText(UpdateExePath!, "stand-in for Update.exe");
        }

        public List<string[]> Started { get; } = new();

        uint IProcessImpl.GetCurrentProcessId() => DashboardPid;

        void IProcessImpl.StartProcess(string exePath, IEnumerable<string> args, string workDir, bool showWindow) => Started.Add(args.ToArray());
    }

    /// <summary>An update source that offers one full release.</summary>
    private sealed class OneRelease(string version) : IUpdateSource
    {
        private static readonly byte[] Package = "not a real package"u8.ToArray();

        public Task<VelopackAssetFeed> GetReleaseFeed(IVelopackLogger logger, string? appId, string channel, Guid? stagingId = null, VelopackAsset? latestLocalRelease = null) =>
            Task.FromResult(new VelopackAssetFeed
            {
                Assets = new[]
                {
                    new VelopackAsset
                    {
                        PackageId = appId,
                        Version = SemanticVersion.Parse(version),
                        Type = VelopackAssetType.Full,
                        FileName = $"{appId}-{version}-full.nupkg",
                        Size = Package.Length,
                        SHA1 = Convert.ToHexString(SHA1.HashData(Package)),
                        SHA256 = Convert.ToHexString(SHA256.HashData(Package)),
                    },
                },
            });

        public Task DownloadReleaseEntry(IVelopackLogger logger, VelopackAsset releaseEntry, string localFile, Action<int> progress, CancellationToken cancelToken = default) =>
            File.WriteAllBytesAsync(localFile, Package, cancelToken);
    }
}
