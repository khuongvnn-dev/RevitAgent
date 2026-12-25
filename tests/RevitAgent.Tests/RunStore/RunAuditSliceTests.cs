using System.IO;
using System.Text.Json;
using RevitAgent.Core;
using RevitAgent.Core.Audit;
using RevitAgent.Core.Policy;
using RevitAgent.Core.RunStore;

namespace RevitAgent.Tests.RunStore;

/// <summary>Every run used to get a copy of the whole audit log of the day: 597 MB in 195 runs, nearly all of it about other work.</summary>
public class RunAuditSliceTests
{
    private readonly AgentPaths _paths = new(TestGateway.NewTempDir("revitagent_home_"));

    private void Call(string tool, DateTimeOffset at) =>
        new AuditLog(_paths).Record(new AuditEntry(at, "c", "s", tool, "Read", "{}", true, null, 1));

    [Fact]
    public void ARun_KeepsOnlyTheCallsMadeDuringIt()
    {
        var store = new RevitAgent.Core.RunStore.RunStore(_paths, new GatewayPolicy());
        var run = store.CreateRun("walls", "manual", "scenario_run");
        var ended = run.StartedAt.AddMinutes(2);
        Call("earlier_work", run.StartedAt.AddMinutes(-10));
        Call("scenario_run", run.StartedAt.AddSeconds(-1));
        Call("doc_open", run.StartedAt.AddSeconds(30));
        Call("last_step", ended.AddSeconds(1));
        Call("later_work", ended.AddMinutes(10));

        store.FinishRun(run.FolderPath, new RunFinishInfo { EndedAt = ended, Verdict = "PASS" });

        var kept = File.ReadAllLines(Path.Combine(run.FolderPath, "logs", "audit.jsonl")).Select(l => JsonDocument.Parse(l).RootElement.GetProperty("tool").GetString());
        Assert.Equal(["scenario_run", "doc_open", "last_step"], kept);
    }

    [Fact]
    public void ARunWithoutCalls_GetsNoAuditFile()
    {
        var store = new RevitAgent.Core.RunStore.RunStore(_paths, new GatewayPolicy());
        var run = store.CreateRun("walls", "manual", "scenario_run");
        Call("earlier_work", run.StartedAt.AddHours(-1));

        store.FinishRun(run.FolderPath, new RunFinishInfo { EndedAt = run.StartedAt.AddSeconds(5), Verdict = "PASS" });

        Assert.False(File.Exists(Path.Combine(run.FolderPath, "logs", "audit.jsonl")));
    }

    [Fact]
    public void ARunOverMidnight_KeepsTheCallsOfBothDays()
    {
        var store = new RevitAgent.Core.RunStore.RunStore(_paths, new GatewayPolicy());
        var run = store.CreateRun("nightly", "schedule", "scenario_run");
        var midnight = new DateTimeOffset(run.StartedAt.LocalDateTime.Date.AddDays(1));
        Call("before_midnight", midnight.AddSeconds(-1));
        Call("after_midnight", midnight.AddSeconds(1));

        store.FinishRun(run.FolderPath, new RunFinishInfo { EndedAt = midnight.AddMinutes(1), Verdict = "PASS" });

        Assert.Equal(2, File.ReadAllLines(Path.Combine(run.FolderPath, "logs", "audit.jsonl")).Length);
    }
}
