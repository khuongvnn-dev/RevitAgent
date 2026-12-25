using System.IO;
using Microsoft.Extensions.DependencyInjection;
using RevitAgent.Core.Audit;
using RevitAgent.Core.Tools;
using RevitAgent.Host.Services;
using RevitAgent.Host.ViewModels;

namespace RevitAgent.Tests.Host;

/// <summary>The log: sentences instead of codes, only what matters by default, and a history right after a restart.</summary>
public class ActivityLogViewModelTests
{
    private static AuditEntry Entry(string tool, string permission = "Read", bool ok = true, string args = "{}", string session = "agent-1", DateTimeOffset? at = null) =>
        new(at ?? DateTimeOffset.Now, Guid.NewGuid().ToString("N")[..12], session, tool, permission, args, ok, ok ? null : "DEPENDENCY_FAILED", 1200);

    private static LocalizationService English()
    {
        var english = new LocalizationService();
        english.SetLanguage("en-US");
        return english;
    }

    [Fact]
    public async Task EveryToolOfTheGateway_HasAPhraseInBothLanguages()
    {
        await using var provider = TestGateway.BuildProvider(out _);
        var tools = provider.GetRequiredService<ToolRegistry>().Tools.Select(t => t.Name).ToArray();
        Assert.NotEmpty(tools);
        foreach (var language in new[] { "vi-VN", "en-US" })
        {
            var localization = new LocalizationService();
            localization.SetLanguage(language);
            var without = tools.Where(t => localization.GetString("Str_Act_" + t) == "Str_Act_" + t).ToArray();
            Assert.True(without.Length == 0, $"{language}: no phrase (Str_Act_<tool>) for {string.Join(", ", without)}");
        }
    }

    [Theory]
    [InlineData("revit_launch", "{\"year\":2024}", "agent-1", true, "AI opened Revit 2024")]
    [InlineData("revit_launch", "{\"year\":2024}", "agent-1", false, "AI could not open Revit 2024")]
    [InlineData("bridge_install", "{\"years\":[2022,2024]}", "dashboard", true, "You installed the Bridge for Revit 2022, 2024")]
    [InlineData("bridge_install", "{\"years\":[2024]}", "update", true, "RevitAgent installed the Bridge for Revit 2024")] // by itself, after an update
    [InlineData("doc_open", "{\"path\":\"D:\\\\Work\\\\Tower.rvt\"}", "agent-1", true, "AI opened Tower.rvt")]
    [InlineData("doc_save", "{\"path\":\"D:\\\\cut", "agent-1", true, "AI saved")] // clipped arguments no longer parse
    [InlineData("ui_click", "{}", "agent-1/scenario-7", true, "A scenario clicked")]
    [InlineData("tool_of_tomorrow", "{}", "agent-1", false, "AI could not use tool_of_tomorrow")]
    public void ACall_ReadsAsASentence(string tool, string args, string session, bool ok, string expected) =>
        Assert.Equal(expected, new ActivityText(English()).Sentence(Entry(tool, "Admin", ok, args, session)));

    [Fact]
    public void Level_ReadingIsRoutine_WorkIsNotable_FailedWorkIsAProblem()
    {
        Assert.Equal(ActivityLevel.Routine, ActivityText.LevelOf(Entry("doc_info")));
        Assert.Equal(ActivityLevel.Routine, ActivityText.LevelOf(Entry("doc_info", ok: false)));
        Assert.Equal(ActivityLevel.Routine, ActivityText.LevelOf(Entry("ui_click", "Interact")));
        Assert.Equal(ActivityLevel.Problem, ActivityText.LevelOf(Entry("ui_click", "Interact", ok: false)));
        Assert.Equal(ActivityLevel.Notable, ActivityText.LevelOf(Entry("doc_save", "Write")));
        Assert.Equal(ActivityLevel.Problem, ActivityText.LevelOf(Entry("doc_save", "Write", ok: false)));
    }

    [Fact]
    public Task Log_ShowsWhatMatters_CountsRepeats_AndSearches() => UiThread.RunAsync(() =>
    {
        using var rig = new HostRig();
        rig.Localization.SetLanguage("en-US");
        var log = rig.NewLog();
        Assert.False(log.HasLines);

        rig.Audit.Record(Entry("doc_info"));
        Assert.False(log.HasLines); // only reading so far
        rig.Audit.Record(Entry("doc_save", "Write"));
        rig.Audit.Record(Entry("doc_save", "Write"));
        rig.Audit.Record(Entry("doc_close", "Write", ok: false));
        rig.Audit.Record(Entry("revit_list_installed", session: "dashboard")); // the dashboard reads this by itself

        string[] Shown() => log.LinesView.Cast<ActivityLine>().Select(l => l.DisplayText).ToArray();
        Assert.Equal(new[] { "AI could not close", "AI saved (2 times)" }, Shown());
        Assert.True(log.Lines[0].IsProblem);
        Assert.Contains("DEPENDENCY_FAILED", log.Lines[0].Detail);
        Assert.Equal(Shown(), log.Recent.Select(l => l.DisplayText));

        log.ShowEverything = true;
        Assert.Equal(3, Shown().Length);
        log.SearchText = "file information";
        Assert.Equal("AI read the file information", Assert.Single(Shown()));
        log.SearchText = "doc_close"; // the technical name works as well
        Assert.Equal("AI could not close", Assert.Single(Shown()));
        log.SearchText = "nothing like this";
        Assert.False(log.HasLines);

        log.SearchText = string.Empty;
        rig.Localization.SetLanguage("vi-VN");
        Assert.Contains("AI không đóng tệp được", Shown());
        return Task.CompletedTask;
    });

    [Fact]
    public Task Events_HaveSentences_AndAreNotListedTwice() => UiThread.RunAsync(() =>
    {
        using var rig = new HostRig();
        rig.Localization.SetLanguage("en-US");
        var log = rig.NewLog();

        rig.Log.AddLog("MCP", "Client Connected", "session x");
        rig.Log.AddLog("ERROR", "Save Config Failed", "The disk is full");
        rig.Log.AddLog("safe_dismiss", "safe_dismiss", "pid 1"); // the audit log brings the same thing
        rig.Audit.Record(Entry("safe_dismiss", "Interact"));
        rig.Audit.Record(Entry("owner_approval", "Admin", ok: false));
        rig.Log.AddLog("dialog_click", "dialog_click", "pid 1"); // the call of the AI brings the same thing
        rig.Audit.Record(Entry("revit_handle_dialog", "Interact"));

        Assert.Equal(
            new[] { "AI answered a dialog", "The request of the AI was refused", "RevitAgent answered a Revit dialog", "RevitAgent had a problem: The disk is full", "An AI connected" },
            log.Recent.Select(l => l.DisplayText));
        Assert.Equal(new[] { false, false, false, true, false }, log.Recent.Select(l => l.IsProblem));
        return Task.CompletedTask;
    });

    [Fact]
    public Task RevitClosedByHand_IsALineOfItsOwn_NotAProblem() => UiThread.RunAsync(() =>
    {
        using var rig = new HostRig();
        rig.Localization.SetLanguage("en-US");
        var log = rig.NewLog();

        rig.Log.AddLog("revit_watchdog", "revit_watchdog", "Revit 2024 (pid 1) crashed with exit code 1.");
        rig.Log.AddLog("revit_closed", "revit_closed", "Revit 2024 (pid 2) was closed, not by the gateway.");

        Assert.Equal(new[] { "Revit was closed", "Revit stopped or does not respond" }, log.Recent.Select(l => l.DisplayText));
        Assert.Equal(new[] { false, true }, log.Recent.Select(l => l.IsProblem));
        rig.Localization.SetLanguage("vi-VN");
        Assert.Equal("Revit đã được đóng", log.Recent[0].DisplayText);
        return Task.CompletedTask;
    });

    [Fact]
    public Task Recent_KeepsTheFiveNewest() => UiThread.RunAsync(() =>
    {
        using var rig = new HostRig();
        var log = rig.NewLog();
        foreach (var year in Enumerable.Range(2020, 7))
        {
            rig.Audit.Record(Entry("revit_launch", "Admin", args: "{\"year\":" + year + "}"));
        }

        Assert.Equal(ActivityLogViewModel.RecentLines, log.Recent.Count);
        Assert.EndsWith("2026", log.Recent[0].Text);
        return Task.CompletedTask;
    });

    [Fact]
    public Task History_IsReadFromDisk_BelowWhatHappenedSinceTheStart() => UiThread.RunAsync(async () =>
    {
        using var rig = new HostRig();
        rig.Localization.SetLanguage("en-US");
        rig.Audit.Record(Entry("revit_launch", "Admin", args: "{\"year\":2024}", at: DateTimeOffset.Now.AddHours(-2)));
        rig.Audit.Record(Entry("doc_save", "Write", at: DateTimeOffset.Now.AddHours(-1)));

        var log = rig.NewLog(); // a restart: nothing in memory
        rig.Log.AddLog("SYSTEM", "Dashboard Started", "ready");
        await log.LoadHistoryAsync();

        Assert.Equal(new[] { "RevitAgent started", "AI saved", "AI opened Revit 2024" }, log.Recent.Select(l => l.DisplayText));
        await log.LoadHistoryAsync();
        Assert.Equal(3, log.Lines.Count);
    });

    [Fact]
    public async Task LoadRecent_ReadsTheNewestEntriesOfSeveralDays_AndSkipsAHalfWrittenLine()
    {
        await using var provider = TestGateway.BuildProvider(out var paths);
        var audit = provider.GetRequiredService<AuditLog>();
        Assert.Empty(audit.LoadRecent(10));

        audit.Record(Entry("doc_open"));
        audit.Record(Entry("doc_save"));
        var today = Assert.Single(Directory.GetFiles(paths.AuditDir, "*.jsonl"));
        File.Copy(today, Path.Combine(paths.AuditDir, "20200101.jsonl"));
        File.AppendAllText(today, "{\"at\":\"2026-");

        Assert.Equal(new[] { "doc_open", "doc_save", "doc_open", "doc_save" }, audit.LoadRecent(10).Select(e => e.Tool));
        Assert.Equal(new[] { "doc_save", "doc_open", "doc_save" }, audit.LoadRecent(3).Select(e => e.Tool));
    }

    [Fact]
    public void RunText_SaysResultTimeAndDuration()
    {
        var l = English();
        Assert.Equal(new[] { "Passed", "Failed", "Not finished", "Unknown" }, new[] { "pass", "FAIL", "UNFINISHED", null }.Select(v => RunText.Verdict(l, v)));
        Assert.Equal(new[] { "AI", "You", "Schedule", "Unknown" }, new[] { "agent", "manual", "schedule", null }.Select(t => RunText.Trigger(l, t)));

        var now = DateTimeOffset.Now;
        Assert.Equal("Stopped", RunText.Verdict(l, "STOPPED"));
        Assert.True(RunText.IsUnfinished("RUNNING"));
        Assert.False(RunText.IsUnfinished("PASS"));

        var noon = new DateTimeOffset(DateTime.Today.AddHours(12));
        Assert.Contains("12:00", RunText.When(l, noon, DateTime.Today));
        Assert.NotEqual(RunText.When(l, noon, DateTime.Today), RunText.When(l, noon.AddDays(-1), DateTime.Today));
        Assert.Equal(noon.AddDays(-9).ToString("dd/MM/yyyy", System.Globalization.CultureInfo.InvariantCulture) + " 12:00", RunText.When(l, noon.AddDays(-9), DateTime.Today));
        Assert.Contains("27", RunText.Duration(l, TimeSpan.FromSeconds(27)));
        Assert.Matches("1.*26", RunText.Duration(l, TimeSpan.FromSeconds(86)));
    }
}
