using System.Diagnostics;
using System.IO;
using System.Text.Json;
using RevitAgent.Core;
using RevitAgent.Core.Audit;
using RevitAgent.Core.Notify;
using RevitAgent.Core.Revit;
using RevitAgent.Core.Revit.Tools;
using RevitAgent.Core.Tools;
using RevitAgent.Tests.Notify;

namespace RevitAgent.Tests.Revit;

public class RevitWatchdogTests
{
    private static (AgentPaths paths, LaunchedProcessRegistry registry, FakeNotifier notifier, GatewayEvents events, AuditLog audit) CreateEnv()
    {
        var tempDir = TestGateway.NewTempDir("revit_watchdog_tests_");
        var paths = new AgentPaths(tempDir);
        var registry = new LaunchedProcessRegistry(paths);
        var notifier = new FakeNotifier();
        var events = new GatewayEvents();
        var audit = new AuditLog(paths);
        return (paths, registry, notifier, events, audit);
    }

    /// <summary>
    /// The watchdog sends notifications fire-and-forget (Task.Run): wait for <paramref name="count"/> calls instead of a fixed
    /// 50 ms, which was too short on a cold first run after a build; the short settle after it still lets an extra call show up.
    /// </summary>
    private static async Task WaitForCallsAsync(FakeNotifier notifier, int count)
    {
        var deadline = DateTime.UtcNow.AddSeconds(10);
        while (notifier.Calls.Count < count && DateTime.UtcNow < deadline)
        {
            await Task.Delay(10);
        }

        await Task.Delay(50);
    }

    private static void RegisterDummyPid(LaunchedProcessRegistry registry, int pid, int year = 2024)
    {
        var entry = new LaunchedProcess
        {
            Pid = pid,
            StartTimeUtc = DateTime.UtcNow,
            ExePath = "C:\\Program Files\\Autodesk\\Revit 2024\\Revit.exe",
            Year = year,
            LaunchedAtUtc = DateTime.UtcNow,
        };
        var list = new List<LaunchedProcess>(registry.ReadAllEntries().Where(e => e.Pid != pid)) { entry };
        File.WriteAllText(registry.FilePath, JsonSerializer.Serialize(list, GatewayJson.Options));
    }

    [Fact]
    public async Task Watchdog_HangEpisode_NotifiesExactlyOnce_ThenNotifiesRecovery()
    {
        var (paths, registry, notifier, events, audit) = CreateEnv();
        int pid = 9101;
        RegisterDummyPid(registry, pid, 2024);

        var now = DateTimeOffset.UtcNow;
        bool responding = false;
        bool hung = true;
        string? title = "Autodesk Revit 2024 - [TestProject.rvt]";

        var statusEvents = new List<(string Cat, string Msg)>();
        events.Status += (cat, msg) => statusEvents.Add((cat, msg));

        var watchdogEvents = new List<RevitWatchdogEvent>();
        using var watchdog = new RevitWatchdog(
            registry,
            notifier,
            events,
            paths,
            audit,
            probe: _ => new ProcessProbeResult(true, false, null, responding, hung, title, new IntPtr(12345)),
            clock: () => now,
            capture: (hwnd, path) =>
            {
                File.WriteAllBytes(path, new byte[] { 0x89, 0x50, 0x4E, 0x47 });
                return path;
            },
            journalFinder: _ => "C:\\Journals\\journal.0001.txt"
        );
        watchdog.WatchdogEvent += e => watchdogEvents.Add(e);

        // 1. Initial poll at 0s: start hang tracking, no notification yet (hang_after_sec defaults to 120)
        await watchdog.PollOnceAsync();
        Assert.Empty(notifier.Calls);
        Assert.Empty(watchdogEvents);

        // 2. Poll at 60s: still hanging, < 120s, no notification yet
        now = now.AddSeconds(60);
        await watchdog.PollOnceAsync();
        Assert.Empty(notifier.Calls);

        // 3. Poll at 120s: reached 120s! Exactly one RevitHang notification
        now = now.AddSeconds(60);
        await watchdog.PollOnceAsync();
        // Give async Task.Run a moment if any
        await WaitForCallsAsync(notifier, 1);

        var hangCall = Assert.Single(notifier.Calls);
        Assert.Equal(NotificationKind.RevitHang, hangCall.Kind);
        Assert.Contains("not responding after 120s", hangCall.Text);
        Assert.Contains("TestProject.rvt", hangCall.Text);
        Assert.NotNull(hangCall.Images);
        Assert.Single(hangCall.Images);

        var hangEv = Assert.Single(watchdogEvents);
        Assert.Equal(RevitWatchdogEventKind.Hang, hangEv.Kind);
        Assert.Equal(pid, hangEv.Pid);
        Assert.Equal(2024, hangEv.Year);

        Assert.Contains(statusEvents, s => s.Cat == "revit_watchdog" && s.Msg.Contains("has not responded"));

        // 4. Poll at 130s: still hanging! Must NOT send duplicate notification in same episode
        now = now.AddSeconds(10);
        await watchdog.PollOnceAsync();
        await WaitForCallsAsync(notifier, 1);
        Assert.Single(notifier.Calls);
        Assert.Single(watchdogEvents);

        // 5. Poll at 140s: process recovers! (responding = true, hung = false)
        responding = true;
        hung = false;
        now = now.AddSeconds(10);
        await watchdog.PollOnceAsync();
        await WaitForCallsAsync(notifier, 2);

        Assert.Equal(2, notifier.Calls.Count);
        var recoveryCall = notifier.Calls[1];
        Assert.Contains("responding again", recoveryCall.Text);

        Assert.Equal(2, watchdogEvents.Count);
        var recoveryEv = watchdogEvents[1];
        Assert.Equal(RevitWatchdogEventKind.Recovered, recoveryEv.Kind);
        Assert.Equal(pid, recoveryEv.Pid);

        Assert.Contains(statusEvents, s => s.Cat == "revit_watchdog" && s.Msg.Contains("is responding again"));

        // 6. Poll at 150s: still responding, no new notifications
        now = now.AddSeconds(10);
        await watchdog.PollOnceAsync();
        await WaitForCallsAsync(notifier, 2);
        Assert.Equal(2, notifier.Calls.Count);
        Assert.Equal(2, watchdogEvents.Count);
    }

    [Fact]
    public async Task Watchdog_CrashDetection_NotifiesWithExitCode_Title_AndJournal()
    {
        var (paths, registry, notifier, events, audit) = CreateEnv();
        int pid = 8822;
        RegisterDummyPid(registry, pid, 2024);

        var now = DateTimeOffset.UtcNow;
        var statusEvents = new List<(string Cat, string Msg)>();
        events.Status += (cat, msg) => statusEvents.Add((cat, msg));
        var watchdogEvents = new List<RevitWatchdogEvent>();

        bool alive = true;
        using var watchdog = new RevitWatchdog(
            registry,
            notifier,
            events,
            paths,
            audit,
            probe: p => alive
                ? new ProcessProbeResult(true, false, null, true, false, "Autodesk Revit 2024", IntPtr.Zero)
                : new ProcessProbeResult(true, true, -1073741819, false, false, null, IntPtr.Zero),
            clock: () => now,
            journalFinder: year => $"C:\\Users\\User\\AppData\\Local\\Autodesk\\Revit\\Autodesk Revit {year}\\Journals\\journal.0999.txt"
        );
        watchdog.WatchdogEvent += e => watchdogEvents.Add(e);

        // First poll while alive to record last known title
        await watchdog.PollOnceAsync();
        Assert.Empty(notifier.Calls);

        // Process exits unexpectedly (crashes with exit code 0xC0000005 = -1073741819)
        alive = false;
        now = now.AddSeconds(5);
        await watchdog.PollOnceAsync();
        await WaitForCallsAsync(notifier, 1);

        var crashCall = Assert.Single(notifier.Calls);
        Assert.Equal(NotificationKind.RevitCrash, crashCall.Kind);
        Assert.Contains("crashed", crashCall.Text);
        Assert.Contains("-1073741819", crashCall.Text);
        Assert.Contains("Autodesk Revit 2024", crashCall.Text);
        Assert.Contains("journal.0999.txt", crashCall.Text);

        var crashEv = Assert.Single(watchdogEvents);
        Assert.Equal(RevitWatchdogEventKind.Crash, crashEv.Kind);
        Assert.Equal(pid, crashEv.Pid);

        Assert.Contains(statusEvents, s => s.Cat == "revit_watchdog" && s.Msg.Contains("crashed with exit code"));

        // Registry entry must be removed after crash
        Assert.DoesNotContain(registry.ReadAllEntries(), e => e.Pid == pid);
    }

    [Theory]
    [InlineData(0, "closed")]
    [InlineData(1, "crash")] // Task Manager, or a window that Windows closed because it hung
    [InlineData(null, "crash")] // not known: as before
    public async Task Watchdog_ExitWithoutRevitClose_IsACloseOnlyWithExitCodeZero(int? exitCode, string kind)
    {
        var (paths, registry, notifier, events, audit) = CreateEnv();
        RegisterDummyPid(registry, 8823);
        var status = new List<(string Category, string Message)>();
        events.Status += (category, message) => status.Add((category, message));
        var raised = new List<RevitWatchdogEvent>();
        var alive = true;
        using var watchdog = new RevitWatchdog(
            registry, notifier, events, paths, audit,
            probe: _ => alive
                ? new ProcessProbeResult(true, false, null, true, false, "Autodesk Revit 2024", IntPtr.Zero)
                : new ProcessProbeResult(false, true, exitCode, false, false, null, IntPtr.Zero),
            journalFinder: _ => null);
        watchdog.WatchdogEvent += raised.Add;
        await watchdog.PollOnceAsync();

        alive = false;
        await watchdog.PollOnceAsync();
        await watchdog.PollOnceAsync(); // told once

        Assert.Equal(kind, Assert.Single(raised).KindString);
        Assert.Equal(raised, watchdog.GetStatus().LastEvents);
        Assert.Empty(registry.ReadAllEntries());
        var line = Assert.Single(status);
        if (exitCode == 0)
        {
            Assert.Equal("revit_closed", line.Category);
            Assert.Contains("pid 8823", line.Message);
            Assert.Empty(notifier.Calls);
        }
        else
        {
            Assert.Equal("revit_watchdog", line.Category);
            Assert.Contains($"exit code: {exitCode?.ToString() ?? "unknown"}", Assert.Single(notifier.Calls).Text);
        }
    }

    /// <summary>A real process without a window that runs until its input is closed.</summary>
    private static Process StartHelper(int exitCode) =>
        Process.Start(new ProcessStartInfo("cmd.exe", $"/d /c \"set /p line= & exit {exitCode}\"") { RedirectStandardInput = true, UseShellExecute = false, CreateNoWindow = true })!;

    private static void End(Process helper)
    {
        helper.StandardInput.Close();
        Assert.True(helper.WaitForExit(30000));
    }

    [Theory]
    [InlineData(0, false, "closed")]
    [InlineData(0, true, "closed")] // the dashboard lists the processes every 3 s, which drops an ended one from launched.json
    [InlineData(3, false, "crash")]
    [InlineData(3, true, "crash")]
    public async Task Watchdog_RealProcess_ItsExitCodeIsRead(int exitCode, bool listedBeforeThePoll, string kind)
    {
        var (paths, registry, notifier, events, audit) = CreateEnv();
        using var helper = StartHelper(exitCode);
        registry.Register(helper, 2024);
        using var watchdog = new RevitWatchdog(registry, notifier, events, paths, audit, journalFinder: _ => null);
        await watchdog.PollOnceAsync();
        Assert.Empty(watchdog.GetStatus().LastEvents);

        End(helper);
        if (listedBeforeThePoll)
        {
            Assert.Empty(registry.List());
            Assert.Empty(registry.ReadAllEntries());
        }

        await watchdog.PollOnceAsync();
        await watchdog.PollOnceAsync();

        var ev = Assert.Single(watchdog.GetStatus().LastEvents);
        Assert.Equal((kind, helper.Id, 2024), (ev.KindString, ev.Pid, ev.Year));
        Assert.Equal(exitCode == 0 ? 0 : 1, notifier.Calls.Count);
        Assert.All(notifier.Calls, c => Assert.Contains($"exit code: {exitCode}", c.Text));
        Assert.Empty(registry.ReadAllEntries());
    }

    [Theory]
    [InlineData("closed by revit_close")]
    [InlineData("removed by another gateway")] // it reports the end itself; the kill of a scenario's clean-up works the same way
    [InlineData("never seen running")]
    public async Task Watchdog_ProcessDroppedFromTheRegistry_IsNotReported_When(string why)
    {
        var (paths, registry, notifier, events, audit) = CreateEnv();
        using var helper = StartHelper(3);
        registry.Register(helper, 2024);
        using var watchdog = new RevitWatchdog(registry, notifier, events, paths, audit, journalFinder: _ => null);
        if (why != "never seen running")
        {
            await watchdog.PollOnceAsync();
        }

        if (why == "closed by revit_close")
        {
            registry.BeginGracefulClose(helper.Id);
        }

        End(helper);
        Assert.Empty((why == "removed by another gateway" ? new LaunchedProcessRegistry(paths) : registry).List());
        await watchdog.PollOnceAsync();
        await watchdog.PollOnceAsync();

        Assert.Empty(watchdog.GetStatus().LastEvents);
        Assert.Empty(notifier.Calls);
    }

    [Fact]
    public async Task Watchdog_NormalClose_DoesNotTriggerCrashNotification()
    {
        var (paths, registry, notifier, events, audit) = CreateEnv();
        int pid = 7711;
        RegisterDummyPid(registry, pid, 2024);

        var now = DateTimeOffset.UtcNow;
        var watchdogEvents = new List<RevitWatchdogEvent>();

        using var watchdog = new RevitWatchdog(
            registry,
            notifier,
            events,
            paths,
            audit,
            probe: _ => new ProcessProbeResult(false, true, 0, false, false, null, IntPtr.Zero),
            clock: () => now
        );
        watchdog.WatchdogEvent += e => watchdogEvents.Add(e);

        // Mark graceful close as revit_close does
        registry.BeginGracefulClose(pid);

        // Poll
        await watchdog.PollOnceAsync();
        await Task.Delay(50);

        Assert.Empty(notifier.Calls);
        Assert.Empty(watchdogEvents);
    }

    [Fact]
    public async Task Watchdog_IgnoresNonRegisteredProcesses()
    {
        var (paths, registry, notifier, events, audit) = CreateEnv();
        // Do NOT register pid 9999 in registry
        var probedPids = new List<int>();

        using var watchdog = new RevitWatchdog(
            registry,
            notifier,
            events,
            paths,
            audit,
            probe: p =>
            {
                probedPids.Add(p);
                return new ProcessProbeResult(true, false, null, false, true, "Foreign Revit", IntPtr.Zero);
            }
        );

        await watchdog.PollOnceAsync();
        Assert.Empty(probedPids);
        Assert.Empty(notifier.Calls);
    }

    [Fact]
    public async Task WatchdogStatusTool_ReturnsWatchedPids_States_AndEvents()
    {
        var (paths, registry, notifier, events, audit) = CreateEnv();
        int pid = 5566;
        RegisterDummyPid(registry, pid, 2024);

        using var watchdog = new RevitWatchdog(
            registry,
            notifier,
            events,
            paths,
            audit,
            probe: _ => new ProcessProbeResult(true, false, null, true, false, "Revit Main", IntPtr.Zero)
        );

        await watchdog.PollOnceAsync();

        var tool = new RevitWatchdogStatusTool(watchdog);
        var res = await tool.ExecuteAsync(new ToolCall("revit_watchdog_status", null), CancellationToken.None);

        Assert.False(res.IsError);
        var json = res.Structured!.Value.GetRawText();
        Assert.Contains("\"enabled\":true", json);
        Assert.Contains("\"hang_after_sec\":120", json);
        Assert.Contains("\"dialog_after_sec\":60", json);
        Assert.Contains("5566", json);
        Assert.Contains("Revit Main", json);
    }

    [Fact]
    public async Task Watchdog_RespectsCustomConfig_InWatchdogJson()
    {
        var (paths, registry, notifier, events, audit) = CreateEnv();
        int pid = 3344;
        RegisterDummyPid(registry, pid, 2024);

        // Write watchdog.json with hang_after_sec: 20
        var configFile = Path.Combine(paths.ConfigDir, WatchdogOptions.FileName);
        File.WriteAllText(configFile, JsonSerializer.Serialize(new { enabled = true, hang_after_sec = 20 }));

        var now = DateTimeOffset.UtcNow;
        using var watchdog = new RevitWatchdog(
            registry,
            notifier,
            events,
            paths,
            audit,
            probe: _ => new ProcessProbeResult(true, false, null, false, true, "Hung Revit", IntPtr.Zero),
            clock: () => now
        );

        // At 0s
        await watchdog.PollOnceAsync();
        Assert.Empty(notifier.Calls);

        // At 20s: triggers because config set hang_after_sec = 20
        now = now.AddSeconds(20);
        await watchdog.PollOnceAsync();
        await WaitForCallsAsync(notifier, 1);

        Assert.Single(notifier.Calls);
        Assert.Contains("not responding after 20s", notifier.Calls[0].Text);
    }
}
