using System.IO;
using System.Text.Json;
using RevitAgent.Core;
using RevitAgent.Core.Policy;
using RevitAgent.Core.RunStore;
using RevitAgent.Core.RunStore.Tools;
using RevitAgent.Core.Sandbox;
using RevitAgent.Core.Scenario;
using RevitAgent.Core.Tools;

namespace RevitAgent.Tests.Scenarios;

public class ReportedBugTests
{
    private const string Checks = "\nchecks:\n  - id: C1\n    title: t\n    expect: e\n";

    private static (RevitAgent.Core.RunStore.RunStore Store, AgentPaths Paths) Store()
    {
        var paths = new AgentPaths(TestGateway.NewTempDir("revitagent_home_"));
        return (new RevitAgent.Core.RunStore.RunStore(paths, new GatewayPolicy()), paths);
    }

    private static Task<ToolResult> Run(IGatewayTool tool, object args) =>
        tool.ExecuteAsync(new ToolCall(tool.Name, JsonSerializer.SerializeToElement(args)), CancellationToken.None);

    private static int PassCount(RevitAgent.Core.RunStore.RunStore store) =>
        JsonSerializer.SerializeToElement(Assert.Single(store.ListRuns(new RunFilter())).Counts).GetProperty("PASS").GetInt32();

    [Fact]
    public void RunList_KeepsCounts_OfARunWithoutRevit_FromTheIndexAndFromTheFolder()
    {
        var (store, _) = Store();
        var run = store.CreateRun("no-revit", "agent", "scenario_run");
        store.FinishRun(run.FolderPath, new RunFinishInfo { EndedAt = run.StartedAt.AddSeconds(1), Verdict = "PASS", Counts = new Dictionary<string, int> { ["PASS"] = 2 } });
        Assert.Contains("\"revit_version\":null", File.ReadAllText(store.IndexFilePath).Replace(" ", ""));

        Assert.Equal(2, PassCount(store));
        File.Delete(store.IndexFilePath);
        Assert.Equal(2, PassCount(store));
    }

    [Fact]
    public void SandboxList_ContainsMatchesTheIdToo()
    {
        var (store, paths) = Store();
        var sandbox = new SandboxService(paths, new GatewayPolicy(), store);
        var alpha = sandbox.CreateRun("alpha");
        sandbox.CreateRun("beta");

        Assert.Equal(alpha.RunId, Assert.Single(sandbox.ListRuns(10, alpha.RunId)).RunId);
        Assert.Equal(alpha.RunId, Assert.Single(sandbox.ListRuns(10, "ALPH")).RunId);
        Assert.Equal(2, sandbox.ListRuns(10).Count);
        Assert.Single(sandbox.ListRuns(1));
        Assert.Empty(sandbox.ListRuns(10, "no-such-run"));
    }

    [Fact]
    public async Task ScenarioListRuns_ShowsOnlyScenarioRuns_WithTheirError()
    {
        var (store, paths) = Store();
        new SandboxService(paths, new GatewayPolicy(), store).CreateRun("just-a-sandbox");
        var run = store.CreateRun("audit", "agent", "scenario_run");
        File.WriteAllText(Path.Combine(run.FolderPath, "run-info.json"), """{ "runner": "scenario_run", "error": "Revit did not start" }""");
        store.FinishRun(run.FolderPath, new RunFinishInfo { EndedAt = run.StartedAt.AddSeconds(1), Verdict = "ERROR" });

        var result = await Run(new ScenarioListRunsTool(paths, store), new { });
        var json = result.Structured!.Value;

        Assert.Equal(1, json.GetProperty("total").GetInt32());
        Assert.Equal("Revit did not start", json.GetProperty("runs")[0].GetProperty("error").GetString());
    }

    [Theory]
    [InlineData("from", "yesterday-ish")]
    [InlineData("to", "2026-13-45")]
    public async Task RunsList_RefusesADateItCannotRead(string argument, string value)
    {
        var (store, _) = Store();
        var ex = await Assert.ThrowsAsync<GatewayException>(() => Run(new RunsListTool(store), new Dictionary<string, string> { [argument] = value }));
        Assert.Contains(argument, ex.Message);
    }

    [Fact]
    public async Task RunsList_StillTakesADateAndAnEmptyValue()
    {
        var (store, _) = Store();
        store.CreateRun("today");
        var result = await Run(new RunsListTool(store), new { from = "2000-01-01", to = "" });
        Assert.False(result.IsError);
    }

    [Theory]
    [InlineData("true", 1)]
    [InlineData("'true'", 1)]
    [InlineData("\"True\"", 1)]
    [InlineData("false", 0)]
    [InlineData("'false'", 0)]
    public async Task Validate_DocCloseSave_AlsoAsText(string save, int errors)
    {
        await using var host = new ScenarioHost();
        var dir = ScenarioHost.NewScenario("demo", ("scenario.yaml", $"name: demo\nsteps:\n  - tool: doc_close\n    args: {{ save: {save} }}{Checks}"));

        Assert.Equal(errors, ScenarioValidator.Validate(dir, host.Registry).Errors.Count(e => e.Code == "tool-forbidden"));
    }

    [Theory]
    [InlineData("1e999")]
    [InlineData("-1e999")]
    public async Task Validate_AHugeNumber_IsNotAnInternalError(string number)
    {
        await using var host = new ScenarioHost();
        var dir = ScenarioHost.NewScenario("demo", ("scenario.yaml", $"name: demo\nsteps:\n  - tool: model_query_elements\n    args: {{ limit: {number} }}{Checks}"));

        var v = ScenarioValidator.Validate(dir, host.Registry);

        Assert.NotNull(v);
        Assert.Equal(number, ScenarioLoader.Load(dir).Scenario!.Steps[0].Args["limit"]!.GetValue<string>());
        Assert.Equal(1e308, ScenarioLoader.Parse($"name: d\nsteps:\n  - tool: a\n    args: {{ x: 1e308 }}", dir).Scenario!.Steps[0].Args["x"]!.GetValue<double>());
    }

    [Theory]
    [InlineData("name: demo\nsteps:\n\t- tool: a\n", 3)]
    [InlineData("name: demo\nsteps:\n  - tool: a\n\tname: x\n", 4)]
    [InlineData("name: demo\n\nsteps:\n  - tool: a\n    args:\n\t  x: 1\n", 6)]
    public void Parse_ATabInTheIndentation_NamesItsLine(string yaml, int line)
    {
        var issue = Assert.Single(ScenarioLoader.Parse(yaml, @"C:\tmp\demo").Issues, i => i.Code == "yaml-syntax");

        Assert.Equal(line, issue.Line);
        Assert.Contains($"line {line},", issue.Message);
    }

    [Fact]
    public async Task Validate_CloseInAUiScript_IsForbiddenEvenWithAWindow()
    {
        await using var host = new ScenarioHost();
        var dir = ScenarioHost.NewScenario("demo",
            ("scenario.yaml", $"name: demo\nsteps:\n  - name: c\n    ui: 'ui\\c.json'{Checks}"),
            ("ui/c.json", """{ "steps": [ { "action": "close", "window": "Project Units" } ] }"""));

        Assert.Single(ScenarioValidator.Validate(dir, host.Registry).Errors, e => e.Code == "ui-forbidden");
    }
}
