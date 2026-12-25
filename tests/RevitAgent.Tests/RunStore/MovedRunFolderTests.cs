using System.IO;
using System.Text.Json;
using System.Text.Json.Nodes;
using Microsoft.Extensions.DependencyInjection;
using RevitAgent.Contracts.Protocol;
using RevitAgent.Core;
using RevitAgent.Core.Bridge;
using RevitAgent.Core.Machine;
using RevitAgent.Core.Policy;
using RevitAgent.Core.RunStore;
using RevitAgent.Core.Sandbox;
using RevitAgent.Core.Tools;
using RevitAgent.Core.Ui;
using RevitAgent.Core.Ui.Tools;

namespace RevitAgent.Tests.RunStore;

/// <summary>
/// The owner can choose another run folder in Settings, also while the program runs. What shows, checks or writes run data must
/// follow at once; the runs that already lie in the default folder stay usable.
/// </summary>
public class MovedRunFolderTests
{
    private readonly AgentPaths _paths = new(TestGateway.NewTempDir("revitagent_home_"));
    private readonly string _default;
    private readonly string _chosen = TestGateway.NewTempDir("chosen_runs_");

    public MovedRunFolderTests()
    {
        _default = _paths.RunsDir;
        RunStoreOptions.Save(_paths, new RunStoreOptions { Root = _chosen });
    }

    [Fact]
    public async Task GatewayInfo_ReportsTheFolderNewRunsGoTo_AlsoAfterAChange()
    {
        await using var sp = TestGateway.BuildProvider(out var paths);
        var registry = sp.GetRequiredService<ToolRegistry>();
        async Task<JsonElement> Call(string tool, object args) =>
            (await registry.InvokeAsync(tool, JsonSerializer.SerializeToElement(args), "s", CancellationToken.None)).Structured!.Value;
        async Task<string> Reported() => (await Call("gateway_get_info", new { })).GetProperty("paths").GetProperty("runs").GetString()!;

        Assert.Equal(Path.Combine(paths.Root, "runs"), await Reported());

        RunStoreOptions.Save(paths, new RunStoreOptions { Root = _chosen });
        Assert.Equal(_chosen, await Reported());
        Assert.StartsWith(_chosen + Path.DirectorySeparatorChar, (await Call("sandbox_create_run", new { name = "x" })).GetProperty("path").GetString());

        RunStoreOptions.Save(paths, new RunStoreOptions());
        Assert.Equal(Path.Combine(paths.Root, "runs"), await Reported());
    }

    [Fact]
    public void Evidence_MayGoToTheChosenFolder_ToOlderRunsAndToCaptures_ButNowhereElse()
    {
        foreach (var good in new[] { Path.Combine(_chosen, "r1", "a.png"), Path.Combine(_default, "r0", "a.png"), Path.Combine(_paths.CapturesDir, "a.png") })
        {
            Assert.Equal(good, UiPaths.Evidence(_paths, good, _paths.CapturesDir));
        }

        foreach (var bad in new[] { Path.Combine(_paths.ConfigDir, "a.png"), Path.Combine(_paths.Root, "a.png"), _chosen + "-other\\a.png", Path.Combine(_chosen, "..", "a.png") })
        {
            var ex = Assert.Throws<GatewayException>(() => UiPaths.Evidence(_paths, bad, _paths.CapturesDir));
            Assert.Equal(GatewayErrorCodes.PermissionDenied, ex.Code);
            Assert.Contains(_chosen, ex.Message);
        }
    }

    [Fact]
    public void PicturesAndExports_OfARunInTheChosenFolder_AreAccepted()
    {
        var shot = Path.Combine(_chosen, "r1", "evidence", "view.png");
        Assert.Equal(shot, ViewExportImageSupport.ResolveSavePath(_paths, shot));

        var folder = Path.Combine(_chosen, "r1", "evidence", "exports");
        var args = new JsonObject { ["format"] = "ifc", ["folder"] = folder };
        var call = new ToolCall("doc_export", JsonSerializer.SerializeToElement(args));
        Assert.Equal(folder, EditToolSupport.PrepareExport(call, args, new BridgeToolServices(new GatewayPolicy(), _paths))["folder"]!.GetValue<string>());
    }

    [Fact]
    public void ModelOfAnOlderRun_CanStillBeCopied_ButNotTheGatewaysOwnFiles()
    {
        var model = Path.Combine(Directory.CreateDirectory(Path.Combine(_default, "r0")).FullName, "Model.rvt");
        File.WriteAllBytes(model, [1, 2, 3]);
        var own = Path.Combine(_paths.ConfigDir, "Model.rvt");
        File.WriteAllBytes(own, [1, 2, 3]);
        var policy = new GatewayPolicy();
        var sandbox = new SandboxService(_paths, policy);

        var copy = sandbox.CopyModel(model, null, null, "again", "s", CancellationToken.None);

        Assert.StartsWith(_chosen + Path.DirectorySeparatorChar, copy.CopyPath);
        Assert.Equal(GatewayErrorCodes.PermissionDenied, Assert.Throws<GatewayException>(() => sandbox.CopyModel(own, null, null, "own", "s", CancellationToken.None)).Code);
    }

    [Theory]
    [InlineData("old-run", "old-run")]
    [InlineData("120000_x_abc123", "2026-11/2026-11-27/120000_x_abc123")]
    [InlineData("2026-11/2026-11-27/120000_x_abc123", "2026-11/2026-11-27/120000_x_abc123")]
    public void RunOfTheDefaultFolder_IsFoundByItsId_AndTakesAnotherCopy(string runId, string folder)
    {
        var run = Directory.CreateDirectory(Path.GetFullPath(Path.Combine(_default, folder))).FullName;
        var model = Path.Combine(TestGateway.NewTempDir("models_"), "Model.rvt");
        File.WriteAllBytes(model, [1, 2, 3]);
        var policy = new GatewayPolicy();

        var copy = new SandboxService(_paths, policy, new Core.RunStore.RunStore(_paths, policy)).CopyModel(model, runId, null, null, "s", CancellationToken.None);

        Assert.Equal(run, copy.RunDir);
        Assert.Equal(Path.Combine(run, "Model.rvt"), copy.CopyPath);
    }

    [Fact]
    public void UiScript_WritesToTheCurrentRun_WhereverThatLies()
    {
        foreach (var root in new[] { _chosen, _default })
        {
            var run = Directory.CreateDirectory(Path.Combine(root, "r1")).FullName;
            var evidence = new EvidenceService();
            evidence.SetSessionRun("s", run);

            var dir = UiRunScriptTool.ResolveOutDir(_paths, evidence, null, "Door check", "s", 5);

            Assert.StartsWith(Path.Combine(run, "evidence", "ui-scripts", "Door_check_"), dir);
        }
    }

    [Fact]
    public void UiScript_WithoutARun_OrWithARelativeFolder_UsesTheChosenFolder()
    {
        var evidence = new EvidenceService();
        Assert.StartsWith(Path.Combine(_chosen, "ui-scripts", "Door_check_"), UiRunScriptTool.ResolveOutDir(_paths, evidence, " ", "Door check", "s", 5));
        Assert.Equal(Path.Combine(_chosen, "mine"), UiRunScriptTool.ResolveOutDir(_paths, evidence, "mine", "Door check", "s", 5));

        File.WriteAllText(Path.Combine(Directory.CreateDirectory(Path.Combine(_chosen, "mine")).FullName, "report.md"), "earlier");
        Assert.StartsWith(Path.Combine(_chosen, "mine", "Door_check_"), UiRunScriptTool.ResolveOutDir(_paths, evidence, "mine", "Door check", "s", 5));
    }

    [Fact]
    public void UiScript_StillRefusesAFolderOutsideRunsAndCaptures()
    {
        foreach (var bad in new[] { _paths.Root, _paths.ConfigDir, Path.Combine(_chosen, "..", "x"), Path.GetTempPath() })
        {
            var ex = Assert.Throws<GatewayException>(() => UiRunScriptTool.ResolveOutDir(_paths, new EvidenceService(), bad, "x", "s", 5));
            Assert.Equal(GatewayErrorCodes.PermissionDenied, ex.Code);
        }
    }

    [Fact]
    public void DiskCheck_LooksAtTheChosenFolder()
    {
        var readiness = new MachineReadiness(_paths)
        {
            IsLockedProbe = () => false,
            PowerCfgRunner = () => string.Empty,
            RdpProbe = () => (false, 0, 0),
            InstallationsProvider = () => [],
            BridgeListProvider = () => [],
        };

        var disk = Assert.Single(readiness.Check(new MachineCheckOptions { PipeName = "revitagent-test-" + Guid.NewGuid().ToString("N") }).Items, i => i.Id == "disk");

        Assert.Contains(_chosen, disk.Detail);
    }
}
