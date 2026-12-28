using System.IO;
using System.Text.Json;
using Microsoft.Extensions.DependencyInjection;
using RevitAgent.Contracts.Protocol;
using RevitAgent.Core;
using RevitAgent.Core.Bridge;
using RevitAgent.Core.Config;
using RevitAgent.Core.Notify;
using RevitAgent.Core.Notify.Tools;
using RevitAgent.Core.Policy;
using RevitAgent.Core.RunStore;
using RevitAgent.Core.Scenario;
using RevitAgent.Core.Schedule;
using RevitAgent.Core.Tools;
using RevitAgent.Core.Ui;
using RevitAgent.Tests.Scenarios;

namespace RevitAgent.Tests.RunStore;

/// <summary>One data folder with scenarios, runs and captures in it; only its runs folder is part of the sandbox.</summary>
public class DataFolderTests
{
    private readonly AgentPaths _paths = new(TestGateway.NewTempDir("revitagent_home_"));
    private readonly string _data = TestGateway.NewTempDir("data_");

    private string Data(params string[] parts) => Path.Combine([_data, .. parts]);

    private string StoreFile => Path.Combine(_paths.ConfigDir, RunStoreOptions.FileName);

    private static string Scenario(string library, string name, string yaml = "name: x")
    {
        var dir = Directory.CreateDirectory(Path.Combine(library, name)).FullName;
        File.WriteAllText(Path.Combine(dir, "scenario.yaml"), yaml);
        return dir;
    }

    /// <summary>What an older version stored: a run folder and a scenario folder.</summary>
    private void OldSetup(string? runs, string? scenarios)
    {
        if (runs is not null)
        {
            Directory.CreateDirectory(runs);
            RunStoreOptions.Save(_paths, new RunStoreOptions { Root = runs });
        }

        if (scenarios is not null)
        {
            Directory.CreateDirectory(scenarios);
            ScenarioLibraryOptions.Save(_paths, scenarios);
        }
    }

    private void Start() => new ServiceCollection().AddTestGateway(_paths);

    [Fact]
    public void AChosenFolder_HoldsEverything_AndOnlyItsRunsFolderIsTheSandbox()
    {
        File.WriteAllText(Data("the owner's own file.rvt"), "x"); // the data folder may hold other files

        DataFolderChoice.Choose(_data + Path.DirectorySeparatorChar, _paths);

        Assert.Equal(_data, _paths.DataDir);
        Assert.Equal(Data("runs"), _paths.RunsDir);
        Assert.Equal(Data("captures"), _paths.CapturesDir);
        Assert.Equal(Data("scenarios"), _paths.ScenariosDir);
        Assert.Equal(Data("scenarios"), ScenarioLibraryOptions.GetEffectiveLibraryDir(_paths));
        Assert.Equal(0, new FileInfo(Data("runs", "index.jsonl")).Length);
        using var stored = JsonDocument.Parse(File.ReadAllText(StoreFile));
        Assert.Equal(_data, stored.RootElement.GetProperty("folder").GetString());
        Assert.Equal(Data("runs"), stored.RootElement.GetProperty("root").GetString());

        var policy = new GatewayPolicy();
        Assert.True(policy.IsInSandbox(Data("runs", "r1", "model.rvt"), _paths));
        foreach (var outside in new[] { Data("the owner's own file.rvt"), Data("scenarios", "a", "model.rvt"), Data("captures", "model.rvt"), Data("runs-2", "model.rvt") })
        {
            Assert.False(policy.IsInSandbox(outside, _paths), outside);
        }

        Assert.Equal(new[] { Data("runs"), _paths.DefaultRunsDir }, policy.SandboxRoots(_paths));
        var store = new Core.RunStore.RunStore(_paths, policy);
        Assert.Empty(store.ListRuns(new RunFilter())); // an empty index is fine
        store.FinishRun(store.CreateRun("a").FolderPath, new RunFinishInfo { EndedAt = DateTimeOffset.Now, Verdict = "PASS" });
        Assert.Single(store.ListRuns(new RunFilter()));

        DataFolderChoice.Choose(_data, _paths); // again: it is RevitAgent's own
    }

    [Fact]
    public void AFolder_ThatRevitAgentDidNotStore_OrThatIsNotAllowed_IsNotBelieved()
    {
        OwnerSeal.Start(_paths.ConfigDir);
        File.WriteAllText(StoreFile, JsonSerializer.Serialize(new { folder = _data }));
        Assert.Equal(_paths.Root, _paths.DataDir);
        Assert.Equal(_paths.DefaultRunsDir, _paths.RunsDir);

        DataFolderChoice.Choose(_data, _paths);
        File.WriteAllText(StoreFile, File.ReadAllText(StoreFile) + " ");
        Assert.Equal(_paths.DefaultRunsDir, _paths.RunsDir);

        // Also with a seal: a folder that would widen the sandbox counts as none, and the other folders are not used instead.
        ScenarioLibraryOptions.Save(_paths, TestGateway.NewTempDir("library_"));
        foreach (var bad in new[] { @"D:\", "relative", @"\\server\share\x", _paths.ConfigDir, Path.GetDirectoryName(_paths.Root)!, _paths.DefaultRunsDir })
        {
            File.WriteAllText(StoreFile, JsonSerializer.Serialize(new { folder = bad, root = _data }));
            OwnerSeal.Write(StoreFile);

            Assert.Equal(_paths.Root, _paths.DataDir);
            Assert.Equal(_paths.DefaultRunsDir, _paths.RunsDir);
            Assert.Equal(Path.Combine(_paths.Root, "scenarios"), ScenarioLibraryOptions.GetEffectiveLibraryDir(_paths));
            Assert.Equal(new[] { _paths.DefaultRunsDir }, new GatewayPolicy().SandboxRoots(_paths));
        }
    }

    [Fact]
    public void Validate_RefusesWhatTheRunFolderRefused_AndTheFoldersOfRevitAgent()
    {
        foreach (var bad in new[]
                 {
                     @"D:\", @"\\server\share\data", "data", Environment.GetFolderPath(Environment.SpecialFolder.Windows),
                     Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), _paths.ConfigDir, Path.GetDirectoryName(_paths.Root)!,
                     _paths.DefaultRunsDir, Path.Combine(_paths.DefaultCapturesDir, "x"),
                 })
        {
            Assert.NotNull(DataFolderChoice.ValidateNew(bad, _paths));
        }

        Assert.Null(DataFolderChoice.ValidateNew("  ", _paths));
        Assert.Null(DataFolderChoice.ValidateNew(_paths.Root, _paths));

        DataFolderChoice.Choose(_data, _paths);
        foreach (var inside in new[] { Data("runs"), Data("runs", "2026"), Data("captures") })
        {
            Assert.Contains("pick the folder above", DataFolderChoice.ValidateNew(inside, _paths));
        }
    }

    [Theory]
    [InlineData("runs")]
    [InlineData("captures")]
    public void ASubfolderWithFilesOfSomebodyElse_IsRefused_UnlessRevitAgentUsedTheFolder(string sub)
    {
        Directory.CreateDirectory(Data(sub));
        Assert.Null(DataFolderChoice.ValidateNew(_data, _paths)); // empty is fine

        File.WriteAllText(Data(sub, "Original.rvt"), "x");
        Assert.Contains(Data(sub), DataFolderChoice.ValidateNew(_data, _paths));
        Assert.Throws<ArgumentException>(() => DataFolderChoice.Choose(_data, _paths));
        Assert.False(File.Exists(StoreFile));
        Assert.False(Directory.Exists(Data("scenarios")));

        Directory.CreateDirectory(Data("runs"));
        File.WriteAllText(Data("runs", "index.jsonl"), string.Empty);
        Assert.Null(DataFolderChoice.ValidateNew(_data, _paths));
    }

    [Theory]
    [InlineData("runs")]
    [InlineData("captures")]
    [InlineData("scenarios")]
    public void ASubfolder_ThatIsALinkOrAFile_IsRefused(string sub)
    {
        File.WriteAllText(Data(sub), "x");
        Assert.Contains(Data(sub), DataFolderChoice.ValidateNew(_data, _paths));
        File.Delete(Data(sub));

        TestGateway.Junction(Data(sub), TestGateway.NewTempDir("elsewhere_"));
        try
        {
            Assert.Contains("link", DataFolderChoice.ValidateNew(_data, _paths));
        }
        finally
        {
            Directory.Delete(Data(sub));
        }
    }

    [Fact]
    public void Choosing_CopiesTheScenarios_WithoutOverwriting_AndMovesTheScheduleToTheCopies()
    {
        var old = TestGateway.NewTempDir("library_");
        var copied = Scenario(old, "copied");
        File.WriteAllText(Path.Combine(Directory.CreateDirectory(Path.Combine(copied, "ui")).FullName, "01.json"), "{}");
        var taken = Scenario(old, "taken", "name: old");
        var same = Scenario(old, "same");
        var differs = Scenario(old, "differs");
        File.WriteAllText(Path.Combine(differs, "steps.json"), "old");
        File.WriteAllText(Path.Combine(Scenario(Data("scenarios"), "differs"), "steps.json"), "new");
        Directory.CreateDirectory(Path.Combine(old, "no-scenario"));
        Scenario(Data("scenarios"), "taken", "name: new");
        Scenario(Data("scenarios"), "same");
        OldSetup(runs: null, scenarios: old);
        var elsewhere = Path.Combine(TestGateway.NewTempDir("other_"), "s");
        var schedule = new ScheduleConfigStore(_paths);
        schedule.Save(new ScheduleConfig { Enabled = true, Time = "01:30", Scenarios = [copied, taken, same, differs, elsewhere] });

        Assert.Equal(new[] { "differs", "taken" }, DataFolderChoice.Choose(_data, _paths).Order());

        Assert.Equal("{}", File.ReadAllText(Data("scenarios", "copied", "ui", "01.json")));
        Assert.Equal("name: new", File.ReadAllText(Data("scenarios", "taken", "scenario.yaml")));
        Assert.False(Directory.Exists(Data("scenarios", "no-scenario")));
        Assert.True(File.Exists(Path.Combine(copied, "scenario.yaml"))); // nothing is moved
        var after = schedule.Load(); // sealed, or it would not be believed
        Assert.True(after.Enabled);
        Assert.Equal(new[] { Data("scenarios", "copied"), taken, Data("scenarios", "same"), differs, elsewhere }, after.Scenarios);

        DataFolderChoice.Choose(string.Empty, _paths); // the default again, the same way
        Assert.Equal(_paths.Root, _paths.DataDir);
        Assert.Equal(_paths.DefaultRunsDir, _paths.RunsDir);
        var home = Path.Combine(_paths.Root, "scenarios");
        Assert.Equal(home, ScenarioLibraryOptions.GetEffectiveLibraryDir(_paths));
        Assert.Equal("name: new", File.ReadAllText(Path.Combine(home, "taken", "scenario.yaml")));
        Assert.Equal(Path.Combine(home, "copied"), schedule.Load().Scenarios[0]);
        Assert.True(File.Exists(Data("scenarios", "copied", "scenario.yaml")));
    }

    [Fact]
    public void WhenACopyFails_NoSettingChanges_AndNoHalfScenarioStays()
    {
        var old = TestGateway.NewTempDir("library_");
        var scenario = Scenario(old, "a");
        var locked = Path.Combine(scenario, "data.csv");
        File.WriteAllText(locked, "x");
        OldSetup(runs: null, scenarios: old);
        var schedule = new ScheduleConfigStore(_paths);
        schedule.Save(new ScheduleConfig { Scenarios = [scenario] });

        using (new FileStream(locked, FileMode.Open, FileAccess.Read, FileShare.None))
        {
            Assert.Throws<IOException>(() => DataFolderChoice.Choose(_data, _paths));
        }

        Assert.False(File.Exists(StoreFile));
        Assert.Equal(old, ScenarioLibraryOptions.GetEffectiveLibraryDir(_paths));
        Assert.Equal(new[] { scenario }, schedule.Load().Scenarios);
        Assert.False(Directory.Exists(Data("scenarios", "a")));

        DataFolderChoice.Choose(_data, _paths);
        Assert.Equal("x", File.ReadAllText(Data("scenarios", "a", "data.csv")));
    }

    [Fact]
    public void AtStart_AnOldSetupWithBothFoldersSideBySide_BecomesTheDataFolder()
    {
        OldSetup(Data("Runs"), Data("scenarios"));
        File.WriteAllText(Data("Runs", "old-run.txt"), "x");

        Start();

        Assert.Equal(_data, _paths.DataDir);
        Assert.Equal(Data("runs"), _paths.RunsDir, ignoreCase: true);
        Assert.Null(DataFolderChoice.SeparateFolders(_paths));
    }

    [Fact]
    public void AHalfCopyOfAnEarlierTry_IsMadeAgain_AndIsNeverListed_AndALinkedFolderIsNotFollowed()
    {
        var old = TestGateway.NewTempDir("library_");
        var scenario = Scenario(old, "a", "name: a\nrevit_version: 2024\nsteps:\n  - name: s\n    tool: revit_list_instances\n");
        var outside = TestGateway.NewTempDir("outside_");
        File.WriteAllText(Path.Combine(outside, "not-mine.txt"), "x");
        TestGateway.Junction(Path.Combine(scenario, "linked"), outside);
        OldSetup(runs: null, scenarios: old);
        var part = Scenario(Data("scenarios"), "a" + DataFolderChoice.CopyingSuffix, File.ReadAllText(Path.Combine(scenario, "scenario.yaml")));
        File.WriteAllText(Path.Combine(part, "junk"), "x");
        var library = new ScenarioLibraryService(_paths, new Core.RunStore.RunStore(_paths, new GatewayPolicy()));
        Assert.Empty(library.ListScenarios(Data("scenarios")));

        try
        {
            Assert.Empty(DataFolderChoice.Choose(_data, _paths));

            Assert.False(Directory.Exists(part));
            Assert.Equal(new[] { Data("scenarios", "a", "scenario.yaml") }, Directory.GetFileSystemEntries(Data("scenarios", "a")));
            Assert.Single(library.ListScenarios());
            Assert.True(File.Exists(Path.Combine(outside, "not-mine.txt")));
        }
        finally
        {
            Directory.Delete(Path.Combine(scenario, "linked"));
        }
    }

    [Fact]
    public void WhenTheChoiceCannotBeSealed_TheFormerOneStays_AndTheScheduleIsPutBack()
    {
        var old = TestGateway.NewTempDir("library_");
        var scenario = Scenario(old, "a");
        OldSetup(runs: null, scenarios: old);
        var schedule = new ScheduleConfigStore(_paths);
        schedule.Save(new ScheduleConfig { Scenarios = [scenario] });
        var seal = StoreFile + OwnerSeal.Extension;

        // No choice was stored before: none is left behind.
        Directory.CreateDirectory(seal);
        Assert.Throws<UnauthorizedAccessException>(() => DataFolderChoice.Choose(_data, _paths));
        Assert.False(File.Exists(StoreFile));
        Assert.Equal(new[] { scenario }, schedule.Load().Scenarios);
        Directory.Delete(seal);

        DataFolderChoice.Choose(_data, _paths);
        var stored = File.ReadAllText(StoreFile);
        using (new FileStream(seal, FileMode.Open, FileAccess.Read, FileShare.Read))
        {
            Assert.Throws<IOException>(() => DataFolderChoice.Choose(string.Empty, _paths));
        }

        Assert.Equal(stored, File.ReadAllText(StoreFile));
        Assert.Equal(_data, _paths.DataDir);
        Assert.Equal(new[] { Data("scenarios", "a") }, schedule.Load().Scenarios);
    }

    [Fact]
    public async Task ASealThatIsBeingRead_IsWrittenAMomentLater()
    {
        DataFolderChoice.Choose(_data, _paths);
        var reader = new FileStream(StoreFile + OwnerSeal.Extension, FileMode.Open, FileAccess.Read, FileShare.Read);
        var release = Task.Run(async () =>
        {
            await Task.Delay(150);
            await reader.DisposeAsync();
        });

        DataFolderChoice.Choose(string.Empty, _paths);
        await release;

        Assert.Equal(_paths.Root, _paths.DataDir);
        Assert.Equal(_paths.DefaultRunsDir, _paths.RunsDir);
    }

    [Fact]
    public async Task GatewayInfo_ReportsTheScenarioFolder()
    {
        await using var sp = TestGateway.BuildProvider(out var paths);
        var library = TestGateway.NewTempDir("library_");
        ScenarioLibraryOptions.Save(paths, library);
        async Task<string> Reported() => (await Invoke(sp, "gateway_get_info", new { })).Structured!.Value.GetProperty("paths").GetProperty("scenarios").GetString()!;

        Assert.Equal(library, await Reported());
        DataFolderChoice.Choose(_data, paths);
        Assert.Equal(Data("scenarios"), await Reported());
    }

    [Fact]
    public async Task WhenTheDriveOfTheDataFolderIsNotThere_CallsSaySo()
    {
        var drive = Enumerable.Range('D', 'Z' - 'D' + 1).Reverse().Select(c => (char)c + @":\").First(d => !Directory.Exists(d));
        var folder = drive + "RevitAgent";
        await using var sp = TestGateway.BuildProvider(out var paths);
        Directory.CreateDirectory(paths.ConfigDir);
        var file = Path.Combine(paths.ConfigDir, RunStoreOptions.FileName);
        File.WriteAllText(file, JsonSerializer.Serialize(new { folder }));
        OwnerSeal.Write(file);
        var missing = $"The data folder {folder} is not available";

        Assert.Equal(Path.Combine(folder, "captures"), paths.CapturesDir);
        var info = await Invoke(sp, "gateway_get_info", new { });
        Assert.False(info.IsError);
        Assert.Equal(Path.Combine(folder, "runs"), info.Structured!.Value.GetProperty("paths").GetProperty("runs").GetString());

        var run = await Invoke(sp, "sandbox_create_run", new { name = "x" });
        Assert.Equal(GatewayErrorCodes.DependencyFailed, run.ErrorCode);
        Assert.Contains(missing, ((TextContent)run.Content[0]).Text.Replace(@"\\", @"\"));
        var picture = Assert.Throws<GatewayException>(() => UiPaths.Evidence(paths, Path.Combine(folder, "captures", "a.png"), paths.CapturesDir));
        Assert.Contains(missing, picture.Message);
        var older = Path.Combine(paths.DefaultRunsDir, "a.png");
        Assert.Equal(older, UiPaths.Evidence(paths, older, paths.CapturesDir));

        await using var host = new ScenarioHost();
        Directory.CreateDirectory(host.Paths.ConfigDir);
        var other = Path.Combine(host.Paths.ConfigDir, RunStoreOptions.FileName);
        File.Copy(file, other);
        OwnerSeal.Write(other);
        await host.CallOkAsync("recorder_start");
        await host.CallOkAsync("ui_click", new { pid = 1, selector = "id=X" });
        var export = await host.CallAsync("recorder_export", new { name = "one" });
        Assert.Equal(GatewayErrorCodes.DependencyFailed, export.ErrorCode);
    }

    private static Task<ToolResult> Invoke(IServiceProvider sp, string tool, object args) =>
        sp.GetRequiredService<ToolRegistry>().InvokeAsync(tool, JsonSerializer.SerializeToElement(args), "s", CancellationToken.None);

    [Theory]
    [InlineData("runs", "library")] // not its sibling
    [InlineData("copies", "scenarios")] // not called runs
    [InlineData("runs", null)]
    [InlineData(null, "scenarios")]
    [InlineData("runs", "scenarios", "captures")] // somebody else's captures
    [InlineData("runs", "scenarios", "captures", true)] // also next to runs that RevitAgent used
    public void AtStart_AnyOtherSetup_IsLeftAlone(string? runs, string? scenarios, string? full = null, bool used = false)
    {
        if (full is not null)
        {
            File.WriteAllText(Path.Combine(Directory.CreateDirectory(Data(full)).FullName, "mine.png"), "x");
        }

        if (used)
        {
            File.WriteAllText(Path.Combine(Directory.CreateDirectory(Data("runs")).FullName, "index.jsonl"), string.Empty);
        }

        OldSetup(runs is null ? null : Data(runs), scenarios is null ? null : Data(scenarios));
        var before = File.Exists(StoreFile) ? File.ReadAllText(StoreFile) : null;

        Start();

        Assert.Equal(before, File.Exists(StoreFile) ? File.ReadAllText(StoreFile) : null);
        Assert.Equal(_paths.Root, _paths.DataDir);
        Assert.NotNull(DataFolderChoice.SeparateFolders(_paths));
    }

    [Fact]
    public void AtStart_AFileWithoutAGenuineSeal_OrTheDefaultFolders_AreLeftAlone()
    {
        ScenarioLibraryOptions.Save(_paths, Data("scenarios"));
        OwnerSeal.Start(_paths.ConfigDir);
        var byHand = JsonSerializer.Serialize(new { root = Data("runs") });
        File.WriteAllText(StoreFile, byHand);
        Start();
        Assert.Equal(byHand, File.ReadAllText(StoreFile));
        Assert.False(File.Exists(StoreFile + OwnerSeal.Extension));

        RunStoreOptions.Save(_paths, new RunStoreOptions { Root = _paths.DefaultRunsDir });
        ScenarioLibraryOptions.Save(_paths, Path.Combine(_paths.Root, "scenarios"));
        var before = File.ReadAllText(StoreFile);
        Start();
        Assert.Equal(before, File.ReadAllText(StoreFile));
        Assert.Null(DataFolderChoice.SeparateFolders(_paths));
    }

    [Fact]
    public async Task PicturesGoIntoTheChosenFolder_AndOlderOnesStayUsable()
    {
        var older = Path.Combine(_paths.CapturesDir, "older.png");
        DataFolderChoice.Choose(_data, _paths);
        var shot = Data("captures", "shot.png");

        Assert.StartsWith(Data("captures") + Path.DirectorySeparatorChar, ViewExportImageSupport.ResolveSavePath(_paths, null));
        Assert.Equal(older, UiPaths.Evidence(_paths, older, _paths.CapturesDir));
        foreach (var bad in new[] { Data("a.png"), Data("scenarios", "a.png") })
        {
            Assert.Equal(GatewayErrorCodes.PermissionDenied, Assert.Throws<GatewayException>(() => UiPaths.Evidence(_paths, bad, _paths.CapturesDir)).Code);
        }

        foreach (var png in new[] { shot, older })
        {
            File.WriteAllBytes(png, [0x89, 0x50, 0x4E, 0x47, 1]);
            var asked = new Asked();
            await new HumanAskTool(asked, _paths).ExecuteAsync(new ToolCall("human_ask", JsonSerializer.SerializeToElement(new
            {
                question = "Pick one", options = new[] { "A", "B" }, safe_option = "A", screenshot_path = png,
            })), CancellationToken.None);
            Assert.Equal(png, asked.Question!.ScreenshotPath);
        }

        File.WriteAllBytes(Data("outside.png"), [1]);
        await Assert.ThrowsAsync<GatewayException>(() => new HumanAskTool(new Asked(), _paths).ExecuteAsync(new ToolCall("human_ask", JsonSerializer.SerializeToElement(new
        {
            question = "Pick one", options = new[] { "A", "B" }, safe_option = "A", screenshot_path = Data("outside.png"),
        })), CancellationToken.None));
    }

    [Fact]
    public async Task ARecording_IsExportedIntoTheScenariosOfTheChosenFolder()
    {
        await using var host = new ScenarioHost();
        DataFolderChoice.Choose(_data, host.Paths);
        await host.CallOkAsync("recorder_start");
        await host.CallOkAsync("ui_click", new { pid = 1, selector = "id=X" });

        var export = await host.CallOkAsync("recorder_export", new { name = "one" });

        Assert.Equal(Data("scenarios", "one"), export.GetProperty("scenario_dir").GetString());
        await host.CallOkAsync("recorder_export", new { name = "one", out_dir = Data("scenarios", "two") });
        foreach (var bad in new[] { Data("runs", "x"), Data("x"), Data("scenarios") })
        {
            Assert.Equal("PERMISSION_DENIED", (await host.CallAsync("recorder_export", new { name = "x", out_dir = bad })).ErrorCode);
        }
    }

    private sealed class Asked : IHumanEscalation
    {
        public HumanQuestion? Question { get; private set; }

        public Task<HumanAnswer> AskAsync(HumanQuestion q, CancellationToken ct = default)
        {
            Question = q;
            return Task.FromResult(new HumanAnswer("A", "test", false, DateTimeOffset.UtcNow, DateTimeOffset.UtcNow));
        }
    }
}
