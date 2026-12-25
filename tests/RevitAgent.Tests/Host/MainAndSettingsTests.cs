using System.IO;
using RevitAgent.Core.Machine;
using RevitAgent.Core.Schedule;
using RevitAgent.Host.Services;
using RevitAgent.Host.ViewModels;

namespace RevitAgent.Tests.Host;

/// <summary>The save bar, the boxes over the pages, and the overnight schedule.</summary>
public class MainAndSettingsTests
{
    [Fact]
    public void Settings_CountsWhatChanged_AndDiscardPutsItBack()
    {
        using var rig = new HostRig();
        rig.Localization.SetLanguage("en-US");
        var vm = rig.NewSettings();
        Assert.False(vm.HasChanges);

        var minutes = vm.TelegramTimeoutText;
        vm.TelegramTimeoutText = "45";
        vm.EnforceSandbox = !vm.EnforceSandbox;
        Assert.Equal(2, vm.ChangeCount);
        vm.TelegramTimeoutText = minutes; // typed back: no longer a change
        Assert.Equal(1, vm.ChangeCount);

        vm.ReloadConfigCommand.Execute(null);
        Assert.False(vm.HasChanges);
        Assert.True(vm.EnforceSandbox);
    }

    [Theory]
    [InlineData("12ab", "30", false)]
    [InlineData("-100123", "30", true)] // a group has a negative ID
    [InlineData("", "30", true)]
    [InlineData("5", "0", false)]
    [InlineData("5", "240", true)]
    [InlineData("5", "241", false)]
    [InlineData("5", "abc", false)]
    public void Settings_WrongNumbers_AreExplained_AndCannotBeSaved(string chat, string minutes, bool valid)
    {
        using var rig = new HostRig();
        var vm = rig.NewSettings();
        vm.TelegramChatIdText = chat;
        vm.TelegramTimeoutText = minutes;

        Assert.Equal(valid, vm.SaveConfigCommand.CanExecute(null));
        Assert.Equal(valid, vm.Problem.Length == 0);
    }

    [Fact]
    public void Settings_LanguageIsSavedAtOnce_AndIsNotPartOfTheSaveBar()
    {
        using var rig = new HostRig();
        var vm = rig.NewSettings();
        vm.TelegramTimeoutText = "45";

        vm.SelectedLanguage = "en-US";

        Assert.Equal("en-US", rig.Config.LoadConfig().Language);
        Assert.Equal(1, vm.ChangeCount); // the other change still waits
        Assert.Contains("1", vm.ChangesText);
        Assert.DoesNotContain("thay đổi", vm.ChangesText);
    }

    [Fact]
    public Task ChangingThePipeName_RestartsAnOpenGateway_UnderTheNewName() => UiThread.RunAsync(async () =>
    {
        using var rig = new HostRig();
        var main = rig.NewMain();
        await rig.Dashboard.ToggleServerCommand.ExecuteAsync(null);
        Assert.True(rig.Ipc.IsRunning);

        var name = "revitagent-test-" + Guid.NewGuid().ToString("N")[..8];
        main.Settings.IpcPipeName = name;
        main.Settings.SaveConfigCommand.Execute(null);
        for (var i = 0; i < 100 && !(rig.Ipc.IsRunning && rig.Ipc.ActivePipeName == name); i++)
        {
            await Task.Delay(50);
        }

        Assert.True(rig.Ipc.IsRunning);
        Assert.Equal(name, rig.Ipc.ActivePipeName);
        await rig.Dashboard.ToggleServerCommand.ExecuteAsync(null);
    });

    [Fact]
    public Task Boxes_OpenAndClose_AndASavedAddinClosesItsForm() => UiThread.RunAsync(() =>
    {
        using var rig = new HostRig();
        var main = rig.NewMain();
        Assert.False(main.HasOverlay);

        main.OpenOverlayCommand.Execute(OverlayKind.Connect);
        Assert.True(main.HasOverlay);
        main.CloseOverlayCommand.Execute(null);
        Assert.False(main.HasOverlay);

        main.EditAddinCommand.Execute(null);
        Assert.Equal(OverlayKind.Addin, main.Overlay);
        main.Addins.SaveCommand.Execute(null); // empty: stays open with the reason
        Assert.True(main.Addins.MessageIsError);
        Assert.Equal(OverlayKind.Addin, main.Overlay);

        main.Addins.EditName = "A";
        main.Addins.EditPath = @"D:\Work\a.dll";
        main.Addins.SaveCommand.Execute(null);
        Assert.False(main.HasOverlay);

        main.EditAddinCommand.Execute(Assert.Single(main.Addins.Items));
        Assert.Equal("A", main.Addins.EditName);
        main.EditAddinCommand.Execute(null); // "Add" after "Edit" starts empty
        Assert.Equal(string.Empty, main.Addins.EditName);
        Assert.False(main.Addins.IsEditing);

        main.Addins.RemoveCommand.Execute(main.Addins.Items[0]);
        Assert.Empty(main.Addins.Items);
        main.UseToastCommand.Execute(Assert.Single(main.Toasts));
        Assert.Single(main.Addins.Items);
        Assert.Empty(main.Toasts); // undo works once
        return Task.CompletedTask;
    });

    [Fact]
    public Task ShowScreen_OpensTheBoxOnlyWithAPicture() => UiThread.RunAsync(async () =>
    {
        using var rig = new HostRig();
        rig.Instances.Add(HostRig.Instance(42));
        await rig.Dashboard.RefreshAsync();
        var main = rig.NewMain();

        rig.CaptureBytes = null;
        await main.ShowScreenCommand.ExecuteAsync(rig.Dashboard.RevitInstances[0]);
        Assert.False(main.HasOverlay);

        rig.CaptureBytes = HostRig.TinyPng();
        await main.ShowScreenCommand.ExecuteAsync(rig.Dashboard.RevitInstances[0]);
        Assert.Equal(OverlayKind.Screenshot, main.Overlay);
        Assert.Equal(42, rig.Dashboard.ScreenshotOf?.Pid);
    });

    [Fact]
    public Task Tick_MovesTheFirstPage_AndGrantsAreLogged() => UiThread.RunAsync(async () =>
    {
        using var rig = new HostRig();
        rig.Instances.Add(HostRig.Instance(42));
        await rig.Dashboard.RefreshAsync();
        var main = rig.NewMain();
        main.Settings.SelectedLanguage = "en-US";
        main.OnTick();

        Assert.Single(main.Now.Branches).Grant!.GrantCommand.Execute(null);
        Assert.Equal("You let the AI act in one of your Revits", main.Log.Recent[0].Text);
    });

    // ---------------------------------------------------------------- scenarios and schedule

    private static string AddScenario(HostRig rig, string name)
    {
        var dir = Path.Combine(rig.Paths.Root, "scenarios", name);
        Directory.CreateDirectory(dir);
        File.WriteAllText(Path.Combine(dir, "scenario.yaml"), $"name: {name}\nrevit_version: 2024\nsteps:\n  - name: one\n    tool: revit_list_installed\n");
        return dir;
    }

    [Fact]
    public void Schedule_NeedsATimeADayAndAScenario_AndIsReadBack()
    {
        using var rig = new HostRig();
        rig.Localization.SetLanguage("en-US");
        var dir = AddScenario(rig, "night-check");
        var vm = rig.NewScenarios();
        var saved = 0;
        vm.ScheduleSaved += () => saved++;
        vm.UseYears(new[] { 2026, 2024 });
        Assert.False(vm.IsScheduleOn);
        Assert.Equal("The overnight schedule is off.", vm.ScheduleSummary);

        vm.ScheduleEnabled = true;
        vm.ScheduleTime = "25:00";
        vm.SaveScheduleCommand.Execute(null);
        Assert.Equal("The start time must look like 22:00.", vm.ScheduleProblem);

        vm.ScheduleTime = "7:05";
        vm.SaveScheduleCommand.Execute(null);
        Assert.StartsWith("Choose at least one scenario", vm.ScheduleProblem);

        Assert.Single(vm.Scenarios).IsScheduled = true;
        vm.DayMon = vm.DayTue = vm.DayWed = vm.DayThu = vm.DayFri = vm.DaySat = vm.DaySun = false;
        vm.SaveScheduleCommand.Execute(null);
        Assert.Equal("Choose at least one day.", vm.ScheduleProblem);
        Assert.Equal(0, saved);

        vm.DaySat = true;
        vm.ScheduleRevitYear = 2024;
        vm.SaveScheduleCommand.Execute(null);
        Assert.Equal((1, string.Empty, true), (saved, vm.ScheduleProblem, vm.IsScheduleOn));
        Assert.Contains("07:05", vm.ScheduleSummary);

        var config = new ScheduleConfigStore(rig.Paths).Load();
        Assert.Equal(("07:05", 2024, true), (config.Time, config.RevitYear, config.Enabled));
        Assert.Equal(new[] { "Sat" }, config.Days);
        Assert.Equal(dir, Assert.Single(config.Scenarios));

        var next = rig.NewScenarios(); // a restart
        Assert.True(Assert.Single(next.Scenarios).IsScheduled);
        Assert.Equal((false, true), (next.DayMon, next.DaySat));
    }

    [Fact]
    public void Schedule_NamesARevitThatIsOnTheOwnersList()
    {
        using var rig = new HostRig();
        var vm = rig.NewScenarios();
        vm.UseYears(new[] { 2026, 2025 });
        Assert.Equal(2026, vm.ScheduleRevitYear);
        vm.ScheduleRevitYear = 2025;
        vm.UseYears(new[] { 2026, 2025 });
        Assert.Equal(2025, vm.ScheduleRevitYear);
    }

    [Fact]
    public async Task Run_ShowsWhatTheMachineCheckFound_AndGoesOnOnlyWhenTheOwnerSaysSo()
    {
        using var rig = new HostRig();
        AddScenario(rig, "one-step");
        var machine = (MachineReadiness)rig.Provider.GetService(typeof(MachineReadiness))!;
        machine.IsLockedProbe = () => true;
        machine.RdpProbe = () => (false, 1, 0);
        machine.PowerCfgRunner = () => "AC Sleep: 0\nAC Hibernate: 0";
        var vm = rig.NewScenarios();
        var started = 0;
        vm.RunStarted += () => started++;
        rig.Localization.SetLanguage("en-US");
        var progress = new List<string>();
        vm.PropertyChanged += (_, e) =>
        {
            if (e.PropertyName == nameof(vm.ProgressText))
            {
                progress.Add(vm.ProgressText);
            }
        };
        Assert.False(vm.RunBatchCommand.CanExecute(null));

        var scenario = Assert.Single(vm.Scenarios);
        scenario.IsSelected = true;
        Assert.Contains("1", vm.RunButtonText);
        await vm.RunBatchCommand.ExecuteAsync(null);
        Assert.True(vm.HasReadinessProblems);
        Assert.Equal(0, started);
        Assert.False(vm.IsRunning);

        await vm.RunAnywayCommand.ExecuteAsync(null);
        Assert.Equal(1, started);
        Assert.Equal(1, rig.Revit.Count("revit_launch")); // the scripted Revit, not the one of this machine
        Assert.False(vm.HasReadinessProblems);
        Assert.False(vm.IsRunning);
        Assert.Equal("Starting", progress[0]);
        Assert.Contains(progress, p => p.StartsWith("Scenario 1 of 1, 00:0", StringComparison.Ordinal));
        Assert.DoesNotContain(progress.Skip(1), p => p.Contains("Starting")); // the word of the runner is not for people
        Assert.False(vm.HasSeveral);
        Assert.True(Assert.Single(vm.Scenarios).IsSelected); // still ticked for another run
    }
}
