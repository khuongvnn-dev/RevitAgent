using RevitAgent.Core.Policy;
using RevitAgent.Host.Models;
using RevitAgent.Host.Services;
using RevitAgent.Host.ViewModels;

namespace RevitAgent.Tests.Policy;

public sealed class ActionGrantViewModelTests
{
    private static RevitInstanceItem Item(int pid, bool launched) => new() { Pid = pid, YearText = "2024", Title = "P", LaunchedByGateway = launched };

    [Fact]
    public void Rows_ListOnlyForeignRevit_GrantAndRevokeWork_AndGoneRevitLosesItsGrant()
    {
        var store = new ActionGrantStore(TimeProvider.System, pid => pid == 10 ? new DateTime(2026, 11, 25, 8, 0, 0) : null); // pid 10 = a fake running Revit
        var vm = new ActionGrantViewModel(store, new LocalizationService());
        var changes = new List<(int Pid, bool Granted)>();
        vm.Changed += (row, granted) => changes.Add((row.Pid, granted));
        vm.Update(new[] { Item(10, false), Item(11, true) });
        var row = Assert.Single(vm.Rows);
        Assert.Equal(10, row.Pid);

        row.SelectedDuration = row.Options[2];
        vm.Update(new[] { Item(10, false), Item(11, true), Item(12, false) });
        Assert.Same(row, vm.Rows[0]); // another Revit opened: the choice of the owner stays
        Assert.Equal(row.Options[2], vm.Rows[0].SelectedDuration);

        row.GrantCommand.Execute(null);
        Assert.True(row.IsGranted);
        Assert.NotNull(store.FindActive(10));
        Assert.NotEmpty(row.Countdown);

        row.RevokeCommand.Execute(null);
        Assert.Null(store.FindActive(10));
        Assert.Equal(new[] { (10, true), (10, false) }, changes);

        store.Grant(GrantScope.Pid, 10, null);
        vm.Update(Array.Empty<RevitInstanceItem>());
        Assert.Null(store.FindActive(10));
    }
}
