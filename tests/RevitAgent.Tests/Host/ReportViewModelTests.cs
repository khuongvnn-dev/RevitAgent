using System.IO;
using System.IO.Compression;
using RevitAgent.Core.Audit;
using RevitAgent.Core.Policy;
using RevitAgent.Core.RunStore;
using RevitAgent.Host.Services;
using RevitAgent.Host.ViewModels;

namespace RevitAgent.Tests.Host;

/// <summary>The box "Report a problem".</summary>
public class ReportViewModelTests
{
    private static string NewFile(HostRig rig, string name, int bytes = 5)
    {
        var file = Path.Combine(rig.Paths.Root, name);
        File.WriteAllBytes(file, new byte[bytes]);
        return file;
    }

    private static string[] Names(string zip)
    {
        using var open = ZipFile.OpenRead(zip);
        return open.Entries.Select(e => e.FullName).ToArray();
    }

    private static void FailedRun(HostRig rig)
    {
        var store = new RevitAgent.Core.RunStore.RunStore(rig.Paths, new GatewayPolicy());
        var run = store.CreateRun("walls", "manual", "scenario_run");
        store.FinishRun(run.FolderPath, new RunFinishInfo { EndedAt = run.StartedAt.AddSeconds(5), Verdict = "FAIL" });
    }

    [Fact]
    public async Task EverythingIsTicked_AndEachPartShowsItsSize()
    {
        using var rig = new HostRig();
        LogFiles.Write(rig.Paths, "gateway", "x");
        FailedRun(rig);
        var report = rig.NewReport();

        await report.OpenAsync();

        Assert.True(report.WithLogs);
        Assert.True(report.WithRun);
        Assert.True(report.HasFailedRun);
        Assert.All([report.FactsSize, report.LogsSize, report.RunSize], size => Assert.EndsWith(" KB", size));
        Assert.Matches(@"\d\d:\d\d, walls\.", report.RunText); // which run it is
        Assert.False(report.IsMade);
    }

    [Fact]
    public async Task WithoutAFailedRun_ThatLineHasNoSize()
    {
        using var rig = new HostRig();
        var report = rig.NewReport();
        await report.OpenAsync();

        Assert.False(report.HasFailedRun);
        Assert.Empty(report.RunSize);
    }

    [Fact]
    public async Task Create_TakesTheTextTheFilesAndWhatIsTicked_ThenOffersToCopyIt()
    {
        using var rig = new HostRig();
        LogFiles.Write(rig.Paths, "gateway", "x");
        FailedRun(rig);
        var picture = NewFile(rig, "shot.png");
        var report = rig.NewReport(() => [picture, picture]);
        await report.OpenAsync();
        report.Text = "It hangs.";
        report.PickMoreCommand.Execute(null);
        report.WithLogs = false;

        await report.CreateCommand.ExecuteAsync(null);

        Assert.Empty(report.Problem);
        Assert.True(report.IsMade);
        var zip = Path.Combine(rig.Paths.ReportsDir, report.MadeName);
        var names = Names(zip);
        Assert.Contains("files/shot.png", names);
        Assert.DoesNotContain(names, n => n.StartsWith("logs/", StringComparison.Ordinal));
        Assert.Contains(names, n => n.StartsWith("run/", StringComparison.Ordinal));
        Assert.Contains("KB", report.MadeText);
        Assert.Equal(rig.Localization.GetString("Str_ReportHasNames"), report.MadeNote); // the run is in it

        Assert.False(report.IsCopied);
        report.CopyCommand.Execute(null);
        report.OpenFolderCommand.Execute(null);
        Assert.True(report.IsCopied);
        Assert.Equal(zip, Assert.Single(rig.CopiedFiles));
        Assert.Equal(zip, Assert.Single(rig.ShownFiles));
    }

    /// <summary>An AI goes on working while the box is open. What goes into the ZIP is what the box showed, and what it says of it is true.</summary>
    [Fact]
    public async Task WhatChangesMeanwhile_ChangesNothing()
    {
        using var rig = new HostRig();
        LogFiles.Write(rig.Paths, "gateway", "x");
        var report = rig.NewReport();
        await report.OpenAsync();
        Assert.False(report.HasFailedRun);
        report.WithLogs = false; // for the public page

        FailedRun(rig);
        await report.CreateCommand.ExecuteAsync(null);
        Assert.DoesNotContain(Names(Path.Combine(rig.Paths.ReportsDir, report.MadeName)), n => n.StartsWith("run/", StringComparison.Ordinal));
        Assert.Empty(report.MadeNote);

        await report.StartOverCommand.ExecuteAsync(null);
        var making = report.CreateCommand.ExecuteAsync(null);
        report.WithLogs = report.WithRun = false; // too late
        await making;
        Assert.Contains(Names(Path.Combine(rig.Paths.ReportsDir, report.MadeName)), n => n.StartsWith("logs/", StringComparison.Ordinal));
        Assert.NotEmpty(report.MadeNote);
    }

    [Fact]
    public async Task Files_AreListedOnce_AndCanBeTakenOutAgain_FoldersAreNotTaken()
    {
        using var rig = new HostRig();
        var one = NewFile(rig, "one.png", 2_500_000);
        var two = NewFile(rig, "two.txt");
        var report = rig.NewReport();
        await report.OpenAsync();

        report.Add([one, two, one.ToUpperInvariant(), rig.Paths.Root, Path.Combine(rig.Paths.Root, "gone.txt")]);

        Assert.Equal(["one.png", "two.txt"], report.Files.Select(f => f.Name));
        Assert.EndsWith(" MB", report.Files[0].SizeText);
        report.RemoveCommand.Execute(report.Files[0]);
        Assert.Equal("two.txt", Assert.Single(report.Files).Name);
    }

    [Fact]
    public async Task AFileThatIsGoneByThen_IsNamedOnTheResult()
    {
        using var rig = new HostRig();
        var gone = NewFile(rig, "gone.png");
        var report = rig.NewReport();
        await report.OpenAsync();
        report.Add([gone]);
        File.Delete(gone);

        await report.CreateCommand.ExecuteAsync(null);

        Assert.True(report.IsMade);
        Assert.Contains("gone.png (không còn", report.MadeNote);
        rig.Localization.SetLanguage(LocalizationService.CultureEnglish);
        Assert.Contains("gone.png (no longer there)", report.MadeNote);
    }

    [Fact]
    public async Task AZipThatCannotBeMade_SaysWhy_AndKeepsWhatWasWritten()
    {
        using var rig = new HostRig();
        var report = rig.NewReport();
        await report.OpenAsync();
        report.Text = "It hangs.";
        Directory.Delete(rig.Paths.ReportsDir, recursive: true);
        File.WriteAllText(rig.Paths.Root + @"\reports", "a file in the way");

        await report.CreateCommand.ExecuteAsync(null);

        Assert.False(report.IsMade);
        Assert.NotEmpty(report.Problem);
        Assert.Equal("It hangs.", report.Text);
    }

    [Fact]
    public async Task AFaultNobodyThoughtOf_IsSaidToo()
    {
        using var rig = new HostRig();
        var report = rig.NewReport();
        report.Files.Add(new ReportFile(string.Empty, "0 KB")); // no path at all

        await report.CreateCommand.ExecuteAsync(null);

        Assert.False(report.IsMade);
        Assert.NotEmpty(report.Problem);
    }

    /// <summary>Another program can hold the clipboard for a moment.</summary>
    [Fact]
    public async Task ABusyClipboard_IsSaid_NotThrown()
    {
        using var rig = new HostRig();
        var report = new ReportViewModel(new RevitAgent.Core.Report.ProblemReport(rig.Paths), rig.Localization, () => [], _ => throw new System.Runtime.InteropServices.COMException("CLIPBRD_E_CANT_OPEN"), _ => { });
        await report.CreateCommand.ExecuteAsync(null);

        report.CopyCommand.Execute(null);

        Assert.False(report.IsCopied);
        Assert.Contains("CLIPBRD_E_CANT_OPEN", report.Problem);
    }

    [Fact]
    public async Task OpenedAgain_EverythingIsStillThere_UntilAnotherReportIsBegun()
    {
        using var rig = new HostRig();
        var report = rig.NewReport();
        await report.OpenAsync();
        report.Text = "It hangs.";
        report.WithLogs = false;
        report.Add([NewFile(rig, "a.txt")]);

        await report.OpenAsync();
        Assert.Equal("It hangs.", report.Text);
        Assert.False(report.WithLogs);
        Assert.Single(report.Files);

        await report.CreateCommand.ExecuteAsync(null);
        await report.OpenAsync(); // back from the About box
        var first = report.MadeName;
        Assert.NotEmpty(first);

        await report.ChangeCommand.ExecuteAsync(null);
        Assert.False(report.IsMade);
        Assert.Equal("It hangs.", report.Text);
        Assert.False(report.WithLogs);
        Assert.Single(report.Files);

        report.WithRun = false;
        await report.CreateCommand.ExecuteAsync(null);
        Assert.NotEqual(first, report.MadeName);
        Assert.Empty(report.MadeNote); // fit for the public page

        await report.StartOverCommand.ExecuteAsync(null);
        Assert.False(report.IsMade);
        Assert.Empty(report.Text);
        Assert.True(report.WithLogs);
        Assert.Empty(report.Files);
        Assert.Equal(2, Directory.GetFiles(rig.Paths.ReportsDir, "*.zip").Length);
    }

    [Fact]
    public async Task TheTexts_FollowTheLanguage()
    {
        using var rig = new HostRig();
        var report = rig.NewReport();
        await report.CreateCommand.ExecuteAsync(null);
        var vietnamese = report.MadeText;
        var changed = new List<string?>();
        report.PropertyChanged += (_, e) => changed.Add(e.PropertyName);

        rig.Localization.SetLanguage(LocalizationService.CultureEnglish);

        Assert.Contains(nameof(report.MadeText), changed);
        Assert.NotEqual(vietnamese, report.MadeText);
    }

    [Fact]
    public async Task TheButtonInTheBar_OpensTheBox_AndMeasures()
    {
        using var rig = new HostRig();
        var main = rig.NewMain();

        main.OpenOverlayCommand.Execute(OverlayKind.Report);

        Assert.Equal(OverlayKind.Report, main.Overlay);
        for (var i = 0; i < 100 && main.Report.FactsSize.Length == 0; i++)
        {
            await Task.Delay(50);
        }

        Assert.EndsWith(" KB", main.Report.FactsSize);
        main.OpenOverlayCommand.Execute(OverlayKind.About); // the link under the finished ZIP
        Assert.Equal(OverlayKind.About, main.Overlay);
    }
}
