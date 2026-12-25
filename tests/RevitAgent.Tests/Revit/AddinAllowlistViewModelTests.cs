using System.IO;
using Microsoft.Extensions.DependencyInjection;
using RevitAgent.Core.Revit;
using RevitAgent.Host.Services;
using RevitAgent.Host.ViewModels;

namespace RevitAgent.Tests.Revit;

/// <summary>Settings, "Add-in được phép": view model (the only writer of the allowlist).</summary>
public class AddinAllowlistViewModelTests
{
    private static AddinAllowlistViewModel Create(out AddinAllowlistStore store, out string home)
    {
        var sp = TestGateway.BuildProvider(out var paths);
        home = paths.Root;
        store = sp.GetRequiredService<AddinAllowlistStore>();
        return new AddinAllowlistViewModel(store, new LocalizationService());
    }

    [Fact]
    public void AddEditToggleRemove_PersistToTheFile()
    {
        var vm = Create(out var store, out _);
        var saves = 0;
        vm.Saved += () => saves++;
        vm.EditName = "MyAddin.App";
        vm.EditPath = @"D:\Work\MyProject\*\Outcome\MyAddin.dll"; // saved as typed
        vm.EditNote = "dev build";
        vm.SaveCommand.Execute(null);
        Assert.Equal(1, saves);

        Assert.False(vm.MessageIsError, vm.Message);
        var item = Assert.Single(vm.Items);
        var saved = Assert.Single(store.Load().Entries);
        Assert.Equal(@"D:\Work\MyProject\*\Outcome\MyAddin.dll", saved.PathPattern);
        Assert.Equal("dev build", saved.Note);
        Assert.True(saved.Enabled);
        Assert.Equal(string.Empty, vm.EditName); // form cleared

        item.IsEnabled = false;
        Assert.False(Assert.Single(store.Load().Entries).Enabled);

        vm.EditCommand.Execute(item);
        Assert.True(vm.IsEditing);
        Assert.Equal("MyAddin.App", vm.EditName);
        Assert.Equal(saved.PathPattern, vm.EditPath);
        vm.EditName = "Renamed.App";
        vm.SaveCommand.Execute(null);
        var updated = Assert.Single(store.Load().Entries);
        Assert.Equal("Renamed.App", updated.Name);
        Assert.Equal(saved.Id, updated.Id);
        Assert.False(updated.Enabled);

        vm.RemoveCommand.Execute(Assert.Single(vm.Items));
        Assert.Empty(store.Load().Entries);
        Assert.Empty(vm.Items);
    }

    [Fact]
    public void Save_AnAddinThatIsAlreadyListed_AddsNothingAndSaysSo()
    {
        var vm = Create(out var store, out _);
        vm.EditName = "MyAddin.App";
        vm.EditPath = @"D:\Work\*\MyAddin.dll";
        vm.SaveCommand.Execute(null);

        var saves = 0;
        vm.Saved += () => saves++;
        vm.EditName = " myaddin.app ";
        vm.EditPath = @"d:\work\*\myaddin.DLL";
        vm.SaveCommand.Execute(null);

        Assert.Single(store.Load().Entries);
        Assert.Equal(0, saves);
        Assert.True(vm.MessageIsError);
        Assert.Equal(new LocalizationService().GetString("Str_AddinErrDuplicate"), vm.Message);
        Assert.NotEqual("Str_AddinErrDuplicate", vm.Message);

        // Editing the listed entry itself is not a duplicate.
        vm.EditCommand.Execute(Assert.Single(vm.Items));
        vm.EditNote = "changed";
        vm.SaveCommand.Execute(null);
        Assert.Equal("changed", Assert.Single(store.Load().Entries).Note);
    }

    [Fact]
    public void Save_RejectsEmptyNameAndDangerousPattern_AndWritesNothing()
    {
        var vm = Create(out var store, out _);
        vm.EditPath = @"D:\Gits\X\a.dll";
        vm.SaveCommand.Execute(null);
        Assert.True(vm.MessageIsError);

        vm.EditName = "A";
        vm.EditPath = "**";
        vm.SaveCommand.Execute(null);
        Assert.True(vm.MessageIsError);
        Assert.False(File.Exists(store.FilePath));
    }

    [Fact]
    public void Remove_CanBeUndone_AndTheEntryComesBackAsItWas()
    {
        var sp = TestGateway.BuildProvider(out _);
        var store = sp.GetRequiredService<AddinAllowlistStore>();
        using var notifications = new NotificationService();
        var vm = new AddinAllowlistViewModel(store, new LocalizationService(), notifications);
        store.Add(new AddinAllowlistEntry { Name = "A", PathPattern = @"D:\Gits\X\a.dll", Note = "mine", Enabled = false });
        vm.Reload();
        var before = Assert.Single(store.Load().Entries);

        vm.RemoveCommand.Execute(Assert.Single(vm.Items));
        Assert.Empty(store.Load().Entries);
        var toast = Assert.Single(notifications.ActiveToasts);
        Assert.True(toast.HasAction);

        toast.ActionCommand!.Execute(null);
        Assert.Equal(before, Assert.Single(store.Load().Entries));
        Assert.Single(vm.Items);
    }

    [Fact]
    public void Browse_FillsThePath_AndTheNameWhenItIsEmpty()
    {
        var vm = Create(out _, out _);
        vm.BrowseFile = () => @"C:\Tools\B.dll";
        vm.BrowseCommand.Execute(null);
        Assert.Equal(@"C:\Tools\B.dll", vm.EditPath);
        Assert.Equal("B", vm.EditName);

        vm.EditName = "Typed";
        vm.BrowseCommand.Execute(null);
        Assert.Equal("Typed", vm.EditName);
    }

    [Fact]
    public void CorruptFile_IsReported_AndNotOverwritten()
    {
        var vm = Create(out var store, out _);
        File.WriteAllText(store.FilePath, "{ nope");
        vm.Reload();
        Assert.NotNull(vm.FileError);
        vm.EditName = "A";
        vm.EditPath = @"D:\Gits\X\a.dll";
        vm.SaveCommand.Execute(null);
        Assert.True(vm.MessageIsError);
        Assert.Equal("{ nope", File.ReadAllText(store.FilePath));
    }
}
