using System.IO;
using System.Text.Json;
using Microsoft.Extensions.DependencyInjection;
using RevitAgent.Core;
using RevitAgent.Core.Audit;
using RevitAgent.Core.Tools;
using RevitAgent.Tests.Host;

namespace RevitAgent.Tests.Reports;

public class LogFilesTests
{
    private readonly AgentPaths _paths = new(TestGateway.NewTempDir("revitagent_home_"));

    private string Log(string program) => Path.Combine(_paths.LogDir, $"{program}-{DateTimeOffset.Now:yyyyMMdd}.log");

    [Fact]
    public void Write_AddsTheMessageAndTheWholeException_ToTheLogOfThatProgramAndDay()
    {
        LogFiles.Write(_paths, "shim", "first");
        LogFiles.Write(_paths, "shim", "second", new InvalidOperationException("outer", new IOException("inner")));

        var lines = File.ReadAllLines(Log("shim"));
        Assert.EndsWith("] first", lines[0]);
        Assert.EndsWith("] second", lines[1]);
        Assert.Contains(lines, l => l.Contains("System.IO.IOException: inner", StringComparison.Ordinal));
        Assert.False(File.Exists(Log("gateway")));
    }

    [Fact]
    public void Write_WaitsForAReaderThatHoldsTheFile_AndGivesUpWithoutAnException()
    {
        FileStream Hold() => new(Log("gateway"), FileMode.Open, FileAccess.Read, FileShare.Read);
        string Text() => File.ReadAllText(Log("gateway"));

        LogFiles.Write(_paths, "gateway", "first");
        using (Hold())
        {
            LogFiles.Write(_paths, "gateway", "lost");
        }

        Assert.DoesNotContain("lost", Text());

        // Write waits for about 80 ms. On a busy machine the reader can let go later than that, so there are several goes.
        for (var go = 0; go < 20 && !Text().Contains("kept", StringComparison.Ordinal); go++)
        {
            var held = Hold();
            var reader = new Thread(() =>
            {
                Thread.Sleep(20);
                held.Dispose();
            });
            reader.Start();
            LogFiles.Write(_paths, "gateway", "kept");
            reader.Join();
        }

        Assert.Contains("kept", Text());
    }

    [Fact]
    public void DeleteOld_TakesLogsAuditFilesAndReportsOfItsOwn_AfterNinetyDays_AndNoRun()
    {
        var now = DateTime.UtcNow;
        string Make(string dir, string name, int daysOld)
        {
            var file = Path.Combine(dir, name);
            Directory.CreateDirectory(Path.GetDirectoryName(file)!);
            File.WriteAllText(file, "x");
            File.SetLastWriteTimeUtc(file, now.AddDays(-daysOld));
            return file;
        }

        string[] old =
        [
            Make(_paths.AuditDir, "20260101.jsonl", 91), Make(_paths.LogDir, "gateway-20260101.log", 91), Make(_paths.LogDir, "shim-20260101.log", 200),
            Make(_paths.ReportsDir, "revitagent-report-2026-01-01-0900.zip", 91), Make(_paths.ReportsDir, "revitagent-report-2026-01-01-0901.zip.part", 91),
        ];
        string[] stay =
        [
            Make(_paths.AuditDir, "20260301.jsonl", 89), Make(_paths.LogDir, "gateway-20260301.log", 0), Make(_paths.LogDir, "bridge-77.log", 200),
            Make(_paths.ReportsDir, "my own copy.zip", 200), Make(_paths.RunsDir, @"2026-01\r1\run.json", 300), Make(_paths.ConfigDir, "telegram.json", 300),
        ];

        Assert.Equal(old.Length, LogFiles.DeleteOld(_paths, now));

        Assert.All(old, f => Assert.False(File.Exists(f), f));
        Assert.All(stay, f => Assert.True(File.Exists(f), f));
        Assert.Equal(0, LogFiles.DeleteOld(_paths, now));
    }

    /// <summary>The audit log held only an error code, so nobody could tell afterwards why a call had failed.</summary>
    [Fact]
    public async Task AFailedCall_LeavesItsReasonInTheAuditLog()
    {
        using var rig = new HostRig(["good", "bad", "long"]);
        rig.Tools["bad"].Handler = _ => ToolResult.Error(GatewayException.NotFound("Element 77 is not in this model."));
        rig.Tools["long"].Handler = _ => ToolResult.Error(GatewayException.NotFound(new string('x', 2_000)));

        await rig.AiCallsAsync("good");
        await rig.AiCallsAsync("bad");
        await rig.AiCallsAsync("long");

        var notes = rig.Audit.Recent().ToDictionary(e => e.Tool, e => e.Note);
        Assert.Null(notes["good"]);
        Assert.Equal("Element 77 is not in this model.", notes["bad"]);
        Assert.Equal(501, notes["long"]!.Length);
        Assert.Equal("Element 77 is not in this model.", rig.Audit.LoadRecent(10).Single(e => e.Tool == "bad").Note); // on disk as well
    }

    /// <summary>What an AI sends as pid may be anything. The tracker used to throw on text, which hid the tool's own answer.</summary>
    [Theory]
    [InlineData("\"abc\"")]
    [InlineData("12.5")]
    [InlineData("null")]
    [InlineData("99999999999")]
    public async Task AStrangePid_ReachesTheTool(string pid)
    {
        using var rig = new HostRig(["any"]);

        await rig.Registry.InvokeAsync("any", JsonDocument.Parse("{\"pid\":" + pid + "}").RootElement, "agent-1", CancellationToken.None);

        Assert.Single(rig.Tools["any"].Calls);
        Assert.True(Assert.Single(rig.Audit.Recent()).Ok);
    }

    [Fact]
    public void AnEventOfTheDashboard_IsAlsoInTheGatewayLog()
    {
        using var sp = new ServiceCollection().AddSingleton(_paths).AddSingleton<AuditLog>().BuildServiceProvider();
        new RevitAgent.Host.Services.AuditLogService(sp.GetRequiredService<AuditLog>()).AddLog("ERROR", "Open Folder", "no such folder");

        Assert.Contains("[ERROR] Open Folder: no such folder", File.ReadAllText(Log("gateway")));
    }
}
