using System.IO;
using System.Text.Json;
using RevitAgent.Contracts.Protocol;
using RevitAgent.Core;
using RevitAgent.Core.Notify;
using RevitAgent.Core.Notify.Tools;
using RevitAgent.Core.Policy;
using RevitAgent.Core.Sandbox;
using RevitAgent.Core.Tools;
using RevitAgent.Core.Ui;

namespace RevitAgent.Tests.Policy;

/// <summary>Path guards compare where a path really leads, not its text.</summary>
public sealed class RealPathTests : IDisposable
{
    private readonly AgentPaths _paths = new(TestGateway.NewTempDir("revitagent_home_"));
    private readonly string _outside = TestGateway.NewTempDir("revitagent_outside_");
    private readonly List<string> _links = new();

    public void Dispose()
    {
        foreach (var link in _links)
        {
            Directory.Delete(link); // removes the junction only, not the target
        }

        Directory.Delete(_paths.Root, recursive: true);
        Directory.Delete(_outside, recursive: true);
    }

    private string Junction(string link, string target)
    {
        TestGateway.Junction(link, target);
        _links.Add(link);
        return link;
    }

    private static string NewFile(string dir, string name)
    {
        Directory.CreateDirectory(dir);
        var path = Path.Combine(dir, name);
        File.WriteAllText(path, "{}");
        return path;
    }

    private SandboxService Sandbox() => new(_paths, new GatewayPolicy());

    [Fact]
    public void CopyModel_RefusesGatewayDataReachedThroughAJunction()
    {
        NewFile(Path.Combine(_paths.Root, "config"), "secret.json");
        var model = NewFile(_outside, "m.rvt");
        var toHome = Junction(Path.Combine(_outside, "home"), _paths.Root);
        var toConfig = Junction(Path.Combine(_outside, "cfg"), Path.Combine(_paths.Root, "config"));

        foreach (var sneaky in new[] { Path.Combine(toHome, "config", "secret.json"), Path.Combine(toConfig, "secret.json") })
        {
            var ex = Assert.Throws<GatewayException>(() => Sandbox().CopyModel(model, null, new[] { sneaky }, null, null, CancellationToken.None));
            Assert.Equal(GatewayErrorCodes.PermissionDenied, ex.Code);
        }
    }

    [Fact]
    public void CopyModel_RefusesGatewayDataNamedThroughALoopbackShare()
    {
        var secret = NewFile(Path.Combine(_paths.Root, "config"), "secret.json");
        var unc = @"\\localhost\" + secret[0] + "$" + secret[2..];
        if (!File.Exists(unc))
        {
            return; // no administrative share on this machine: nothing to prove
        }

        var ex = Assert.Throws<GatewayException>(() => Sandbox().CopyModel(NewFile(_outside, "m.rvt"), null, new[] { unc }, null, null, CancellationToken.None));
        Assert.Equal(GatewayErrorCodes.PermissionDenied, ex.Code);
    }

    [Fact]
    public void CopyModel_StillCopiesThroughAJunctionToAnOrdinaryFolder()
    {
        var target = Path.Combine(_outside, "models");
        NewFile(target, "m.rvt");
        var link = Junction(Path.Combine(_outside, "link"), target);

        var result = Sandbox().CopyModel(Path.Combine(link, "m.rvt"), null, null, null, null, CancellationToken.None);

        Assert.True(File.Exists(result.CopyPath));
        // the runs folder is inside the gateway home and stays copyable
        Assert.True(File.Exists(Sandbox().CopyModel(result.CopyPath, null, null, null, null, CancellationToken.None).CopyPath));
    }

    [Fact]
    public void Resolve_FollowsJunctions_AlsoForAFileThatDoesNotExistYet_AndIsNullWhenTheTargetIsGone()
    {
        var target = Path.Combine(_outside, "target");
        Directory.CreateDirectory(target);
        var link = Junction(Path.Combine(_outside, "link"), target);

        Assert.Equal(Path.Combine(RealPath.Resolve(target)!, "new", "a.png"), RealPath.Resolve(Path.Combine(link, "new", "a.png")));
        Directory.Delete(target);
        Assert.Null(RealPath.Resolve(Path.Combine(link, "a.png")));
        Assert.False(RealPath.IsInside(Path.Combine(link, "a.png"), _outside));
        Assert.False(RealPath.IsInside(_outside + "-sibling", _outside));
        Assert.True(RealPath.IsInside(_outside, _outside));
    }

    [Fact]
    public void LongPath_IsResolved_AndItsModelIsCopied()
    {
        var model = NewFile(Path.Combine(_outside, new string('a', 130), new string('b', 130)), "m.rvt");

        Assert.Equal(RealPath.Resolve(_outside) + model[_outside.Length..], RealPath.Resolve(model));
        Assert.True(File.Exists(Sandbox().CopyModel(model, null, null, null, null, CancellationToken.None).CopyPath));

        var unc = @"\\localhost\" + model[0] + "$" + model[2..];
        Assert.Equal(File.Exists(unc), RealPath.IsInside(unc, _outside)); // false when this machine has no administrative share
    }

    [Fact]
    public void Evidence_RefusesAJunctionThatLeavesTheEvidenceFolders()
    {
        Directory.CreateDirectory(_paths.RunsDir);
        var link = Junction(Path.Combine(_paths.RunsDir, "out"), _outside);

        var ex = Assert.Throws<GatewayException>(() => UiPaths.NewImageFile(_paths, Path.Combine(link, "shot.png"), _paths.CapturesDir));
        Assert.Equal(GatewayErrorCodes.PermissionDenied, ex.Code);
        var ordinary = Path.Combine(_paths.RunsDir, "r1", "shot.png");
        Assert.Equal(ordinary, UiPaths.NewImageFile(_paths, ordinary, _paths.CapturesDir));
    }

    [Fact]
    public async Task HumanAsk_RefusesAScreenshotReachedThroughAJunction()
    {
        NewFile(_outside, "private.png");
        var link = Junction(Path.Combine(_paths.Root, "shots"), _outside);
        var tool = new HumanAskTool(new NobodyToAsk(), _paths);
        var args = JsonSerializer.SerializeToElement(new { question = "?", options = new[] { "a", "b" }, safe_option = "a", screenshot_path = Path.Combine(link, "private.png") });

        var ex = await Assert.ThrowsAsync<GatewayException>(() => tool.ExecuteAsync(new ToolCall(tool.Name, args), CancellationToken.None));

        Assert.Equal(GatewayErrorCodes.ValidationFailed, ex.Code);
        Assert.Contains("screenshot_path", ex.Message);
    }

    private sealed class NobodyToAsk : IHumanEscalation
    {
        public Task<HumanAnswer> AskAsync(HumanQuestion q, CancellationToken ct = default) => throw new InvalidOperationException("must not be asked");
    }
}
