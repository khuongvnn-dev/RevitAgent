using System.IO;
using System.Text.Json;
using System.Text.Json.Nodes;
using RevitAgent.Core.Scenario;

namespace RevitAgent.Tests.Scenarios;

/// <summary><c>{step:name.path}</c>: substitution, validation, the run and the recorder's use of it.</summary>
public class StepReferenceTests
{
    private static ScenarioVariables Variables()
    {
        var vars = new ScenarioVariables(@"C:\tasks\t");
        vars.SetStepResult("make", JsonNode.Parse("""{ "view_id": 1716449, "name": "A {pid}", "elements": [ { "id": 7 }, { "id": 8 } ], "new_ids": [9, 10], "none": null }"""), succeeded: true);
        vars.SetStepResult("1. read", JsonNode.Parse("""{ "id": 3 }"""), succeeded: true);
        vars.SetStepResult("broke", JsonNode.Parse("""{ "id": 4 }"""), succeeded: false);
        return vars;
    }

    [Fact]
    public void Expand_KeepsTheJsonValue_OfAWholeReference_AndWritesTextInsideAString()
    {
        var args = (JsonObject)JsonNode.Parse("""
            { "view_id": "{step:make.view_id}", "ids": "{step:make.new_ids}", "nested": [ { "ids": [ "{step:make.elements[1].id}" ] } ],
              "dotted": "{step:1. read.id}", "text": "view {step:make.view_id} of {step:make.name}", "list": "ids={step:make.new_ids}" }
            """)!;

        var x = Variables().ExpandArgs(args);

        Assert.Equal(
            """{"view_id":1716449,"ids":[9,10],"nested":[{"ids":[8]}],"dotted":3,"text":"view 1716449 of A {pid}","list":"ids=[9,10]"}""",
            x.ToJsonString());
    }

    [Theory]
    [InlineData("{step:later.id}", "step 'later' has not run")]
    [InlineData("{step:broke.id}", "step 'broke' did not succeed")]
    [InlineData("{step:make.missing}", "no value at 'missing'")]
    [InlineData("{step:make.elements[2].id}", "no value at 'elements[2]'")]
    [InlineData("{step:make.view_id.id}", "no value at 'view_id.id'")]
    [InlineData("{step:make.none}", "no value at 'none'")]
    [InlineData("{step:make}", "not a valid step reference")]
    public void Expand_WithoutTheValue_NamesThePlaceholderAndWhatIsMissing(string reference, string expected)
    {
        var ex = Assert.Throws<InvalidOperationException>(() => Variables().ExpandArgs(new JsonObject { ["id"] = reference }));

        Assert.Contains(reference, ex.Message);
        Assert.Contains(expected, ex.Message);
    }

    [Theory]
    [InlineData("{step:make.view_id}", null)]
    [InlineData("{step:make.elements[0].id}", null)]
    [InlineData("{step:nope.view_id}", "variable-step")]
    [InlineData("{step:use.view_id}", "variable-step")]
    [InlineData("{step:after.view_id}", "variable-step")]
    [InlineData("{step:make}", "variable-syntax")]
    [InlineData("{step:make.elements[x]}", "variable-syntax")]
    [InlineData("{step:make.view_id", "variable-syntax")]
    public async Task Validate_AcceptsOnlyAWellFormedReferenceToAnEarlierStep(string reference, string? code)
    {
        await using var host = new ScenarioHost();
        var dir = ScenarioHost.NewScenario("refs", ("scenario.yaml", $$"""
            name: refs
            steps:
              - name: make
                tool: schedule_create
              - name: use
                tool: echo
                args: { list: ['{{reference}}'] }
              - name: after
                tool: schedule_create
            checks:
              - id: C1
                title: ran
                expect: 'step_ok(use)'
            """));

        var issues = ScenarioValidator.Validate(dir, host.Registry).Issues;

        Assert.Equal(code is null ? [] : new[] { code }, issues.Select(i => i.Code));
        Assert.All(issues, i => Assert.Equal(IssueSeverity.Error, i.Severity));
    }

    [Fact]
    public async Task Run_AStepThatUsesAFailedStep_DoesNotCallItsTool()
    {
        await using var host = new ScenarioHost();
        var dir = ScenarioHost.NewScenario("refs", ("scenario.yaml", """
            name: refs
            steps:
              - name: make
                tool: fail_tool
                on_error: continue
              - name: use
                tool: echo
                args: { model: '{step:make.view_id}' }
            checks:
              - id: C1
                title: ran
                expect: 'step_ok(use)'
            """));

        var s = await host.CallOkAsync("scenario_run", new { scenario_dir = dir, pid = FakeRevit.ExistingPid });

        Assert.Equal("ERROR", s.GetProperty("verdict").GetString());
        Assert.Equal(0, host.Revit.Count("echo"));
        var message = s.GetProperty("failed_steps").EnumerateArray().Last().GetProperty("message").GetString()!;
        Assert.Contains("{step:make.view_id}", message);
        Assert.Contains("did not succeed", message);
    }

    [Fact]
    public async Task RecordExportReplay_UsesTheIdsOfTheReplay_AndKeepsIdsThatExisted()
    {
        await using var host = new ScenarioHost();
        var pid = FakeRevit.ExistingPid;
        await host.CallOkAsync("recorder_start");
        await host.CallOkAsync("model_query_elements", new { pid, category = "Levels" }); // shows the ids 1, 2 and 3
        host.Revit.LastId = 2; // the next created id is 3, which the read above already showed
        await host.CallOkAsync("schedule_create", new { pid, name = "old" });
        host.Revit.LastId = 1000;
        await host.CallOkAsync("schedule_create", new { pid, name = "new" });                              // 1001
        await host.CallOkAsync("model_create_elements", new { pid });                                      // 1002, 1003
        await host.CallOkAsync("model_transform_elements", new { pid, ids = new[] { 1003, 3 }, vector = new[] { 1002, 0, 0 } }); // 1004
        await host.CallOkAsync("model_set_values", new { pid, changes = new object[] { new { ids = new object[] { 1004, "1002", 77 }, set = new { Type = 1003, Offset = 1001 } } } });
        await host.CallOkAsync("schedule_read", new { pid, name = "new", offset = 0 });
        await host.CallOkAsync("model_create_elements", new { pid, level = 1001 });
        await host.CallOkAsync("recorder_stop");

        var export = await host.CallOkAsync("recorder_export", new { name = "created-ids" });
        var dir = export.GetProperty("scenario_dir").GetString()!;
        var steps = ScenarioLoader.Load(dir).Scenario!.Steps;

        Assert.Equal(
            """{"ids":["{step:04-model_create_elements.elements[1].id}",3],"vector":[1002,0,0]}""",
            steps[4].Args.ToJsonString());
        Assert.Equal(
            """{"changes":[{"ids":["{step:05-model_transform_elements.new_ids[0]}","{step:04-model_create_elements.elements[0].id}",77],"set":{"Type":"{step:04-model_create_elements.elements[1].id}","Offset":1001}}]}""",
            steps[5].Args.ToJsonString());
        Assert.Equal("{step:03-schedule_create.view_id}", steps[7].Args["level"]!.GetValue<string>());
        var left = Assert.Single(Todos(export), t => t.Contains("stays a number")); // not for a distance, a value or an id that no call returned as new
        Assert.Contains("step '05-model_transform_elements': id 3 stays a number", left);
        var validation = await host.CallOkAsync("scenario_validate", new { scenario_dir = dir });
        Assert.True(validation.GetProperty("ok").GetBoolean(), validation.GetRawText());

        host.Revit.LastId = 5000; // the replay gets other ids
        var replay = await host.CallOkAsync("scenario_run", new { scenario_dir = dir, pid });

        Assert.Equal("PASS", replay.GetProperty("verdict").GetString());
        var copied = host.Revit.Last("model_transform_elements").GetProperty("ids").EnumerateArray().ToArray();
        Assert.All(copied, v => Assert.Equal(JsonValueKind.Number, v.ValueKind));
        Assert.Equal(new long[] { 5004, 3 }, copied.Select(v => v.GetInt64())); // 5001, 5002: the two schedules
        Assert.Equal(5002, host.Revit.Last("model_create_elements").GetProperty("level").GetInt64());
    }

    private static string[] Todos(JsonElement export) => export.GetProperty("todos").EnumerateArray().Select(t => t.GetString()!).ToArray();

    /// <summary>The agent gives up a copy and starts again on a new one, where Revit gives the same ids again.</summary>
    [Fact]
    public async Task Export_AnotherCopyOfTheModel_StartsWithoutTheIdsOfTheFirst()
    {
        await using var host = new ScenarioHost();
        var pid = FakeRevit.ExistingPid;
        var original = Path.Combine(TestGateway.NewTempDir("revitagent_src_"), "model.rvt");
        File.WriteAllText(original, "m");
        async Task OpenCopy(string run)
        {
            var id = (await host.CallOkAsync("sandbox_create_run", new { name = run })).GetProperty("run_id").GetString();
            var copy = await host.CallOkAsync("sandbox_copy_model", new { source_path = original, run_id = id });
            await host.CallOkAsync("doc_open", new { pid, path = copy.GetProperty("copy_path").GetString() });
            host.Revit.LastId = 1000;
        }

        await host.CallOkAsync("recorder_start");
        await host.CallOkAsync("model_query_elements", new { pid, category = "Levels" }); // a look at the original first: nothing to give up yet
        await OpenCopy("first");
        await host.CallOkAsync("model_create_elements", new { pid, level = 1 });  // 1001, 1002
        await host.CallOkAsync("schedule_create", new { pid, name = "A" });       // 1003
        await OpenCopy("second");
        await host.CallOkAsync("model_create_elements", new { pid, level = 2 });  // 1001, 1002 again
        await host.CallOkAsync("model_transform_elements", new { pid, ids = new[] { 1001, 1003 }, vector = new[] { 0, 0, 1 } });
        await host.CallOkAsync("model_transform_elements", new { pid, ids = new[] { 1003 }, vector = new[] { 0, 0, 1 } });
        await host.CallOkAsync("recorder_stop");

        var export = await host.CallOkAsync("recorder_export", new { name = "again" });
        var dir = export.GetProperty("scenario_dir").GetString()!;
        Assert.Equal("""["{step:04-model_create_elements.elements[0].id}",1003]""", ScenarioLoader.Load(dir).Scenario!.Steps[4].Args["ids"]!.ToJsonString());
        Assert.Contains("from step '04-model_create_elements' on it worked on another one (#8 sandbox_copy_model)", Assert.Single(Todos(export), t => t.Contains("more than one copy")));
        Assert.Contains("id 1003 stays a number, because {step:03-schedule_create.view_id} made it on another copy", Assert.Single(Todos(export), t => t.Contains("stays a number")));
        Assert.Equal(2, File.ReadLines(Path.Combine(dir, "scenario.yaml")).Count(l => l.Contains("# TODO: ") && (l.Contains("more than one copy") || l.Contains("stays a number"))));

        host.Revit.LastId = 5000;
        await host.CallOkAsync("scenario_run", new { scenario_dir = dir, pid });
        var moved = host.Revit.Tools["model_transform_elements"].Calls.Select(c => c.GetProperty("ids")[0].GetInt64()).ToArray();
        Assert.Equal(5004, moved[2]); // 5001 to 5003 are the ones of the first copy; the first two calls are the recorded ones
    }

    [Fact]
    public async Task Export_AnIdThatIsCreatedAgain_BelongsToTheNewestStep_AlsoAfterARead()
    {
        await using var host = new ScenarioHost();
        var pid = FakeRevit.ExistingPid;
        await host.CallOkAsync("recorder_start");
        host.Revit.LastId = 0;
        await host.CallOkAsync("model_create_elements", new { pid });                     // 1, 2
        await host.CallOkAsync("model_query_elements", new { pid, category = "Levels" }); // shows 1, 2 and 3
        host.Revit.LastId = 0; // e.g. the first ones were undone
        await host.CallOkAsync("model_create_elements", new { pid });                     // 1, 2
        await host.CallOkAsync("model_transform_elements", new { pid, ids = new[] { 1, 3 }, vector = new[] { 0, 0, 1 } });

        var export = await host.CallOkAsync("recorder_export", new { name = "newest" });

        var steps = ScenarioLoader.Load(export.GetProperty("scenario_dir").GetString()!).Scenario!.Steps;
        Assert.Equal("""["{step:03-model_create_elements.elements[0].id}",3]""", steps[3].Args["ids"]!.ToJsonString());
        Assert.DoesNotContain(Todos(export), t => t.Contains("stays a number") || t.Contains("more than one copy"));
    }

    /// <summary>The edit tools also take a list that an agent sends as JSON text.</summary>
    [Fact]
    public async Task Export_FindsCreatedIds_InListsSentAsText()
    {
        await using var host = new ScenarioHost();
        var pid = FakeRevit.ExistingPid;
        await host.CallOkAsync("recorder_start");
        host.Revit.LastId = 1000;
        await host.CallOkAsync("model_create_elements", new { pid }); // 1001, 1002
        await host.CallOkAsync("model_transform_elements", new { pid, ids = "[1001, 7]", vector = "[0,0,1001]" });
        await host.CallOkAsync("model_set_values", new { pid, changes = """[{"ids":"[1002]","set":{"Type":1001,"Offset":1002}}]""" });
        await host.CallOkAsync("model_set_values", new { pid, changes = """[{"ids": [7], "set": {"Offset": 1002}}]""" });

        var export = await host.CallOkAsync("recorder_export", new { name = "text" });

        var steps = ScenarioLoader.Load(export.GetProperty("scenario_dir").GetString()!).Scenario!.Steps;
        const string First = "{step:01-model_create_elements.elements[0].id}";
        const string Second = "{step:01-model_create_elements.elements[1].id}";
        Assert.Equal($$"""{"ids":["{{First}}",7],"vector":"[0,0,1001]"}""", steps[1].Args.ToJsonString());
        Assert.Equal($$$"""{"changes":[{"ids":["{{{Second}}}"],"set":{"Type":"{{{First}}}","Offset":1002}}]}""", steps[2].Args.ToJsonString());
        Assert.Equal("""[{"ids": [7], "set": {"Offset": 1002}}]""", steps[3].Args["changes"]!.GetValue<string>()); // no created id: as recorded
        Assert.DoesNotContain(Todos(export), t => t.Contains("stays a number"));
    }
}
