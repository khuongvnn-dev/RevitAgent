using RevitAgent.Host.ViewModels;

namespace RevitAgent.Tests.Host;

public class RunsPageRefreshTests
{
    [Fact]
    public Task ARunThatOnlyWasCreated_AppearsAtTheNextTick_AndAnIdleTickReadsNothing() => UiThread.RunAsync(async () =>
    {
        using var rig = new HostRig();
        var store = (RevitAgent.Core.RunStore.RunStore)rig.Provider.GetService(typeof(RevitAgent.Core.RunStore.RunStore))!;
        var vm = new RunHistoryViewModel(store, rig.Log, rig.Localization);

        store.CreateRun("first", trigger: "agent");
        await vm.RefreshIfChangedAsync();
        Assert.Equal("first", Assert.Single(vm.Runs).Scenario);

        var reloads = 0;
        vm.Runs.CollectionChanged += (_, _) => reloads++;
        await vm.RefreshIfChangedAsync();
        Assert.Equal(0, reloads);

        store.CreateRun("second", trigger: "agent");
        await vm.RefreshIfChangedAsync();
        Assert.Equal(2, vm.Runs.Count);
    });
}
