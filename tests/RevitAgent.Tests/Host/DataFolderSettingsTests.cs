using System.IO;
using RevitAgent.Core;
using RevitAgent.Core.RunStore;
using RevitAgent.Core.Scenario;
using RevitAgent.Host.ViewModels;

namespace RevitAgent.Tests.Host;

public class DataFolderSettingsTests
{
    [Fact]
    public void TwoSeparateFolders_AreKept_WhenAnotherSettingIsSaved()
    {
        using var rig = new HostRig();
        var runs = TestGateway.NewTempDir("old_runs_");
        var library = TestGateway.NewTempDir("old_library_");
        RunStoreOptions.Save(rig.Paths, new RunStoreOptions { Root = runs });
        ScenarioLibraryOptions.Save(rig.Paths, library);
        var vm = rig.NewSettings();

        Assert.Equal(string.Empty, vm.DataFolder);
        Assert.Contains(runs, vm.DataFolderMore);
        Assert.Contains(library, vm.DataFolderMore);
        Assert.Equal(runs, vm.FolderToOpen);
        Assert.False(vm.HasChanges);

        vm.FamilyPlaces = library;
        vm.SaveConfigCommand.Execute(null);

        Assert.Equal(runs, rig.Paths.RunsDir);
        Assert.Equal(library, ScenarioLibraryOptions.GetEffectiveLibraryDir(rig.Paths));
        Assert.Null(RunStoreOptions.Load(rig.Paths).Folder);
        Assert.Equal(string.Empty, vm.DataFolder);
    }

    [Fact]
    public Task AFolderPickedAndSaved_IsShownAtOnce_AndARefusedOneSavesNothing() => UiThread.RunAsync(async () =>
    {
        using var rig = new HostRig();
        var library = TestGateway.NewTempDir("old_library_");
        Directory.CreateDirectory(Path.Combine(library, "one"));
        File.WriteAllText(Path.Combine(library, "one", "scenario.yaml"), "name: one\nrevit_version: 2024\nsteps:\n  - name: s\n    tool: revit_list_instances\n");
        ScenarioLibraryOptions.Save(rig.Paths, library);
        var store = (Core.RunStore.RunStore)rig.Provider.GetService(typeof(Core.RunStore.RunStore))!;
        store.FinishRun(store.CreateRun("before").FolderPath, new RunFinishInfo { EndedAt = DateTimeOffset.Now, Verdict = "PASS" });
        var history = new RunHistoryViewModel(store, rig.Log, rig.Localization);
        var scenarios = rig.NewScenarios();
        var vm = rig.NewSettings();
        var data = TestGateway.NewTempDir("data_");
        var places = vm.FamilyPlaces;

        vm.DataFolder = rig.Paths.ConfigDir;
        vm.FamilyPlaces = data;
        vm.SaveConfigCommand.Execute(null);
        Assert.Null(RunStoreOptions.Load(rig.Paths).Folder);
        vm.ReloadConfigCommand.Execute(null);
        Assert.Equal(places, vm.FamilyPlaces);

        vm.DataFolder = data;
        Assert.Equal(1, vm.ChangeCount);
        vm.SaveConfigCommand.Execute(null);

        Assert.Equal(data, vm.DataFolder);
        Assert.False(vm.HasChanges);
        Assert.Equal(rig.Localization.GetString("Str_DataFolderMore"), vm.DataFolderMore);
        Assert.Equal(Path.Combine(data, "runs"), rig.Paths.RunsDir);
        await history.RefreshIfChangedAsync();
        Assert.Empty(history.Runs);
        scenarios.RefreshLibrary();
        Assert.Equal(Path.Combine(data, "scenarios"), scenarios.LibraryDir);
        Assert.Single(scenarios.Scenarios);

        vm.DataFolder = string.Empty;
        vm.SaveConfigCommand.Execute(null);
        Assert.Equal(rig.Paths.Root, vm.DataFolder);
        Assert.Equal(rig.Paths.Root, rig.Paths.DataDir);
    });

    [Fact]
    public void ScenariosThatWereNotCopied_AreNamed()
    {
        using var rig = new HostRig();
        var library = TestGateway.NewTempDir("old_library_");
        var data = TestGateway.NewTempDir("data_");
        foreach (var (root, text) in new[] { (library, "old"), (Path.Combine(data, "scenarios"), "new") })
        {
            File.WriteAllText(Path.Combine(Directory.CreateDirectory(Path.Combine(root, "door-check")).FullName, "scenario.yaml"), text);
        }

        ScenarioLibraryOptions.Save(rig.Paths, library);
        var vm = rig.NewSettings();
        vm.DataFolder = data;

        vm.SaveConfigCommand.Execute(null);

        Assert.Single(rig.Notifications.History, n => n.Message.Contains("door-check"));
    }

    [Fact]
    public void WhenSomethingFailsAfterTheFolderChanged_ThePageShowsTheFolderInUse()
    {
        using var rig = new HostRig();
        RunStoreOptions.Save(rig.Paths, new RunStoreOptions { Root = TestGateway.NewTempDir("old_runs_") });
        var vm = rig.NewSettings();
        var data = TestGateway.NewTempDir("data_");
        vm.DataFolder = data + Path.DirectorySeparatorChar;

        using (new FileStream(rig.Config.ConfigFilePath, FileMode.Open, FileAccess.Read, FileShare.None))
        {
            vm.SaveConfigCommand.Execute(null);
        }

        Assert.False(vm.IsConfigStatusSuccess);
        Assert.Equal(data, rig.Paths.DataDir);
        Assert.Equal(data, vm.DataFolder);
        Assert.Equal(rig.Localization.GetString("Str_DataFolderMore"), vm.DataFolderMore);
        Assert.False(vm.HasChanges);
    }
}
