using System.IO;
using System.IO.Compression;
using System.Net;
using System.Net.Http;
using System.Security.Cryptography;
using Velopack;
using Velopack.Locators;
using Velopack.Logging;
using Velopack.Sources;

namespace RevitAgent.Tests.Host;

/// <summary>This program "installed" in a temp folder; records the processes Velopack starts instead of starting them.</summary>
internal sealed class FakeInstall : TestVelopackLocator, IProcessImpl
{
    public const uint DashboardPid = 4242;

    public FakeInstall(string version = "2.0.0", string? root = null)
        : this(version, new DirectoryInfo(root ?? TestGateway.NewTempDir("revitagent_update_")))
    {
    }

    private FakeInstall(string version, DirectoryInfo root)
        : base("RevitAgentApp", version, Path.Combine(root.FullName, "packages"), Path.Combine(root.FullName, "current"), root.FullName, Path.Combine(root.FullName, "Update.exe"))
    {
        Directory.CreateDirectory(PackagesDir!);
        File.WriteAllText(UpdateExePath!, "stand-in for Update.exe");
    }

    public List<string[]> Started { get; } = new();

    public string[] Packages => Directory.GetFiles(PackagesDir!, "*.nupkg").Select(f => Path.GetFileName(f)).Order(StringComparer.Ordinal).ToArray();

    uint IProcessImpl.GetCurrentProcessId() => DashboardPid;

    void IProcessImpl.StartProcess(string exePath, IEnumerable<string> args, string workDir, bool showWindow) => Started.Add(args.ToArray());
}

/// <summary>A feed address: offers full releases, or answers with an HTTP error.</summary>
internal sealed class FakeFeed(params string[] versions) : IUpdateSource
{
    /// <summary>What the web server answers instead of a list; null code = there is no connection at all.</summary>
    public HttpRequestException? Refuses { get; set; }

    /// <summary>Offers each release as a small package too, with only the changes since the release before.</summary>
    public bool WithDeltas { get; init; }

    /// <summary>The web server takes this long to answer.</summary>
    public Task AnswersAfter { get; set; } = Task.CompletedTask;

    /// <summary>The connection is lost in the middle of each download.</summary>
    public bool BreaksOff { get; init; }

    public int Asked { get; private set; }

    public List<string> Downloaded { get; } = new();

    /// <summary>Nothing has been released at this address.</summary>
    public static FakeFeed Empty() => new() { Refuses = new HttpRequestException("Not Found", null, HttpStatusCode.NotFound) };

    public static FakeFeed Offline() => new() { Refuses = new HttpRequestException("No such host is known.") };

    public async Task<VelopackAssetFeed> GetReleaseFeed(IVelopackLogger logger, string? appId, string channel, Guid? stagingId = null, VelopackAsset? latestLocalRelease = null)
    {
        Asked++;
        await AnswersAfter;
        if (Refuses is not null)
        {
            throw Refuses;
        }

        VelopackAssetType[] types = WithDeltas ? [VelopackAssetType.Full, VelopackAssetType.Delta] : [VelopackAssetType.Full];
        return new VelopackAssetFeed
        {
            Assets = (from version in versions from type in types select Asset(appId!, version, type)).ToArray(),
        };
    }

    private static VelopackAsset Asset(string id, string version, VelopackAssetType type)
    {
        var package = Package(id, version);
        return new VelopackAsset
        {
            PackageId = id,
            Version = SemanticVersion.Parse(version),
            Type = type,
            FileName = $"{id}-{version}-{(type == VelopackAssetType.Full ? "full" : "delta")}.nupkg",
            Size = type == VelopackAssetType.Full ? package.Length : 1,
            SHA1 = Convert.ToHexString(SHA1.HashData(package)),
            SHA256 = Convert.ToHexString(SHA256.HashData(package)),
        };
    }

    public Task DownloadReleaseEntry(IVelopackLogger logger, VelopackAsset releaseEntry, string localFile, Action<int> progress, CancellationToken cancelToken = default)
    {
        Downloaded.Add(releaseEntry.FileName);
        if (BreaksOff)
        {
            return Task.FromException(new IOException("The response ended prematurely."));
        }

        return File.WriteAllBytesAsync(localFile, Package(releaseEntry.PackageId!, releaseEntry.Version.ToString()), cancelToken);
    }

    /// <summary>The smallest package Velopack recognises on disk.</summary>
    public static byte[] Package(string id, string version)
    {
        using var stream = new MemoryStream();
        using (var zip = new ZipArchive(stream, ZipArchiveMode.Create, leaveOpen: true))
        {
            var entry = zip.CreateEntry(id + ".nuspec");
            entry.LastWriteTime = new DateTimeOffset(2026, 12, 25, 0, 0, 0, TimeSpan.Zero);
            using var writer = new StreamWriter(entry.Open());
            writer.Write($"""
                <?xml version="1.0" encoding="utf-8"?>
                <package xmlns="http://schemas.microsoft.com/packaging/2010/07/nuspec.xsd">
                  <metadata><id>{id}</id><title>{id}</title><description>{id}</description><authors>{id}</authors><version>{version}</version><channel>win</channel><mainExe>x.exe</mainExe><os>win</os></metadata>
                </package>
                """);
        }

        return stream.ToArray();
    }
}
