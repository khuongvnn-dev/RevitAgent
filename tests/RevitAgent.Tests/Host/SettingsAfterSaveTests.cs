namespace RevitAgent.Tests.Host;

public class SettingsAfterSaveTests
{
    [Fact]
    public void AfterSave_EveryFieldShowsWhatWasStored()
    {
        using var rig = new HostRig();
        var vm = rig.NewSettings();
        vm.AllowedInputProcesses = "notepad,  zz-a.EXE , zz-a,, ZZ-A.exe";
        vm.TelegramChatIdText = " 00123 ";
        vm.TelegramTimeoutText = " 045 ";
        vm.IpcPipeName = "  a-pipe  ";
        vm.RunStoreRoot = string.Empty;

        vm.SaveConfigCommand.Execute(null);

        Assert.Equal("notepad, zz-a", vm.AllowedInputProcesses);
        Assert.Equal("123", vm.TelegramChatIdText);
        Assert.Equal("45", vm.TelegramTimeoutText);
        Assert.Equal("a-pipe", vm.IpcPipeName);
        Assert.Equal(rig.Paths.RunsDir, vm.RunStoreRoot);
        Assert.False(vm.HasChanges);
    }
}
