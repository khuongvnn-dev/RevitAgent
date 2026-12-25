using System.IO;
using System.IO.Compression;
using System.Text.Json;
using System.Text.Json.Nodes;
using RevitAgent.Core;
using RevitAgent.Core.Audit;
using RevitAgent.Core.Install;
using RevitAgent.Core.Policy;
using RevitAgent.Core.Report;
using RevitAgent.Core.RunStore;
using RevitAgent.Core.Tools;

namespace RevitAgent.Tests.Reports;

/// <summary>The ZIP of "Report a problem", made from the logs and runs of a temp home.</summary>
public class ProblemReportTests
{
    private const string Project = "Tower-B-Acme";
    private static readonly string User = Environment.UserName;
    private static readonly DateTimeOffset Now = DateTimeOffset.Now;

    private readonly AgentPaths _paths = new(TestGateway.NewTempDir("revitagent_home_"));
    private readonly AuditLog _audit;
    private readonly ProblemReport _report;

    public ProblemReportTests()
    {
        _audit = new AuditLog(_paths);
        _report = new ProblemReport(_paths, NoRevit(), () => new DateTimeOffset(2026, 12, 25, 9, 14, 0, TimeSpan.FromHours(7)));
    }

    private BridgeInstaller NoRevit() => new(new BridgeInstallEnvironment
    {
        InstallRoot = Path.Combine(_paths.Root, "bridge"),
        UserAddinsDir = _ => Path.Combine(_paths.Root, "addins"),
        Trust = new InMemoryBridgeTrustStore(),
        Installations = () => [],
        PayloadRoots = () => [],
    });

    private void Call(string tool, string args, string? error = null, string? note = null) =>
        _audit.Record(new AuditEntry(Now, "c1", "s1", tool, "Read", args, error is null, error, 12, note));

    private static Dictionary<string, string> Read(ReportResult made)
    {
        using var zip = ZipFile.OpenRead(made.File);
        return zip.Entries.ToDictionary(e => e.FullName, e => new StreamReader(e.Open()).ReadToEnd());
    }

    private string Run(string verdict, string name = "doors")
    {
        var store = new RevitAgent.Core.RunStore.RunStore(_paths, new GatewayPolicy());
        var run = store.CreateRun(name, "manual", "scenario_run");
        File.WriteAllText(Path.Combine(run.FolderPath, "report.md"), $"# {name} {verdict}");
        store.FinishRun(run.FolderPath, new RunFinishInfo { EndedAt = run.StartedAt.AddSeconds(3), Verdict = verdict });
        return run.FolderPath;
    }

    [Fact]
    public void Everything_IsInOneZip_ThatSaysWhatTheUserWroteAndWhatFailed()
    {
        Call("doc_info", "{}");
        Call("view_export_image", "{\"view_id\":7}", "REVIT_API_ERROR", "Cannot export " + Project);
        LogFiles.Write(_paths, "gateway", "started");
        var run = Run("FAIL");
        var shot = Path.Combine(_paths.Root, "my shot.png");
        File.WriteAllText(shot, "picture");

        var made = _report.Create(new ReportRequest("Bấm Xuất ảnh thì báo lỗi.", [shot]));

        Assert.Equal("revitagent-report-2026-12-25-0914.zip", Path.GetFileName(made.File));
        Assert.Equal(new FileInfo(made.File).Length, made.Bytes);
        Assert.True(made.FitsGithub);
        Assert.True(made.HasNames);
        Assert.Empty(made.LeftOut);
        var files = Read(made);
        Assert.Contains("Bấm Xuất ảnh thì báo lỗi.", files["summary.txt"]);
        Assert.Contains("LAST FAILED CALLS (1 in", files["summary.txt"]);
        Assert.Contains("view_export_image  REVIT_API_ERROR  12 ms", files["summary.txt"]);
        Assert.All(files.Keys.Where(k => k != "summary.txt"), k => Assert.Contains(k, files["summary.txt"]));
        Assert.Contains("\"tool\":\"view_export_image\"", files["failed-calls.jsonl"]);
        Assert.DoesNotContain("doc_info", files["failed-calls.jsonl"]);
        Assert.Contains("Cannot export " + Project, files[$"audit/{Now:yyyyMMdd}.jsonl"]);
        Assert.Contains("started", files[$"logs/gateway-{Now:yyyyMMdd}.log"]);
        Assert.Contains("# doors FAIL", files["run/report.md"]);
        Assert.Contains("run/run.json", files.Keys);
        Assert.Equal("picture", files["files/my shot.png"]);
        Assert.Equal(ProgramInfo.FullVersion, JsonDocument.Parse(files["versions.json"]).RootElement.GetProperty("revitagent").GetString());
        Assert.Empty(Directory.GetFiles(_paths.ReportsDir, "*.part"));
        Assert.True(Directory.Exists(run));
    }

    /// <summary>"Always in it. No project names." is what the box says about the facts.</summary>
    [Fact]
    public void WithoutLogsAndRun_NoFileOrProjectNameIsInside()
    {
        Call("doc_open", $"{{\"path\":\"D:\\\\Jobs\\\\{Project}.rvt\"}}", "NOT_FOUND", $"File 'D:\\Jobs\\{Project}.rvt' does not exist.");
        _audit.Record(new AuditEntry(Now, "c2", "s1", "open " + Project, ToolRegistry.UnknownPermission, "{}", false, "NOT_FOUND", 1, "Unknown tool"));
        LogFiles.Write(_paths, "gateway", "Could not copy " + Project, Thrown());
        Run("FAIL", Project);

        var made = _report.Create(new ReportRequest("It hangs.", Logs: false, FailedRun: false));
        Assert.False(made.HasNames);
        var files = Read(made);

        Assert.Equal(["exceptions.txt", "failed-calls.jsonl", "summary.txt", "versions.json"], files.Keys.Order(StringComparer.Ordinal));
        Assert.All(files, f => Assert.DoesNotContain(Project, f.Value));
        Assert.All(files, f => Assert.DoesNotContain(User, f.Value, StringComparison.OrdinalIgnoreCase));
        Assert.Contains("doc_open", files["failed-calls.jsonl"]);
        Assert.Contains("(unknown tool)", files["failed-calls.jsonl"]); // its name is what an AI made up
        Assert.Contains("System.IO.IOException", files["exceptions.txt"]); // what and where, not the message
        Assert.Contains("ProblemReportTests.Thrown()", files["exceptions.txt"]);
    }

    private static Exception Thrown()
    {
        try
        {
            throw new IOException($"The file D:\\Jobs\\{Project}.rvt is locked.");
        }
        catch (IOException ex)
        {
            return ex;
        }
    }

    [Fact]
    public void Logs_LoseTokensNamesOfUserAndComputerAndTypedText_AndKeepTheRest()
    {
        const string Token = "123456789:" + "AAHdqTcvCH1vGWJxfSeofSAs0K5PALDsaw0"; // invented, in two parts so that no scanner takes it for a real one
        Call("ui_type", "{\"ref\":\"e5\",\"text\":\"S3cret-Pw\"}", "INVALID_STATE", "The field holds \"S3\", wanted \"S3cret-Pw\".");
        Call("ui_keys", "{\"keys\":\"ctrl+s\"}");
        Call("ui_run_script", "{\"script\":\"{ \\\"steps\\\": [\\\"S3cret-Pw\\\"] }\",\"vars\":{\"pw\":\"S3cret-Pw\"}}");
        Call("ui_run_script", "{\"vars\":{\"pw\":\"S3cret-Pw\",…"); // long arguments are clipped in the log
        Call("doc_open", $"{{\"path\":\"C:\\\\Users\\\\{User}\\\\Desktop\\\\{Project}.rvt\"}}");
        LogFiles.Write(_paths, "gateway", $"Telegram https://api.telegram.org/bot{Token}/getMe failed; {{\"user\":\"{User}\",\"machine\":\"{Environment.MachineName}\"}} C:/Users/{User}/x, c:\\USERS\\{User}\\y, C:\\Users\\{User}2\\z");

        var files = Read(_report.Create(new ReportRequest(FailedRun: false)));
        var audit = files[$"audit/{Now:yyyyMMdd}.jsonl"];
        var log = files[$"logs/gateway-{Now:yyyyMMdd}.log"];

        Assert.All(files.Values, text => Assert.DoesNotContain("S3cret-Pw", text));
        Assert.All(files.Values, text => Assert.DoesNotContain(Token, text));
        Assert.Contains("[9 characters]", audit);
        Assert.Contains("The field holds", audit);
        Assert.Contains("%USERPROFILE%", audit);
        Assert.Contains(Project, audit); // the owner is told that names of files and projects stay
        Assert.Contains("[telegram token]", log);
        Assert.Contains("\"user\":\"[hidden]\",\"machine\":\"[hidden]\"", log);
        Assert.Contains("%USERPROFILE%/x, %USERPROFILE%\\y", log);
        Assert.Contains($"\\{User}2\\z", log); // another user whose name only begins the same way
        var lines = audit.Split('\n', StringSplitOptions.RemoveEmptyEntries);
        Assert.Equal(5, lines.Length);
        Assert.All(lines, l => JsonDocument.Parse(l).Dispose());
    }

    /// <summary>The reason of a failed call repeats the typed text: clipped, reformatted by the field, or cut off with the rest.</summary>
    [Fact]
    public void WhatWasTyped_IsNotInTheReasonOfAFailureEither()
    {
        const string Typed = "S3cret 12 Nguyen Trai, floor 5, room 501, phone 0900 000 000, deliver before nine in the morning";
        Call("ui_type", GatewayJson.Serialize(new { selector = "id=1", text = Typed }), "CONFLICT", $"Set the value of Edit \"Address\" but it reads \"\" (wanted \"{Typed[..79]}…\"): the control reformatted it.");
        Call("ui_type", GatewayJson.Serialize(new { text = "S3cret-1234567890" }), "CONFLICT", "Typed into Edit \"Pin\" but the value reads \"S3cret-123\".");
        Call("ui_type", GatewayJson.Serialize(new { text = Typed }), "CONFLICT", "Set the value of Edit \"Address\" but it reads \"\" (wanted \"S3cret 12 Ng…");
        Call("ui_type", "{\"text\":\"S3cret 12 Nguyen Tr…", "CONFLICT", "Typed into Edit 'S3cret 12");
        Call("ui_run_script", "{\"script_path\":\"login.json\"}", "CONFLICT", "Step 3 (type id=1 text='S3cret-1') failed.");
        Call("ui_run_script", "{\"script_path\":\"login.json\",\"vars\":\"{\\\"pw\\\":\\\"S3cret-1\\\"}\"}"); // the tool takes them as JSON text too
        Call("ui_run_script", "{\"vars\":{\"pins\":[\"S3cret-1\",{\"x\":\"S3cret-2\"}]}}");
        Call("ui_run_script", "{\"script\":{\"steps\":[{\"action\":\"click\",\"selector\":\"id=OK\"},{\"action\":\"type\",\"text\":\"S3cret-1\"}]}}");
        Call("ui_keys", "{\"keys\":[\"S3cret-1\"]}");
        Call("ui_expect", "{\"selector\":\"id=1\",\"text\":\"S3cret-1\"}", "CONFLICT", "Expected \"S3cret-1\" but it reads \"S3cret\".");
        Call("ui_type", "{\"text\":7788990}", "NOT_READY", "Edit is disabled.");
        Call("ui_type", "{\"text\":\"S3cret-1\",\"text\":\"S3cret-2\"}");

        var audit = Read(_report.Create(new ReportRequest(FailedRun: false)))[$"audit/{Now:yyyyMMdd}.jsonl"];

        Assert.DoesNotContain("S3cret", audit);
        Assert.DoesNotContain("7788990", audit);
        Assert.Contains("Set the value of Edit [", audit);
        Assert.Contains("the control reformatted it.", audit);
        Assert.Contains("Edit is disabled.", audit);
        Assert.Contains("login.json", audit);
        Assert.Contains("id=OK", audit);
        Assert.Contains("[a line that could not be read]", audit);
    }

    /// <summary>jsmith, whose profile folder is jsmith.CONTOSO, on the computer BIM-PC07 of the domain CONTOSO.</summary>
    [Theory]
    [InlineData(@"opened C:\Users\jsmith.CONTOSO\Desktop\a.rvt", @"opened %USERPROFILE%\Desktop\a.rvt")]
    [InlineData(@"opened C:\Users\JSMITH~1.CON\a.rvt", @"opened %USERPROFILE%.CON\a.rvt")]
    [InlineData(@"/c/Users/jsmith/a.rvt", "/c/Users/[hidden]/a.rvt")]
    [InlineData(@"\\bim-pc07\Jobs\a.rvt", @"\\[hidden]\Jobs\a.rvt")]
    [InlineData(@"D:\Jobs\Tower_jsmith.rvt", @"D:\Jobs\Tower_[hidden].rvt")]
    [InlineData(@"CONTOSO\jsmith may not write", @"[hidden]\[hidden] may not write")]
    [InlineData(@"{""note"":""first line\njsmith wrote the second""}", @"{""note"":""first line\n[hidden] wrote the second""}")]
    [InlineData(@"{""args"":""{\""choice\"":\""Retry\"",\""answered_by\"":\""Ann \\\""AK\\\"" Lee\"",\""via\"":\""phone\""}""}", @"{""args"":""{\""choice\"":\""Retry\"",\""answered_by\"":\""[hidden]\"",\""via\"":\""phone\""}""}")]
    [InlineData(@"{ ""user"": ""x"", ""machine"": """" }", @"{ ""user"": ""[hidden]"", ""machine"": ""[hidden]"" }")]
    [InlineData("approved via telegram by owner (telegram: Ann Lee)", "approved via telegram by owner (telegram: [hidden])")]
    [InlineData("'Save' -> 'No' (answered on Telegram by annlee77) at once", "'Save' -> 'No' (answered on Telegram by [hidden]) at once")]
    [InlineData("jsmithson and BIM-PC071 are others", "jsmithson and BIM-PC071 are others")]
    public void NamesOfThePersonAndTheComputer_AreHidden_InEveryForm(string line, string expected) =>
        Assert.Equal(expected, new ReportMask(["jsmith", "jsmith.CONTOSO"], ["BIM-PC07", "CONTOSO"]).Line(line));

    [Fact]
    public void ANameWithAccents_IsHidden_AlsoTheWayJsonWritesIt()
    {
        var mask = new ReportMask(["Nguyễn Văn A"], []);
        var plain = @"D:\Nguyễn Văn A\a.rvt";
        var once = JsonSerializer.Serialize(plain);
        Assert.DoesNotContain("ễ", once);

        Assert.Equal(@"D:\[hidden]\a.rvt", mask.Line(plain));
        Assert.Equal(JsonSerializer.Serialize(@"D:\[hidden]\a.rvt"), mask.Line(once));
        Assert.Equal(JsonSerializer.Serialize(JsonSerializer.Serialize(@"D:\[hidden]\a.rvt")).Length, mask.Line(JsonSerializer.Serialize(once)).Length);
    }

    /// <summary>The report of a run is a web page, where à stands as &amp;#224; and an apostrophe as &amp;#39;.</summary>
    [Theory]
    [InlineData("Hoàng")]
    [InlineData("André")]
    [InlineData("O'Brien")]
    [InlineData("R&D")]
    [InlineData("Phương")]
    public void AName_IsHidden_AlsoTheWayAWebPageWritesIt(string user)
    {
        var line = System.Net.WebUtility.HtmlEncode($@"C:\Users\{user}\a.rvt, D:\Jobs\Tower_{user}.rvt, {user}");

        Assert.Equal(@"%USERPROFILE%\a.rvt, D:\Jobs\Tower_[hidden].rvt, [hidden]", new ReportMask([user], []).Line(line));
    }

    /// <summary>"admin" says nothing about anybody, and hiding "server" would make holes in every log.</summary>
    [Fact]
    public void ANameThatIsAnOrdinaryWord_Stays_ExceptAsTheProfileFolder()
    {
        var mask = new ReportMask(["admin", "an"], ["SERVER"]);

        Assert.Equal("an admin of the server", mask.Line("an admin of the server"));
        Assert.Equal(@"%USERPROFILE%\a.rvt, %USERPROFILE%\b.rvt", mask.Line(@"C:\Users\Admin\a.rvt, C:\Users\an\b.rvt"));
    }

    [Fact]
    public void TheNewestRunThatDidNotPass_IsTaken_WithTheCallsMadeDuringIt()
    {
        Run("FAIL", "first");
        var failed = Run("ERROR", "second");
        Run("PASS", "third");
        var started = JsonDocument.Parse(File.ReadAllText(Path.Combine(failed, "run.json"))).RootElement.GetProperty("started_at").GetDateTimeOffset();

        // Runs of older versions carry the whole audit log of the day.
        string Line(string tool, TimeSpan after) => JsonSerializer.Serialize(new { at = started + after, tool, ok = true });
        Directory.CreateDirectory(Path.Combine(failed, "logs"));
        File.WriteAllLines(Path.Combine(failed, "logs", "audit.jsonl"),
            [Line("long_before", TimeSpan.FromMinutes(-5)), Line("starts_it", TimeSpan.FromSeconds(-1)), Line("in_it", TimeSpan.FromSeconds(1)), "{\"at\":\"20", Line("long_after", TimeSpan.FromMinutes(5))]);

        var files = Read(_report.Create(new ReportRequest(Logs: false)));

        Assert.Contains("# second ERROR", files["run/report.md"]);
        Assert.Contains("starts_it", files["run/logs/audit.jsonl"]);
        Assert.Contains("in_it", files["run/logs/audit.jsonl"]);
        Assert.DoesNotContain("long_", files["run/logs/audit.jsonl"]);
    }

    /// <summary>The program that ran it was stopped or crashed, so nobody wrote a result.</summary>
    [Fact]
    public void ARunThatNeverEnded_CountsAsFailed_WhenItsProgramIsGone()
    {
        void Unfinished(string name, TimeSpan ago, bool scenario)
        {
            var run = new RevitAgent.Core.RunStore.RunStore(_paths, new GatewayPolicy()).CreateRun(name);
            if (scenario)
            {
                File.WriteAllText(Path.Combine(run.ScenarioDir, "scenario.yaml"), "name: " + name);
            }

            var file = Path.Combine(run.FolderPath, "run.json");
            var json = JsonNode.Parse(File.ReadAllText(file))!;
            json["started_at"] = (DateTimeOffset.Now - ago).ToString("O");
            File.WriteAllText(file, json.ToJsonString());
        }

        Unfinished("runs now", TimeSpan.Zero, scenario: true);
        Unfinished("files of an AI", TimeSpan.FromDays(1), scenario: false); // such a folder never gets a result
        Assert.Null(_report.LastFailedRun());

        Unfinished("died", TimeSpan.FromDays(2), scenario: true);
        Assert.Equal("died", _report.LastFailedRun()!.Scenario);
        Assert.Null(new ProblemReport(_paths, NoRevit(), allRunsBegan: DateTimeOffset.MinValue).LastFailedRun()); // the Shim, while a dashboard is at work
        Assert.Contains("run/scenario/scenario.yaml", Read(_report.Create(new ReportRequest(Logs: false))).Keys);
    }

    /// <summary>A run in which Revit crashed holds a copy of Revit's journal: the computer, its network, other models.</summary>
    [Fact]
    public void RevitsOwnLog_IsLeftOut_AndNamed()
    {
        var logs = Path.Combine(Run("ERROR"), "logs");
        File.WriteAllText(Path.Combine(logs, "journal.0099.txt"), "Additional IP address/name found for host " + Environment.MachineName);
        File.WriteAllText(Path.Combine(logs, "bridge.log"), "x");

        var made = _report.Create(new ReportRequest());

        var files = Read(made);
        Assert.Equal(new LeftOut("run/logs/journal.0099.txt", LeftOutReason.RevitJournal), Assert.Single(made.LeftOut));
        Assert.DoesNotContain("run/logs/journal.0099.txt", files.Keys);
        Assert.Contains("run/logs/bridge.log", files.Keys);
        Assert.Contains("journal.0099.txt (Revit's own log", files["summary.txt"]);
    }

    [Fact]
    public void TheNamesOfTheFiles_DoNotTellTheNameOfThePerson()
    {
        var run = Run("FAIL");
        File.WriteAllText(Path.Combine(run, "evidence", $"Tower_{User} - Floor Plan.png"), "picture");
        File.WriteAllText(Path.Combine(run, "evidence", $"{User}.md"), "x");

        var files = Read(_report.Create(new ReportRequest(Logs: false)));

        Assert.All(files, f => Assert.DoesNotContain(User, f.Key + f.Value, StringComparison.OrdinalIgnoreCase));
        Assert.Equal("picture", files["run/evidence/Tower_[hidden] - Floor Plan.png"]);
    }

    /// <summary>The box measures the facts each time it opens.</summary>
    [Fact]
    public void AVeryLongLogLine_DoesNotHoldItUp()
    {
        LogFiles.Write(_paths, "gateway", "x\n   at the door " + string.Concat(Enumerable.Repeat("in the wall of the room on the second floor of the house, ", 10_000)));

        var time = System.Diagnostics.Stopwatch.StartNew();
        Assert.NotEqual(0, _report.Measure(ReportPart.Facts));
        Assert.InRange(time.Elapsed, TimeSpan.Zero, TimeSpan.FromSeconds(5)); // it was half a minute
    }

    [Fact]
    public void ModelsAndSettings_AreNeverTaken()
    {
        var run = Run("FAIL");
        File.WriteAllText(Path.Combine(run, "tower.rvt"), "model");
        File.WriteAllText(Path.Combine(run, "tower.ifc"), "model");
        File.WriteAllText(Path.Combine(_paths.ConfigDir, "telegram.json"), "{}");
        File.WriteAllText(Path.Combine(_paths.Root, "appsettings.enc"), "x");

        var names = Read(_report.Create(new ReportRequest())).Keys;

        Assert.DoesNotContain(names, n => n.Contains("tower", StringComparison.Ordinal) || n.Contains("telegram", StringComparison.Ordinal) || n.Contains("appsettings", StringComparison.Ordinal));
    }

    [Fact]
    public void OldPicturesOfALongRun_AreLeftOut_AndNamed()
    {
        var run = Run("FAIL");
        var evidence = Directory.CreateDirectory(Path.Combine(run, "evidence")).FullName;
        for (var i = 0; i < 4; i++)
        {
            var picture = Path.Combine(evidence, $"{i}.png");
            File.WriteAllBytes(picture, new byte[5 * 1024 * 1024]);
            File.SetLastWriteTimeUtc(picture, DateTime.UtcNow.AddMinutes(i));
        }

        var made = _report.Create(new ReportRequest(Logs: false));

        Assert.Equal(["run/evidence/2.png", "run/evidence/3.png"], Read(made).Keys.Where(k => k.EndsWith(".png", StringComparison.Ordinal)).Order());
        Assert.Equal("2 older pictures of the run", Assert.Single(made.LeftOut).ToString());
    }

    [Fact]
    public void AFileThatCannotBeRead_IsNamed_AndTheRestIsMade()
    {
        var locked = Path.Combine(_paths.Root, "locked.xlsx");
        File.WriteAllText(locked, "x");
        using var held = new FileStream(locked, FileMode.Open, FileAccess.ReadWrite, FileShare.None);

        var made = _report.Create(new ReportRequest("x", [locked, Path.Combine(_paths.Root, "gone.png")]));

        Assert.Equal(["files/locked.xlsx (cannot be read)", "files/gone.png (not there)"], made.LeftOut.Select(l => l.ToString()));
        Assert.Contains("files/locked.xlsx (cannot be read)", Read(made)["summary.txt"]);
    }

    [Fact]
    public void TwoFilesWithTheSameName_AndVeryLongNames_StayApart()
    {
        string Make(string folder, string name)
        {
            var file = Path.Combine(Directory.CreateDirectory(Path.Combine(_paths.Root, folder)).FullName, name);
            File.WriteAllText(file, folder);
            return file;
        }

        var made = _report.Create(new ReportRequest(Files: [Make("a", "log.txt"), Make("b", "log.txt"), Make("a", new string('n', 150) + ".txt"), Make("b", new string('n', 150) + ".txt")]));
        var files = Read(made).Where(f => f.Key.StartsWith("files/", StringComparison.Ordinal)).ToArray();

        Assert.Equal(["a", "b", "a", "b"], files.Select(f => f.Value));
        Assert.Equal(["files/log.txt", "files/log-2.txt"], files.Take(2).Select(f => f.Key));
        Assert.All(files, f => Assert.InRange(f.Key.Length, 1, 130));
        Assert.All(files, f => Assert.EndsWith(".txt", f.Key));
    }

    [Fact]
    public void OddFileNames_DoNotStopTheReport()
    {
        var smile = char.ConvertFromUtf32(0x1F600);
        string[] names = ["Error at 10.35 " + new string('x', 125), "a." + new string('b', 130), new string('n', 114) + smile + smile + smile + ".png", new string('n', 115) + smile + smile + smile + ".png"];
        var files = names.Select(n => Path.Combine(_paths.Root, n)).ToArray();
        Array.ForEach(files, f => File.WriteAllText(f, "x"));

        var made = _report.Create(new ReportRequest(Files: files, Logs: false));

        Assert.Empty(made.LeftOut);
        Assert.Equal(4, Read(made).Count(f => f.Key.StartsWith("files/", StringComparison.Ordinal) && f.Value == "x"));
    }

    [Fact]
    public void TwoReportsInOneMinute_DoNotReplaceEachOther()
    {
        var first = _report.Create(new ReportRequest("one"));
        var second = _report.Create(new ReportRequest("two"));

        Assert.EndsWith("0914-2.zip", second.File);
        Assert.Contains("one", Read(first)["summary.txt"]);
        Assert.Contains("two", Read(second)["summary.txt"]);
    }

    [Fact]
    public void ALogThatAnotherProgramIsWriting_IsReadAnyway()
    {
        LogFiles.Write(_paths, "gateway", "before");
        using var writer = new FileStream(Path.Combine(_paths.LogDir, $"gateway-{Now:yyyyMMdd}.log"), FileMode.Append, FileAccess.Write, FileShare.Read);

        Assert.Contains("before", Read(_report.Create(new ReportRequest()))[$"logs/gateway-{Now:yyyyMMdd}.log"]);
    }

    [Fact]
    public void Measure_SaysHowLargeEachPartIs_AndZeroWhenThereIsNone()
    {
        Assert.InRange(_report.Measure(ReportPart.Facts), 100, 10_000);
        Assert.Equal(0, _report.Measure(ReportPart.FailedRun));

        Run("PASS");
        Assert.Equal(0, _report.Measure(ReportPart.FailedRun));

        var run = Run("BLOCKED");
        File.WriteAllBytes(Path.Combine(run, "shot.png"), System.Security.Cryptography.RandomNumberGenerator.GetBytes(200_000));
        Assert.InRange(_report.Measure(ReportPart.FailedRun), 200_000, 230_000);
        Assert.Empty(Directory.GetFiles(_paths.ReportsDir));
    }

    [Fact]
    public void ThreeDaysOfLogsAreTaken_NotTheWholeHistory()
    {
        for (var day = 0; day < 5; day++)
        {
            foreach (var file in new[] { Path.Combine(_paths.AuditDir, $"2026120{day}.jsonl"), Path.Combine(_paths.LogDir, $"gateway-2026120{day}.log") })
            {
                File.WriteAllText(file, "{}\n");
                File.SetLastWriteTimeUtc(file, new DateTime(2026, 12, 1 + day, 0, 0, 0, DateTimeKind.Utc));
            }
        }

        var names = Read(_report.Create(new ReportRequest(FailedRun: false))).Keys.Where(k => k.Contains('/')).Order(StringComparer.Ordinal);

        Assert.Equal(["audit/20261202.jsonl", "audit/20261203.jsonl", "audit/20261204.jsonl", "logs/gateway-20261202.log", "logs/gateway-20261203.log", "logs/gateway-20261204.log"], names);
    }

    // ---------------------------------------------------------------- RevitAgent.Shim.exe report

    private (int Exit, JsonElement Json) Command(params string[] args)
    {
        var output = new StringWriter();
        var exit = ReportCommand.Run(args, _report, output);
        var line = output.ToString().Trim();
        Assert.All(line, c => Assert.InRange(c, ' ', '~')); // one line, and the same in every console code page
        return (exit, JsonDocument.Parse(line).RootElement.Clone());
    }

    [Fact]
    public void TheCommand_MakesTheSameZip_AndPrintsWhereItIs()
    {
        Run("FAIL");
        var file = Path.Combine(_paths.Root, "ảnh.png");
        File.WriteAllText(file, "x");

        var (exit, json) = Command("--text", "không mở được", "--file", file, "--file", @"C:\nowhere\x.txt", "--no-run");

        Assert.Equal(ReportCommand.ExitMade, exit);
        var made = json.GetProperty("file").GetString()!;
        var zip = Read(new ReportResult(made, 0, []));
        Assert.Equal(new FileInfo(made).Length, json.GetProperty("bytes").GetInt64());
        Assert.Equal("files/x.txt (not there)", Assert.Single(json.GetProperty("left_out").EnumerateArray()).GetString());
        Assert.Contains("không mở được", zip["summary.txt"]);
        Assert.Contains("files/ảnh.png", zip.Keys);
        Assert.DoesNotContain(zip.Keys, k => k.StartsWith("run/", StringComparison.Ordinal));
    }

    [Theory]
    [InlineData("--nonsense")]
    [InlineData("--text")]
    [InlineData("--file")]
    [InlineData("--file", "")]
    public void TheCommand_RefusesWhatItDoesNotKnow_AndMakesNothing(string argument, params string[] more)
    {
        var (exit, json) = Command(["--no-logs", argument, .. more]);

        Assert.Equal(ReportCommand.ExitInvalid, exit);
        Assert.Contains(argument, json.GetProperty("error").GetString());
        Assert.Empty(Directory.GetFiles(_paths.ReportsDir));
    }

    [Fact]
    public void TheCommand_SaysWhyThereIsNoZip()
    {
        Directory.CreateDirectory(Path.Combine(_paths.ReportsDir, "revitagent-report-2026-12-25-0914.zip.part")); // in the way

        var (exit, json) = Command();

        Assert.Equal(ReportCommand.ExitFailed, exit);
        Assert.NotEmpty(json.GetProperty("error").GetString()!);
        Assert.Empty(Directory.GetFiles(_paths.ReportsDir, "*.zip"));
    }

    [Fact]
    public void Help_IsPrintedAsText()
    {
        var output = new StringWriter();
        Assert.Equal(0, ReportCommand.Run(["--help"], _report, output));
        Assert.Contains("--no-logs", output.ToString());
    }
}
