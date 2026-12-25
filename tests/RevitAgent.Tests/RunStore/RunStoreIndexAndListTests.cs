using System.IO;
using System.Text.Json;
using System.Text.Json.Nodes;
using RevitAgent.Contracts.Protocol;
using RevitAgent.Core;
using RevitAgent.Core.Policy;
using RevitAgent.Core.RunStore;
using RevitAgent.Core.RunStore.Tools;
using RevitAgent.Core.Scenario;
using RevitAgent.Core.Tools;
using Xunit;

namespace RevitAgent.Tests.RunStore;

public class RunStoreIndexAndListTests
{
    private static (RevitAgent.Core.RunStore.RunStore Store, AgentPaths Paths) Create()
    {
        var paths = new AgentPaths(TestGateway.NewTempDir("revitagent_home_"));
        var store = new RevitAgent.Core.RunStore.RunStore(paths, new GatewayPolicy());
        return (store, paths);
    }

    [Fact]
    public void SetTrigger_SaysWhoStartedTheRun_InTheFileAndInTheList()
    {
        var (store, _) = Create();
        var run = store.CreateRun("doors-audit", "agent", "scenario_run"); // sandbox_create_run knows only AI callers
        store.SetTrigger(run.FolderPath, "manual");
        store.FinishRun(run.FolderPath, new RunFinishInfo { EndedAt = run.StartedAt.AddSeconds(5), Verdict = "PASS" });

        Assert.Equal("manual", Assert.Single(store.ListRuns(new RunFilter())).Trigger);
        store.SetTrigger(Path.Combine(run.FolderPath, "data"), "agent"); // no run.json there: nothing is written
        Assert.Empty(Directory.GetFiles(Path.Combine(run.FolderPath, "data")));
    }

    [Fact]
    public void AStoppedRun_IsMarked_InTheIndexAndInTheFolder()
    {
        var (store, _) = Create();
        var run = store.CreateRun("walls", "manual", "scenario_run");
        store.FinishRun(run.FolderPath, new RunFinishInfo { EndedAt = run.StartedAt.AddSeconds(5), Verdict = "ERROR", Stopped = true });
        Assert.True(Assert.Single(store.ListRuns(new RunFilter())).Stopped);

        File.Delete(store.IndexFilePath); // the list then comes from the folders
        Assert.True(Assert.Single(store.ListRuns(new RunFilter())).Stopped);
    }

    [Fact]
    public void FinishRun_UpdatesRunJson_AndAppendsLineToIndexJsonl()
    {
        var (store, _) = Create();
        var run = store.CreateRun("doors-audit", "manual", "test finish");

        // Simulate reports
        File.WriteAllText(Path.Combine(run.FolderPath, "report.html"), "<html><body>Report</body></html>");
        File.WriteAllText(Path.Combine(run.FolderPath, "report.md"), "# Report");

        var ended = run.StartedAt.AddSeconds(15);
        store.FinishRun(run.FolderPath, new RunFinishInfo
        {
            EndedAt = ended,
            Verdict = "PASS",
            Pid = 1234,
            RevitYear = 2024,
            Counts = new { steps = new { total = 3, succeeded = 3 }, rules = new { total = 2, pass = 2 } },
        });

        // 1. run.json updated
        using (var doc = JsonDocument.Parse(File.ReadAllText(Path.Combine(run.FolderPath, RevitAgent.Core.RunStore.RunStore.RunJsonFile))))
        {
            var root = doc.RootElement;
            Assert.Equal("PASS", root.GetProperty("verdict").GetString());
            Assert.True(root.TryGetProperty("ended_at", out var endProp) && endProp.GetString() != null);
            Assert.Equal(2024, root.GetProperty("revit").GetProperty("year").GetInt32());
            Assert.Equal(3, root.GetProperty("counts").GetProperty("steps").GetProperty("total").GetInt32());
        }

        // 2. index.jsonl appended
        Assert.True(File.Exists(store.IndexFilePath));
        var lines = File.ReadAllLines(store.IndexFilePath);
        Assert.Single(lines);
        using (var indexDoc = JsonDocument.Parse(lines[0]))
        {
            var root = indexDoc.RootElement;
            Assert.Equal(run.Id, root.GetProperty("id").GetString());
            Assert.Equal("doors-audit", root.GetProperty("scenario").GetString());
            Assert.Equal("PASS", root.GetProperty("verdict").GetString());
            Assert.Contains(run.Id, root.GetProperty("run_dir").GetString()!);
            Assert.Contains("report.html", root.GetProperty("report_html").GetString()!);
            Assert.Equal(2024, root.GetProperty("revit_version").GetInt32());
        }
    }

    [Fact]
    public void IndexAppend_ToleratesConcurrentWriters()
    {
        var (store, _) = Create();
        var threadCount = 10;
        var runsPerThread = 5;

        Parallel.For(0, threadCount, t =>
        {
            for (var i = 0; i < runsPerThread; i++)
            {
                var run = store.CreateRun($"parallel-{t}-{i}");
                store.FinishRun(run.FolderPath, new RunFinishInfo
                {
                    EndedAt = DateTimeOffset.Now,
                    Verdict = "PASS",
                });
            }
        });

        var lines = File.ReadAllLines(store.IndexFilePath);
        Assert.Equal(threadCount * runsPerThread, lines.Length);
        Assert.All(lines, l =>
        {
            using var doc = JsonDocument.Parse(l);
            Assert.Equal("PASS", doc.RootElement.GetProperty("verdict").GetString());
        });
    }

    [Fact]
    public async Task IndexAppend_WaitsForAnotherWriterThatHoldsTheFile()
    {
        var (store, _) = Create();
        var run = store.CreateRun("busy-index");
        Task finish;
        using (new FileStream(store.IndexFilePath, FileMode.Create, FileAccess.Write, FileShare.Read))
        {
            finish = Task.Run(() => store.FinishRun(run.FolderPath, new RunFinishInfo { EndedAt = DateTimeOffset.Now, Verdict = "PASS" }));
            await Task.Delay(1200); // a slow disk, a virus scan or a queue of other writers
        }

        await finish;
        Assert.Single(File.ReadAllLines(store.IndexFilePath));
    }

    [Fact]
    public async Task RunsListTool_FiltersAndOrdersNewestFirst()
    {
        var (store, _) = Create();

        var t0 = DateTimeOffset.UtcNow.AddMinutes(-30);
        var t1 = DateTimeOffset.UtcNow.AddMinutes(-20);
        var t2 = DateTimeOffset.UtcNow.AddMinutes(-10);

        var r1 = store.CreateRun("wall-check", "manual");
        store.FinishRun(r1.FolderPath, new RunFinishInfo { EndedAt = t0.AddSeconds(10), Verdict = "PASS" });

        var r2 = store.CreateRun("window-check", "schedule");
        store.FinishRun(r2.FolderPath, new RunFinishInfo { EndedAt = t1.AddSeconds(10), Verdict = "FAIL" });

        var r3 = store.CreateRun("wall-inventory", "agent");
        store.FinishRun(r3.FolderPath, new RunFinishInfo { EndedAt = t2.AddSeconds(10), Verdict = "PASS" });

        var listTool = new RunsListTool(store);

        // 1. All runs (newest first: r3, r2, r1)
        var allRes = await listTool.ExecuteAsync(new ToolCall("runs_list", JsonSerializer.SerializeToElement(new { }), "s"), CancellationToken.None);
        var allRuns = allRes.Structured!.Value.GetProperty("runs").EnumerateArray().ToArray();
        Assert.Equal(3, allRuns.Length);
        Assert.Equal(r3.Id, allRuns[0].GetProperty("id").GetString());
        Assert.Equal(r2.Id, allRuns[1].GetProperty("id").GetString());
        Assert.Equal(r1.Id, allRuns[2].GetProperty("id").GetString());

        // 2. Filter by scenario substring "wall"
        var wallRes = await listTool.ExecuteAsync(new ToolCall("runs_list", JsonSerializer.SerializeToElement(new { scenario = "wall" }), "s"), CancellationToken.None);
        var wallRuns = wallRes.Structured!.Value.GetProperty("runs").EnumerateArray().ToArray();
        Assert.Equal(2, wallRuns.Length);
        Assert.Contains(wallRuns, r => r.GetProperty("id").GetString() == r1.Id);
        Assert.Contains(wallRuns, r => r.GetProperty("id").GetString() == r3.Id);

        // 3. Filter by verdict "FAIL"
        var failRes = await listTool.ExecuteAsync(new ToolCall("runs_list", JsonSerializer.SerializeToElement(new { verdict = "FAIL" }), "s"), CancellationToken.None);
        var failRuns = failRes.Structured!.Value.GetProperty("runs").EnumerateArray().ToArray();
        Assert.Single(failRuns);
        Assert.Equal(r2.Id, failRuns[0].GetProperty("id").GetString());

        // 4. Limit = 1
        var limitRes = await listTool.ExecuteAsync(new ToolCall("runs_list", JsonSerializer.SerializeToElement(new { limit = 1 }), "s"), CancellationToken.None);
        var limitRuns = limitRes.Structured!.Value.GetProperty("runs").EnumerateArray().ToArray();
        Assert.Single(limitRuns);
        Assert.Equal(r3.Id, limitRuns[0].GetProperty("id").GetString());
    }

    [Fact]
    public async Task CrashSafety_UnindexedAndInFlightRuns_AreDiscoveredAndListed()
    {
        var (store, _) = Create();

        // Run 1: finished and indexed
        var r1 = store.CreateRun("normal-run");
        store.FinishRun(r1.FolderPath, new RunFinishInfo { EndedAt = DateTimeOffset.Now, Verdict = "PASS" });

        // Run 2: in-flight / crashed (never finished, no index line)
        var r2 = store.CreateRun("crashed-run");

        var listTool = new RunsListTool(store);
        var res = await listTool.ExecuteAsync(new ToolCall("runs_list", JsonSerializer.SerializeToElement(new { }), "s"), CancellationToken.None);
        var runs = res.Structured!.Value.GetProperty("runs").EnumerateArray().ToArray();

        Assert.Equal(2, runs.Length);
        var crashedEntry = runs.Single(r => r.GetProperty("id").GetString() == r2.Id);
        Assert.Equal("RUNNING", crashedEntry.GetProperty("verdict").GetString());
    }

    [Fact]
    public async Task LegacySuiteKey_InRunJsonAndIndex_IsReadAsScenario()
    {
        var (store, _) = Create();

        // Record only in index.jsonl (old "suite" key).
        var indexed = new JsonObject
        {
            ["id"] = "idx-old-1", ["suite"] = "old-indexed", ["verdict"] = "PASS",
            ["started_at"] = DateTimeOffset.UtcNow.AddDays(-3).ToString("O"), ["run_dir"] = "idx-old-1",
        };
        File.WriteAllText(store.IndexFilePath, indexed.ToJsonString() + Environment.NewLine);

        // Crash-style folder with only run.json carrying the old key.
        var dir = Path.Combine(store.RootDir, "2026-01", "2026-01-02", "010203_old-folder_abc123");
        Directory.CreateDirectory(dir);
        var runJson = new JsonObject
        {
            ["id"] = "old-folder-1", ["suite"] = "old-folder", ["verdict"] = "FAIL",
            ["started_at"] = DateTimeOffset.UtcNow.AddDays(-2).ToString("O"),
        };
        File.WriteAllText(Path.Combine(dir, "run.json"), runJson.ToJsonString());

        var runs = store.ListRuns(new RevitAgent.Core.RunStore.RunFilter { Limit = 50 });
        Assert.Contains(runs, r => r.Id == "idx-old-1" && r.Scenario == "old-indexed");
        Assert.Contains(runs, r => r.Scenario == "old-folder");

        var filtered = store.ListRuns(new RevitAgent.Core.RunStore.RunFilter { Scenario = "old-indexed" });
        Assert.Single(filtered);

        var listTool = new RunsListTool(store);
        var res = await listTool.ExecuteAsync(new ToolCall("runs_list", JsonSerializer.SerializeToElement(new { scenario = "old-indexed" }), "s"), CancellationToken.None);
        var row = res.Structured!.Value.GetProperty("runs").EnumerateArray().Single();
        Assert.Equal("old-indexed", row.GetProperty("scenario").GetString());
    }

    [Fact]
    public async Task OldLayoutCompatibility_DiscoversRunsDirectlyUnderRoot()
    {
        var (store, paths) = Create();

        // Create an old-layout folder directly under root: <root>\20261120-031500-old-test\
        var oldRunId = "20261120-031500-old-test";
        var oldDir = Path.Combine(store.RootDir, oldRunId);
        Directory.CreateDirectory(oldDir);
        var oldInfo = new JsonObject
        {
            ["run_id"] = oldRunId,
            ["name"] = "legacy-check",
            ["runner"] = "scenario_run",
            ["suite"] = "legacy-check",
            ["verdict"] = "PASS",
            ["created_at"] = DateTimeOffset.UtcNow.AddDays(-5).ToString("O"),
            ["started"] = DateTimeOffset.UtcNow.AddDays(-5).ToString("O"),
            ["ended"] = DateTimeOffset.UtcNow.AddDays(-5).AddMinutes(2).ToString("O"),
        };
        File.WriteAllText(Path.Combine(oldDir, "run-info.json"), oldInfo.ToJsonString());

        // 1. runs_list discovers it
        var listTool = new RunsListTool(store);
        var res = await listTool.ExecuteAsync(new ToolCall("runs_list", JsonSerializer.SerializeToElement(new { }), "s"), CancellationToken.None);
        var runs = res.Structured!.Value.GetProperty("runs").EnumerateArray().ToArray();

        Assert.Contains(runs, r => r.GetProperty("id").GetString() == oldRunId && r.GetProperty("verdict").GetString() == "PASS");

        // 2. scenario_list_runs also discovers it
        var scenarioListTool = new ScenarioListRunsTool(paths, store);
        var sRes = await scenarioListTool.ExecuteAsync(new ToolCall("scenario_list_runs", JsonSerializer.SerializeToElement(new { scenario = "legacy" }), "s"), CancellationToken.None);
        var sRuns = sRes.Structured!.Value.GetProperty("runs").EnumerateArray().ToArray();
        Assert.Single(sRuns);
        Assert.Equal(oldRunId, sRuns[0].GetProperty("run_id").GetString());

        // 3. runs_get retrieves it
        var getTool = new RunsGetTool(store);
        var gRes = await getTool.ExecuteAsync(new ToolCall("runs_get", JsonSerializer.SerializeToElement(new { run_id = oldRunId }), "s"), CancellationToken.None);
        Assert.Equal(oldRunId, gRes.Structured!.Value.GetProperty("run_id").GetString());
        Assert.Equal(oldDir, gRes.Structured!.Value.GetProperty("run_dir").GetString());
    }

    [Fact]
    public async Task RunsGetTool_ReturnsRunJsonAndFilesWithSizes()
    {
        var (store, _) = Create();
        var run = store.CreateRun("inspect-me");
        File.WriteAllText(Path.Combine(run.FolderPath, "sample.txt"), "hello world 123");
        File.WriteAllBytes(Path.Combine(run.FolderPath, "data", "out.bin"), new byte[] { 1, 2, 3, 4, 5 });

        var getTool = new RunsGetTool(store);
        var res = await getTool.ExecuteAsync(new ToolCall("runs_get", JsonSerializer.SerializeToElement(new { run_id = run.Id }), "s"), CancellationToken.None);

        Assert.Equal(run.Id, res.Structured!.Value.GetProperty("run_id").GetString());
        Assert.Equal(run.FolderPath, res.Structured!.Value.GetProperty("run_dir").GetString());
        Assert.Equal(run.Id, res.Structured!.Value.GetProperty("run").GetProperty("id").GetString());

        var files = res.Structured!.Value.GetProperty("files").EnumerateArray().ToArray();
        Assert.Contains(files, f => f.GetProperty("path").GetString() == "sample.txt" && f.GetProperty("size").GetInt64() == 15);
        Assert.Contains(files, f => f.GetProperty("path").GetString() == Path.Combine("data", "out.bin") && f.GetProperty("size").GetInt64() == 5);
    }
}
