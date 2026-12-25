using System.IO;
using System.Text.Json;
using Microsoft.Extensions.DependencyInjection;
using RevitAgent.Core;
using RevitAgent.Core.Audit;
using RevitAgent.Core.Composition;
using RevitAgent.Core.Machine;
using RevitAgent.Core.Notify;
using RevitAgent.Core.Policy;
using RevitAgent.Core.Revit;
using RevitAgent.Core.Scenario;
using RevitAgent.Core.Schedule;
using RevitAgent.Core.Tools;

namespace RevitAgent.Tests.Notify;

/// <summary>
/// Every message to the owner's phone is in the language of the dashboard. Only the questions were: dialogs, crashes, nightly runs
/// and approvals came in English. The English wording is pinned as well, it must stay as it was.
/// </summary>
public class OwnerLanguageTests
{
    private const string En = "en-US";
    private const string Vi = "vi-VN";

    private static OwnerLanguage Language(string culture) => new() { Culture = culture };

    [Theory]
    [InlineData("vi-VN", "chào")]
    [InlineData("VI", "chào")]
    [InlineData("en-US", "hello")]
    [InlineData("fr-FR", "hello")]
    [InlineData(" ", "hello")]
    public void Say_IsEnglish_UnlessTheOwnerReadsVietnamese(string culture, string expected) =>
        Assert.Equal(expected, Language(culture).Say("hello", "chào"));

    // ---- notifications ---------------------------------------------------------------------------------------------

    private static readonly Dictionary<NotificationKind, (string En, string Vi)> Headers = new()
    {
        [NotificationKind.RunResult] = ("🏁 <b>[RunResult] Scenario result</b>", "🏁 <b>[RunResult] Kết quả kịch bản</b>"),
        [NotificationKind.RevitHang] = ("⚠️ <b>[RevitHang] Revit is not responding</b>", "⚠️ <b>[RevitHang] Revit không phản hồi</b>"),
        [NotificationKind.RevitCrash] = ("🔥 <b>[RevitCrash] Revit crashed</b>", "🔥 <b>[RevitCrash] Revit dừng đột ngột</b>"),
        [NotificationKind.AddinBlocked] = ("🛡️ <b>[AddinBlocked] Unregistered add-in blocked</b>", "🛡️ <b>[AddinBlocked] Đã chặn add-in chưa đăng ký</b>"),
        [NotificationKind.AgentNeedsHuman] = ("🙋 <b>[AgentNeedsHuman] The AI agent needs your help</b>", "🙋 <b>[AgentNeedsHuman] AI cần bạn giúp</b>"),
        [NotificationKind.DialogDismissed] = ("📢 <b>[DialogDismissed] RevitAgent notification</b>", "📢 <b>[DialogDismissed] Thông báo từ RevitAgent</b>"),
    };

    [Theory]
    [InlineData(En)]
    [InlineData(Vi)]
    public async Task Headers_AreInTheOwnersLanguage_ForEveryKind(string culture)
    {
        var paths = new AgentPaths(TestGateway.NewTempDir("revitagent_lang_"));
        var config = new TelegramConfigStore(paths);
        config.Save(new TelegramOptions { BotToken = "555:LANG_TOKEN", ChatId = 42, Enabled = true });
        foreach (var kind in Enum.GetValues<NotificationKind>())
        {
            string? body = null;
            using var client = new TelegramClient(new FakeHttpMessageHandler(r =>
            {
                body = r.Content!.ReadAsStringAsync().Result;
                return FakeHttpMessageHandler.OkJson(new { ok = true, result = new { message_id = 1 } });
            }));

            await new TelegramNotifier(config, client, new AuditLog(paths), Language(culture)).NotifyAsync(kind, "text");

            var expected = culture == Vi ? Headers[kind].Vi : Headers[kind].En;
            Assert.Equal(expected + "\n\ntext", JsonDocument.Parse(body!).RootElement.GetProperty("text").GetString());
        }
    }

    [Theory]
    [InlineData(En, "Revit pid 42 (2024): the gateway clicked 'Close' on the dialog 'Warning' to continue doc_open.\n\nSomething is old.")]
    [InlineData(Vi, "Revit pid 42 (2024): RevitAgent đã bấm 'Close' trong hộp thoại 'Warning' để tiếp tục doc_open.\n\nSomething is old.")]
    public void DismissedDialog(string culture, string expected)
    {
        Assert.Equal(expected, RevitReadiness.SafeDismissMessage(Language(culture), 42, 2024, "Warning", "Close", "doc_open", "Something is old."));

        // Without a year or a text; a long text is cut so that it fits under a photo.
        Assert.StartsWith("Revit pid 42: ", RevitReadiness.SafeDismissMessage(Language(culture), 42, null, "W", "OK", "doc_open", ""));
        Assert.DoesNotContain("\n", RevitReadiness.SafeDismissMessage(Language(culture), 42, null, "W", "OK", "doc_open", ""));
        Assert.EndsWith("xx…", RevitReadiness.SafeDismissMessage(Language(culture), 42, null, "W", "OK", "doc_open", new string('x', 5_000)));
        Assert.InRange(RevitReadiness.SafeDismissMessage(Language(culture), 42, null, "W", "OK", "doc_open", new string('x', 5_000)).Length, 600, 800);
    }

    [Theory]
    [InlineData(En, "Revit 2024 (pid 9102) is not responding after 120s (title: 'Tower').", "Revit (pid 9102) is responding again.", "Revit 2024 (pid 9102) crashed (exit code: -5, title: 'Tower').\nJournal: C:\\journal.1.txt")]
    [InlineData(Vi, "Revit 2024 (pid 9102) không phản hồi sau 120 giây (tiêu đề: 'Tower').", "Revit (pid 9102) đã phản hồi trở lại.", "Revit 2024 (pid 9102) đã dừng đột ngột (mã thoát: -5, tiêu đề: 'Tower').\nJournal: C:\\journal.1.txt")]
    public async Task Watchdog(string culture, string hang, string recovered, string crash)
    {
        var paths = new AgentPaths(TestGateway.NewTempDir("revitagent_lang_"));
        var launched = Launched(paths, 9102);
        var sent = new QueueNotifier();
        var now = DateTimeOffset.UtcNow;
        var state = new ProcessProbeResult(true, false, null, Responding: false, Hung: true, "Tower", IntPtr.Zero);
        using var watchdog = new RevitWatchdog(launched, sent, new GatewayEvents(), paths, new AuditLog(paths),
            probe: _ => state, clock: () => now, journalFinder: _ => @"C:\journal.1.txt", language: Language(culture));

        await watchdog.PollOnceAsync();
        now = now.AddSeconds(120);
        await watchdog.PollOnceAsync();
        Assert.Equal(hang, await sent.NextAsync());

        state = state with { Responding = true, Hung = false };
        await watchdog.PollOnceAsync();
        Assert.Equal(recovered, await sent.NextAsync());

        state = state with { HasExited = true, ExitCode = -5 };
        await watchdog.PollOnceAsync();
        Assert.Equal(crash, await sent.NextAsync());
    }

    [Theory]
    [InlineData(En, "Revit 2024 (pid 9103) crashed (exit code: unknown, title: '(none)').")]
    [InlineData(Vi, "Revit 2024 (pid 9103) đã dừng đột ngột (mã thoát: không rõ, tiêu đề: '(không có)').")]
    public async Task Watchdog_NothingKnownAboutTheProcess(string culture, string expected)
    {
        var paths = new AgentPaths(TestGateway.NewTempDir("revitagent_lang_"));
        var sent = new QueueNotifier();
        using var watchdog = new RevitWatchdog(Launched(paths, 9103), sent, new GatewayEvents(), paths, new AuditLog(paths),
            probe: _ => new ProcessProbeResult(false, false, null, false, false, null, IntPtr.Zero), journalFinder: _ => null, language: Language(culture));

        await watchdog.PollOnceAsync();

        Assert.Equal(expected, await sent.NextAsync());
    }

    [Theory]
    [InlineData(En, "Missed the nightly run 2026-11-23")]
    [InlineData(Vi, "Đã lỡ lịch chạy đêm ngày 2026-11-23")]
    public async Task MissedNightlyRun(string culture, string expected)
    {
        await using var sp = Gateway(culture, out var sent, out _);
        sp.GetRequiredService<ScheduleConfigStore>().Save(new ScheduleConfig { Enabled = true, Time = "22:00", Days = ["Mon"], Scenarios = ["any"], LastFired = At(22, 22) });

        await sp.GetRequiredService<ScheduleService>().CheckMissedOnStartupAsync(At(24, 8));

        Assert.Equal(expected, await sent.NextAsync());
    }

    [Theory]
    [InlineData(En, "Skipped the nightly run: the machine is not ready\n- ")]
    [InlineData(Vi, "Đã bỏ qua lịch chạy đêm: máy chưa sẵn sàng\n- ")]
    public async Task SkippedNightlyRun(string culture, string expected)
    {
        await using var sp = Gateway(culture, out var sent, out _);

        var result = await sp.GetRequiredService<ScenarioBatchRunner>().RunBatchAsync(new BatchRequest { ScenarioDirs = [@"C:\scenarios\any"], Trigger = "schedule", RevitYear = 2024 });

        Assert.True(result.SkippedByReadiness);
        Assert.StartsWith(expected, await sent.NextAsync());
    }

    [Theory]
    [InlineData(En, @"^language-run: [A-Z]+ \([0-9]+ pass, [0-9]+ fail, [0-9.,]+s\)\n")]
    [InlineData(Vi, @"^language-run: [A-Z]+ \([0-9]+ đạt, [0-9]+ không đạt, [0-9.,]+ giây\)\n")]
    public async Task ScenarioResult(string culture, string expected)
    {
        // The verdict keeps its code word: the reports use it too.
        await using var host = new Scenarios.ScenarioHost();
        var sent = new QueueNotifier();
        var dir = Scenarios.ScenarioHost.NewScenario("language-run", ("scenario.yaml", """
            name: language-run
            revit_version: 2024
            steps:
              - name: categories
                tool: schedule_list_schedulable_categories
            checks:
              - id: C1
                title: Categories exist
                expect: 'count(categories.json -> categories) > 0'
            """));
        var runner = new ScenarioBatchRunner(host.Registry, host.Paths, host.Policy, new Core.RunStore.RunStore(host.Paths, host.Policy), sent, Machine(host.Paths, locked: false), Language(culture));

        await runner.RunBatchAsync(new BatchRequest { ScenarioDirs = [dir], IgnoreReadinessErrors = true });

        Assert.Matches(expected, await sent.NextAsync());
    }

    // ---- questions -------------------------------------------------------------------------------------------------

    [Theory]
    [InlineData(En, "(no title)", " Nobody has answered it for 60 s. Without your answer nothing will be clicked.", "Revit pid 42 (2024): nobody has answered the dialog '(no title)' for 60 s. It cannot be answered from here: please do it in Revit.")]
    [InlineData(Vi, "(không có tiêu đề)", " Đã 60 giây chưa ai trả lời. Bạn không trả lời thì không bấm nút nào.", "Revit pid 42 (2024): đã 60 giây chưa ai trả lời hộp thoại '(không có tiêu đề)'. Không trả lời được từ đây: bạn hãy xử lý trong Revit.")]
    public void DialogThatNobodyLooksAfter(string culture, string title, string question, string report)
    {
        var minute = TimeSpan.FromMinutes(1);
        var asked = RevitReadiness.DialogQuestion(Language(culture), 42, null, string.Empty, "3 elements", null, ["Yes", "No"], null, minute, () => false, minute);

        Assert.Equal(title, asked.Title);
        Assert.EndsWith("Revit pid 42." + question, asked.Text);
        Assert.True(asked.BypassQueue);
        Assert.False(RevitReadiness.DialogQuestion(Language(culture), 42, null, "Delete?", "3 elements", null, ["Yes", "No"], null, minute, () => false).BypassQueue);
        Assert.Equal(report, RevitReadiness.UnansweredMessage(Language(culture), 42, 2024, string.Empty, minute));
    }

    [Theory]
    [InlineData(En, " No safe button: nothing will be clicked on timeout.", "Already handled directly in Revit.", "Question cancelled (the run stopped).")]
    [InlineData(Vi, " Không có nút an toàn: hết hạn thì không bấm nút nào.", "Bạn đã xử lý trực tiếp trong Revit.", "Câu hỏi đã hủy (lần chạy đã dừng).")]
    public void QuestionAboutADialog(string culture, string noSafeButton, string handled, string stopped)
    {
        var vanished = false;
        var risky = RevitReadiness.DialogQuestion(Language(culture), 42, 2024, "Delete?", "3 elements", @"C:\shot.png", ["Yes", "No"], null, TimeSpan.FromMinutes(5), () => vanished);
        var safe = RevitReadiness.DialogQuestion(Language(culture), 42, null, "Delete?", "3 elements", null, ["Yes", "No"], "No", TimeSpan.FromMinutes(5), () => vanished);

        Assert.Equal("3 elements\n\nRevit pid 42 (2024)." + noSafeButton, risky.Text);
        Assert.Equal("3 elements\n\nRevit pid 42.", safe.Text);
        Assert.Equal(("Delete?", @"C:\shot.png", "", TimeSpan.FromMinutes(5), "RevitAgent"), (risky.Title, risky.ScreenshotPath, risky.SafeOption, risky.Timeout, risky.From));
        Assert.Equal("No", safe.SafeOption);
        Assert.Equal(new[] { "Yes", "No" }, safe.Options); // the buttons keep the names they have in Revit
        Assert.Equal(stopped, risky.CancelNote!());
        vanished = true;
        Assert.Equal(handled, risky.CancelNote!());
    }

    [Theory]
    [InlineData(En, "bridge_install", "Owner approval required", "'agent-1' asks to install the RevitAgent Bridge for Revit 2023, 2024. It changes the shared Revit add-ins folder of this machine.", "Approve", "Deny", "Request closed (answered on another channel or cancelled).")]
    [InlineData(Vi, "bridge_install", "AI xin phép bạn", "'agent-1' xin cài RevitAgent Bridge cho Revit 2023, 2024. Việc này thay đổi thư mục add-in Revit dùng chung của máy này.", "Cho phép", "Từ chối", "Yêu cầu đã đóng (đã trả lời ở nơi khác hoặc đã hủy).")]
    [InlineData(En, "bridge_uninstall", "Owner approval required", "'agent-1' asks to UNINSTALL the RevitAgent Bridge for Revit 2023, 2024. It changes the shared Revit add-ins folder of this machine.", "Approve", "Deny", "Request closed (answered on another channel or cancelled).")]
    [InlineData(Vi, "bridge_uninstall", "AI xin phép bạn", "'agent-1' xin GỠ RevitAgent Bridge khỏi Revit 2023, 2024. Việc này thay đổi thư mục add-in Revit dùng chung của máy này.", "Cho phép", "Từ chối", "Yêu cầu đã đóng (đã trả lời ở nơi khác hoặc đã hủy).")]
    [InlineData(En, "other_tool", "Owner approval required", "'agent-1' asks to run other_tool for Revit 2023, 2024.", "Approve", "Deny", "Request closed (answered on another channel or cancelled).")]
    [InlineData(Vi, "other_tool", "AI xin phép bạn", "'agent-1' xin chạy other_tool cho Revit 2023, 2024.", "Cho phép", "Từ chối", "Yêu cầu đã đóng (đã trả lời ở nơi khác hoặc đã hủy).")]
    public async Task Approval(string culture, string tool, string title, string text, string approve, string deny, string closed)
    {
        await using var sp = Gateway(culture, out _, out var owner);
        var channel = sp.GetServices<IOwnerApprovalChannel>().OfType<TelegramOwnerApprovalChannel>().Single();
        var request = new OwnerApprovalRequest(tool, "agent-1", [2023, 2024], TimeSpan.FromMinutes(5));

        owner.Choice = approve;
        Assert.True((await channel.AskAsync(request, CancellationToken.None)).Approved);
        owner.Choice = deny;
        Assert.True(await channel.AskAsync(request, CancellationToken.None) is { Approved: false, Explicit: true });

        var q = owner.Asked!;
        Assert.Equal((title, text, deny, closed), (q.Title, q.Text, q.SafeOption, q.CancelNote!()));
        Assert.Equal(new[] { approve, deny }, q.Options);
    }

    /// <summary>The answer is compared with the words that were on the buttons, not with those of the language now.</summary>
    [Theory]
    [InlineData("Cho phép", true)]
    [InlineData("Từ chối", false)]
    public async Task Approval_WhenTheDashboardLanguageChangesMeanwhile_StillCounts(string choice, bool approved)
    {
        await using var sp = Gateway(Vi, out _, out var owner);
        owner.Choice = choice;
        owner.BeforeAnswer = () => sp.GetRequiredService<OwnerLanguage>().Culture = En;

        var decision = await sp.GetServices<IOwnerApprovalChannel>().OfType<TelegramOwnerApprovalChannel>().Single()
            .AskAsync(new OwnerApprovalRequest("bridge_install", "agent-1", [2024], TimeSpan.FromMinutes(5)), CancellationToken.None);

        Assert.Equal(approved, decision.Approved);
        Assert.True(decision.Explicit);
    }

    [Theory]
    [InlineData(En, "Revit pid 42, open document 'Tower'. Unsaved work in it may be lost. The gateway sends one WM_CLOSE only: a save prompt stays for you to answer, nothing is killed")]
    [InlineData(Vi, "Revit pid 42, đang mở 'Tower'. Phần chưa lưu trong đó có thể mất. RevitAgent chỉ gửi một yêu cầu đóng: hộp thoại lưu để bạn trả lời, không tắt ngang chương trình nào")]
    public void ClosingTheOwnersRevit(string culture, string detail)
    {
        var request = RevitProcessService.ForeignCloseApproval(new CloseRequest { Pid = 42, SessionId = "agent-1" }, 2024, "Autodesk Revit 2024 - [Tower - Level 1]", Language(culture));

        Assert.Equal(detail, request.Detail); // the dashboard card shows it too
        Assert.EndsWith(": " + detail, request.Describe(Language(culture)));
    }

    // ---- rig -------------------------------------------------------------------------------------------------------

    /// <summary>The services as the Host builds them: the language reaches every sender through the container.</summary>
    private static ServiceProvider Gateway(string culture, out QueueNotifier sent, out Owner owner)
    {
        var notifier = sent = new QueueNotifier();
        var human = owner = new Owner();
        var paths = new AgentPaths(TestGateway.NewTempDir("revitagent_lang_"));
        var sp = new ServiceCollection().AddTestGateway(paths)
            .AddSingleton<INotifier>(notifier)
            .AddSingleton<IHumanEscalation>(human)
            .AddSingleton(Machine(paths, locked: true))
            .BuildServiceProvider();
        sp.GetRequiredService<OwnerLanguage>().Culture = culture;
        return sp;
    }

    private static MachineReadiness Machine(AgentPaths paths, bool locked) => new(paths) { IsLockedProbe = () => locked, RdpProbe = () => (false, 1, 0), PowerCfgRunner = () => string.Empty };

    private static DateTimeOffset At(int day, int hour) => new(2026, 11, day, hour, 0, 0, TimeSpan.FromHours(7));

    private static LaunchedProcessRegistry Launched(AgentPaths paths, int pid)
    {
        var registry = new LaunchedProcessRegistry(paths);
        var entry = new LaunchedProcess { Pid = pid, StartTimeUtc = DateTime.UtcNow, ExePath = "Revit.exe", Year = 2024, LaunchedAtUtc = DateTime.UtcNow };
        File.WriteAllText(registry.FilePath, JsonSerializer.Serialize(new[] { entry }, GatewayJson.Options));
        return registry;
    }

    private sealed class QueueNotifier : INotifier
    {
        private readonly System.Threading.Channels.Channel<string> _texts = System.Threading.Channels.Channel.CreateUnbounded<string>();

        public Task NotifyAsync(NotificationKind kind, string text, IReadOnlyList<string>? imagePaths = null, CancellationToken ct = default)
        {
            _texts.Writer.TryWrite(text);
            return Task.CompletedTask;
        }

        public Task<string> NextAsync() => _texts.Reader.ReadAsync().AsTask().WaitAsync(TimeSpan.FromSeconds(20));
    }

    private sealed class Owner : IHumanEscalation
    {
        public string Choice { get; set; } = string.Empty;

        public Action? BeforeAnswer { get; set; }

        public HumanQuestion? Asked { get; private set; }

        public Task<HumanAnswer> AskAsync(HumanQuestion q, CancellationToken ct = default)
        {
            Asked = q;
            BeforeAnswer?.Invoke();
            return Task.FromResult(new HumanAnswer(Choice, "owner", false, DateTimeOffset.UtcNow, DateTimeOffset.UtcNow));
        }
    }
}
